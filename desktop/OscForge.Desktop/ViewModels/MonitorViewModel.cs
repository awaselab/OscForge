using System.ComponentModel;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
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
    private const int DefaultWifiListenPort = 9100;

    private readonly DeviceContext device;
    private readonly GpioViewModel gpio;
    private readonly RelayRulesViewModel relayRules;
    private readonly Dictionary<string, MonitorRow> latest = new(StringComparer.Ordinal);
    private string? rememberedServiceName;
    private readonly bool initialized;

    public MonitorViewModel(DeviceContext device, GpioViewModel gpio, RelayRulesViewModel relayRules)
    {
        this.device = device;
        this.gpio = gpio;
        this.relayRules = relayRules;
        Values = [];
        var preferences = RelayTargetSettings.Load();
        RelayHost = preferences.ManualHost ?? "127.0.0.1";
        RelayPort = (preferences.ManualPort ?? 9000).ToString(CultureInfo.InvariantCulture);
        RelayTargetKind = preferences.UseOscQuery ? OscQueryTargetKind : 0;
        RelayStatus = "";
        WifiListenPort = (preferences.WifiListenPort ?? DefaultWifiListenPort).ToString(CultureInfo.InvariantCulture);
        WifiRelayStatus = "";
        LocalAddresses = DescribeLocalAddresses();
        OscQueryServices = [];
        rememberedServiceName = preferences.ServiceName;
        OscQueryStatus = "Search for OSCQuery services on this PC and the local network." +
            (rememberedServiceName is null ? "" : $" Last used: \"{rememberedServiceName}\".");
        device.PropertyChanged += OnDevicePropertyChanged;
        device.Released += (_, _) => Reset();
        initialized = true;
    }

    [ObservableProperty] public partial IReadOnlyList<MonitorRow> Values { get; private set; }
    [ObservableProperty] public partial MonitorRow? SelectedValue { get; set; }
    [ObservableProperty] public partial string? RelayHost { get; set; }
    [ObservableProperty] public partial string? RelayPort { get; set; }
    [ObservableProperty] public partial string RelayStatus { get; private set; }
    [ObservableProperty] public partial string? WifiListenPort { get; set; }
    [ObservableProperty] public partial string WifiRelayStatus { get; private set; }
    [ObservableProperty] public partial string LocalAddresses { get; private set; }

    /// <summary>0 = manual host and port (default), 1 = OSCQuery discovery.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOscQueryTarget))]
    public partial int RelayTargetKind { get; set; }

    [ObservableProperty] public partial IReadOnlyList<OscQueryServiceRow> OscQueryServices { get; private set; }
    [ObservableProperty] public partial OscQueryServiceRow? SelectedOscQueryService { get; set; }
    [ObservableProperty] public partial string OscQueryStatus { get; private set; }

    public bool IsOscQueryTarget => RelayTargetKind == OscQueryTargetKind;

    public bool IsUsbConnected => device.IsConnected;
    public bool IsMonitoring => device.Mode != OperationMode.ModeStandalone;
    public bool IsRelaying => device.Mode == OperationMode.ModePcRelay;
    public bool IsWifiRelaying => device.WifiRelay is not null;
    public string MonitorButtonText => device.Mode == OperationMode.ModeStandalone ? "Start monitor" : "Stop monitor";
    public string RelayButtonText => IsRelaying ? "Stop USB relay" : "Start USB relay";
    public string WifiRelayButtonText => IsWifiRelaying ? "Stop Wi-Fi relay" : "Start Wi-Fi relay";
    public bool CanToggleMonitor => IsUsbConnected && !IsRelaying;
    public bool CanEditRelayTarget => !IsRelaying && !IsWifiRelaying;
    public bool CanEditWifiListenPort => !IsWifiRelaying;
    public bool HasValues => Values.Count != 0;

    private void OnDevicePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(DeviceContext.Mode):
                OnPropertyChanged(nameof(IsMonitoring));
                OnPropertyChanged(nameof(IsRelaying));
                OnPropertyChanged(nameof(MonitorButtonText));
                OnPropertyChanged(nameof(RelayButtonText));
                OnPropertyChanged(nameof(CanToggleMonitor));
                OnPropertyChanged(nameof(CanEditRelayTarget));
                break;
            case nameof(DeviceContext.Session):
                OnPropertyChanged(nameof(IsUsbConnected));
                OnPropertyChanged(nameof(CanToggleMonitor));
                break;
            case nameof(DeviceContext.Relay) when device.Relay is null:
                RelayStatus = "";
                break;
            case nameof(DeviceContext.WifiRelay):
                OnPropertyChanged(nameof(IsWifiRelaying));
                OnPropertyChanged(nameof(WifiRelayButtonText));
                OnPropertyChanged(nameof(CanEditRelayTarget));
                OnPropertyChanged(nameof(CanEditWifiListenPort));
                if (device.WifiRelay is null)
                    WifiRelayStatus = "";
                break;
        }
    }

    partial void OnValuesChanged(IReadOnlyList<MonitorRow> value) => OnPropertyChanged(nameof(HasValues));

    partial void OnRelayTargetKindChanged(int value)
    {
        if (initialized && value == OscQueryTargetKind && OscQueryServices.Count == 0 && SearchOscQueryCommand.CanExecute(null))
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
        var relaySender = await CreateRelaySenderAsync("USB relay was not started and the ESP32 mode is unchanged.");
        var serviceName = relaySender.ServiceName;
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
        device.BeginRelay(relaySender, TrackTarget(relaySender));
        device.Status = $"USB relay running to {DescribeTarget(relaySender)} with {rules.Count} saved rule(s). " +
            "ESP32 direct OSC is stopped." + (relayRules.IsDirty ? " Unsaved rule edits are not applied." : "") +
            RememberTarget(null);
    });

    [RelayCommand]
    private Task ToggleWifiRelay() => device.RunAsync(async () =>
    {
        if (device.WifiRelay is not null)
        {
            device.StopWifiRelay();
            device.Status = "Wi-Fi relay stopped. OSC sent to this PC is no longer relayed.";
            return;
        }
        var listenPort = InputRules.PortNumber(WifiListenPort, "Listen port");
        if (listenPort == 0)
            throw new InvalidDataException("Listen port must be an integer from 1 to 65535.");
        var relaySender = await CreateRelaySenderAsync("Wi-Fi relay was not started.");
        OscUdpReceiver receiver;
        try
        {
            relaySender.Rules = relayRules.SavedRules;
            receiver = OscUdpReceiver.Start(listenPort, relaySender);
        }
        catch
        {
            relaySender.Dispose();
            throw;
        }
        device.BeginWifiRelay(receiver, TrackTarget(relaySender));
        LocalAddresses = DescribeLocalAddresses();
        device.Status = $"Wi-Fi relay listening on UDP port {listenPort} and sending to {DescribeTarget(relaySender)} " +
            $"with {relaySender.Rules.Count} saved rule(s)." +
            (relayRules.IsDirty ? " Unsaved rule edits are not applied." : "") + RememberTarget(listenPort);
    });

    /// <summary>Creates a sender for the selected target; OSCQuery names are resolved again because the list may be stale.</summary>
    private async Task<OscUdpRelay> CreateRelaySenderAsync(string notStarted)
    {
        if (!IsOscQueryTarget)
            return await OscUdpRelay.CreateAsync(RelayHost?.Trim() ?? "", InputRules.PortNumber(RelayPort, "Relay port"));
        var serviceName = SelectedOscQueryService?.Name ??
            throw new InvalidDataException("Search for OSCQuery services and select one before starting a relay.");
        device.Status = $"Checking OSCQuery service \"{serviceName}\"...";
        var result = await OscQueryDiscovery.SearchAsync();
        ShowOscQueryServices(result, serviceName);
        var service = OscQueryDiscovery.FindByName(result.Services, serviceName) ?? throw new IOException(
            $"OSCQuery service \"{serviceName}\" was not found, is not unique, or has no UDP target. {notStarted}");
        return OscUdpRelay.Create(service.Target, serviceName);
    }

    private static OscQueryRelayTarget? TrackTarget(OscUdpRelay relay) => relay.ServiceName is { } name
        ? new OscQueryRelayTarget(relay, name, OscQueryDiscovery.SearchAsync)
        : null;

    /// <summary>Stores the target in use (and the Wi-Fi listen port when given); returns a note if that failed.</summary>
    private string RememberTarget(int? listenPort)
    {
        var previous = RelayTargetSettings.Load();
        if (IsOscQueryTarget)
            rememberedServiceName = SelectedOscQueryService?.Name ?? rememberedServiceName;
        var manualPort = InputRules.TryPort(RelayPort, out var port) ? port : previous.ManualPort;
        try
        {
            RelayTargetSettings.Save(new RelayTargetPreferences(IsOscQueryTarget,
                IsOscQueryTarget ? previous.ManualHost : RelayHost?.Trim(),
                IsOscQueryTarget ? previous.ManualPort : manualPort,
                rememberedServiceName, listenPort ?? previous.WifiListenPort));
            return "";
        }
        catch (Exception ex) when (InputRules.IsOperationError(ex))
        {
            return $" The relay target was not remembered: {ex.Message}";
        }
    }

    private static string DescribeLocalAddresses()
    {
        try
        {
            var addresses = NetworkInterface.GetAllNetworkInterfaces()
                .Where(nic => nic.OperationalStatus == OperationalStatus.Up &&
                    nic.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(nic => nic.GetIPProperties().UnicastAddresses)
                .Select(unicast => unicast.Address)
                .Where(address => address.AddressFamily == AddressFamily.InterNetwork &&
                    !address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                .Select(address => address.ToString())
                .Distinct()
                .ToArray();
            return addresses.Length == 0
                ? "This PC has no IPv4 network address."
                : $"This PC: {string.Join(", ", addresses)}";
        }
        catch (NetworkInformationException)
        {
            return "";
        }
    }

    private static string DescribeTarget(OscUdpRelay relay) => relay.ServiceName is { } name
        ? relay.Target is { } target ? $"\"{name}\" ({target})" : $"\"{name}\""
        : $"{relay.Target}";

    [RelayCommand]
    private void ClearValues() => Reset();

    public void Reset()
    {
        if (device.Session is { } link)
            while (link.Values.TryRead(out _)) { }
        if (device.WifiRelay is { } receiver)
            while (receiver.Values.TryRead(out _)) { }
        latest.Clear();
        gpio.ClearLiveValues();
        Values = [];
    }

    /// <summary>Drains values received over USB and the Wi-Fi relay; called by the UI timer.</summary>
    public void Poll()
    {
        var link = device.Session;
        var receiver = device.WifiRelay;
        var changed = (link is not null && Drain(link.Values)) | (receiver is not null && Drain(receiver.Values));
        if (changed)
        {
            var selected = SelectedValue?.Address;
            Values = latest.Values.OrderBy(row => row.Address, StringComparer.Ordinal).ToArray();
            if (selected is not null)
                SelectedValue = latest.GetValueOrDefault(selected);
            gpio.ShowLiveValues(latest);
        }
        if (device.Relay is { } active)
            RelayStatus = DescribeCounters(active);
        if (receiver is not null)
            WifiRelayStatus = $"UDP :{receiver.Port} · received {receiver.Received}" +
                (receiver.Invalid == 0 ? "" : $" · unsupported {receiver.Invalid}") +
                (receiver.Looped == 0 ? "" : $" · loop discarded {receiver.Looped}") +
                " " + DescribeCounters(receiver.Relay);
        if (link is not null)
        {
            var invalid = link.InvalidFrames;
            device.FrameWarning = invalid == 0 ? null : $"Discarded malformed USB frames: {invalid}";
        }
    }

    private bool Drain(System.Threading.Channels.ChannelReader<OscBundle> values)
    {
        var changed = false;
        for (var i = 0; i < 256 && values.TryRead(out var bundle); i++)
        {
            if (latest.Count == MaximumAddresses && !latest.ContainsKey(bundle.Address))
                latest.Remove(latest.Keys.First());
            latest[bundle.Address] = new(bundle.Address,
                string.Join(", ", bundle.Params.Select(FormatValue)), DateTime.Now.ToString("HH:mm:ss"));
            changed = true;
        }
        return changed;
    }

    private static string DescribeCounters(OscUdpRelay relay) =>
        (relay.Target is null
            ? $"→ waiting for \"{relay.ServiceName}\" (not found; nothing is sent)"
            : $"→ {DescribeTarget(relay)}") +
        $" · sent {relay.Sent}" +
        (relay.Dropped == 0 ? "" : $" · dropped {relay.Dropped}") +
        (relay.Failed == 0 ? "" : $" · failed {relay.Failed}") +
        (relay.Unsent == 0 ? "" : $" · not sent while waiting {relay.Unsent}");

    private static string FormatValue(OscParam value) => value.ValueCase switch
    {
        OscParam.ValueOneofCase.ValInt => value.ValInt.ToString(CultureInfo.InvariantCulture),
        OscParam.ValueOneofCase.ValFloat => value.ValFloat.ToString("G", CultureInfo.InvariantCulture),
        OscParam.ValueOneofCase.ValStr => value.ValStr,
        OscParam.ValueOneofCase.ValBool => value.ValBool ? "true" : "false",
        _ => "(no value)"
    };
}
