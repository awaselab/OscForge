# OscForge

ボタンやセンサーを、コードを書かずにVRChatにつなぐアプリケーションです。
VRChatとSeeed XIAO ESP32C3があれば、まずはボタン1つで試せます。

→ [日本語ガイド：ボタン1つでVRChatを操作する](docs/vrchat-quickstart-ja.md)

OscForge turns an ESP32 into an OSC device with Wi-Fi, OSCQuery, and USB
configuration. Use the generic firmware without writing code, or integrate the
library into an Arduino sketch.

## Get started

With a Seeed XIAO ESP32C3, use the [OscForge Desktop Firmware page](docs/user-guide.md#install-or-update-firmware)
to write the generic firmware, then configure Wi-Fi, OSC, and GPIO in the
same app. No VS Code, Python, or PlatformIO installation is needed.

To build or upload the firmware from source instead:

```bash
uv sync --dev
uv run platformio run -t upload
```

Configure the board over USB with [OscForge Desktop or the serial client](docs/user-guide.md).
The device then sends OSC over the network without a PC relay. Optionally,
OscForge Desktop can relay the values from the PC and rename, scale, or
convert them first, receiving them over USB or, without a USB connection, over
Wi-Fi. The PC relay can find its target with OSCQuery, including VRChat on the
same Windows PC.

For sketch examples, see [Basic.ino](examples/Basic/Basic.ino) and the
[TGAM1 UART example](examples/TGAM1/README.md), which combines custom sensor
nodes with GUI-configured GPIO bindings.

## Documentation

- [User guide](docs/user-guide.md): desktop app, serial client, and configuration.
- [Specification](docs/specification.md): runtime behavior, sketch API, GPIO,
  transport configuration, and VRChat compatibility.
- [Development](docs/development.md): builds, tests, diagnostics, and releases.
- [Agent guide](AGENTS.md): repository layout and development entry points.

## License

OscForge is licensed under the [MIT License](LICENSE). See
[third-party notices](THIRD-PARTY-NOTICES.md) for bundled dependencies.
