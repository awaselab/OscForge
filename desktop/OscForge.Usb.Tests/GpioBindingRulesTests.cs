using Xunit;

namespace Oscforge.Usb.Tests;

public sealed class GpioBindingRulesTests
{
    private static BoardInfoResponse Board() => new()
    {
        MaxBindings = 16,
        Pins =
        {
            new PinInfo { Gpio = 2, Label = "D0", CanInput = true, CanOutput = true, HasPull = true, CanAnalogInput = true, Strapping = true },
            new PinInfo { Gpio = 3, Label = "D1", CanInput = true, CanOutput = true, HasPull = true, CanAnalogInput = true },
            new PinInfo { Gpio = 5, Label = "D3", CanInput = true, CanOutput = true, HasPull = true }
        }
    };

    private static IoBinding Digital(uint pin, string path) => new()
    {
        Pin = pin,
        Mode = IoMode.DigitalInput,
        Pull = IoPull.Up,
        ValueType = IoValueType.IoValueBool,
        DebounceMs = 20,
        OscPath = path
    };

    [Fact]
    public void SchemaVersionIsDerivedFromTheMostAdvancedBinding()
    {
        Assert.Equal(1U, GpioBindingRules.SchemaVersion([Digital(3, "/button")]));
        var analog = new IoBinding { Mode = IoMode.AnalogInput };
        Assert.Equal(2U, GpioBindingRules.SchemaVersion([Digital(3, "/button"), analog]));
        var rotary = new IoBinding { Mode = IoMode.RotaryEncoder };
        Assert.Equal(3U, GpioBindingRules.SchemaVersion([analog, rotary]));
    }

    [Fact]
    public void ValidatesPinCapabilitiesAndAnalogTiming()
    {
        var board = Board();
        var bindings = new List<IoBinding>
        {
            new() { Pin = 5, Mode = IoMode.AnalogInput, ValueType = IoValueType.IoValueBool, OscPath = "/level" }
        };
        Assert.Contains("does not support analog", GpioBindingRules.Validate(bindings, board, 0));
        bindings[0].Pin = 3;
        Assert.Null(GpioBindingRules.Validate(bindings, board, 0));
        bindings[0].IntervalMs = 49;
        Assert.Contains("at least 50", GpioBindingRules.Validate(bindings, board, 0));
        bindings[0].IntervalMs = 50;
        bindings[0].AnalogScaleEnabled = true;
        bindings[0].AnalogMin = 1;
        bindings[0].AnalogMax = 1;
        Assert.Contains("minimum < maximum", GpioBindingRules.Validate(bindings, board, 0));
    }

    [Fact]
    public void ValidatesRotaryPinsAndIntegerValue()
    {
        var board = Board();
        var rotary = new IoBinding
        {
            Pin = 3, EncoderPinB = 3, Mode = IoMode.RotaryEncoder, Pull = IoPull.Up,
            ValueType = IoValueType.IoValueInt32, OscPath = "/dial", EncoderStepsPerDetent = 4
        };
        var bindings = new List<IoBinding> { rotary };
        Assert.Contains("different", GpioBindingRules.Validate(bindings, board, 0));
        rotary.EncoderPinB = 5;
        Assert.Null(GpioBindingRules.Validate(bindings, board, 0));
        rotary.ValueType = IoValueType.IoValueBool;
        Assert.Contains("integer", GpioBindingRules.Validate(bindings, board, 0));
    }

    [Fact]
    public void RejectsOverlappingPinsAndOscPathsAndFiltersAvailablePins()
    {
        var board = Board();
        var bindings = new List<IoBinding> { Digital(3, "/button"), Digital(2, "/button") };
        Assert.Contains("already used", GpioBindingRules.Validate(bindings, board, 1));
        bindings[1].OscPath = "/other";
        bindings[1].Pin = 3;
        Assert.Contains("overlaps", GpioBindingRules.Validate(bindings, board, 1));
        bindings[1].Pin = 5;
        Assert.Null(GpioBindingRules.Validate(bindings, board, 1));
        Assert.DoesNotContain(GpioBindingRules.AvailablePins(board, IoMode.DigitalInput, bindings, null),
            pin => pin.Gpio is 3 or 5);
        Assert.Contains("already used by the sketch", GpioBindingRules.Validate(
            [Digital(3, "/sketch")], board, 0, ["/sketch"]));
    }
}
