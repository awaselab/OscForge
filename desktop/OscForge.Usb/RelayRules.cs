using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Oscforge.Usb;

public enum RelayOutputType
{
    Keep,
    Bool,
    Int,
    Float
}

/// <summary>PC relay processing for one exact OSC address.</summary>
public sealed class RelayRule
{
    public string Address { get; set; } = "";
    /// <summary>Empty keeps the incoming address.</summary>
    public string OutputAddress { get; set; } = "";
    public bool Drop { get; set; }
    public bool Scale { get; set; }
    public float InMin { get; set; }
    public float InMax { get; set; } = 1;
    public float OutMin { get; set; }
    public float OutMax { get; set; } = 1;
    public RelayOutputType OutputType { get; set; }
    /// <summary>Negates boolean output values.</summary>
    public bool Invert { get; set; }

    public RelayRule Clone() => (RelayRule)MemberwiseClone();
}

internal sealed class RelayRuleFile
{
    public int FormatVersion { get; set; }
    public List<RelayRule> Rules { get; set; } = [];
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    UseStringEnumConverter = true,
    RespectNullableAnnotations = true)]
[JsonSerializable(typeof(RelayRuleFile))]
internal sealed partial class RelayRuleJsonContext : JsonSerializerContext;

/// <summary>An immutable, validated set of relay rules that is safe to share with the USB worker thread.</summary>
public sealed class RelayRuleSet
{
    public const int FormatVersion = 1;
    private const int MaximumFileBytes = 1_048_576;
    private const int MaximumAddressBytes = 255;
    private readonly RelayRule[] ordered;
    private readonly Dictionary<string, RelayRule> byAddress;

    public static RelayRuleSet Empty { get; } = new([]);

    private RelayRuleSet(IEnumerable<RelayRule> rules)
    {
        ordered = rules.Select(rule => rule.Clone()).ToArray();
        byAddress = ordered.ToDictionary(rule => rule.Address, StringComparer.Ordinal);
    }

    public int Count => ordered.Length;

    /// <summary>Editable copies of the rules in their saved order.</summary>
    public IReadOnlyList<RelayRule> Rules => ordered.Select(rule => rule.Clone()).ToArray();

    /// <summary>Validates and snapshots <paramref name="rules"/>.</summary>
    public static RelayRuleSet Create(IReadOnlyList<RelayRule> rules)
    {
        for (int i = 0; i < rules.Count; i++)
        {
            if (Validate(rules[i], rules.Take(i)) is { } error)
                throw new InvalidDataException($"Rule {i + 1} ({rules[i].Address}): {error}");
        }
        return new RelayRuleSet(rules);
    }

    /// <summary>Returns a user-facing error, or null when <paramref name="rule"/> is valid.</summary>
    public static string? Validate(RelayRule rule, IEnumerable<RelayRule> others)
    {
        if (AddressError(rule.Address) is { } address)
            return address;
        if (rule.OutputAddress.Length != 0 && AddressError(rule.OutputAddress) is { } output)
            return $"Output {char.ToLowerInvariant(output[0])}{output[1..]}";
        if (others.Any(other => !ReferenceEquals(other, rule) &&
                string.Equals(other.Address, rule.Address, StringComparison.Ordinal)))
            return "Another rule already matches this address.";
        if (!Enum.IsDefined(rule.OutputType))
            return "Output type is not supported.";
        if (rule.Scale)
        {
            if (!float.IsFinite(rule.InMin) || !float.IsFinite(rule.InMax) ||
                !float.IsFinite(rule.OutMin) || !float.IsFinite(rule.OutMax))
                return "Scale limits must be finite numbers.";
            if (rule.InMin == rule.InMax)
                return "Input min and max must differ.";
        }
        return null;
    }

    private static string? AddressError(string address)
    {
        if (!address.StartsWith('/'))
            return "Address must start with '/'.";
        if (Encoding.UTF8.GetByteCount(address) > MaximumAddressBytes)
            return $"Address must be at most {MaximumAddressBytes} UTF-8 bytes.";
        if (address.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || "#*,?[]{}".Contains(c)))
            return "Address cannot contain spaces, control characters, or # * , ? [ ] { }.";
        return null;
    }

    /// <summary>Returns the processed message, or null when it should not be sent.</summary>
    public OscBundle? Apply(OscBundle input)
    {
        if (!byAddress.TryGetValue(input.Address, out var rule))
            return input;
        if (rule.Drop)
            return null;
        var output = new OscBundle { Address = rule.OutputAddress.Length == 0 ? input.Address : rule.OutputAddress };
        foreach (var value in input.Params)
            output.Params.Add(Convert(rule, value));
        return output;
    }

    private static OscParam Convert(RelayRule rule, OscParam value)
    {
        double number;
        switch (value.ValueCase)
        {
            case OscParam.ValueOneofCase.ValInt: number = value.ValInt; break;
            case OscParam.ValueOneofCase.ValFloat: number = value.ValFloat; break;
            case OscParam.ValueOneofCase.ValBool: number = value.ValBool ? 1 : 0; break;
            default: return value.Clone();
        }
        if (rule.Scale)
        {
            number = rule.OutMin + (number - rule.InMin) * ((double)rule.OutMax - rule.OutMin) / ((double)rule.InMax - rule.InMin);
            number = Math.Clamp(number, Math.Min(rule.OutMin, rule.OutMax), Math.Max(rule.OutMin, rule.OutMax));
        }
        var type = rule.OutputType != RelayOutputType.Keep ? rule.OutputType : value.ValueCase switch
        {
            OscParam.ValueOneofCase.ValInt => RelayOutputType.Int,
            OscParam.ValueOneofCase.ValBool => RelayOutputType.Bool,
            _ => RelayOutputType.Float
        };
        return type switch
        {
            RelayOutputType.Bool => new OscParam { ValBool = (number >= 0.5) != rule.Invert },
            RelayOutputType.Int => new OscParam
            {
                ValInt = (int)Math.Clamp(Math.Round(number, MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue)
            },
            _ => new OscParam { ValFloat = (float)number }
        };
    }

    public static string Serialize(IReadOnlyList<RelayRule> rules)
    {
        Create(rules);
        return JsonSerializer.Serialize(
            new RelayRuleFile { FormatVersion = FormatVersion, Rules = rules.ToList() },
            RelayRuleJsonContext.Default.RelayRuleFile);
    }

    /// <summary>Parses and validates a rule file. The returned list is a fresh editable copy.</summary>
    public static List<RelayRule> Deserialize(string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > MaximumFileBytes)
            throw new InvalidDataException("Relay rule file is too large.");
        RelayRuleFile file;
        try
        {
            file = JsonSerializer.Deserialize(json, RelayRuleJsonContext.Default.RelayRuleFile)
                ?? throw new InvalidDataException("Relay rule file is empty.");
        }
        catch (JsonException ex) { throw new InvalidDataException($"Relay rule file is not valid: {ex.Message}", ex); }
        if (file.FormatVersion != FormatVersion)
            throw new InvalidDataException($"Unsupported relay rule format version {file.FormatVersion}.");
        // Nullable annotations are not enforced for list elements.
        if (file.Rules.Any(rule => rule is null))
            throw new InvalidDataException("Relay rule file contains an empty rule.");
        Create(file.Rules);
        return file.Rules;
    }
}
