using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Oscforge.Usb;

public static class OscMessage
{
    /// <summary>Encodes a USB value as a standard OSC message without changing address, types, or values.</summary>
    public static byte[] Encode(OscBundle bundle)
    {
        if (!bundle.Address.StartsWith('/') || bundle.Params.Count == 0)
            throw new InvalidDataException("OSC messages need an address starting with '/' and at least one value.");
        var tags = new StringBuilder(",");
        var arguments = new List<byte>();
        Span<byte> number = stackalloc byte[4];
        foreach (var value in bundle.Params)
        {
            switch (value.ValueCase)
            {
                case OscParam.ValueOneofCase.ValInt:
                    tags.Append('i');
                    BinaryPrimitives.WriteInt32BigEndian(number, value.ValInt);
                    arguments.AddRange(number.ToArray());
                    break;
                case OscParam.ValueOneofCase.ValFloat:
                    tags.Append('f');
                    BinaryPrimitives.WriteSingleBigEndian(number, value.ValFloat);
                    arguments.AddRange(number.ToArray());
                    break;
                case OscParam.ValueOneofCase.ValStr:
                    tags.Append('s');
                    AppendString(arguments, value.ValStr);
                    break;
                case OscParam.ValueOneofCase.ValBool:
                    tags.Append(value.ValBool ? 'T' : 'F');
                    break;
                default:
                    throw new InvalidDataException($"OSC value for {bundle.Address} has no type.");
            }
        }
        var packet = new List<byte>();
        AppendString(packet, bundle.Address);
        AppendString(packet, tags.ToString());
        packet.AddRange(arguments);
        return packet.ToArray();
    }

    /// <summary>
    /// Decodes one OSC message with <c>i</c>, <c>f</c>, <c>s</c>, <c>T</c>, and <c>F</c> arguments.
    /// Returns null for bundles, other argument types, messages without arguments, and malformed packets.
    /// </summary>
    public static OscBundle? TryDecode(ReadOnlySpan<byte> packet)
    {
        if (packet.Length % 4 != 0)
            return null;
        var offset = 0;
        if (ReadString(packet, ref offset) is not { } address || !address.StartsWith('/') ||
            ReadString(packet, ref offset) is not { Length: > 1 } tags || tags[0] != ',')
            return null;
        var bundle = new OscBundle { Address = address };
        foreach (var tag in tags.AsSpan(1))
        {
            switch (tag)
            {
                case 'i' when offset + 4 <= packet.Length:
                    bundle.Params.Add(new OscParam { ValInt = BinaryPrimitives.ReadInt32BigEndian(packet[offset..]) });
                    offset += 4;
                    break;
                case 'f' when offset + 4 <= packet.Length:
                    bundle.Params.Add(new OscParam { ValFloat = BinaryPrimitives.ReadSingleBigEndian(packet[offset..]) });
                    offset += 4;
                    break;
                case 's':
                    if (ReadString(packet, ref offset) is not { } text)
                        return null;
                    bundle.Params.Add(new OscParam { ValStr = text });
                    break;
                case 'T':
                case 'F':
                    bundle.Params.Add(new OscParam { ValBool = tag == 'T' });
                    break;
                default:
                    return null;
            }
        }
        return offset == packet.Length ? bundle : null;
    }

    private static string? ReadString(ReadOnlySpan<byte> packet, ref int offset)
    {
        var length = packet[offset..].IndexOf((byte)0);
        if (length < 0)
            return null;
        string text;
        try { text = new UTF8Encoding(false, true).GetString(packet.Slice(offset, length)); }
        catch (DecoderFallbackException) { return null; }
        offset += length + 4 - length % 4;
        return offset <= packet.Length ? text : null;
    }

    private static void AppendString(List<byte> output, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        if (Array.IndexOf(bytes, (byte)0) >= 0)
            throw new InvalidDataException("OSC strings cannot contain NUL.");
        output.AddRange(bytes);
        output.AddRange(new byte[4 - bytes.Length % 4]);
    }
}

/// <summary>Applies relay rules and sends relayed USB values to one UDP OSC endpoint.</summary>
public sealed class OscUdpRelay : IDisposable
{
    private readonly Socket socket;
    private readonly AddressFamily family;
    private IPEndPoint? target;
    private long sent;
    private long failed;
    private long dropped;
    private long unsent;
    private RelayRuleSet rules = RelayRuleSet.Empty;

    private OscUdpRelay(IPEndPoint target, string? serviceName)
    {
        this.target = target;
        family = target.AddressFamily;
        ServiceName = serviceName;
        socket = new Socket(family, SocketType.Dgram, ProtocolType.Udp);
    }

    /// <summary>Current UDP target, or null while an OSCQuery service is unavailable and nothing is sent.</summary>
    public IPEndPoint? Target => Volatile.Read(ref target);

    /// <summary>OSCQuery service instance name, or null for a manually entered target.</summary>
    public string? ServiceName { get; }

    /// <summary>Local UDP port the relay sends from, or null before the first send.</summary>
    public int? LocalPort
    {
        get
        {
            try { return (socket.LocalEndPoint as IPEndPoint)?.Port; }
            catch (ObjectDisposedException) { return null; }
        }
    }

    public long Sent => Interlocked.Read(ref sent);
    public long Failed => Interlocked.Read(ref failed);
    public long Dropped => Interlocked.Read(ref dropped);

    /// <summary>Values not sent because there was no target; they are never resent.</summary>
    public long Unsent => Interlocked.Read(ref unsent);

    /// <summary>Rules applied to each value; replace to update a running relay.</summary>
    public RelayRuleSet Rules
    {
        get => Volatile.Read(ref rules);
        set => Volatile.Write(ref rules, value ?? throw new ArgumentNullException(nameof(value)));
    }

    public static async Task<OscUdpRelay> CreateAsync(string host, int port, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(host))
            throw new InvalidDataException("Relay host is required.");
        if (port is < 1 or > 65535)
            throw new InvalidDataException("Relay port must be an integer from 1 to 65535.");
        if (!IPAddress.TryParse(host, out var address))
        {
            IPAddress[] addresses;
            try { addresses = await Dns.GetHostAddressesAsync(host, cancellationToken); }
            catch (SocketException ex) { throw new IOException($"Could not resolve relay host {host}.", ex); }
            address = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ??
                addresses.FirstOrDefault() ?? throw new IOException($"Could not resolve relay host {host}.");
        }
        return new OscUdpRelay(new IPEndPoint(address, port), null);
    }

    /// <summary>Creates a relay for an endpoint resolved from the named OSCQuery service.</summary>
    public static OscUdpRelay Create(IPEndPoint target, string serviceName) => new(target, serviceName);

    /// <summary>Points the relay at a new endpoint of the same address family, or pauses sending with null.</summary>
    public void Retarget(IPEndPoint? endpoint)
    {
        if (endpoint is not null && endpoint.AddressFamily != family)
            throw new ArgumentException("The relay target cannot change address family.", nameof(endpoint));
        Volatile.Write(ref target, endpoint);
    }

    public void Send(OscBundle bundle)
    {
        if (Rules.Apply(bundle) is not { } output)
        {
            Interlocked.Increment(ref dropped);
            return;
        }
        if (Target is not { } endpoint)
        {
            Interlocked.Increment(ref unsent);
            return;
        }
        try
        {
            socket.SendTo(OscMessage.Encode(output), endpoint);
            Interlocked.Increment(ref sent);
        }
        catch (Exception ex) when (ex is SocketException or InvalidDataException or ObjectDisposedException)
        {
            // One bad value or a missing receiver must not stop USB monitoring.
            Interlocked.Increment(ref failed);
        }
    }

    public void Dispose() => socket.Dispose();
}
