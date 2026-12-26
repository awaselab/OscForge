using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Channels;

namespace Oscforge.Usb;

/// <summary>
/// Receives OSC messages over UDP (for example from an ESP32 in Direct UDP mode) and passes each one to an
/// <see cref="OscUdpRelay"/>. Decoded messages are also published on <see cref="Values"/> for monitoring.
/// </summary>
public sealed class OscUdpReceiver : IDisposable
{
    private const int MaximumPacketBytes = 65_507;

    private readonly Socket socket;
    private readonly CancellationTokenSource stop = new();
    private readonly Channel<OscBundle> values = Channel.CreateBounded<OscBundle>(
        new BoundedChannelOptions(256) { FullMode = BoundedChannelFullMode.DropOldest, SingleWriter = true });
    private long received;
    private long invalid;
    private long looped;

    private OscUdpReceiver(Socket socket, OscUdpRelay relay)
    {
        this.socket = socket;
        Relay = relay;
        Port = ((IPEndPoint)socket.LocalEndPoint!).Port;
        Completion = Task.Run(() => RunAsync(stop.Token));
    }

    public OscUdpRelay Relay { get; }

    /// <summary>UDP port the receiver listens on, on every IPv4 interface.</summary>
    public int Port { get; }

    public ChannelReader<OscBundle> Values => values.Reader;

    /// <summary>OSC messages received and passed to the relay.</summary>
    public long Received => Interlocked.Read(ref received);

    /// <summary>Packets that were not a supported OSC message.</summary>
    public long Invalid => Interlocked.Read(ref invalid);

    /// <summary>Packets sent by this relay to itself; they are discarded so values never loop.</summary>
    public long Looped => Interlocked.Read(ref looped);

    internal Task Completion { get; }

    /// <summary>Listens on <paramref name="port"/> (0 picks a free port) and relays through <paramref name="relay"/>.</summary>
    public static OscUdpReceiver Start(int port, OscUdpRelay relay)
    {
        ArgumentNullException.ThrowIfNull(relay);
        if (port is < 0 or > 65535)
            throw new InvalidDataException("Listen port must be an integer from 1 to 65535.");
        if (relay.Target is { } target && IsLocalEndpoint(target, port))
            throw new InvalidDataException(
                $"The relay target {target} is this receiver. Choose a different listen port or relay target.");
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            if (OperatingSystem.IsWindows())
                socket.ExclusiveAddressUse = true;
            socket.Bind(new IPEndPoint(IPAddress.Any, port));
        }
        catch (SocketException ex)
        {
            socket.Dispose();
            throw new IOException(ex.SocketErrorCode == SocketError.AddressAlreadyInUse
                ? $"UDP port {port} is already in use by another application."
                : $"Could not listen on UDP port {port}: {ex.Message}", ex);
        }
        return new OscUdpReceiver(socket, relay);
    }

    /// <summary>Returns true when <paramref name="target"/> is UDP <paramref name="port"/> on this PC.</summary>
    public static bool IsLocalEndpoint(IPEndPoint target, int port) =>
        target.Port == port && IsLocalAddress(target.Address);

    private static bool IsLocalAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
            return true;
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .SelectMany(nic => nic.GetIPProperties().UnicastAddresses)
                .Any(unicast => unicast.Address.Equals(address));
        }
        catch (NetworkInformationException)
        {
            return false;
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[MaximumPacketBytes];
        EndPoint any = new IPEndPoint(IPAddress.Any, 0);
        while (!cancellationToken.IsCancellationRequested)
        {
            SocketReceiveFromResult result;
            try { result = await socket.ReceiveFromAsync(buffer, SocketFlags.None, any, cancellationToken); }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionReset or SocketError.MessageSize)
            {
                // Windows reports ICMP errors and oversized datagrams on the next receive; keep listening.
                Interlocked.Increment(ref invalid);
                continue;
            }
            var source = (IPEndPoint)result.RemoteEndPoint;
            if (Relay.LocalPort is { } relayPort && IsLocalEndpoint(source, relayPort))
            {
                Interlocked.Increment(ref looped);
                continue;
            }
            if (OscMessage.TryDecode(buffer.AsSpan(0, result.ReceivedBytes)) is not { } bundle)
            {
                Interlocked.Increment(ref invalid);
                continue;
            }
            Interlocked.Increment(ref received);
            Relay.Send(bundle);
            values.Writer.TryWrite(bundle);
        }
    }

    /// <summary>Stops listening. The relay is not disposed.</summary>
    public void Dispose()
    {
        stop.Cancel();
        socket.Dispose();
        values.Writer.TryComplete();
    }
}
