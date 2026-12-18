using Oscforge.Usb;
using Xunit;

namespace Oscforge.Usb.Tests;

public sealed class DeviceProfileCodecTests
{
    [Fact]
    public void RoundTripsDeviceAndIoSettingsWithoutWifiSecrets()
    {
        var board = new BoardInfoResponse
        {
            Board = "XIAO ESP32C3",
            FirmwareVer = 4,
            MaxBindings = 16,
            Pins = { new PinInfo { Gpio = 3, Label = "D1", CanInput = true, HasPull = true } }
        };
        var device = new DeviceConfig
        {
            DeviceName = "OscForge",
            TransportMode = TransportMode.TransportDirectUdp,
            OscTargetHost = "192.168.1.10",
            OscTargetPort = 9000,
            OscLocalPort = 9001
        };
        var io = new IoConfig
        {
            SchemaVersion = 1,
            Bindings = { new IoBinding
            {
                Pin = 3,
                Mode = IoMode.DigitalInput,
                Pull = IoPull.Up,
                OscPath = "/input/Jump"
            } }
        };

        var json = DeviceProfileCodec.Serialize(board, device, io);
        var profile = DeviceProfileCodec.Deserialize(json);

        Assert.DoesNotContain("wifi", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("password", json, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("XIAO ESP32C3", profile.SourceBoard.Name);
        Assert.Equal(4U, profile.SourceBoard.FirmwareVersion);
        Assert.Equal(device, profile.Device);
        Assert.Equal(io, profile.Io);
    }

    [Fact]
    public void RejectsUnsupportedFormatVersionsAndMissingFields()
    {
        Assert.Contains("version", Assert.Throws<InvalidDataException>(() =>
            DeviceProfileCodec.Deserialize("""{"format_version":2}""")).Message);
        Assert.Contains("required field", Assert.Throws<InvalidDataException>(() =>
            DeviceProfileCodec.Deserialize("""{"format_version":1}""")).Message);
    }
}
