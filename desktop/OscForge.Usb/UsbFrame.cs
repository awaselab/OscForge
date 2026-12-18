using Google.Protobuf;

namespace Oscforge.Usb;

internal sealed class UsbFrame
{
    private const int MaxDecoded = 3072;
    private const int MaxEncoded = MaxDecoded + MaxDecoded / 254 + 1;
    private readonly byte[] encoded = new byte[MaxEncoded];
    private readonly byte[] decoded = new byte[MaxDecoded];
    private int length;
    private bool overflow;

    public OscForgePacket? Push(byte value)
    {
        if (value != 0)
        {
            if (length == encoded.Length)
                overflow = true;
            else
                encoded[length++] = value;
            return null;
        }

        var size = length;
        length = 0;
        if (overflow)
        {
            overflow = false;
            throw new InvalidDataException("USB frame exceeded the firmware frame limit.");
        }
        if (size == 0)
            return null;

        int read = 0, write = 0;
        while (read < size)
        {
            var code = encoded[read++];
            var count = code - 1;
            if (count > size - read || count > decoded.Length - write)
                throw new InvalidDataException("Invalid COBS block.");
            encoded.AsSpan(read, count).CopyTo(decoded.AsSpan(write));
            read += count;
            write += count;
            if (code != 255 && read < size)
            {
                if (write == decoded.Length)
                    throw new InvalidDataException("Decoded USB frame exceeded the firmware frame limit.");
                decoded[write++] = 0;
            }
        }
        var packet = OscForgePacket.Parser.ParseFrom(decoded, 0, write);
        if (packet.PayloadCase == OscForgePacket.PayloadOneofCase.None)
            throw new InvalidDataException("USB packet has no recognized payload.");
        return packet;
    }

    public static byte[] Encode(OscForgePacket packet)
    {
        if (packet.CalculateSize() > MaxDecoded)
            throw new InvalidDataException("Request exceeds the firmware frame limit.");
        var output = new byte[MaxEncoded + 1];
        int codeIndex = 0, write = 1;
        byte code = 1;
        foreach (var value in packet.ToByteArray())
        {
            if (value == 0)
            {
                output[codeIndex] = code;
                codeIndex = write++;
                code = 1;
                continue;
            }
            output[write++] = value;
            if (++code == 255)
            {
                output[codeIndex] = code;
                codeIndex = write++;
                code = 1;
            }
        }
        output[codeIndex] = code;
        return output[..(write + 1)];
    }
}
