using CommunityToolkit.Mvvm.ComponentModel;
using Oscforge.Usb;

namespace Oscforge.Desktop.ViewModels;

public sealed record MonitorRow(string Address, string Value, string Time);

public sealed record OscQueryServiceRow(OscQueryService Service)
{
    public string Name => Service.Name;
    public string Detail => $"UDP {Service.Target} · {(Service.IsLocal ? "this PC" : "network")}";
}

public sealed record PinChoice(PinInfo Pin)
{
    public override string ToString() =>
        $"GPIO {Pin.Gpio}{(string.IsNullOrEmpty(Pin.Label) ? "" : $" · {Pin.Label}")}{(Pin.Strapping ? " · boot strap" : "")}";
}

public sealed record BoardPinRow(string Name, string Label, string Capabilities, bool Strapping);

public sealed partial class GpioBindingRow(IoBinding binding) : ObservableObject
{
    public IoBinding Binding { get; } = binding;

    public string Headline => Binding.OscPath.Length == 0 ? "(no OSC path)" : Binding.OscPath;

    public string Detail => Binding.Mode == IoMode.Disabled
        ? $"GPIO {Binding.Pin} · Disabled"
        : $"GPIO {Binding.Pin}{(Binding.Mode == IoMode.RotaryEncoder ? $" / {Binding.EncoderPinB}" : "")} · {ModeName(Binding.Mode)}";

    public string ModeTag => Binding.Mode switch
    {
        IoMode.DigitalInput => "IN",
        IoMode.DigitalOutput => "OUT",
        IoMode.AnalogInput => "ADC",
        IoMode.RotaryEncoder => "ENC",
        _ => "OFF"
    };

    [ObservableProperty]
    public partial string CurrentValue { get; set; } = "—";

    public string? InputError { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasValidationError))]
    public partial string? ValidationError { get; private set; }

    public bool HasValidationError => ValidationError is not null;

    public void SetValidationError(string? error) => ValidationError = error;

    public void Refresh()
    {
        OnPropertyChanged(nameof(Headline));
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(ModeTag));
    }

    public static string ModeName(IoMode mode) => mode switch
    {
        IoMode.DigitalInput => "Digital input",
        IoMode.DigitalOutput => "Digital output",
        IoMode.AnalogInput => "Analog input",
        IoMode.RotaryEncoder => "Rotary encoder",
        _ => "Disabled"
    };
}
