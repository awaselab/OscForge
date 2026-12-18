using System.Text.Json;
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
        using var document = JsonDocument.Parse(json);
        var metadata = document.RootElement.GetProperty("source_board");
        Assert.Equal(4U, metadata.GetProperty("firmware_version").GetUInt32());
        Assert.True(metadata.GetProperty("pins")[0].GetProperty("can_input").GetBoolean());
        Assert.Equal("XIAO ESP32C3", profile.SourceBoard.Name);
        Assert.Equal(new ProfilePin(3, "D1", true, false, true, false, false),
            Assert.Single(profile.SourceBoard.Pins));
        Assert.Equal(device, profile.Device);
        Assert.Equal(io, profile.Io);
    }

    [Fact]
    public void ReadsExistingVersionOneProfiles()
    {
        var profile = DeviceProfileCodec.Deserialize("""
            {
              "format_version": 1,
              "source_board": {
                "name": "XIAO ESP32C3", "firmware_version": 1, "max_bindings": 16,
                "pins": [{
                  "gpio": 3, "label": "D1", "can_input": true, "can_output": true,
                  "has_pull": true, "strapping": false, "can_analog_input": true
                }]
              },
              "device_config": {
                "transportMode": "TRANSPORT_DIRECT_UDP", "oscTargetPort": 9000
              },
              "io_config": {
                "schemaVersion": 1,
                "bindings": [{"pin": 3, "mode": "IO_MODE_DIGITAL_INPUT", "oscPath": "/input/Jump"}]
              }
            }
            """);

        Assert.Equal(16U, profile.SourceBoard.MaxBindings);
        Assert.Equal(new ProfilePin(3, "D1", true, true, true, false, true),
            Assert.Single(profile.SourceBoard.Pins));
        Assert.Equal(TransportMode.TransportDirectUdp, profile.Device.TransportMode);
        Assert.Equal(9000U, profile.Device.OscTargetPort);
        Assert.Equal("/input/Jump", Assert.Single(profile.Io.Bindings).OscPath);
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
