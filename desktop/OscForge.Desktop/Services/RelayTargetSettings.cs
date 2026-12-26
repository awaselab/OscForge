using System.Text.Json;

namespace Oscforge.Desktop.Services;

/// <summary>
/// Relay target choices remembered between runs. For OSCQuery only the service name is stored, never its address.
/// </summary>
internal sealed record RelayTargetPreferences(
    bool UseOscQuery, string? ManualHost, int? ManualPort, string? ServiceName, int? WifiListenPort);

/// <summary>Reads and writes <c>relay-target.json</c>; every field is optional.</summary>
internal static class RelayTargetSettings
{
    private const int FormatVersion = 1;

    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OscForge", "relay-target.json");

    /// <summary>Returns the remembered choices; unreadable files and invalid fields are ignored.</summary>
    public static RelayTargetPreferences Load()
    {
        var empty = new RelayTargetPreferences(false, null, null, null, null);
        try
        {
            if (!File.Exists(SettingsPath))
                return empty;
            using var document = JsonDocument.Parse(File.ReadAllText(SettingsPath));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("format_version", out var version) || version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out var number) || number != FormatVersion)
                return empty;
            return new RelayTargetPreferences(
                Text(root, "target_kind") == "oscquery",
                Text(root, "manual_host"),
                Port(root, "manual_port"),
                Text(root, "oscquery_service_name"),
                Port(root, "wifi_listen_port"));
        }
        catch (Exception ex) when (InputRules.IsOperationError(ex))
        {
            return empty;
        }
    }

    public static void Save(RelayTargetPreferences preferences)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        var temporary = SettingsPath + ".tmp";
        using (var stream = File.Create(temporary))
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("format_version", FormatVersion);
            writer.WriteString("target_kind", preferences.UseOscQuery ? "oscquery" : "manual");
            if (preferences.ManualHost is { Length: > 0 } host)
                writer.WriteString("manual_host", host);
            if (preferences.ManualPort is { } port)
                writer.WriteNumber("manual_port", port);
            if (preferences.ServiceName is { Length: > 0 } name)
                writer.WriteString("oscquery_service_name", name);
            if (preferences.WifiListenPort is { } listen)
                writer.WriteNumber("wifi_listen_port", listen);
            writer.WriteEndObject();
        }
        File.Move(temporary, SettingsPath, overwrite: true);
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
        value.GetString() is { Length: > 0 } text
            ? text
            : null;

    private static int? Port(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var port) && port is >= 1 and <= 65535
            ? port
            : null;
}
