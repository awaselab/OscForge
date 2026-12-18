using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Google.Protobuf;

namespace Oscforge.Usb;

public sealed record DeviceProfile(
    ProfileBoard SourceBoard,
    DeviceConfig Device,
    IoConfig Io);

public sealed record ProfileBoard(
    string Name,
    uint FirmwareVersion,
    uint MaxBindings,
    IReadOnlyList<ProfilePin> Pins);

public sealed record ProfilePin(
    uint Gpio,
    string Label,
    bool CanInput,
    bool CanOutput,
    bool HasPull,
    bool Strapping,
    bool CanAnalogInput);

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(ProfileBoard))]
internal sealed partial class ProfileJsonContext : JsonSerializerContext;

public static class DeviceProfileCodec
{
    public const int FormatVersion = 1;
    private const int MaximumProfileBytes = 1_048_576;

    public static string Serialize(BoardInfoResponse board, DeviceConfig device, IoConfig io)
    {
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(io);

        var metadata = new ProfileBoard(
            board.Board,
            board.FirmwareVer,
            board.MaxBindings,
            board.Pins.Select(pin => new ProfilePin(
                pin.Gpio, pin.Label, pin.CanInput, pin.CanOutput,
                pin.HasPull, pin.Strapping, pin.CanAnalogInput)).ToArray());
        var root = new JsonObject
        {
            ["format_version"] = FormatVersion,
            ["source_board"] = JsonSerializer.SerializeToNode(metadata, ProfileJsonContext.Default.ProfileBoard),
            ["device_config"] = JsonNode.Parse(JsonFormatter.Default.Format(device)),
            ["io_config"] = JsonNode.Parse(JsonFormatter.Default.Format(io))
        };
        var json = root.ToJsonString(ProfileJsonContext.Default.Options);
        if (EncodingLength(json) > MaximumProfileBytes)
            throw new InvalidDataException("Profile is too large.");
        return json;
    }

    public static DeviceProfile Deserialize(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (EncodingLength(json) > MaximumProfileBytes)
            throw new InvalidDataException("Profile is too large.");

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Profile root must be a JSON object.");
            if (!root.TryGetProperty("format_version", out var version) ||
                !version.TryGetInt32(out var formatVersion) || formatVersion != FormatVersion)
                throw new InvalidDataException($"Unsupported profile format. Expected version {FormatVersion}.");

            var board = root.GetProperty("source_board").Deserialize(ProfileJsonContext.Default.ProfileBoard)
                ?? throw new InvalidDataException("Profile source board metadata is missing.");
            if (string.IsNullOrWhiteSpace(board.Name) || board.Pins is null)
                throw new InvalidDataException("Profile source board metadata is invalid.");
            var deviceNode = JsonNode.Parse(root.GetProperty("device_config").GetRawText())
                ?? throw new InvalidDataException("Profile device configuration is missing.");
            var ioNode = JsonNode.Parse(root.GetProperty("io_config").GetRawText())
                ?? throw new InvalidDataException("Profile GPIO configuration is missing.");
            var device = JsonParser.Default.Parse<DeviceConfig>(deviceNode.ToJsonString());
            var io = JsonParser.Default.Parse<IoConfig>(ioNode.ToJsonString());
            return new(board, device, io);
        }
        catch (KeyNotFoundException ex)
        {
            throw new InvalidDataException("Profile is missing a required field.", ex);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Profile JSON is invalid: {ex.Message}", ex);
        }
        catch (InvalidJsonException ex)
        {
            throw new InvalidDataException($"Profile configuration is invalid: {ex.Message}", ex);
        }
    }

    private static int EncodingLength(string value) =>
        System.Text.Encoding.UTF8.GetByteCount(value);
}
