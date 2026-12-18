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

    private static void AppendString(List<byte> output, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        if (Array.IndexOf(bytes, (byte)0) >= 0)
            throw new InvalidDataException("OSC strings cannot contain NUL.");
        output.AddRange(bytes);
        output.AddRange(new byte[4 - bytes.Length % 4]);
    }
}

/// <summary>Sends relayed USB values to one UDP OSC endpoint.</summary>
public sealed class OscUdpRelay : IDisposable
{
    private readonly Socket socket;
    private long sent;
    private long failed;

    private OscUdpRelay(IPEndPoint target)
    {
        Target = target;
        socket = new Socket(target.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
    }

    public IPEndPoint Target { get; }
    public long Sent => Interlocked.Read(ref sent);
    public long Failed => Interlocked.Read(ref failed);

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
        return new OscUdpRelay(new IPEndPoint(address, port));
    }

    public void Send(OscBundle bundle)
    {
        try
        {
            socket.SendTo(OscMessage.Encode(bundle), Target);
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
