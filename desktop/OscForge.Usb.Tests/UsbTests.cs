using System.Collections.Concurrent;
using Xunit;
using Payload = Oscforge.OscForgePacket.PayloadOneofCase;

namespace Oscforge.Usb.Tests;

public sealed class UsbTests
{
    [Fact]
    public void ProtocolCompatibilityWarnsWithoutAssumingLegacyFirmwareVersion()
    {
        var board = new BoardInfoResponse { Board = XiaoFirmware.BoardName };
        Assert.Contains("does not report", ProtocolCompatibility.Warning(board));
        Assert.True(ProtocolCompatibility.CanInstallBundledFirmware(board));

        board.ProtocolVersion = ProtocolCompatibility.Version;
        Assert.Null(ProtocolCompatibility.Warning(board));
        Assert.False(ProtocolCompatibility.CanInstallBundledFirmware(board));

        board.ProtocolVersion = ProtocolCompatibility.Version + 1;
        Assert.Contains("Update OscForge Desktop", ProtocolCompatibility.Warning(board));
        Assert.False(ProtocolCompatibility.CanInstallBundledFirmware(board));

        board.ProtocolVersion = 0;
        board.Board = "Other board";
        Assert.Contains("custom sketch", ProtocolCompatibility.Warning(board));
        Assert.False(ProtocolCompatibility.CanInstallBundledFirmware(board));
    }

    [Fact]
    public void BoardProtocolVersionRoundTripsAndIsOptional()
    {
        var oldBoard = BoardInfoResponse.Parser.ParseFrom(Array.Empty<byte>());
        Assert.Equal(0U, oldBoard.ProtocolVersion);
        var wireBoard = BoardInfoResponse.Parser.ParseFrom(new byte[] { 0x28, 0x01 });
        Assert.Equal(1U, wireBoard.ProtocolVersion);
        var board = new OscForgePacket
        {
            BoardInfoResp = new() { Board = XiaoFirmware.BoardName, ProtocolVersion = ProtocolCompatibility.Version }
        };
        Assert.Equal(board, Feed(new UsbFrame(), UsbFrame.Encode(board)));
    }

    [Fact]
    public void FramesMatchTheFirmwareWireFormat()
    {
        var ping = new OscForgePacket { Sequence = 1, Ping = new() { Timestamp = 42 } };
        // Protobuf bytes: 08 01 2A 02 08 2A. No embedded zeros.
        Assert.Equal(new byte[] { 7, 8, 1, 42, 2, 8, 42, 0 }, UsbFrame.Encode(ping));
        var parser = new UsbFrame();
        Assert.Equal(ping, Feed(parser, [7, 8, 1, 42, 2, 8, 42, 0]));
        var config = new OscForgePacket { ConfigSetReq = new() { Device = new() { DeviceName = new('a', 510) } } };
        Assert.Equal(config, Feed(parser, UsbFrame.Encode(config)));
        var zero = new OscForgePacket { OscBundle = new() { Params = { new OscParam { ValFloat = 0 } } } };
        Assert.Equal(zero, Feed(parser, UsbFrame.Encode(zero)));
    }

    [Fact]
    public void DecoderRecoversAfterMalformedAndOversizedFrames()
    {
        var parser = new UsbFrame();
        Assert.Throws<InvalidDataException>(() => Feed(parser, [4, 8, 0]));
        var oversized = Enumerable.Repeat((byte)1, 4000).Append((byte)0);
        Assert.Throws<InvalidDataException>(() => Feed(parser, oversized));
        var board = new OscForgePacket { BoardInfoReq = new() };
        Assert.Equal(board, Feed(parser, UsbFrame.Encode(board)));
    }

    [Fact]
    public async Task SettingsAndMonitorShareTheLinkWithoutSwitchingModesOnConnect()
    {
        var link = new FakeLink();
        await using var usb = new UsbSession(link);
        Assert.Equal("test board", (await usb.GetBoardAsync()).Board);
        Assert.Equal(Payload.BoardInfoReq, Assert.Single(link.Sent).PayloadCase);
        var response = await usb.SetMonitoringAsync(true);
        Assert.Equal(SyncResponse.Types.OperationMode.ModeHybrid, response.Mode);
        using var sampleTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var sample = await usb.Values.ReadAsync(sampleTimeout.Token);
        Assert.Equal("/axis", sample.Address);
        Assert.Equal(0.5f, Assert.Single(sample.Params).ValFloat);
        Assert.True((await usb.SaveIoAsync(new IoConfig { SchemaVersion = 1 })).Ok);
        Assert.True(Assert.Single(link.Sent, p => p.PayloadCase == Payload.IoConfigSetReq).IoConfigSetReq.Persist);
        Assert.Equal(SyncResponse.Types.OperationMode.ModeStandalone, (await usb.SetMonitoringAsync(false)).Mode);
        await usb.GetBoardAsync();
        Assert.False(usb.Values.TryRead(out _));
        Assert.Equal(1, usb.InvalidFrames);
    }

    [Fact]
    public async Task AnUnacknowledgedWriteIsNotRetriedAndClosesTheSession()
    {
        var link = new FakeLink { DropWrites = true };
        var usb = new UsbSession(link, TimeSpan.FromMilliseconds(50));
        var error = await Assert.ThrowsAsync<IOException>(() => usb.SaveIoAsync(new IoConfig()));
        Assert.Contains("may have been applied", error.Message);
        Assert.Single(link.Sent);
        await Assert.ThrowsAsync<IOException>(() => usb.GetBoardAsync());
        await Assert.ThrowsAsync<TimeoutException>(() => usb.DisposeAsync().AsTask());
    }

    [Fact]
    public async Task ReadRequestsAreRetriedOnceAfterTimeout()
    {
        var link = new FakeLink
        {
            DropFirstReplyFor =
            [
                Payload.BoardInfoReq,
                Payload.ConfigGetReq,
                Payload.IoConfigGetReq
            ]
        };
        await using var usb = new UsbSession(link, TimeSpan.FromMilliseconds(50));

        Assert.Equal("test board", (await usb.GetBoardAsync()).Board);
        Assert.True((await usb.GetConfigAsync()).Ok);
        Assert.True((await usb.GetIoAsync()).Ok);

        Assert.Equal(2, link.Sent.Count(packet => packet.PayloadCase == Payload.BoardInfoReq));
        Assert.Equal(2, link.Sent.Count(packet => packet.PayloadCase == Payload.ConfigGetReq));
        Assert.Equal(2, link.Sent.Count(packet => packet.PayloadCase == Payload.IoConfigGetReq));
    }

    [Fact]
    public async Task ReadRequestStopsAfterItsSingleRetryAlsoTimesOut()
    {
        var link = new FakeLink { DropEveryReplyFor = [Payload.BoardInfoReq] };
        var usb = new UsbSession(link, TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAsync<TimeoutException>(() => usb.GetBoardAsync());

        Assert.Equal(2, link.Sent.Count(packet => packet.PayloadCase == Payload.BoardInfoReq));
        await Assert.ThrowsAsync<TimeoutException>(() => usb.DisposeAsync().AsTask());
    }

    [Fact]
    public async Task MonitoringRequestIsNotRetriedAfterTimeout()
    {
        var link = new FakeLink { DropEveryReplyFor = [Payload.SyncReq] };
        var usb = new UsbSession(link, TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAsync<TimeoutException>(() => usb.SetMonitoringAsync(true));

        Assert.Single(link.Sent);
        await Assert.ThrowsAsync<TimeoutException>(() => usb.DisposeAsync().AsTask());
    }

    [Fact]
    public async Task MissingPongAfterSyncFaultsTheSession()
    {
        var link = new FakeLink { DropPong = true };
        var usb = new UsbSession(link);
        await usb.SetMonitoringAsync(true);
        await Assert.ThrowsAsync<TimeoutException>(() => usb.Completion.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Single(link.Sent, p => p.PayloadCase == Payload.Ping);
        await Assert.ThrowsAsync<TimeoutException>(() => usb.DisposeAsync().AsTask());
    }

    [Fact]
    public async Task RelayForwardsOnlyWhileTheDeviceConfirmsPcRelay()
    {
        var link = new FakeLink();
        await using var usb = new UsbSession(link);
        var forwarded = new ConcurrentQueue<OscBundle>();
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.Equal(SyncResponse.Types.OperationMode.ModeHybrid, (await usb.SetMonitoringAsync(true)).Mode);
        var response = await usb.StartRelayAsync(bundle => { forwarded.Enqueue(bundle); first.TrySetResult(); });
        Assert.Equal(SyncResponse.Types.OperationMode.ModePcRelay, response.Mode);
        await first.Task.WaitAsync(TimeSpan.FromSeconds(3));
        // The monitor still receives relayed values.
        Assert.Equal("/axis", (await usb.Values.ReadAsync()).Address);

        await usb.SetMonitoringAsync(false);
        await usb.GetBoardAsync();
        var bundle = Assert.Single(forwarded);
        Assert.Equal("/axis", bundle.Address);
        var request = link.Sent.Last(p => p.PayloadCase == Payload.SyncReq).SyncReq;
        Assert.False(request.RequestUsbMode || request.RequestPcRelay);
    }

    [Fact]
    public async Task FirmwareWithoutRelaySupportOnlyMonitors()
    {
        var link = new FakeLink { SupportsRelay = false };
        await using var usb = new UsbSession(link);
        var forwarded = 0;
        var response = await usb.StartRelayAsync(_ => Interlocked.Increment(ref forwarded));
        Assert.Equal(SyncResponse.Types.OperationMode.ModeHybrid, response.Mode);
        Assert.Equal("/axis", (await usb.Values.ReadAsync()).Address);
        await usb.GetBoardAsync();
        Assert.Equal(0, Volatile.Read(ref forwarded));
    }

    [Fact]
    public async Task RelayFaultsWhenTheDeviceHasFallenBackToDirectOsc()
    {
        var link = new FakeLink { PongMode = SyncResponse.Types.OperationMode.ModeStandalone };
        var usb = new UsbSession(link);
        await usb.StartRelayAsync(_ => { });
        var error = await Assert.ThrowsAsync<InvalidDataException>(
            () => usb.Completion.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Contains("left PC relay mode", error.Message);
        await Assert.ThrowsAsync<InvalidDataException>(() => usb.DisposeAsync().AsTask());
    }

    [Fact]
    public void OscMessagesKeepAddressTypesAndArgumentOrder()
    {
        var bundle = new OscBundle
        {
            Address = "/a",
            Params =
            {
                new OscParam { ValInt = -2 }, new OscParam { ValFloat = 0.5f },
                new OscParam { ValStr = "hi" }, new OscParam { ValBool = true }, new OscParam { ValBool = false }
            }
        };
        Assert.Equal(new byte[]
        {
            (byte)'/', (byte)'a', 0, 0,
            (byte)',', (byte)'i', (byte)'f', (byte)'s', (byte)'T', (byte)'F', 0, 0,
            0xFF, 0xFF, 0xFF, 0xFE, 0x3F, 0x00, 0x00, 0x00, (byte)'h', (byte)'i', 0, 0
        }, OscMessage.Encode(bundle));
        Assert.Throws<InvalidDataException>(() => OscMessage.Encode(new OscBundle { Address = "/a" }));
    }

    [Fact]
    public async Task UdpRelaySendsEncodedMessages()
    {
        using var receiver = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        var port = ((System.Net.IPEndPoint)receiver.Client.LocalEndPoint!).Port;
        using var relay = await OscUdpRelay.CreateAsync("127.0.0.1", port);
        var bundle = new OscBundle { Address = "/v", Params = { new OscParam { ValFloat = 1 } } };
        relay.Send(bundle);
        relay.Send(new OscBundle { Address = "bad" });
        var received = await receiver.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(OscMessage.Encode(bundle), received.Buffer);
        Assert.Equal(1, relay.Sent);
        Assert.Equal(1, relay.Failed);

        relay.Rules = RelayRuleSet.Create(
        [
            new RelayRule { Address = "/v", OutputAddress = "/w", OutputType = RelayOutputType.Int },
            new RelayRule { Address = "/x", Drop = true }
        ]);
        relay.Send(new OscBundle { Address = "/x", Params = { new OscParam { ValInt = 1 } } });
        relay.Send(bundle);
        received = await receiver.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(OscMessage.Encode(new OscBundle { Address = "/w", Params = { new OscParam { ValInt = 1 } } }),
            received.Buffer);
        Assert.Equal(1, relay.Dropped);
    }

    private static OscForgePacket? Feed(UsbFrame parser, IEnumerable<byte> bytes)
    {
        OscForgePacket? packet = null;
        foreach (var value in bytes)
            packet = parser.Push(value) ?? packet;
        return packet;
    }

    private sealed class FakeLink : IUsbLink
    {
        private readonly Queue<byte> replies = new();
        private readonly Dictionary<Payload, int> requestCounts = [];
        public ConcurrentQueue<OscForgePacket> Sent { get; } = new();
        public bool DropWrites { get; init; }
        public bool DropPong { get; init; }
        public bool SupportsRelay { get; init; } = true;
        public SyncResponse.Types.OperationMode? PongMode { get; init; }
        private SyncResponse.Types.OperationMode mode;
        public HashSet<Payload> DropFirstReplyFor { get; init; } = [];
        public HashSet<Payload> DropEveryReplyFor { get; init; } = [];

        public int Read(byte[] buffer)
        {
            if (replies.TryDequeue(out var value))
            {
                buffer[0] = value;
                return 1;
            }
            Thread.Sleep(5);
            return 0;
        }

        public void Write(byte[] buffer)
        {
            var request = Feed(new UsbFrame(), buffer)!;
            Sent.Enqueue(request);
            var requestCount = requestCounts.GetValueOrDefault(request.PayloadCase);
            requestCounts[request.PayloadCase] = requestCount + 1;
            if (DropEveryReplyFor.Contains(request.PayloadCase) ||
                (DropFirstReplyFor.Contains(request.PayloadCase) && requestCount == 0))
                return;
            switch (request.PayloadCase)
            {
                case Payload.BoardInfoReq:
                    Reply(new() { BoardInfoResp = new() { Board = "test board" } });
                    break;
                case Payload.ConfigGetReq:
                    Reply(new() { ConfigGetResp = new() { Ok = true } });
                    break;
                case Payload.IoConfigGetReq:
                    Reply(new() { IoConfigGetResp = new() { Ok = true } });
                    break;
                case Payload.SyncReq:
                    mode = request.SyncReq.RequestPcRelay && SupportsRelay
                        ? SyncResponse.Types.OperationMode.ModePcRelay
                        : request.SyncReq.RequestUsbMode
                            ? SyncResponse.Types.OperationMode.ModeHybrid
                            : SyncResponse.Types.OperationMode.ModeStandalone;
                    Reply(new() { SyncResp = new() { Synced = true, Mode = mode } });
                    if (request.SyncReq.RequestUsbMode)
                    {
                        foreach (var value in new byte[] { 4, 8, 0 })
                            replies.Enqueue(value);
                    }
                    Reply(new() { OscBundle = new() { Address = "/axis", Params = { new OscParam { ValFloat = 0.5f } } } });
                    break;
                case Payload.IoConfigSetReq when !DropWrites:
                    Reply(new() { IoConfigSetResp = new() { Ok = true } });
                    break;
                case Payload.Ping when !DropPong:
                    Reply(new() { Pong = new() { Timestamp = request.Ping.Timestamp, Mode = PongMode ?? mode } });
                    break;
            }
        }

        private void Reply(OscForgePacket packet)
        {
            packet.Sequence = 999;
            foreach (var value in UsbFrame.Encode(packet))
                replies.Enqueue(value);
        }

        public void Dispose() { }
    }
}
