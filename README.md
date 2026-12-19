# OscForge

OscForge turns an ESP32 into an OSC device with Wi-Fi, OSCQuery, and USB
configuration. Use the generic firmware without writing code, or integrate the
library into an Arduino sketch.

## Get started

1. Install [uv](https://docs.astral.sh/uv/) and sync the development tools:

   ```bash
   uv sync --dev
   ```

2. Build and upload the generic firmware to a Seeed XIAO ESP32C3:

   ```bash
   uv run platformio run -t upload
   ```

3. Configure Wi-Fi, the OSC target, and GPIO over USB using
   [OscForge Desktop or the serial client](docs/user-guide.md).
   The device then sends OSC over the network without a PC relay. Optionally,
   OscForge Desktop can relay the values from the PC and rename, scale, or
   convert them first.

For sketch examples, see [Basic.ino](examples/Basic/Basic.ino) and the
[TGAM1 UART example](examples/TGAM1/README.md), which combines custom sensor
nodes with GUI-configured GPIO bindings.

## Documentation

- [User guide](docs/user-guide.md): desktop app, serial client, and configuration.
- [Specification](docs/specification.md): runtime behavior, sketch API, GPIO,
  transport configuration, and VRChat compatibility.
- [Development](docs/development.md): builds, tests, diagnostics, and releases.
- [Agent guide](AGENTS.md): repository layout and development entry points.
