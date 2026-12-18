using System.Diagnostics;
using System.IO.Ports;
using System.Threading.Channels;
using Google.Protobuf;
using Payload = Oscforge.OscForgePacket.PayloadOneofCase;

namespace Oscforge.Usb;

internal interface IUsbLink : IDisposable
{
    int Read(byte[] buffer);
    void Write(byte[] buffer);
}

public sealed class UsbSession : IAsyncDisposable
{
    private static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(2);
    // Firmware returns to direct OSC 3 s after its last keepalive; stop relaying before that.
    private static readonly TimeSpan RelayDeadline = TimeSpan.FromSeconds(2);

    private sealed class SerialLink(SerialPort port) : IUsbLink
    {
        public int Read(byte[] buffer)
        {
            try { return port.Read(buffer, 0, buffer.Length); }
            catch (TimeoutException) { return 0; }
        }
        public void Write(byte[] buffer) => port.Write(buffer, 0, buffer.Length);
        public void Dispose() => port.Dispose();
    }

    private sealed record Command(
        OscForgePacket Packet, Payload Expected, bool Mutating, bool RetryOnTimeout,
        Action<OscBundle>? Relay = null)
    {
        public TaskCompletionSource<OscForgePacket> Reply { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Retried { get; set; }
    }

    private readonly Channel<Command> commands = Channel.CreateUnbounded<Command>();
    private readonly Channel<OscBundle> values = Channel.CreateBounded<OscBundle>(
        new BoundedChannelOptions(256) { FullMode = BoundedChannelFullMode.DropOldest, SingleWriter = true });
    private readonly CancellationTokenSource stop = new();
    private readonly TimeSpan requestTimeout;
    private readonly Task worker;
    private int invalidFrames;
    public int InvalidFrames => Volatile.Read(ref invalidFrames);
    public ChannelReader<OscBundle> Values => values.Reader;
    public Task Completion => worker;

    public static string[] GetPorts()
    {
        var ports = SerialPort.GetPortNames().AsEnumerable();
        if (OperatingSystem.IsMacOS())
            ports = ports.Concat(Directory.EnumerateFiles("/dev", "cu.*"))
                .Select(p => p.StartsWith("/dev/tty.", StringComparison.Ordinal) ? "/dev/cu." + p[9..] : p)
                .Where(File.Exists)
                .Where(p => !p.Equals("/dev/cu.Bluetooth-Incoming-Port", StringComparison.Ordinal));
        return ports.Distinct().Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static Task<UsbSession> OpenAsync(string name) => Task.Run(() =>
    {
        // Windows usbser can leave RTS asserted and DTR deasserted on close, holding the ESP32 in reset.
        // Keep RTS deasserted on Windows and preserve the existing line settings elsewhere.
        var port = new SerialPort(name, 115200)
        {
            ReadTimeout = 50, WriteTimeout = 500, DtrEnable = true, RtsEnable = !OperatingSystem.IsWindows()
        };
        try
        {
            port.Open();
            return new UsbSession(new SerialLink(port));
        }
        catch
        {
            port.Dispose();
            throw;
        }
    });

    internal UsbSession(IUsbLink link, TimeSpan? requestTimeout = null)
    {
        this.requestTimeout = requestTimeout ?? DefaultRequestTimeout;
        worker = Task.Run(() => Run(link));
    }

    public async Task<SyncResponse> SetMonitoringAsync(bool enabled)
    {
        var response = (await Request(new()
        {
            SyncReq = new() { ClientVersion = 1, RequestUsbMode = enabled }
        }, Payload.SyncResp)).SyncResp;
        if (!response.Synced || (enabled
                ? response.Mode is not (SyncResponse.Types.OperationMode.ModeUsbDirect or
                    SyncResponse.Types.OperationMode.ModeHybrid)
                : response.Mode != SyncResponse.Types.OperationMode.ModeStandalone))
            throw new InvalidDataException("Device did not enter the requested operating mode.");
        return response;
    }

    /// <summary>
    /// Asks the device to stop direct OSC and forwards its USB values to <paramref name="relay"/>.
    /// Values are forwarded only after the device confirms <c>MODE_PC_RELAY</c>. Firmware without
    /// relay support stays in USB/hybrid monitoring and nothing is forwarded.
    /// </summary>
    public async Task<SyncResponse> StartRelayAsync(Action<OscBundle> relay)
    {
        ArgumentNullException.ThrowIfNull(relay);
        var response = (await Request(new()
        {
            SyncReq = new() { ClientVersion = 1, RequestUsbMode = true, RequestPcRelay = true }
        }, Payload.SyncResp, relay: relay)).SyncResp;
        if (!response.Synced || response.Mode == SyncResponse.Types.OperationMode.ModeStandalone)
            throw new InvalidDataException("Device did not enter the requested operating mode.");
        return response;
    }

    public async Task<ConfigGetResponse> GetConfigAsync() =>
        (await Request(new() { ConfigGetReq = new() { IncludeSensitive = true } }, Payload.ConfigGetResp,
            retryOnTimeout: true))
        .ConfigGetResp;

    public async Task<BoardInfoResponse> GetBoardAsync() =>
        (await Request(new() { BoardInfoReq = new() }, Payload.BoardInfoResp, retryOnTimeout: true)).BoardInfoResp;

    public async Task<IoConfigGetResponse> GetIoAsync() =>
        (await Request(new() { IoConfigGetReq = new() }, Payload.IoConfigGetResp,
            retryOnTimeout: true)).IoConfigGetResp;

    public async Task<ConfigSetResponse> SaveConfigAsync(DeviceConfig device, WifiConfig wifi) =>
        (await Request(new() { ConfigSetReq = new() { Device = device, Wifi = wifi, Persist = true } },
            Payload.ConfigSetResp, mutating: true)).ConfigSetResp;

    public async Task<IoConfigSetResponse> SaveIoAsync(IoConfig config) =>
        (await Request(new() { IoConfigSetReq = new() { Config = config, Persist = true } },
            Payload.IoConfigSetResp, mutating: true)).IoConfigSetResp;

    private Task<OscForgePacket> Request(
        OscForgePacket packet, Payload expected, bool mutating = false, bool retryOnTimeout = false,
        Action<OscBundle>? relay = null)
    {
        var command = new Command(packet, expected, mutating, retryOnTimeout, relay);
        if (!commands.Writer.TryWrite(command))
            throw new IOException("USB session is closed.");
        return command.Reply.Task;
    }

    private void Run(IUsbLink link)
    {
        var frame = new UsbFrame();
        var buffer = new byte[1024];
        uint sequence = 0;
        uint? expectedPong = null;
        var lastPing = Stopwatch.GetTimestamp();
        // relayAlive is when the latest acknowledged request left the PC, so it precedes the device's own timer.
        long relayAlive = 0;
        Action<OscBundle>? relay = null;
        long sentAt = 0;
        Command? pending = null;
        Exception? error = null;
        var monitoring = false;

        void Send(OscForgePacket packet)
        {
            packet.Sequence = ++sequence;
            link.Write(UsbFrame.Encode(packet));
        }

        try
        {
            using (link)
            {
                while (!stop.IsCancellationRequested)
                {
                    if (pending is not null && Stopwatch.GetElapsedTime(sentAt) >= requestTimeout)
                    {
                        if (!pending.RetryOnTimeout || pending.Retried)
                            throw new TimeoutException($"Timed out waiting for {pending.Expected}.");
                        pending.Retried = true;
                        sentAt = Stopwatch.GetTimestamp();
                        Send(pending.Packet);
                    }
                    if (monitoring && Stopwatch.GetElapsedTime(lastPing).TotalSeconds >= 1)
                    {
                        if (expectedPong.HasValue)
                            throw new TimeoutException("Device stopped responding to USB keepalives.");
                        expectedPong = unchecked((uint)Environment.TickCount64);
                        lastPing = Stopwatch.GetTimestamp();
                        Send(new() { Ping = new() { Timestamp = expectedPong.Value } });
                    }
                    if (pending is null && commands.Reader.TryRead(out pending))
                    {
                        // Stop forwarding before any mode change reaches the device, so direct OSC
                        // never resumes while the PC is still sending.
                        if (pending.Packet.PayloadCase == Payload.SyncReq)
                            relay = null;
                        sentAt = Stopwatch.GetTimestamp();
                        Send(pending.Packet);
                    }

                    var count = link.Read(buffer);
                    for (int i = 0; i < count; i++)
                    {
                        OscForgePacket? packet;
                        try { packet = frame.Push(buffer[i]); }
                        catch (Exception ex) when (ex is InvalidDataException or InvalidProtocolBufferException)
                        {
                            Interlocked.Increment(ref invalidFrames);
                            continue;
                        }
                        if (packet is null)
                            continue;
                        if (packet.PayloadCase == Payload.Pong && packet.Pong.Timestamp == expectedPong)
                        {
                            expectedPong = null;
                            if (relay is not null)
                            {
                                if (packet.Pong.Mode != SyncResponse.Types.OperationMode.ModePcRelay)
                                    throw new InvalidDataException(
                                        "Device left PC relay mode and resumed direct OSC. PC relay stopped.");
                                relayAlive = lastPing;
                            }
                        }
                        else if (packet.PayloadCase == Payload.OscBundle && monitoring)
                        {
                            values.Writer.TryWrite(packet.OscBundle);
                            if (relay is not null && Stopwatch.GetElapsedTime(relayAlive) < RelayDeadline)
                                relay(packet.OscBundle);
                        }
                        // Firmware uses independent TX sequence numbers; serialize requests and match the response kind.
                        else if (pending is not null && packet.PayloadCase == pending.Expected)
                        {
                            if (packet.PayloadCase == Payload.SyncResp)
                            {
                                monitoring = packet.SyncResp.Synced && packet.SyncResp.Mode !=
                                    SyncResponse.Types.OperationMode.ModeStandalone;
                                expectedPong = null;
                                lastPing = Stopwatch.GetTimestamp();
                                relay = monitoring && packet.SyncResp.Mode ==
                                    SyncResponse.Types.OperationMode.ModePcRelay ? pending.Relay : null;
                                relayAlive = sentAt;
                            }
                            pending.Reply.SetResult(packet);
                            pending = null;
                        }
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or TimeoutException)
        {
            error = ex;
            throw;
        }
        finally
        {
            commands.Writer.TryComplete(error);
            values.Writer.TryComplete(error);
            var failure = error ?? new IOException("USB session was disconnected.");
            if (pending is not null)
                pending.Reply.TrySetException(pending.Mutating
                    ? new IOException("The update may have been applied. Read it back before retrying.", failure)
                    : failure);
            while (commands.Reader.TryRead(out var next))
                next.Reply.TrySetException(failure);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        try { await worker; }
        finally { stop.Dispose(); }
    }
}
