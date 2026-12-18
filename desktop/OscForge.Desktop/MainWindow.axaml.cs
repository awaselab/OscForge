using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Google.Protobuf;
using Oscforge.Usb;
using Mode = Oscforge.SyncResponse.Types.OperationMode;

namespace Oscforge.Desktop;

public sealed record MonitorRow(string Address, string Value, string Time);

public sealed partial class MainWindow : Window
{
    private static readonly JsonFormatter IoFormatter = new(JsonFormatter.Settings.Default.WithIndentation("  "));
    private readonly Dictionary<string, MonitorRow> latest = new(StringComparer.Ordinal);
    private readonly DispatcherTimer monitorTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private UsbSession? session;
    private BoardInfoResponse? board;
    private Mode mode;
    private bool busy;
    private bool closing;
    private bool readyToClose;

    public MainWindow()
    {
        InitializeComponent();
        ReloadPorts();
        Ports.SelectionChanged += (_, _) => UpdateControls();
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
        IoJson.Clear();
        SaveNetworkButton.IsEnabled = false;
        SaveIoButton.IsEnabled = false;
        BoardPins.ItemsSource = null;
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
        IoJson.Text = IoFormatter.Format(response.Config ??
            throw new InvalidDataException("GPIO configuration is missing."));
        SaveIoButton.IsEnabled = true;
        Status.Text = "GPIO bindings read.";
    });

    private async void SaveIo(object? sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var config = JsonParser.Default.Parse<IoConfig>(IoJson.Text ?? "");
        var info = board ?? throw new InvalidDataException("Board capabilities are not available.");
        if (config.SchemaVersion is < 1 or > 3)
            throw new InvalidDataException("Use GPIO schemaVersion 1 (digital), 2 (analog), or 3 (rotary).");
        if (config.Bindings.Count > info.MaxBindings)
            throw new InvalidDataException($"This board supports at most {info.MaxBindings} bindings.");
        foreach (var binding in config.Bindings)
        {
            CheckText(binding.OscPath, "OSC path", 47);
            CheckText(binding.Description, "Binding description", 31);
            if (!Enum.IsDefined(binding.Mode) || !Enum.IsDefined(binding.Pull) || !Enum.IsDefined(binding.ValueType))
                throw new InvalidDataException($"GPIO {binding.Pin}: unknown mode, pull, or value type.");
        }
        var response = await Connected().SaveIoAsync(config);
        EnsureSaved(response.Ok, response.Message);
        Status.Text = "GPIO settings saved.";
    });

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
            MonitorValues.ItemsSource = latest.Values.OrderBy(row => row.Address, StringComparer.Ordinal).ToArray();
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
