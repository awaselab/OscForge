using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oscforge.Desktop.Services;
using Oscforge.Usb;
using OperationMode = Oscforge.SyncResponse.Types.OperationMode;

namespace Oscforge.Desktop.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly DispatcherTimer monitorTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };

    public MainWindowViewModel(IProfileFiles files)
    {
        Ports = [];
        Device = new DeviceContext();
        Firmware = new FirmwareViewModel(Device);
        Network = new NetworkViewModel(Device);
        Gpio = new GpioViewModel(Device, Network, files);
        MonitorViewModel? monitor = null;
        RelayRules = new RelayRulesViewModel(Device, () => monitor?.SelectedValue?.Address);
        Monitor = monitor = new MonitorViewModel(Device, Gpio, RelayRules);
        Device.PropertyChanged += OnDevicePropertyChanged;

        ReloadPorts();
        RelayRules.LoadSaved();
        monitorTimer.Tick += (_, _) => Monitor.Poll();
        monitorTimer.Start();
    }

    public DeviceContext Device { get; }
    public NetworkViewModel Network { get; }
    public GpioViewModel Gpio { get; }
    public MonitorViewModel Monitor { get; }
    public RelayRulesViewModel RelayRules { get; }
    public FirmwareViewModel Firmware { get; }

    [ObservableProperty] public partial string[] Ports { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConnect))]
    public partial string? SelectedPort { get; set; }

    partial void OnSelectedPortChanged(string? value) => Firmware.Port = value;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNetworkPage), nameof(IsGpioPage), nameof(IsMonitorPage), nameof(IsRelayRulesPage), nameof(IsFirmwarePage), nameof(ShowConnectBanner))]
    public partial int SelectedPageIndex { get; set; }

    public bool IsNetworkPage => SelectedPageIndex == 0;
    public bool IsGpioPage => SelectedPageIndex == 1;
    public bool IsMonitorPage => SelectedPageIndex == 2;
    public bool IsRelayRulesPage => SelectedPageIndex == 3;
    public bool IsFirmwarePage => SelectedPageIndex == 4;

    /// <summary>Only Network and GPIO need a USB connection; Monitor and Relay rules also serve the Wi-Fi relay.</summary>
    public bool ShowConnectBanner => !Device.IsConnected && (IsNetworkPage || IsGpioPage);

    public bool CanSelectPort => !Device.IsBusy && !Device.IsConnected;
    public bool CanConnect => !Device.IsBusy && (Device.IsConnected || SelectedPort is not null);
    public string ConnectButtonText => Device.IsConnected ? "Disconnect" : "Connect";
    public bool IsModeActive => Device.IsConnected && Device.Mode != OperationMode.ModeStandalone;

    public string ModeLabel => !Device.IsConnected ? "Offline" : Device.Mode switch
    {
        OperationMode.ModeHybrid => "Monitoring · Hybrid",
        OperationMode.ModeUsbDirect => "Monitoring · USB only",
        OperationMode.ModePcRelay => "PC relay",
        _ => "Standalone"
    };

    private void OnDevicePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(DeviceContext.IsBusy):
            case nameof(DeviceContext.Session):
                OnPropertyChanged(nameof(CanSelectPort));
                OnPropertyChanged(nameof(CanConnect));
                OnPropertyChanged(nameof(ConnectButtonText));
                OnPropertyChanged(nameof(ModeLabel));
                OnPropertyChanged(nameof(IsModeActive));
                OnPropertyChanged(nameof(ShowConnectBanner));
                break;
            case nameof(DeviceContext.Mode):
                OnPropertyChanged(nameof(ModeLabel));
                OnPropertyChanged(nameof(IsModeActive));
                break;
        }
    }

    [RelayCommand]
    private void RefreshPorts() => ReloadPorts();

    [RelayCommand]
    private void ShowFirmware() => SelectedPageIndex = 4;

    private void ReloadPorts()
    {
        try
        {
            var oldPort = SelectedPort;
            var ports = UsbSession.GetPorts();
            Ports = ports;
            SelectedPort = ports.Contains(oldPort) ? oldPort : null;
            if (SelectedPort is null)
            {
                var candidates = ports.Where(p => p.StartsWith("/dev/cu.usb", StringComparison.Ordinal) ||
                    p.StartsWith("COM", StringComparison.OrdinalIgnoreCase)).ToArray();
                if (candidates.Length == 1)
                    SelectedPort = candidates[0];
            }
            if (ports.Length == 0)
                Device.Status = "No serial ports found. Connect the ESP32 and refresh.";
        }
        catch (Exception ex) when (InputRules.IsOperationError(ex))
        {
            Device.Status = $"Could not enumerate serial ports: {ex.Message}";
        }
    }

    [RelayCommand]
    private Task ToggleConnection() => Device.RunAsync(async () =>
    {
        if (Device.IsConnected)
        {
            await Device.DisconnectAsync();
            Device.Status = "Disconnected. The ESP32 handles OSC directly when configured.";
            return;
        }
        if (SelectedPort is not { } port)
            throw new InvalidDataException("Select the OscForge serial port.");
        await Device.ConnectAsync(port);
    });

    public void Dispose()
    {
        monitorTimer.Stop();
        Device.StopWifiRelay();
    }
}
