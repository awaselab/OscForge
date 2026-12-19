using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oscforge.Desktop.Services;
using OperationMode = Oscforge.SyncResponse.Types.OperationMode;

namespace Oscforge.Desktop.ViewModels;

public sealed partial class NetworkViewModel : ObservableObject
{
    private readonly DeviceContext device;

    public NetworkViewModel(DeviceContext device)
    {
        this.device = device;
        TransportIndex = -1;
        device.Released += (_, _) => Clear();
    }

    [ObservableProperty] public partial string? DeviceName { get; set; }
    [ObservableProperty] public partial int TransportIndex { get; set; }
    [ObservableProperty] public partial string? ServiceName { get; set; }
    [ObservableProperty] public partial string? TargetHost { get; set; }
    [ObservableProperty] public partial string? TargetPort { get; set; }
    [ObservableProperty] public partial string? LocalPort { get; set; }
    [ObservableProperty] public partial string? Ssid { get; set; }
    [ObservableProperty] public partial string? Password { get; set; }
    [ObservableProperty] public partial bool UseDhcp { get; set; }
    [ObservableProperty] public partial string? StaticIp { get; set; }
    [ObservableProperty] public partial string? SubnetMask { get; set; }
    [ObservableProperty] public partial string? Gateway { get; set; }
    [ObservableProperty] public partial bool CanSave { get; private set; }

    /// <summary>True once device settings were read, saved, or imported into the editor.</summary>
    [ObservableProperty] public partial bool IsDeviceConfigLoaded { get; set; }

    [RelayCommand]
    private Task Read() => device.RunAsync(async () =>
    {
        var response = await device.Connected().GetConfigAsync();
        InputRules.EnsureOk(response.Ok, response.Message);
        var config = response.Device ?? throw new InvalidDataException("Device configuration is missing.");
        var wifi = response.Wifi ?? throw new InvalidDataException("Wi-Fi configuration is missing.");
        DeviceName = config.DeviceName;
        TransportIndex = (int)config.TransportMode;
        ServiceName = config.OscQueryServiceName;
        TargetHost = config.OscTargetHost;
        TargetPort = config.OscTargetPort.ToString(CultureInfo.InvariantCulture);
        LocalPort = config.OscLocalPort.ToString(CultureInfo.InvariantCulture);
        Ssid = wifi.Ssid;
        Password = wifi.Password;
        UseDhcp = wifi.UseDhcp;
        StaticIp = wifi.StaticIp;
        SubnetMask = wifi.SubnetMask;
        Gateway = wifi.Gateway;
        CanSave = true;
        IsDeviceConfigLoaded = true;
        device.Status = "Network settings read.";
    });

    [RelayCommand]
    private Task Save() => device.RunAsync(async () =>
    {
        var link = device.Connected();
        if (device.Mode != OperationMode.ModeStandalone)
            throw new InvalidDataException("Stop the monitor or PC relay before saving network settings.");
        var config = ReadDeviceEditor();
        var wifi = new WifiConfig
        {
            Ssid = InputRules.Field(Ssid, "Wi-Fi SSID", 31),
            Password = InputRules.Field(Password, "Wi-Fi password", 63),
            UseDhcp = UseDhcp,
            StaticIp = InputRules.Field(StaticIp, "Static IP", 31),
            SubnetMask = InputRules.Field(SubnetMask, "Subnet mask", 31),
            Gateway = InputRules.Field(Gateway, "Gateway", 31)
        };
        if (wifi.Ssid.Length != 0 && !wifi.UseDhcp &&
            (!InputRules.IsIpv4(wifi.StaticIp) || !InputRules.IsIpv4(wifi.SubnetMask) || !InputRules.IsIpv4(wifi.Gateway)))
            throw new InvalidDataException("Static IP, subnet mask, and gateway must be IPv4 addresses.");
        var response = await link.SaveConfigAsync(config, wifi);
        InputRules.EnsureSaved(response.Ok, response.Message);
        IsDeviceConfigLoaded = true;
        device.Status = "Network settings saved.";
    });

    public DeviceConfig ReadDeviceEditor()
    {
        if (TransportIndex is not (0 or 1))
            throw new InvalidDataException("Select a supported OSC transport.");
        return new DeviceConfig
        {
            DeviceName = InputRules.Field(DeviceName, "Device name", 31),
            TransportMode = (TransportMode)TransportIndex,
            OscQueryServiceName = InputRules.Field(ServiceName, "OSCQuery service name", 63),
            OscTargetHost = InputRules.Field(TargetHost, "VRChat host", 63),
            OscTargetPort = InputRules.PortNumber(TargetPort, "Target port"),
            OscLocalPort = InputRules.PortNumber(LocalPort, "Local OSC port")
        };
    }

    public void ApplyDeviceConfig(DeviceConfig config)
    {
        DeviceName = config.DeviceName;
        TransportIndex = Enum.IsDefined(config.TransportMode) ? (int)config.TransportMode : -1;
        ServiceName = config.OscQueryServiceName;
        TargetHost = config.OscTargetHost;
        TargetPort = config.OscTargetPort.ToString(CultureInfo.InvariantCulture);
        LocalPort = config.OscLocalPort.ToString(CultureInfo.InvariantCulture);
        IsDeviceConfigLoaded = true;
    }

    private void Clear()
    {
        Password = DeviceName = ServiceName = TargetHost = TargetPort = LocalPort = null;
        Ssid = StaticIp = SubnetMask = Gateway = null;
        UseDhcp = false;
        TransportIndex = -1;
        CanSave = false;
        IsDeviceConfigLoaded = false;
    }
}
