using System.Text.Json;

namespace Oscforge.Desktop.Services;

/// <summary>Remembers the last OSCQuery service name used for the PC relay (only the name, never its address).</summary>
internal static class RelayTargetSettings
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OscForge", "relay-target.json");

    /// <summary>Returns the remembered name, or null when there is none or the file is unreadable.</summary>
    public static string? LoadServiceName()
    {
        try
        {
            if (!File.Exists(SettingsPath))
                return null;
            using var document = JsonDocument.Parse(File.ReadAllText(SettingsPath));
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("format_version", out var version) && version.ValueKind == JsonValueKind.Number &&
                version.TryGetInt32(out var number) && number == 1 &&
                root.TryGetProperty("oscquery_service_name", out var name) && name.ValueKind == JsonValueKind.String &&
                name.GetString() is { Length: > 0 } text
                    ? text
                    : null;
        }
        catch (Exception ex) when (InputRules.IsOperationError(ex))
        {
            return null;
        }
    }

    public static void SaveServiceName(string name)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        var temporary = SettingsPath + ".tmp";
        using (var stream = File.Create(temporary))
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("format_version", 1);
            writer.WriteString("oscquery_service_name", name);
            writer.WriteEndObject();
        }
        File.Move(temporary, SettingsPath, overwrite: true);
    }
}
