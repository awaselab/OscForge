using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Google.Protobuf;

namespace Oscforge.Desktop.Services;

internal static class InputRules
{
    public static string Field(string? value, string name, int maxBytes)
    {
        value ??= "";
        if (value.Contains('\0') || value.Contains('\r') || value.Contains('\n') ||
            Encoding.UTF8.GetByteCount(value) > maxBytes)
            throw new InvalidDataException($"{name} must be at most {maxBytes} UTF-8 bytes with no NUL or line breaks.");
        return value;
    }

    public static ushort PortNumber(string? text, string name) =>
        ushort.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            ? port : throw new InvalidDataException($"{name} must be an integer from 0 to 65535.");

    public static bool TryPort(string? text, out int port)
    {
        port = ushort.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : 0;
        return port != 0;
    }

    public static bool IsIpv4(string text) => text.Split('.') is { Length: 4 } parts &&
        parts.All(part => byte.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out _)) &&
        IPAddress.TryParse(text, out var address) && address.AddressFamily == AddressFamily.InterNetwork;

    public static bool TryUInt(string? text, out uint value) =>
        uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value <= 60000;

    public static bool IsOperationError(Exception ex) =>
        ex is IOException or InvalidDataException or TimeoutException or UnauthorizedAccessException or InvalidOperationException or
            ArgumentException or InvalidJsonException or System.Text.Json.JsonException or NotSupportedException;

    public static void EnsureOk(bool ok, string message)
    {
        if (!ok)
            throw new InvalidDataException(string.IsNullOrEmpty(message) ? "Device rejected the request." : message);
    }

    public static void EnsureSaved(bool ok, string message)
    {
        if (!ok)
        {
            var detail = string.IsNullOrEmpty(message) ? "Device did not confirm the save." : message;
            throw new InvalidDataException($"{detail} Read back the current settings before retrying.");
        }
    }
}
