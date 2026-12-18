using System.Text;

namespace Oscforge.Usb;

public static class GpioBindingRules
{
    public static uint SchemaVersion(IEnumerable<IoBinding> bindings)
    {
        var modes = bindings.Select(binding => binding.Mode).ToHashSet();
        return modes.Contains(IoMode.RotaryEncoder) ? 3U :
            modes.Contains(IoMode.AnalogInput) ? 2U : 1U;
    }

    public static IReadOnlyList<PinInfo> AvailablePins(
        BoardInfoResponse board, IoMode mode, IEnumerable<IoBinding> bindings,
        IoBinding? current, bool encoderB = false)
    {
        var used = bindings.Where(binding => binding != current && binding.Mode != IoMode.Disabled)
            .SelectMany(binding => binding.Mode == IoMode.RotaryEncoder
                ? new[] { binding.Pin, binding.EncoderPinB }
                : new[] { binding.Pin })
            .ToHashSet();
        return board.Pins.Where(pin =>
            (mode switch
            {
                IoMode.DigitalInput or IoMode.RotaryEncoder => pin.CanInput,
                IoMode.DigitalOutput => pin.CanOutput,
                IoMode.AnalogInput => pin.CanAnalogInput,
                _ => pin.CanInput || pin.CanOutput
            }) &&
            (!encoderB || pin.Gpio != current?.Pin) &&
            !used.Contains(pin.Gpio)).ToArray();
    }

    public static string? Validate(
        IReadOnlyList<IoBinding> bindings, BoardInfoResponse board, int index,
        IEnumerable<string>? sketchPaths = null)
    {
        var binding = bindings[index];
        var rotary = binding.Mode == IoMode.RotaryEncoder;
        var analog = binding.Mode == IoMode.AnalogInput;
        if (!Enum.IsDefined(binding.Mode) || !Enum.IsDefined(binding.Pull) ||
            !Enum.IsDefined(binding.ValueType))
            return "Choose a supported mode, pull resistor, and value type.";
        if (!analog && !rotary && binding.Mode != IoMode.DigitalInput &&
            binding.Mode != IoMode.DigitalOutput && binding.Mode != IoMode.Disabled)
            return "Unsupported GPIO mode.";
        if (binding.ValueType == IoValueType.IoValueInt32 &&
            binding.Mode != IoMode.DigitalInput && !rotary)
            return "Integer values are supported only for digital inputs and rotary encoders.";
        if (rotary && binding.ValueType != IoValueType.IoValueInt32)
            return "Rotary encoders must send integer values.";
        if (binding.AnalogScaleEnabled && !analog)
            return "Output range is available only for analog inputs.";
        if (binding.Mode != IoMode.Disabled)
        {
            if (string.IsNullOrEmpty(binding.OscPath) ||
                Encoding.UTF8.GetByteCount(binding.OscPath) > 47 ||
                !ValidOscPath(binding.OscPath))
                return "Enter a valid OSC path (2–47 UTF-8 bytes, starting with /).";
            if (Encoding.UTF8.GetByteCount(binding.Description) > 31)
                return "Description must be at most 31 UTF-8 bytes.";

            var pin = board.Pins.FirstOrDefault(candidate => candidate.Gpio == binding.Pin);
            if (pin is null)
                return $"GPIO {binding.Pin} is not available on this board.";
            if ((binding.Mode == IoMode.DigitalInput || rotary) && !pin.CanInput)
                return $"GPIO {binding.Pin} cannot be used as an input.";
            if (binding.Mode == IoMode.DigitalOutput && !pin.CanOutput)
                return $"GPIO {binding.Pin} cannot be used as an output.";
            if (analog && !pin.CanAnalogInput)
                return $"GPIO {binding.Pin} does not support analog input.";
            if (binding.DebounceMs > 60000 || binding.IntervalMs > 60000)
                return "Timing must be between 0 and 60000 ms.";
            if (analog && (binding.DebounceMs != 0 ||
                binding.IntervalMs is > 0 and < 50))
                return "Analog inputs require 0 ms debounce and a 0 or at least 50 ms interval.";
            if (analog && binding.AnalogScaleEnabled &&
                (!float.IsFinite(binding.AnalogMin) || !float.IsFinite(binding.AnalogMax) ||
                 binding.AnalogMin >= binding.AnalogMax))
                return "Output range must have finite minimum < maximum.";
            if (rotary)
            {
                var pinB = board.Pins.FirstOrDefault(candidate => candidate.Gpio == binding.EncoderPinB);
                if (pinB is null || !pinB.CanInput)
                    return "Select an available input pin for encoder B.";
                if (binding.Pin == binding.EncoderPinB)
                    return "Encoder A and B pins must be different.";
                if (binding.DebounceMs != 0 || binding.IntervalMs != 0)
                    return "Rotary encoders use 0 ms debounce and interval.";
                if ((binding.EncoderMin != 0 || binding.EncoderMax != 0) &&
                    binding.EncoderMin >= binding.EncoderMax)
                    return "Encoder minimum must be less than maximum.";
                if (binding.EncoderStepsPerDetent > 4)
                    return "Steps per detent must be 1–4 (or 0 for the firmware default).";
            }
            if (binding.Pull != IoPull.None &&
                ((binding.Mode != IoMode.DigitalInput && !rotary) ||
                 !pin.HasPull || (rotary &&
                    !board.Pins.Any(candidate => candidate.Gpio == binding.EncoderPinB && candidate.HasPull))))
                return "This pin or mode does not support the selected pull resistor.";
        }

        if (binding.Mode == IoMode.Disabled)
            return null;
        for (var otherIndex = 0; otherIndex < bindings.Count; otherIndex++)
        {
            if (otherIndex == index)
                continue;
            var other = bindings[otherIndex];
            if (other.Mode == IoMode.Disabled)
                continue;
            var pinsOverlap = binding.Pin == other.Pin ||
                (rotary && (binding.EncoderPinB == other.Pin ||
                            (other.Mode == IoMode.RotaryEncoder &&
                             binding.EncoderPinB == other.EncoderPinB))) ||
                (other.Mode == IoMode.RotaryEncoder && other.EncoderPinB == binding.Pin);
            if (pinsOverlap)
                return $"GPIO {binding.Pin} overlaps another binding.";
            if (string.Equals(binding.OscPath, other.OscPath, StringComparison.Ordinal))
                return "This OSC path is already used by another binding.";
        }
        if (sketchPaths?.Contains(binding.OscPath, StringComparer.Ordinal) == true)
            return "This OSC path is already used by the sketch.";
        return null;
    }

    private static bool ValidOscPath(string path)
    {
        if (path.Length < 2 || path[0] != '/' || path[^1] == '/' ||
            path.Contains("//", StringComparison.Ordinal))
            return false;
        return path.All(character => character > ' ' &&
            character is not ('#' or '*' or ',' or '?' or '[' or ']' or '{' or '}'));
    }
}
