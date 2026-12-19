using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Channels;
using MeaMod.DNS.Model;
using Xunit;

namespace Oscforge.Usb.Tests;

public sealed class OscQueryTests
{
    private static readonly IPAddress Lan = IPAddress.Parse("192.168.10.6");

    [Fact]
    public void HostInfoFollowsTheFirmwareRules()
    {
        Assert.Equal(new IPEndPoint(IPAddress.Loopback, 9000), OscQueryDiscovery.ParseHostInfo(
            """{"NAME":"VRChat","OSC_IP":"127.0.0.1","OSC_PORT":9000,"OSC_TRANSPORT":"UDP"}""", Lan, 18080));
        // Missing or unusable fields fall back to the address that answered and the mDNS port.
        Assert.Equal(new IPEndPoint(Lan, 18080), OscQueryDiscovery.ParseHostInfo("{}", Lan, 18080));
        Assert.Equal(new IPEndPoint(Lan, 18080),
            OscQueryDiscovery.ParseHostInfo("""{"OSC_IP":"","OSC_PORT":0,"OSC_TRANSPORT":"udp"}""", Lan, 18080));
        Assert.Equal(new IPEndPoint(Lan, 18080), OscQueryDiscovery.ParseHostInfo("""{"OSC_PORT":70000}""", Lan, 18080));
        Assert.Equal(new IPEndPoint(Lan, 18080), OscQueryDiscovery.ParseHostInfo("""{"OSC_PORT":"9000"}""", Lan, 18080));

        Assert.Null(OscQueryDiscovery.ParseHostInfo("""{"OSC_TRANSPORT":"TCP"}""", Lan, 18080));
        Assert.Null(OscQueryDiscovery.ParseHostInfo("""{"OSC_IP":"not-an-ip"}""", Lan, 18080));
        Assert.Null(OscQueryDiscovery.ParseHostInfo("""{"OSC_IP":"1"}""", Lan, 18080));
        Assert.Null(OscQueryDiscovery.ParseHostInfo("""{"OSC_IP":"::1"}""", Lan, 18080));
        Assert.Null(OscQueryDiscovery.ParseHostInfo("[]", Lan, 18080));
        Assert.Null(OscQueryDiscovery.ParseHostInfo("{", Lan, 18080));
    }

    [Fact]
    public void RecordsBuildInstancesAndHonorGoodbyes()
    {
        var records = new OscQueryRecords();
        var instance = new DomainName("VRChat-Client-AB12._oscjson._tcp.local");
        var host = new DomainName("pc.local");
        records.Add(new PTRRecord { Name = OscQueryRecords.ServiceType, DomainName = instance });
        records.Add(new PTRRecord { Name = new DomainName("_other._tcp.local"), DomainName = new DomainName("x._other._tcp.local") });
        Assert.Equal([instance], records.InstancesWithoutService());

        records.Add(new SRVRecord { Name = instance, Port = 18080, Target = host });
        Assert.Empty(records.InstancesWithoutService());
        Assert.Equal([host], records.HostsWithoutAddress());

        records.Add(new ARecord { Name = host, Address = Lan });
        var found = Assert.Single(records.Instances());
        Assert.Equal("VRChat-Client-AB12", found.Name);
        Assert.Equal(18080, found.Port);
        Assert.Equal([Lan], found.Addresses);

        records.Add(new PTRRecord { Name = OscQueryRecords.ServiceType, DomainName = instance, TTL = TimeSpan.Zero });
        Assert.Empty(records.Instances());
    }

    [Fact]
    public async Task LocalServicesAreQueriedOverLoopbackFirst()
    {
        var instance = new OscQueryInstance("VRChat", 18080, [Lan]);
        var asked = new List<Uri>();
        var service = await OscQueryDiscovery.ResolveAsync(instance, isLocal: true, (uri, _) =>
        {
            asked.Add(uri);
            return Task.FromResult("""{"OSC_IP":"127.0.0.1","OSC_PORT":9000}""");
        }, CancellationToken.None);
        Assert.Equal([new Uri("http://127.0.0.1:18080/?HOST_INFO")], asked);
        Assert.Equal(new OscQueryService("VRChat", new IPEndPoint(IPAddress.Loopback, 9000), true), service);

        // If loopback is refused, the advertised address is tried next.
        asked.Clear();
        service = await OscQueryDiscovery.ResolveAsync(instance, isLocal: true, (uri, _) =>
        {
            asked.Add(uri);
            return uri.Host == "127.0.0.1"
                ? Task.FromException<string>(new InvalidOperationException("unknown charset"))
                : Task.FromResult("{}");
        }, CancellationToken.None);
        Assert.Equal(2, asked.Count);
        Assert.Equal(new IPEndPoint(Lan, 18080), service?.Target);
    }

    [Fact]
    public async Task RemoteServicesAreNeverQueriedOverLoopback()
    {
        var asked = new List<Uri>();
        var service = await OscQueryDiscovery.ResolveAsync(new OscQueryInstance("Quest", 18080, [Lan]), isLocal: false,
            (uri, _) =>
            {
                asked.Add(uri);
                return Task.FromResult("""{"OSC_TRANSPORT":"TCP"}""");
            }, CancellationToken.None);
        Assert.Null(service);
        Assert.Equal([new Uri("http://192.168.10.6:18080/?HOST_INFO")], asked);
    }

    [Fact]
    public void NamedSelectionIsExactAndNeverFallsBack()
    {
        var a = new OscQueryService("VRChat", new IPEndPoint(Lan, 9000), false);
        var b = new OscQueryService("Other", new IPEndPoint(Lan, 9001), false);
        Assert.Equal(a, OscQueryDiscovery.FindByName([b, a], "VRChat"));
        Assert.Null(OscQueryDiscovery.FindByName([a, b], "vrchat"));
        Assert.Null(OscQueryDiscovery.FindByName([b], "VRChat"));
        Assert.Null(OscQueryDiscovery.FindByName([a, a with { Target = new IPEndPoint(Lan, 9002) }], "VRChat"));
    }

    [Fact]
    public async Task RelayWithoutTargetSendsNothingAndDoesNotResend()
    {
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var target = (IPEndPoint)receiver.Client.LocalEndPoint!;
        using var relay = OscUdpRelay.Create(target, "Receiver");
        var first = new OscBundle { Address = "/a", Params = { new OscParam { ValInt = 1 } } };
        var second = new OscBundle { Address = "/a", Params = { new OscParam { ValInt = 2 } } };

        relay.Retarget(null);
        relay.Send(first);
        Assert.Equal(1, relay.Unsent);
        relay.Retarget(target);
        relay.Send(second);
        var received = await receiver.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(OscMessage.Encode(second), received.Buffer);
        Assert.Equal(0, receiver.Available);
        Assert.Equal(1, relay.Sent);
        Assert.Throws<ArgumentException>(() => relay.Retarget(new IPEndPoint(IPAddress.IPv6Loopback, 9000)));
    }

    [Fact]
    public async Task TrackerFollowsTheSameNameOnlyAndPausesAfterTwoMisses()
    {
        var original = new IPEndPoint(Lan, 9000);
        var moved = new IPEndPoint(Lan, 9100);
        var other = new OscQueryService("Other", new IPEndPoint(Lan, 9200), false);
        using var relay = OscUdpRelay.Create(original, "VRChat");
        var results = Channel.CreateUnbounded<OscQuerySearchResult>();
        var calls = Channel.CreateUnbounded<int>();
        var count = 0;
        using var tracker = new OscQueryRelayTarget(relay, "VRChat", async token =>
        {
            await calls.Writer.WriteAsync(++count, token);
            return await results.Reader.ReadAsync(token);
        }, TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(1));

        async Task Answer(params OscQueryService[] services)
        {
            await calls.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            await results.Writer.WriteAsync(new(services, []));
        }
        async Task NextSearchStarted() =>
            await calls.Reader.WaitToReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        await Answer(new OscQueryService("VRChat", moved, true), other);
        await NextSearchStarted();
        Assert.Equal(moved, relay.Target);

        await Answer(other);
        await NextSearchStarted();
        Assert.Equal(moved, relay.Target);

        await Answer(other);
        await NextSearchStarted();
        Assert.Null(relay.Target);

        await Answer(new OscQueryService("VRChat", original, true));
        await NextSearchStarted();
        Assert.Equal(original, relay.Target);

        tracker.Dispose();
        await tracker.Completion.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
