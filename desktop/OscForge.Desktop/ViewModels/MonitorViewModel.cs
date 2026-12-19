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
    private const int OscQueryTargetKind = 1;

    private readonly DeviceContext device;
    private readonly GpioViewModel gpio;
    private readonly RelayRulesViewModel relayRules;
    private readonly Dictionary<string, MonitorRow> latest = new(StringComparer.Ordinal);
    private string? rememberedServiceName;

    public MonitorViewModel(DeviceContext device, GpioViewModel gpio, RelayRulesViewModel relayRules)
    {
        this.device = device;
        this.gpio = gpio;
        this.relayRules = relayRules;
        Values = [];
        RelayHost = "127.0.0.1";
        RelayPort = "9000";
        RelayStatus = "";
        OscQueryServices = [];
        rememberedServiceName = RelayTargetSettings.LoadServiceName();
        OscQueryStatus = "Search for OSCQuery services on this PC and the local network." +
            (rememberedServiceName is null ? "" : $" Last used: \"{rememberedServiceName}\".");
        device.PropertyChanged += OnDevicePropertyChanged;
        device.Released += (_, _) => Reset();
    }

    [ObservableProperty] public partial IReadOnlyList<MonitorRow> Values { get; private set; }
    [ObservableProperty] public partial MonitorRow? SelectedValue { get; set; }
    [ObservableProperty] public partial string? RelayHost { get; set; }
    [ObservableProperty] public partial string? RelayPort { get; set; }
    [ObservableProperty] public partial string RelayStatus { get; private set; }

    /// <summary>0 = manual host and port (default), 1 = OSCQuery discovery.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOscQueryTarget))]
    public partial int RelayTargetKind { get; set; }

    [ObservableProperty] public partial IReadOnlyList<OscQueryServiceRow> OscQueryServices { get; private set; }
    [ObservableProperty] public partial OscQueryServiceRow? SelectedOscQueryService { get; set; }
    [ObservableProperty] public partial string OscQueryStatus { get; private set; }

    public bool IsOscQueryTarget => RelayTargetKind == OscQueryTargetKind;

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

    partial void OnRelayTargetKindChanged(int value)
    {
        if (value == OscQueryTargetKind && OscQueryServices.Count == 0 && SearchOscQueryCommand.CanExecute(null))
            SearchOscQueryCommand.Execute(null);
    }

    [RelayCommand]
    private async Task SearchOscQuery()
    {
        var name = SelectedOscQueryService?.Name ?? rememberedServiceName;
        OscQueryStatus = "Searching for OSCQuery services (about 3 seconds)...";
        try { ShowOscQueryServices(await OscQueryDiscovery.SearchAsync(), name); }
        catch (Exception ex) when (InputRules.IsOperationError(ex))
        {
            OscQueryStatus = $"OSCQuery search failed: {ex.Message}";
        }
    }

    /// <summary>Lists the search result and reselects <paramref name="name"/> only if exactly one service has it.</summary>
    private void ShowOscQueryServices(OscQuerySearchResult result, string? name)
    {
        OscQueryServices = result.Services.Select(service => new OscQueryServiceRow(service)).ToArray();
        var match = name is null ? null : OscQueryDiscovery.FindByName(result.Services, name);
        SelectedOscQueryService = OscQueryServices.FirstOrDefault(row => row.Service == match);
        var status = result.Services.Count == 0
            ? "No OSCQuery service with a UDP target was found. Start the target app (for example VRChat with OSC enabled), then search again."
            : $"Found {result.Services.Count} service(s). Select one, then start the PC relay.";
        if (name is not null && match is null && result.Services.Count != 0)
            status += $" \"{name}\" was not found or is not unique.";
        if (result.Unresolved.Count != 0)
            status += $" No usable HOST_INFO from: {string.Join(", ", result.Unresolved)}.";
        OscQueryStatus = status;
    }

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
        OscUdpRelay relaySender;
        string? serviceName = null;
        if (IsOscQueryTarget)
        {
            serviceName = SelectedOscQueryService?.Name ??
                throw new InvalidDataException("Search for OSCQuery services and select one before starting the PC relay.");
            // Resolve the name again right before switching modes; the listed endpoint may be stale.
            device.Status = $"Checking OSCQuery service \"{serviceName}\"...";
            var result = await OscQueryDiscovery.SearchAsync();
            ShowOscQueryServices(result, serviceName);
            var service = OscQueryDiscovery.FindByName(result.Services, serviceName) ?? throw new IOException(
                $"OSCQuery service \"{serviceName}\" was not found, is not unique, or has no UDP target. " +
                "PC relay was not started and the ESP32 mode is unchanged.");
            relaySender = OscUdpRelay.Create(service.Target, serviceName);
        }
        else
        {
            var port = InputRules.PortNumber(RelayPort, "Relay port");
            relaySender = await OscUdpRelay.CreateAsync(RelayHost?.Trim() ?? "", port);
        }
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
        device.BeginRelay(relaySender, serviceName is null
            ? null
            : new OscQueryRelayTarget(relaySender, serviceName, OscQueryDiscovery.SearchAsync));
        var note = "";
        if (serviceName is not null)
        {
            rememberedServiceName = serviceName;
            try { RelayTargetSettings.SaveServiceName(serviceName); }
            catch (Exception ex) when (InputRules.IsOperationError(ex))
            {
                note = $" The service name was not remembered: {ex.Message}";
            }
        }
        device.Status = $"PC relay running to {DescribeTarget(relaySender)} with {rules.Count} saved rule(s). " +
            "ESP32 direct OSC is stopped." + (relayRules.IsDirty ? " Unsaved rule edits are not applied." : "") + note;
    });

    private static string DescribeTarget(OscUdpRelay relay) => relay.ServiceName is { } name
        ? relay.Target is { } target ? $"\"{name}\" ({target})" : $"\"{name}\""
        : $"{relay.Target}";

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
            RelayStatus = (active.Target is null
                    ? $"→ waiting for \"{active.ServiceName}\" (not found; nothing is sent)"
                    : $"→ {DescribeTarget(active)}") +
                $" · sent {active.Sent}" +
                (active.Dropped == 0 ? "" : $" · dropped {active.Dropped}") +
                (active.Failed == 0 ? "" : $" · failed {active.Failed}") +
                (active.Unsent == 0 ? "" : $" · not sent while waiting {active.Unsent}");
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
