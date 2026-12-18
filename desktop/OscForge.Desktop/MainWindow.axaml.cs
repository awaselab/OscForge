using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Google.Protobuf;
using Oscforge.Usb;
using Mode = Oscforge.SyncResponse.Types.OperationMode;

namespace Oscforge.Desktop;

public sealed record MonitorRow(string Address, string Value, string Time);

public sealed class GpioBindingRow(IoBinding binding) : INotifyPropertyChanged
{
    private string currentValue = "—";
    public IoBinding Binding { get; } = binding;
    public string Summary => Binding.Mode == IoMode.Disabled
        ? $"GPIO {Binding.Pin} · Disabled"
        : $"GPIO {Binding.Pin}{(Binding.Mode == IoMode.RotaryEncoder ? $" / {Binding.EncoderPinB}" : "")} · {Binding.Mode switch
        {
            IoMode.DigitalInput => "Digital input",
            IoMode.DigitalOutput => "Digital output",
            IoMode.AnalogInput => "Analog input",
            IoMode.RotaryEncoder => "Rotary encoder",
            _ => "Disabled"
        }} · {Binding.OscPath}";

    public string CurrentValue
    {
        get => currentValue;
        set
        {
            if (currentValue == value) return;
            currentValue = value;
            OnPropertyChanged();
        }
    }

    public string? InputError { get; set; }
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Refresh() => OnPropertyChanged(nameof(Summary));
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new(name));
}

public sealed record PinChoice(PinInfo Pin)
{
    public override string ToString() =>
        $"GPIO {Pin.Gpio}{(string.IsNullOrEmpty(Pin.Label) ? "" : $" · {Pin.Label}")}{(Pin.Strapping ? " · boot strap" : "")}";
}

public sealed partial class MainWindow : Window
{
    private readonly Dictionary<string, MonitorRow> latest = new(StringComparer.Ordinal);
    private readonly ObservableCollection<GpioBindingRow> gpioRows = [];
    private readonly List<IoBinding> bindings = [];
    private readonly DispatcherTimer monitorTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private UsbSession? session;
    private BoardInfoResponse? board;
    private Mode mode;
    private bool busy;
    private bool closing;
    private bool readyToClose;
    private bool loadingEditor;
    private bool updatingPins;
    private bool ioLoaded;
    private string? editorInputError;

    public MainWindow()
    {
        InitializeComponent();
        GpioBindings.ItemsSource = gpioRows;
        ReloadPorts();
        Ports.SelectionChanged += (_, _) => UpdateControls();
        BindingMode.SelectedIndex = 1;
        BindingPull.SelectedIndex = 0;
        BindingValueType.SelectedIndex = 0;
        BindingSteps.SelectedIndex = 3;
        monitorTimer.Tick += (_, _) => ShowValues();
        monitorTimer.Start();
        Closing += OnClosing;
        UpdateControls();
    }

    private void RefreshPorts(object? sender, RoutedEventArgs e) => ReloadPorts();

    private void ReloadPorts()
    {
        try
        {
            var oldPort = Ports.SelectedItem as string;
            var ports = UsbSession.GetPorts();
            Ports.ItemsSource = ports;
            Ports.SelectedItem = ports.Contains(oldPort) ? oldPort : null;
            if (Ports.SelectedItem is null)
            {
                var candidates = ports.Where(p => p.StartsWith("/dev/cu.usb", StringComparison.Ordinal) ||
                    p.StartsWith("COM", StringComparison.OrdinalIgnoreCase)).ToArray();
                if (candidates.Length == 1)
                    Ports.SelectedItem = candidates[0];
            }
            if (ports.Length == 0)
                Status.Text = "No serial ports found. Connect the ESP32 and refresh.";
            UpdateControls();
        }
        catch (Exception ex) when (IsOperationError(ex))
        {
            Status.Text = $"Could not enumerate serial ports: {ex.Message}";
        }
    }

    private async void ToggleConnection(object? sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (session is not null)
        {
            await DisconnectAsync();
            Status.Text = "Disconnected. The ESP32 handles OSC directly when configured.";
            return;
        }
        if (Ports.SelectedItem is not string port)
            throw new InvalidDataException("Select the OscForge serial port.");
        Status.Text = $"Connecting to {port}...";
        var link = await UsbSession.OpenAsync(port);
        session = link;
        _ = ObserveSessionAsync(link);
        try
        {
            board = await link.GetBoardAsync();
        }
        catch (TimeoutException ex)
        {
            await ReleaseAsync(link);
            throw new IOException($"No OscForge board replied on {port}. Check the port and that the board is running OscForge firmware.", ex);
        }
        catch (Exception ex) when (IsOperationError(ex))
        {
            await ReleaseAsync(link);
            throw;
        }
        PinHeading.Text = $"Board pins · up to {board.MaxBindings} bindings";
        BoardPins.ItemsSource = board.Pins.Select(pin =>
            $"GPIO {pin.Gpio}  {pin.Label}  ·  {string.Join(", ", PinCapabilities(pin))}").ToArray();
        RefreshPinChoices();
        ConnectionStatus.Text = $"{board.Board} · firmware {board.FirmwareVer} · {port}";
        Status.Text = "Connected. Read settings or start the USB monitor.";
    });

    private static IEnumerable<string> PinCapabilities(PinInfo pin)
    {
        if (pin.CanInput) yield return "input";
        if (pin.CanOutput) yield return "output";
        if (pin.CanAnalogInput) yield return "analog";
        if (pin.HasPull) yield return "pull";
        if (pin.Strapping) yield return "strapping";
    }

    private async Task ObserveSessionAsync(UsbSession link)
    {
        try { await link.Completion; }
        catch (Exception ex) when (IsOperationError(ex))
        {
            if (!busy && session == link)
            {
                await ReleaseAsync(link);
                Status.Text = $"USB connection lost: {ex.Message}";
                UpdateControls();
            }
        }
    }

    private async Task ReleaseAsync(UsbSession link)
    {
        session = null;
        board = null;
        mode = Mode.ModeStandalone;
        Password.Clear();
        DeviceName.Clear();
        ServiceName.Clear();
        TargetHost.Clear();
        TargetPort.Clear();
        LocalPort.Clear();
        Ssid.Clear();
        StaticIp.Clear();
        SubnetMask.Clear();
        Gateway.Clear();
        Dhcp.IsChecked = false;
        Transport.SelectedIndex = -1;
        bindings.Clear();
        gpioRows.Clear();
        GpioBindings.SelectedIndex = -1;
        ioLoaded = false;
        SaveNetworkButton.IsEnabled = false;
        SaveIoButton.IsEnabled = false;
        BoardPins.ItemsSource = null;
        PinHeading.Text = "Read device information to see supported pins.";
        FrameWarnings.IsVisible = false;
        ConnectionStatus.Text = "Disconnected";
        ResetValues();
        try { await link.DisposeAsync(); }
        catch (Exception ex) when (link.Completion.IsFaulted && IsOperationError(ex))
        {
            // The caller or session observer displays the original error.
        }
    }

    private async Task DisconnectAsync()
    {
        if (session is not { } link)
            return;
        try
        {
            if (mode != Mode.ModeStandalone)
                await link.SetMonitoringAsync(false);
        }
        finally { await ReleaseAsync(link); }
    }

    private async void ReadNetwork(object? sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var response = await Connected().GetConfigAsync();
        EnsureOk(response.Ok, response.Message);
        var device = response.Device ?? throw new InvalidDataException("Device configuration is missing.");
        var wifi = response.Wifi ?? throw new InvalidDataException("Wi-Fi configuration is missing.");
        DeviceName.Text = device.DeviceName;
        Transport.SelectedIndex = (int)device.TransportMode;
        ServiceName.Text = device.OscQueryServiceName;
        TargetHost.Text = device.OscTargetHost;
        TargetPort.Text = device.OscTargetPort.ToString(CultureInfo.InvariantCulture);
        LocalPort.Text = device.OscLocalPort.ToString(CultureInfo.InvariantCulture);
        Ssid.Text = wifi.Ssid;
        Password.Text = wifi.Password;
        Dhcp.IsChecked = wifi.UseDhcp;
        StaticIp.Text = wifi.StaticIp;
        SubnetMask.Text = wifi.SubnetMask;
        Gateway.Text = wifi.Gateway;
        SaveNetworkButton.IsEnabled = true;
        Status.Text = "Network settings read.";
    });

    private async void SaveNetwork(object? sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var link = Connected();
        if (Transport.SelectedIndex is not (0 or 1))
            throw new InvalidDataException("Select a supported OSC transport.");
        if (mode != Mode.ModeStandalone)
            throw new InvalidDataException("Stop the monitor before saving network settings.");
        var device = new DeviceConfig
        {
            DeviceName = Field(DeviceName, "Device name", 31),
            TransportMode = (TransportMode)Transport.SelectedIndex,
            OscQueryServiceName = Field(ServiceName, "OSCQuery service name", 63),
            OscTargetHost = Field(TargetHost, "VRChat host", 63),
            OscTargetPort = PortNumber(TargetPort, "Target port"),
            OscLocalPort = PortNumber(LocalPort, "Local OSC port")
        };
        var wifi = new WifiConfig
        {
            Ssid = Field(Ssid, "Wi-Fi SSID", 31),
            Password = Field(Password, "Wi-Fi password", 63),
            UseDhcp = Dhcp.IsChecked == true,
            StaticIp = Field(StaticIp, "Static IP", 31),
            SubnetMask = Field(SubnetMask, "Subnet mask", 31),
            Gateway = Field(Gateway, "Gateway", 31)
        };
        if (wifi.Ssid.Length != 0 && !wifi.UseDhcp &&
            (!IsIpv4(wifi.StaticIp) || !IsIpv4(wifi.SubnetMask) || !IsIpv4(wifi.Gateway)))
            throw new InvalidDataException("Static IP, subnet mask, and gateway must be IPv4 addresses.");
        var response = await link.SaveConfigAsync(device, wifi);
        EnsureSaved(response.Ok, response.Message);
        Status.Text = "Network settings saved.";
    });

    private async void ReadIo(object? sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var response = await Connected().GetIoAsync();
        EnsureOk(response.Ok, response.Message);
        var config = response.Config ?? throw new InvalidDataException("GPIO configuration is missing.");
        bindings.Clear();
        gpioRows.Clear();
        foreach (var binding in config.Bindings)
            AddBindingRow(binding.Clone());
        ioLoaded = true;
        if (bindings.Count > 0)
            GpioBindings.SelectedIndex = 0;
        else
            ClearEditor();
        SaveIoButton.IsEnabled = true;
        UpdateBindingActions();
        Status.Text = $"GPIO bindings read ({bindings.Count}).";
    });

    private async void SaveIo(object? sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        StoreEditor();
        var info = board ?? throw new InvalidDataException("Board capabilities are not available.");
        if (bindings.Count > info.MaxBindings)
            throw new InvalidDataException($"This board supports at most {info.MaxBindings} bindings.");
        var invalidInput = gpioRows.Select((row, index) => (row, index))
            .FirstOrDefault(item => item.row.InputError is not null, (null!, -1)).index;
        if (invalidInput >= 0)
        {
            GpioBindings.SelectedIndex = invalidInput;
            throw new InvalidDataException($"Binding {invalidInput + 1}: {gpioRows[invalidInput].InputError}");
        }
        for (var index = 0; index < bindings.Count; index++)
        {
            var error = GpioBindingRules.Validate(bindings, info, index);
            if (error is not null)
            {
                GpioBindings.SelectedIndex = index;
                BindingError.Text = error;
                BindingError.IsVisible = true;
                throw new InvalidDataException($"Binding {index + 1}: {error}");
            }
        }
        var config = new IoConfig { SchemaVersion = GpioBindingRules.SchemaVersion(bindings) };
        config.Bindings.Add(bindings);
        var response = await Connected().SaveIoAsync(config);
        EnsureSaved(response.Ok, response.Message);
        Status.Text = $"GPIO settings saved (schema {config.SchemaVersion}).";
    });

    private void AddBinding(object? sender, RoutedEventArgs e)
    {
        if (board is null || bindings.Count >= board.MaxBindings)
            return;
        var binding = new IoBinding
        {
            Mode = IoMode.DigitalInput,
            Pull = IoPull.Up,
            ValueType = IoValueType.IoValueBool,
            DebounceMs = 20,
            OscPath = UniquePath("/input/new")
        };
        var choices = GpioBindingRules.AvailablePins(board, binding.Mode, bindings, null);
        var pin = choices.FirstOrDefault(candidate => !candidate.Strapping) ?? choices.FirstOrDefault();
        if (pin is null)
        {
            Status.Text = "No unused digital input GPIO pins are available.";
            return;
        }
        binding.Pin = pin.Gpio;
        AddBindingRow(binding);
        GpioBindings.SelectedIndex = bindings.Count - 1;
        UpdateBindingActions();
        Status.Text = "Binding added. Configure it, then save to the device.";
    }

    private void DuplicateBinding(object? sender, RoutedEventArgs e)
    {
        if (CurrentIndex is not int index || board is null || bindings.Count >= board.MaxBindings)
            return;
        var copy = bindings[index].Clone();
        var choices = GpioBindingRules.AvailablePins(board, copy.Mode, bindings, null);
        var primary = choices.FirstOrDefault(pin => pin.Gpio != copy.EncoderPinB && !pin.Strapping) ??
            choices.FirstOrDefault(pin => pin.Gpio != copy.EncoderPinB);
        if (primary is null)
        {
            Status.Text = "No unused compatible GPIO pin is available to duplicate this binding.";
            return;
        }
        copy.Pin = primary.Gpio;
        if (copy.Mode == IoMode.RotaryEncoder)
        {
            var secondary = choices.FirstOrDefault(pin => pin.Gpio != copy.Pin && !pin.Strapping) ??
                choices.FirstOrDefault(pin => pin.Gpio != copy.Pin);
            if (secondary is null)
            {
                Status.Text = "No second unused input pin is available for this encoder.";
                return;
            }
            copy.EncoderPinB = secondary.Gpio;
        }
        copy.OscPath = UniquePath(copy.OscPath);
        AddBindingRow(copy);
        GpioBindings.SelectedIndex = bindings.Count - 1;
        UpdateBindingActions();
        Status.Text = "Binding duplicated. Review the GPIO pins and OSC path before saving.";
    }

    private void RemoveBinding(object? sender, RoutedEventArgs e)
    {
        if (CurrentIndex is not int index)
            return;
        bindings.RemoveAt(index);
        gpioRows.RemoveAt(index);
        if (bindings.Count > 0)
            GpioBindings.SelectedIndex = Math.Min(index, bindings.Count - 1);
        else
            ClearEditor();
        UpdateBindingActions();
        Status.Text = "Binding removed. Save to apply the change to the device.";
    }

    private int? CurrentIndex => GpioBindings.SelectedIndex is >= 0 and var index &&
        index < bindings.Count ? index : null;

    private string UniquePath(string basePath)
    {
        var used = bindings.Select(binding => binding.OscPath).ToHashSet(StringComparer.Ordinal);
        if (!used.Contains(basePath))
            return basePath;
        for (var suffix = 2; ; suffix++)
        {
            var candidate = $"{basePath}{suffix}";
            if (!used.Contains(candidate))
                return candidate;
        }
    }

    private void AddBindingRow(IoBinding binding)
    {
        bindings.Add(binding);
        gpioRows.Add(new(binding));
    }

    private void LoadSelectedBinding()
    {
        if (loadingEditor)
            return;
        if (CurrentIndex is not int index)
        {
            ClearEditor();
            return;
        }
        var binding = bindings[index];
        loadingEditor = true;
        try
        {
            editorInputError = gpioRows[index].InputError;
            BindingEditor.IsEnabled = true;
            BindingMode.SelectedIndex = (int)binding.Mode;
            BindingPull.SelectedIndex = (int)binding.Pull;
            BindingValueType.SelectedIndex = (int)binding.ValueType;
            BindingInverted.IsChecked = binding.Inverted;
            BindingDebounce.Text = binding.DebounceMs.ToString(CultureInfo.InvariantCulture);
            BindingInterval.Text = binding.IntervalMs.ToString(CultureInfo.InvariantCulture);
            BindingScale.IsChecked = binding.AnalogScaleEnabled;
            BindingAnalogMin.Text = binding.AnalogMin.ToString("G", CultureInfo.InvariantCulture);
            BindingAnalogMax.Text = binding.AnalogMax.ToString("G", CultureInfo.InvariantCulture);
            BindingEncoderMin.Text = binding.EncoderMin == 0 && binding.EncoderMax == 0
                ? "" : binding.EncoderMin.ToString(CultureInfo.InvariantCulture);
            BindingEncoderMax.Text = binding.EncoderMin == 0 && binding.EncoderMax == 0
                ? "" : binding.EncoderMax.ToString(CultureInfo.InvariantCulture);
            BindingSteps.SelectedIndex = binding.EncoderStepsPerDetent is >= 1 and <= 4
                ? (int)binding.EncoderStepsPerDetent - 1 : 3;
            BindingOscPath.Text = binding.OscPath;
            BindingDescription.Text = binding.Description;
            ConfigureModeFields(binding.Mode);
            RefreshPinChoices(binding);
            RefreshBindingSummary(index);
            ValidateCurrentBinding(index);
        }
        finally { loadingEditor = false; }
        UpdateBindingActions();
    }

    private void SelectBinding(object? sender, SelectionChangedEventArgs e) => LoadSelectedBinding();

    private void ClearEditor()
    {
        loadingEditor = true;
        try
        {
            BindingEditor.IsEnabled = false;
            BindingMode.SelectedIndex = -1;
            BindingPin.ItemsSource = BindingPinB.ItemsSource = null;
            BindingPull.SelectedIndex = -1;
            BindingValueType.SelectedIndex = -1;
            BindingDebounce.Clear();
            BindingInterval.Clear();
            BindingScale.IsChecked = false;
            BindingAnalogMin.Clear();
            BindingAnalogMax.Clear();
            BindingEncoderMin.Clear();
            BindingEncoderMax.Clear();
            BindingSteps.SelectedIndex = -1;
            BindingInverted.IsChecked = false;
            BindingOscPath.Clear();
            BindingDescription.Clear();
            BindingError.IsVisible = StrappingWarning.IsVisible = false;
            editorInputError = null;
            ConfigureModeFields(IoMode.Disabled);
        }
        finally { loadingEditor = false; }
        UpdateBindingActions();
    }

    private void EditorChanged(object? sender, RoutedEventArgs e)
    {
        if (loadingEditor || CurrentIndex is not int index)
            return;
        StoreEditor();
        var binding = bindings[index];
        var oldMode = binding.Mode;
        NormalizeMode(binding);
        if (binding.Mode != oldMode)
        {
            editorInputError = null;
            gpioRows[index].InputError = null;
        }
        loadingEditor = true;
        try
        {
            BindingPull.SelectedIndex = (int)binding.Pull;
            BindingValueType.SelectedIndex = (int)binding.ValueType;
            BindingDebounce.Text = binding.DebounceMs.ToString(CultureInfo.InvariantCulture);
            BindingInterval.Text = binding.IntervalMs.ToString(CultureInfo.InvariantCulture);
            BindingScale.IsChecked = binding.AnalogScaleEnabled;
            BindingEncoderMin.Text = binding.EncoderMin == 0 && binding.EncoderMax == 0
                ? "" : binding.EncoderMin.ToString(CultureInfo.InvariantCulture);
            BindingEncoderMax.Text = binding.EncoderMin == 0 && binding.EncoderMax == 0
                ? "" : binding.EncoderMax.ToString(CultureInfo.InvariantCulture);
            ConfigureModeFields(binding.Mode);
            RefreshPinChoices(binding);
        }
        finally { loadingEditor = false; }
        RefreshBindingSummary(index);
        ValidateCurrentBinding(index);
    }

    private void EditorPinChanged(object? sender, RoutedEventArgs e)
    {
        if (loadingEditor || updatingPins || CurrentIndex is not int index)
            return;
        StoreEditor();
        RefreshPinChoices(bindings[index]);
        RefreshBindingSummary(index);
        ValidateCurrentBinding(index);
    }

    private void EditorTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (loadingEditor || CurrentIndex is not int index)
            return;
        StoreEditor();
        RefreshBindingSummary(index);
        ValidateCurrentBinding(index);
    }

    private void StoreEditor()
    {
        if (CurrentIndex is not int index)
            return;
        var binding = bindings[index];
        editorInputError = null;
        if (BindingMode.SelectedIndex >= 0)
            binding.Mode = (IoMode)BindingMode.SelectedIndex;
        if (BindingPull.SelectedIndex >= 0)
            binding.Pull = (IoPull)BindingPull.SelectedIndex;
        if (BindingValueType.SelectedIndex >= 0)
            binding.ValueType = (IoValueType)BindingValueType.SelectedIndex;
        if (BindingPin.SelectedItem is PinChoice pin)
            binding.Pin = pin.Pin.Gpio;
        if (BindingPinB.SelectedItem is PinChoice pinB)
            binding.EncoderPinB = pinB.Pin.Gpio;
        binding.Inverted = BindingInverted.IsChecked == true;
        binding.AnalogScaleEnabled = BindingScale.IsChecked == true;
        binding.OscPath = BindingOscPath.Text ?? "";
        binding.Description = BindingDescription.Text ?? "";
        if (!TryUInt(BindingDebounce.Text, out var debounce))
            editorInputError = "Debounce must be a whole number from 0 to 60000 ms.";
        else
            binding.DebounceMs = debounce;
        if (!TryUInt(BindingInterval.Text, out var interval))
            editorInputError ??= "Sample interval must be a whole number from 0 to 60000 ms.";
        else
            binding.IntervalMs = interval;
        if (binding.AnalogScaleEnabled)
        {
            if (!float.TryParse(BindingAnalogMin.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var min) ||
                !float.TryParse(BindingAnalogMax.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var max))
                editorInputError ??= "Enter numeric minimum and maximum values for the analog range.";
            else
            {
                binding.AnalogMin = min;
                binding.AnalogMax = max;
            }
        }
        if (binding.Mode == IoMode.RotaryEncoder)
        {
            var minText = BindingEncoderMin.Text ?? "";
            var maxText = BindingEncoderMax.Text ?? "";
            if (minText.Length == 0 && maxText.Length == 0)
                binding.EncoderMin = binding.EncoderMax = 0;
            else if (!int.TryParse(minText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var min) ||
                     !int.TryParse(maxText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var max))
                editorInputError ??= "Enter both encoder limits as whole numbers, or leave both blank for defaults.";
            else
            {
                binding.EncoderMin = min;
                binding.EncoderMax = max;
            }
            binding.EncoderStepsPerDetent = (uint)Math.Max(BindingSteps.SelectedIndex + 1, 1);
        }
        if (editorInputError is not null)
        {
            BindingError.Text = editorInputError;
            BindingError.IsVisible = true;
        }
        gpioRows[index].InputError = editorInputError;
    }

    private static bool TryUInt(string? text, out uint value) =>
        uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value <= 60000;

    private static void NormalizeMode(IoBinding binding)
    {
        if (binding.Mode == IoMode.RotaryEncoder)
        {
            binding.ValueType = IoValueType.IoValueInt32;
            if (binding.Pull == IoPull.None)
                binding.Pull = IoPull.Up;
            binding.DebounceMs = binding.IntervalMs = 0;
            if (binding.EncoderStepsPerDetent is < 1 or > 4)
                binding.EncoderStepsPerDetent = 4;
        }
        else
        {
            binding.EncoderPinB = 0;
            binding.EncoderMin = binding.EncoderMax = 0;
            binding.EncoderStepsPerDetent = 0;
        }
        if (binding.Mode == IoMode.AnalogInput)
        {
            binding.Pull = IoPull.None;
            binding.DebounceMs = 0;
        }
        else
        {
            binding.AnalogScaleEnabled = false;
            binding.AnalogMin = binding.AnalogMax = 0;
        }
        if (binding.Mode == IoMode.DigitalOutput)
            binding.Pull = IoPull.None;
    }

    private void ConfigureModeFields(IoMode mode)
    {
        var digitalInput = mode == IoMode.DigitalInput;
        var analog = mode == IoMode.AnalogInput;
        var rotary = mode == IoMode.RotaryEncoder;
        var pull = digitalInput || rotary;
        PullLabel.IsVisible = BindingPull.IsVisible = pull;
        ValueTypeLabel.IsVisible = BindingValueType.IsVisible = digitalInput || rotary;
        DebounceLabel.IsVisible = BindingDebounce.IsVisible = digitalInput;
        IntervalLabel.IsVisible = BindingInterval.IsVisible = analog;
        ScaleLabel.IsVisible = BindingScale.IsVisible = analog;
        RangeLabel.IsVisible = AnalogRange.IsVisible = analog && BindingScale.IsChecked == true;
        PinBLabel.IsVisible = BindingPinB.IsVisible = rotary;
        EncoderRangeLabel.IsVisible = EncoderRange.IsVisible = rotary;
        StepsLabel.IsVisible = BindingSteps.IsVisible = rotary;
        InvertedLabel.IsVisible = BindingInverted.IsVisible = mode is
            IoMode.DigitalInput or IoMode.DigitalOutput or IoMode.RotaryEncoder;
    }

    private void RefreshPinChoices(IoBinding? binding = null)
    {
        if (board is null)
            return;
        var mode = binding?.Mode ?? (BindingMode.SelectedIndex >= 0
            ? (IoMode)BindingMode.SelectedIndex : IoMode.DigitalInput);
        var available = GpioBindingRules.AvailablePins(board, mode, bindings, binding);
        var availableB = GpioBindingRules.AvailablePins(board, IoMode.RotaryEncoder, bindings, binding, encoderB: true);
        updatingPins = true;
        try
        {
            BindingPin.ItemsSource = available.Select(pin => new PinChoice(pin)).ToArray();
            BindingPin.SelectedItem = BindingPin.Items.Cast<PinChoice>()
                .FirstOrDefault(choice => choice.Pin.Gpio == binding?.Pin);
            BindingPinB.ItemsSource = availableB.Select(pin => new PinChoice(pin)).ToArray();
            BindingPinB.SelectedItem = BindingPinB.Items.Cast<PinChoice>()
                .FirstOrDefault(choice => choice.Pin.Gpio == binding?.EncoderPinB);
            UpdateStrappingWarning();
        }
        finally { updatingPins = false; }
    }

    private void UpdateStrappingWarning()
    {
        StrappingWarning.IsVisible = (BindingPin.SelectedItem as PinChoice)?.Pin.Strapping == true ||
            (BindingPinB.SelectedItem as PinChoice)?.Pin.Strapping == true;
    }

    private void RefreshBindingSummary(int index)
    {
        if (index >= 0 && index < gpioRows.Count)
            gpioRows[index].Refresh();
    }

    private void ValidateCurrentBinding(int index)
    {
        if (gpioRows[index].InputError is { } inputError)
        {
            BindingError.Text = inputError;
            BindingError.IsVisible = true;
            return;
        }
        var info = board;
        var error = info is null ? null : GpioBindingRules.Validate(bindings, info, index);
        BindingError.Text = error ?? "";
        BindingError.IsVisible = error is not null;
    }

    private void UpdateBindingActions()
    {
        AddBindingButton.IsEnabled = ioLoaded && board is not null && bindings.Count < board.MaxBindings;
        var selected = CurrentIndex is not null;
        DuplicateBindingButton.IsEnabled = ioLoaded && selected && bindings.Count < (board?.MaxBindings ?? 0);
        RemoveBindingButton.IsEnabled = ioLoaded && selected;
        SaveIoButton.IsEnabled = ioLoaded && session is not null && board is not null;
    }

    private async void ToggleMonitor(object? sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var link = Connected();
        var response = await link.SetMonitoringAsync(mode == Mode.ModeStandalone);
        mode = response.Mode;
        Status.Text = mode switch
        {
            Mode.ModeHybrid => "Monitoring in Hybrid mode. ESP32 direct OSC remains enabled.",
            Mode.ModeUsbDirect => "Monitoring over USB only. No Wi-Fi SSID is configured.",
            _ => "Monitor stopped. ESP32 returned to Standalone mode."
        };
    });

    private void ClearMonitor(object? sender, RoutedEventArgs e) => ResetValues();

    private void ResetValues()
    {
        if (session is { } link)
            while (link.Values.TryRead(out _)) { }
        latest.Clear();
        foreach (var row in gpioRows)
            row.CurrentValue = "—";
        MonitorValues.ItemsSource = Array.Empty<MonitorRow>();
    }

    private void ShowValues()
    {
        if (session is not { } link)
            return;
        bool changed = false;
        for (int i = 0; i < 256 && link.Values.TryRead(out var bundle); i++)
        {
            if (latest.Count == 200 && !latest.ContainsKey(bundle.Address))
                latest.Remove(latest.Keys.First());
            latest[bundle.Address] = new(bundle.Address,
                string.Join(", ", bundle.Params.Select(FormatValue)), DateTime.Now.ToString("HH:mm:ss"));
            changed = true;
        }
        if (changed)
        {
            MonitorValues.ItemsSource = latest.Values.OrderBy(row => row.Address, StringComparer.Ordinal).ToArray();
            foreach (var row in gpioRows)
            {
                if (latest.TryGetValue(row.Binding.OscPath, out var value))
                    row.CurrentValue = value.Value;
            }
        }
        var invalid = link.InvalidFrames;
        FrameWarnings.IsVisible = invalid != 0;
        FrameWarnings.Text = $"Discarded malformed USB frames: {invalid}";
    }

    private static string FormatValue(OscParam value) => value.ValueCase switch
    {
        OscParam.ValueOneofCase.ValInt => value.ValInt.ToString(CultureInfo.InvariantCulture),
        OscParam.ValueOneofCase.ValFloat => value.ValFloat.ToString("G", CultureInfo.InvariantCulture),
        OscParam.ValueOneofCase.ValStr => value.ValStr,
        OscParam.ValueOneofCase.ValBool => value.ValBool ? "true" : "false",
        _ => "(no value)"
    };

    private UsbSession Connected() => session ?? throw new IOException("USB session is not connected.");

    private static void EnsureOk(bool ok, string message)
    {
        if (!ok)
            throw new InvalidDataException(string.IsNullOrEmpty(message) ? "Device rejected the request." : message);
    }

    private static void EnsureSaved(bool ok, string message)
    {
        if (!ok)
        {
            var detail = string.IsNullOrEmpty(message) ? "Device did not confirm the save." : message;
            throw new InvalidDataException($"{detail} Read back the current settings before retrying.");
        }
    }

    private static string Field(TextBox field, string name, int maxBytes)
    {
        var value = field.Text ?? "";
        CheckText(value, name, maxBytes);
        return value;
    }

    private static void CheckText(string value, string name, int maxBytes)
    {
        if (value.Contains('\0') || value.Contains('\r') || value.Contains('\n') ||
            Encoding.UTF8.GetByteCount(value) > maxBytes)
            throw new InvalidDataException($"{name} must be at most {maxBytes} UTF-8 bytes with no NUL or line breaks.");
    }

    private static ushort PortNumber(TextBox field, string name) =>
        ushort.TryParse(field.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            ? port : throw new InvalidDataException($"{name} must be an integer from 0 to 65535.");

    private static bool IsIpv4(string text) => text.Split('.') is { Length: 4 } parts &&
        parts.All(part => byte.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out _)) &&
        IPAddress.TryParse(text, out var address) && address.AddressFamily == AddressFamily.InterNetwork;

    private static bool IsOperationError(Exception ex) =>
        ex is IOException or InvalidDataException or TimeoutException or UnauthorizedAccessException or InvalidOperationException or
            ArgumentException or InvalidJsonException;

    private async Task RunAsync(Func<Task> action)
    {
        if (busy)
            return;
        busy = true;
        UpdateControls();
        try { await action(); }
        catch (Exception ex) when (IsOperationError(ex))
        {
            Status.Text = ex.Message;
        }
        finally
        {
            if (session is { } link && link.Completion.IsFaulted)
                await ReleaseAsync(link);
            busy = false;
            UpdateControls();
            if (closing)
                Close();
        }
    }

    private void UpdateControls()
    {
        Ports.IsEnabled = RefreshPortsButton.IsEnabled = !busy && session is null;
        ConnectionButton.IsEnabled = !busy && (session is not null || Ports.SelectedItem is string);
        ConnectionButton.Content = session is null ? "Connect" : "Disconnect";
        Tools.IsEnabled = !busy && session is not null;
        MonitorButton.Content = mode == Mode.ModeStandalone ? "Start monitor" : "Stop monitor";
        UpdateBindingActions();
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (readyToClose || (!busy && session is null))
        {
            monitorTimer.Stop();
            return;
        }
        e.Cancel = true;
        closing = true;
        if (busy)
            return;
        busy = true;
        try { await DisconnectAsync(); }
        catch (Exception ex) when (IsOperationError(ex))
        {
            Status.Text = $"Disconnect failed: {ex.Message}. The device will time out of USB mode.";
            closing = false;
            busy = false;
            UpdateControls();
            return;
        }
        readyToClose = true;
        Dispatcher.UIThread.Post(Close);
    }
}
