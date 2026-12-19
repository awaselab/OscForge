using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oscforge.Desktop.Services;
using Oscforge.Usb;
using OperationMode = Oscforge.SyncResponse.Types.OperationMode;

namespace Oscforge.Desktop.ViewModels;

public sealed partial class MonitorViewModel : ObservableObject
{
    private const int MaximumAddresses = 200;

    private readonly DeviceContext device;
    private readonly GpioViewModel gpio;
    private readonly RelayRulesViewModel relayRules;
    private readonly Dictionary<string, MonitorRow> latest = new(StringComparer.Ordinal);

    public MonitorViewModel(DeviceContext device, GpioViewModel gpio, RelayRulesViewModel relayRules)
    {
        this.device = device;
        this.gpio = gpio;
        this.relayRules = relayRules;
        Values = [];
        RelayHost = "127.0.0.1";
        RelayPort = "9000";
        RelayStatus = "";
        device.PropertyChanged += OnDevicePropertyChanged;
        device.Released += (_, _) => Reset();
    }

    [ObservableProperty] public partial IReadOnlyList<MonitorRow> Values { get; private set; }
    [ObservableProperty] public partial MonitorRow? SelectedValue { get; set; }
    [ObservableProperty] public partial string? RelayHost { get; set; }
    [ObservableProperty] public partial string? RelayPort { get; set; }
    [ObservableProperty] public partial string RelayStatus { get; private set; }

    public bool IsMonitoring => device.Mode != OperationMode.ModeStandalone;
    public bool IsRelaying => device.Mode == OperationMode.ModePcRelay;
    public string MonitorButtonText => device.Mode == OperationMode.ModeStandalone ? "Start monitor" : "Stop monitor";
    public string RelayButtonText => IsRelaying ? "Stop PC relay" : "Start PC relay";
    public bool CanToggleMonitor => !IsRelaying;
    public bool CanEditRelayTarget => !IsRelaying;
    public bool HasValues => Values.Count != 0;

    private void OnDevicePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DeviceContext.Mode))
        {
            OnPropertyChanged(nameof(IsMonitoring));
            OnPropertyChanged(nameof(IsRelaying));
            OnPropertyChanged(nameof(MonitorButtonText));
            OnPropertyChanged(nameof(RelayButtonText));
            OnPropertyChanged(nameof(CanToggleMonitor));
            OnPropertyChanged(nameof(CanEditRelayTarget));
        }
        else if (e.PropertyName == nameof(DeviceContext.Relay) && device.Relay is null)
            RelayStatus = "";
    }

    partial void OnValuesChanged(IReadOnlyList<MonitorRow> value) => OnPropertyChanged(nameof(HasValues));

    [RelayCommand]
    private Task ToggleMonitor() => device.RunAsync(async () =>
    {
        var link = device.Connected();
        var response = await link.SetMonitoringAsync(device.Mode == OperationMode.ModeStandalone);
        device.Mode = response.Mode;
        device.Status = device.Mode switch
        {
            OperationMode.ModeHybrid => "Monitoring in Hybrid mode. ESP32 direct OSC remains enabled.",
            OperationMode.ModeUsbDirect => "Monitoring over USB only. No Wi-Fi SSID is configured.",
            _ => "Monitor stopped. ESP32 returned to Standalone mode."
        };
    });

    [RelayCommand]
    private Task ToggleRelay() => device.RunAsync(async () =>
    {
        var link = device.Connected();
        if (device.Mode == OperationMode.ModePcRelay)
        {
            // The USB session stops forwarding before this request reaches the device.
            device.Mode = (await link.SetMonitoringAsync(false)).Mode;
            device.StopRelay();
            device.Status = "PC relay stopped. The ESP32 resumed direct OSC (Standalone mode).";
            return;
        }
        var port = InputRules.PortNumber(RelayPort, "Relay port");
        var relaySender = await OscUdpRelay.CreateAsync(RelayHost?.Trim() ?? "", port);
        var rules = relayRules.SavedRules;
        relaySender.Rules = rules;
        SyncResponse response;
        try { response = await link.StartRelayAsync(relaySender.Send); }
        catch
        {
            relaySender.Dispose();
            throw;
        }
        device.Mode = response.Mode;
        if (device.Mode != OperationMode.ModePcRelay)
        {
            relaySender.Dispose();
            device.Status = "This firmware does not support PC relay; the PC is not sending OSC. " +
                "The monitor is running and the ESP32 keeps its own OSC output. Update the firmware to use PC relay.";
            return;
        }
        device.Relay = relaySender;
        device.Status = $"PC relay running to {relaySender.Target} with {rules.Count} saved rule(s). " +
            "ESP32 direct OSC is stopped." + (relayRules.IsDirty ? " Unsaved rule edits are not applied." : "");
    });

    [RelayCommand]
    private void ClearValues() => Reset();

    public void Reset()
    {
        if (device.Session is { } link)
            while (link.Values.TryRead(out _)) { }
        latest.Clear();
        gpio.ClearLiveValues();
        Values = [];
    }

    /// <summary>Drains values received over USB; called by the UI timer.</summary>
    public void Poll()
    {
        if (device.Session is not { } link)
            return;
        var changed = false;
        for (var i = 0; i < 256 && link.Values.TryRead(out var bundle); i++)
        {
            if (latest.Count == MaximumAddresses && !latest.ContainsKey(bundle.Address))
                latest.Remove(latest.Keys.First());
            latest[bundle.Address] = new(bundle.Address,
                string.Join(", ", bundle.Params.Select(FormatValue)), DateTime.Now.ToString("HH:mm:ss"));
            changed = true;
        }
        if (changed)
        {
            var selected = SelectedValue?.Address;
            Values = latest.Values.OrderBy(row => row.Address, StringComparer.Ordinal).ToArray();
            if (selected is not null)
                SelectedValue = latest.GetValueOrDefault(selected);
            gpio.ShowLiveValues(latest);
        }
        if (device.Relay is { } active)
            RelayStatus = $"→ {active.Target} · sent {active.Sent}" +
                (active.Dropped == 0 ? "" : $" · dropped {active.Dropped}") +
                (active.Failed == 0 ? "" : $" · failed {active.Failed}");
        var invalid = link.InvalidFrames;
        device.FrameWarning = invalid == 0 ? null : $"Discarded malformed USB frames: {invalid}";
    }

    private static string FormatValue(OscParam value) => value.ValueCase switch
    {
        OscParam.ValueOneofCase.ValInt => value.ValInt.ToString(CultureInfo.InvariantCulture),
        OscParam.ValueOneofCase.ValFloat => value.ValFloat.ToString("G", CultureInfo.InvariantCulture),
        OscParam.ValueOneofCase.ValStr => value.ValStr,
        OscParam.ValueOneofCase.ValBool => value.ValBool ? "true" : "false",
        _ => "(no value)"
    };
}
