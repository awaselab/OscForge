using System.Collections.Concurrent;
using Xunit;
using Payload = Oscforge.OscForgePacket.PayloadOneofCase;

namespace Oscforge.Usb.Tests;

public sealed class UsbTests
{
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
                    Reply(new()
                    {
                        SyncResp = new()
                        {
                            Synced = true,
                            Mode = request.SyncReq.RequestUsbMode
                                ? SyncResponse.Types.OperationMode.ModeHybrid
                                : SyncResponse.Types.OperationMode.ModeStandalone
                        }
                    });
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
                    Reply(new() { Pong = new() { Timestamp = request.Ping.Timestamp } });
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
