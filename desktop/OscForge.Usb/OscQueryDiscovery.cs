using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using MeaMod.DNS.Model;
using MeaMod.DNS.Multicast;

namespace Oscforge.Usb;

/// <summary>An OSCQuery service whose <c>HOST_INFO</c> advertised a compatible UDP OSC endpoint.</summary>
public sealed record OscQueryService(string Name, IPEndPoint Target, bool IsLocal);

/// <summary>Services found by one search, and instance names whose <c>HOST_INFO</c> could not be used.</summary>
public sealed record OscQuerySearchResult(IReadOnlyList<OscQueryService> Services, IReadOnlyList<string> Unresolved);

/// <summary>An mDNS-announced <c>_oscjson._tcp</c> instance before its <c>HOST_INFO</c> is read.</summary>
internal sealed record OscQueryInstance(string Name, int Port, IReadOnlyList<IPAddress> Addresses);

/// <summary>Finds OSCQuery services with mDNS and reads their UDP OSC endpoint from <c>HOST_INFO</c>.</summary>
public static class OscQueryDiscovery
{
    private static readonly TimeSpan BrowseRound = TimeSpan.FromSeconds(1);
    private const int BrowseRounds = 3;
    private static readonly TimeSpan HttpTimeout = TimeSpan.FromMilliseconds(1500);

    public static async Task<OscQuerySearchResult> SearchAsync(CancellationToken cancellationToken = default)
    {
        var instances = await BrowseAsync(cancellationToken);
        var localAddresses = LocalAddresses();
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            Timeout = HttpTimeout,
            MaxResponseContentBufferSize = 64 * 1024
        };
        var resolved = await Task.WhenAll(instances.Select(instance => ResolveAsync(instance,
            instance.Addresses.Any(localAddresses.Contains), (uri, token) => http.GetStringAsync(uri, token),
            cancellationToken)));
        var services = new List<OscQueryService>();
        var unresolved = new List<string>();
        for (var i = 0; i < instances.Count; i++)
        {
            if (resolved[i] is { } service)
                services.Add(service);
            else
                unresolved.Add(instances[i].Name);
        }
        services.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        unresolved.Sort(StringComparer.Ordinal);
        return new(services, unresolved);
    }

    /// <summary>
    /// Returns the only service whose instance name equals <paramref name="name"/> exactly (case-sensitive),
    /// or null when it is missing or ambiguous. Never substitutes another service.
    /// </summary>
    public static OscQueryService? FindByName(IEnumerable<OscQueryService> services, string name) =>
        services.Where(service => string.Equals(service.Name, name, StringComparison.Ordinal)).Take(2).ToArray()
            is [var only] ? only : null;

    /// <summary>
    /// Applies the firmware's <c>HOST_INFO</c> rules: <c>OSC_TRANSPORT</c> must be absent, empty, or <c>UDP</c>
    /// (any case); an <c>OSC_PORT</c> that is not an integer from 1 to 65535 uses the mDNS port; a missing or
    /// empty <c>OSC_IP</c> uses the address that answered. Returns null for an incompatible or invalid answer.
    /// Only IPv4 targets are accepted.
    /// </summary>
    public static IPEndPoint? ParseHostInfo(string json, IPAddress answeredBy, int servicePort)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            if (root.TryGetProperty("OSC_TRANSPORT", out var transport) &&
                !(transport.ValueKind == JsonValueKind.String && transport.GetString() is { } name &&
                    (name.Length == 0 || name.Equals("UDP", StringComparison.OrdinalIgnoreCase))))
                return null;

            var port = root.TryGetProperty("OSC_PORT", out var oscPort) &&
                oscPort.ValueKind == JsonValueKind.Number && oscPort.TryGetInt32(out var value) &&
                value is >= 1 and <= 65535
                    ? value
                    : servicePort;
            if (port is < 1 or > 65535)
                return null;

            var address = answeredBy;
            if (root.TryGetProperty("OSC_IP", out var oscIp))
            {
                if (oscIp.ValueKind != JsonValueKind.String)
                    return null;
                var text = oscIp.GetString()!;
                if (text.Length != 0 && !TryParseIpv4(text, out address))
                    return null;
            }
            return address.AddressFamily == AddressFamily.InterNetwork ? new IPEndPoint(address, port) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Reads <c>HOST_INFO</c> for one instance. A service on this PC is asked over loopback first, because
    /// some hosts (VRChat on Windows) only answer local applications there.
    /// </summary>
    internal static async Task<OscQueryService?> ResolveAsync(OscQueryInstance instance, bool isLocal,
        Func<Uri, CancellationToken, Task<string>> fetch, CancellationToken cancellationToken)
    {
        if (instance.Port is < 1 or > 65535)
            return null;
        IEnumerable<IPAddress> candidates = instance.Addresses;
        if (isLocal)
            candidates = candidates.Prepend(IPAddress.Loopback);
        foreach (var address in candidates.Distinct())
        {
            var uri = new Uri(string.Create(CultureInfo.InvariantCulture,
                $"http://{address}:{instance.Port}/?HOST_INFO"));
            string body;
            try { body = await fetch(uri, cancellationToken); }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Any failure (refused, timeout, bad charset, oversized body) only rules out this address.
                continue;
            }
            return ParseHostInfo(body, address, instance.Port) is { } target
                ? new OscQueryService(instance.Name, target, isLocal)
                : null;
        }
        return null;
    }

    private static async Task<IReadOnlyList<OscQueryInstance>> BrowseAsync(CancellationToken cancellationToken)
    {
        var records = new OscQueryRecords();
        using var mdns = new MulticastService { UseIpv6 = false, IgnoreDuplicateMessages = false };
        mdns.AnswerReceived += (_, e) =>
        {
            foreach (var record in e.Message.Answers.Concat(e.Message.AdditionalRecords))
                records.Add(record);
        };
        try
        {
            mdns.Start();
            for (var round = 0; round < BrowseRounds; round++)
            {
                mdns.SendQuery(OscQueryRecords.ServiceType, type: DnsType.PTR);
                foreach (var name in records.InstancesWithoutService())
                    mdns.SendQuery(name, type: DnsType.SRV);
                foreach (var host in records.HostsWithoutAddress())
                    mdns.SendQuery(host, type: DnsType.A);
                await Task.Delay(BrowseRound, cancellationToken);
            }
        }
        catch (SocketException ex)
        {
            throw new IOException($"mDNS search failed: {ex.Message}", ex);
        }
        finally
        {
            mdns.Stop();
        }
        return records.Instances();
    }

    private static HashSet<IPAddress> LocalAddresses()
    {
        var addresses = new HashSet<IPAddress> { IPAddress.Loopback };
        try
        {
            foreach (var networkInterface in NetworkInterface.GetAllNetworkInterfaces())
                foreach (var unicast in networkInterface.GetIPProperties().UnicastAddresses)
                    addresses.Add(unicast.Address);
        }
        catch (NetworkInformationException)
        {
            // Without the interface list only loopback services are treated as local.
        }
        return addresses;
    }

    private static bool TryParseIpv4(string text, out IPAddress address)
    {
        address = IPAddress.None;
        return text.Split('.') is { Length: 4 } parts &&
            parts.All(part => part.Length is > 0 and <= 3 && part.All(char.IsAsciiDigit) &&
                int.Parse(part, CultureInfo.InvariantCulture) <= 255) &&
            IPAddress.TryParse(text, out address!);
    }
}

/// <summary>Collects PTR, SRV, and A records for <c>_oscjson._tcp</c>; a zero TTL (goodbye) removes a record.</summary>
internal sealed class OscQueryRecords
{
    internal static readonly DomainName ServiceType = new("_oscjson._tcp.local");

    private readonly Lock gate = new();
    private readonly HashSet<DomainName> instances = [];
    private readonly Dictionary<DomainName, SRVRecord> services = [];
    private readonly Dictionary<DomainName, HashSet<IPAddress>> addresses = [];

    public void Add(ResourceRecord record)
    {
        var goodbye = record.TTL <= TimeSpan.Zero;
        lock (gate)
        {
            switch (record)
            {
                case PTRRecord ptr when ptr.Name == ServiceType && ptr.DomainName.Labels.Count > 0:
                    // DNS names compare case-insensitively, so the first-seen spelling of the name is kept.
                    if (goodbye)
                        instances.Remove(ptr.DomainName);
                    else
                        instances.Add(ptr.DomainName);
                    break;
                case SRVRecord srv:
                    if (goodbye)
                        services.Remove(srv.Name!);
                    else
                        services[srv.Name!] = srv;
                    break;
                case ARecord a:
                    if (goodbye)
                        addresses.GetValueOrDefault(a.Name!)?.Remove(a.Address);
                    else
                    {
                        if (!addresses.TryGetValue(a.Name!, out var set))
                            addresses[a.Name!] = set = [];
                        set.Add(a.Address);
                    }
                    break;
            }
        }
    }

    public IReadOnlyList<DomainName> InstancesWithoutService()
    {
        lock (gate)
            return instances.Where(name => !services.ContainsKey(name)).ToArray();
    }

    public IReadOnlyList<DomainName> HostsWithoutAddress()
    {
        lock (gate)
            return instances.Select(name => services.GetValueOrDefault(name)?.Target)
                .OfType<DomainName>().Distinct()
                .Where(host => addresses.GetValueOrDefault(host) is not { Count: > 0 }).ToArray();
    }

    public IReadOnlyList<OscQueryInstance> Instances()
    {
        lock (gate)
            return instances.Select(name =>
            {
                var srv = services.GetValueOrDefault(name);
                var ips = srv?.Target is { } host && addresses.GetValueOrDefault(host) is { } set
                    ? set.Where(ip => ip.AddressFamily == AddressFamily.InterNetwork)
                        .OrderBy(ip => ip.ToString(), StringComparer.Ordinal).ToArray()
                    : [];
                return new OscQueryInstance(name.Labels[0], srv?.Port ?? 0, ips);
            }).OrderBy(instance => instance.Name, StringComparer.Ordinal).ToArray();
    }
}
