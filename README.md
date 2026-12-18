# OscForge

OscForge is an ESP32-focused PlatformIO library that hides Wi-Fi, OSC/OSCQuery,
LittleFS, and USB Protobuf handling behind a small sketch-facing API.

## Runtime behavior

- `addNode()` registers the OSC path, type, description, and OSCQuery metadata.
- `send()` emits a standard OSC message over UDP.
- Typed `onReceive()` overloads handle int32, float, string, and boolean messages
  received on `localPort` without lossy conversions.
- `sendVector3()` sends and the matching `onReceive()` overload handles three
  float arguments in one OSC message (`,fff` type tag).
- In `direct_udp` mode, messages are sent to the configured host and port.
- In `oscquery` mode, OscForge discovers `_oscjson._tcp` services through mDNS,
  reads `?HOST_INFO`, and uses the discovered UDP OSC endpoint.
- The device also advertises its own `_oscjson._tcp` service and serves
  `HOST_INFO` plus its registered node tree over HTTP.
- When a USB host has requested USB or hybrid mode, `send()` mirrors values as
  COBS-framed Protobuf packets. USB remains the config/debug control plane.
- Wi-Fi and transport configuration are persisted in LittleFS.

Multi-argument OSC support currently covers Vector3 messages only; OSC bundles
with time tags are not supported.

## Generic firmware (no code)

`src/main.cpp` is a generic firmware: flash it once, then configure Wi-Fi, the
OSC target, and GPIO bindings over USB without writing any code. GPIO bindings
are stored in LittleFS and turned into OSC nodes automatically:

- `digital_in`: reads a pin, debounces it, and sends an OSC bool (default) or
  int32 (`0`/`1`) on change (and every `interval_ms` when it is non-zero).
  OSCQuery `ACCESS` is read-only.
- `digital_out`: drives a pin from received OSC bools. OSCQuery `ACCESS` is
  write-only.
- `analog_in`: averages four ADC1 readings and sends an OSC float normalized to
  `0.0`–`1.0`. OSCQuery `ACCESS` is read-only. Uses the Arduino default 12-bit
  ADC resolution; the value is not a calibrated voltage.
- `rotary_encoder`: reads quadrature A/B inputs and sends an OSC int32 counter.
  The counter starts at its minimum, defaults to `0`–`100`, and saturates at
  either configured limit. OSCQuery `ACCESS` is read-only.
- `inverted` flips the logical value, e.g. for buttons wired to GND with a pull-up.

The firmware rejects pins that would break USB serial, flash access, or the
input/output capabilities of the chip. `board-info` lists usable pins, their
board labels (e.g. `D1` on XIAO ESP32C3), and strapping pins that can affect
booting. Paths registered by the sketch with `addNode()` cannot be reused by
bindings, and a sketch cannot override a binding path.

## Sketch API

```cpp
#include <Arduino.h>
#include <OscForge.h>

OscForge oscForge;

void onOsc(const char* path, float value) {
  // Float input values arrive here.
}

void onVector3(const char* path, float x, float y, float z) {
  // Vector3 input values arrive here.
}

void setup() {
  Serial.begin(115200);
  oscForge.begin(Serial);
  oscForge.addNode("/sensor/distance", OscForge::OscType::Float, "Distance in cm");
  oscForge.addNode("/sensor/position", OscForge::OscType::Vector3, "Position");
  oscForge.addNode("/status/led", OscForge::OscType::Boolean, "LED state");
  oscForge.onReceive(onOsc);
  oscForge.onReceive(onVector3);
}

void loop() {
  oscForge.update();
  oscForge.send("/sensor/distance", 12.5F);
  oscForge.sendVector3("/sensor/position", 0.1F, 0.2F, 0.3F);
}
```

`send()` and `sendVector3()` return `false` when the path/type pair was not
registered or when no enabled output accepted the message. OSCQuery advertises
Vector3 nodes with `TYPE: "fff"`. In USB/hybrid mode, the three components are
mirrored as `x`, `y`, and `z` float parameters.

### Hardware Vector3 smoke test

The separate `seeed_xiao_esp32c3_vector3_test` environment sends
`/oscforge/vector3` with `0.125, 0.5, -0.75` once per second using the network
configuration already stored on the device. It does not save or change that
configuration. The generic firmware remains the default build target.

```bash
uv run platformio run -e seeed_xiao_esp32c3_vector3_test \
  -t upload --upload-port /dev/cu.usbmodemXXXX
uv run platformio device monitor --port /dev/cu.usbmodemXXXX
```

Inspect the raw OSC message in the Unity-side debugger. This diagnostic path
is not a VRChat avatar parameter, so it tests packet delivery/decoding rather
than avatar movement.

## Development setup

```bash
uv sync --dev
uv run python extra_scripts/generate_proto.py
uv run platformio run
```

## Host-side serial client

Generate protobuf bindings first, then run the helper client:

```bash
uv run python extra_scripts/generate_proto.py
uv run python tools/serial_client.py --port /dev/tty.usbmodemXXXX handshake --ping
```

While waiting for a response, the client reports and skips malformed USB frames
within the configured timeout. It does not automatically resend requests. If a
configuration update times out, check the current configuration before retrying,
because the device might already have applied the update.

Get current config:

```bash
uv run python tools/serial_client.py --port /dev/tty.usbmodemXXXX config-get --include-sensitive
```

Apply config from JSON:

```bash
uv run python tools/serial_client.py --port /dev/tty.usbmodemXXXX config-set --config-json ./config.json
```

List usable pins, then apply GPIO bindings
([tools/examples/io_button_led.json](tools/examples/io_button_led.json)):

```bash
uv run python tools/serial_client.py --port /dev/tty.usbmodemXXXX board-info
uv run python tools/serial_client.py --port /dev/tty.usbmodemXXXX io-set --io-json tools/examples/io_button_led.json
uv run python tools/serial_client.py --port /dev/tty.usbmodemXXXX io-get
```

Watch values live over USB (keeps the device in USB/hybrid mode with pings):

```bash
uv run python tools/serial_client.py --port /dev/tty.usbmodemXXXX monitor
```

### OscForge Desktop (Windows and macOS)

The Avalonia desktop app needs a USB connection only when configuring or monitoring
the board. The ESP32 sends OSC directly to VRChat over the network; you can close
the app and unplug the USB data connection once the ESP32 has another power source.
The desktop app does not send OSC or run in the background.

Download the ZIP for your computer from [GitHub Releases](https://github.com/awaselab/OscForge/releases)
when a desktop release is available. These Native AOT packages do not require
a separate .NET runtime install:

- **Windows x64:** Extract `OscForge-Desktop-win-x64.zip` and run
  `OscForge.Desktop.exe` from the extracted folder.
- **macOS:** Use `OscForge-Desktop-osx-arm64.zip` for Apple Silicon or
  `OscForge-Desktop-osx-x64.zip` for Intel, and extract `OscForge.app`.
  The current builds are ad hoc signed for bundle integrity, not Developer ID
  signed or notarized. Gatekeeper can still block a downloaded app; use the
  source build below until a Developer ID-signed and notarized release is available.

To build from source with the .NET 11 SDK:

```bash
dotnet run --project desktop/OscForge.Desktop
dotnet test desktop/OscForge.Usb.Tests
```

1. Connect the ESP32 by USB, select its serial port (`COM…` on Windows or
   `/dev/cu.usbmodem…` on macOS), and click **Connect**. Close any other serial
   monitor or CLI using that port first. Use **Refresh ports** after plugging in.
2. On **Network**, click **Read from device** to load Wi-Fi and OSC settings, then
   **Save to device** to apply and persist your edits. The Wi-Fi password is
   transferred over USB for editing, masked in the form, and not saved by the app.
3. On **GPIO**, read the bindings first; saving replaces the full list. Add,
   duplicate, or remove entries, then choose a pin and mode from the form.
   The Button, Analog, and Rotary encoder templates add a ready-to-edit binding.
   Pin choices are filtered using the connected board's capabilities, and
   boot-strapping pins are marked. The form only shows settings relevant to
   the selected mode and reports invalid values inline. Schema version is
   selected automatically based on whether analog inputs (v2) or rotary
   encoders (v3) are configured.
4. After reading both Network and GPIO settings, use **Export profile** to
   save an `.oscforge.json` file. It includes OSC/device settings, GPIO
   bindings, and source-board capability metadata; Wi-Fi SSID and password are
   never included. **Import profile (replace)** loads its device and GPIO
   settings into the editor, while **Import GPIO (add)** appends only its
   bindings to the already-read GPIO list. Imports are validated against the
   currently connected board and are not written to the device until you click
   **Save to device**. Incompatible GPIO rows are shown with validation errors.
5. On **Monitor**, click **Start monitor** to see the latest value per OSC address.
   While monitoring, matching GPIO binding rows also show their latest value.
   With a Wi-Fi SSID configured, Hybrid mode leaves direct OSC enabled while
   mirroring values to USB. Stop the monitor before saving network settings.
   Stopping the monitor or disconnecting normally restores Standalone mode;
   on an unexpected disconnect the firmware falls back when keepalives expire.

On Windows, if the ESP32's COM port is present but connecting times out after
using an older build or another serial tool, close the tool, unplug and replug
the board, then refresh ports and reconnect. An asserted RTS line can leave the
ESP32-C3 held in reset; OscForge Desktop leaves RTS deasserted on Windows.

Board, network, and GPIO read requests are retried once if the device does not
reply in time. Configuration writes and monitor mode changes are not retried.
If a save times out, reconnect and read the settings before retrying: the device
may already have applied the write.

To publish a Native AOT executable locally, install the platform's native
toolchain (Visual Studio Build Tools with **Desktop development with C++** on
Windows or the Xcode command line tools on macOS). Run the command on the
target OS:

```bash
dotnet publish desktop/OscForge.Desktop -c Release -r win-x64 --self-contained -p:PublishAot=true
dotnet publish desktop/OscForge.Desktop -c Release -r osx-arm64 --self-contained -p:PublishAot=true
```

Leave off `-p:PublishAot=true` for a non-AOT self-contained build. Keep the
executable and native libraries in the generated `publish` directory together. Run
`OscForge.Desktop.exe` on Windows or `./OscForge.Desktop` from the publish
directory on macOS. Use `osx-x64` for an Intel Mac.

#### Automated desktop packages

Run **OscForge Desktop packages** manually from the Actions tab to test the
packaging workflow. It runs the USB tests and uploads all three Native AOT ZIPs
as workflow artifacts without creating a release. Debug symbols are uploaded
as separate `OscForge-Symbols-*` artifacts and are not included in the release ZIPs.

To prepare a release, tag a commit that contains the workflow and push the tag:

```bash
git tag desktop-v0.1.0
git push origin desktop-v0.1.0
```

Use `desktop-vX.Y.Z` for a desktop release or append a prerelease suffix such
as `-rc.1`. After all three packages pass their build jobs, the workflow attaches
the ZIPs to a draft GitHub Release. Check the packages and bundled dependency
license requirements before publishing the draft. For macOS distribution, sign
with Developer ID and [notarize the app](https://developer.apple.com/documentation/security/notarizing-macos-software-before-distribution)
before publishing its ZIP.

When changing a workflow's action versions, run `gh actions-lock` from the
repository root (install the extension with `gh extension install github/gh-actions-lock`).
Commit the workflow and regenerated [lockfile](.github/workflows/actions.lock)
together. Use `gh actions-lock --verify` to check the pinned commits.

### OSCQuery test receiver

On a computer on the same LAN as the ESP32, use its LAN IPv4 address:

```bash
uv run python tools/oscquery_test_receiver.py --ip 192.168.10.6
```

The tool advertises `OscForge-Test` as an `_oscjson._tcp` service, serves
`HOST_INFO` on TCP port 18080, and prints OSC packets received on UDP port
19000. Set the device transport to `oscquery` and `osc_query_service_name` to
`OscForge-Test` to avoid selecting another service. The address and both ports
must be reachable from the ESP32; allow them through the firewall if necessary.
Use `--name`, `--http-port`, or `--osc-port` to choose different values, and
Ctrl+C to stop the receiver. This is an unauthenticated diagnostic tool for
trusted networks, not a PC relay.

When applying the device configuration with `config-set`, include the existing
Wi-Fi settings in the JSON: this command also updates Wi-Fi and an omitted
password is treated as empty. Use `--no-persist` for a temporary test setting.

Binding fields: `pin` (GPIO number), `mode` (`digital_in` / `digital_out` /
`analog_in` / `rotary_encoder` / `disabled`), `pull` (`none` / `up` / `down`,
inputs only), `inverted`, `debounce_ms` (default 20 for digital, 0 for analog
and encoder), `interval_ms`,
`osc_path` (max 47 UTF-8 bytes), `description` (max 31 UTF-8 bytes), and
`value_type` (`bool` by default; `int32` for `digital_in` or
`rotary_encoder`, whose value is always an int32 counter).
Up to 16 bindings are supported. Sending an empty `bindings` array clears them.

For example, a button connected between GPIO3 and GND can send the integer
values required by VRChat's `/input/Jump`:

```json
{
  "bindings": [
    {
      "pin": 3,
      "mode": "digital_in",
      "pull": "up",
      "inverted": true,
      "osc_path": "/input/Jump",
      "value_type": "int32"
    }
  ]
}
```

Digital inputs send on changes; with `interval_ms` set to zero, the initial state is
not sent until it changes. Existing bindings without `value_type` remain bool.

For an analog knob, add `{"pin": 4, "mode": "analog_in", "osc_path": "/oscforge/knob"}`
to your existing `bindings` array (`io-set` replaces the whole array). Use a
pin marked `can_analog_input` by `board-info`, such as GPIO4 on XIAO ESP32C3.
An analog input sends its first available value, then reports changes of at
least 0.01 or arrival at either endpoint. `interval_ms: 0` samples at the
default 50 ms; use 50–60000 for a custom sampling interval. `inverted: true`
reverses the range. `output_min` and `output_max` optionally remap the normalized
input linearly, for example to `-1.0`–`1.0`; specify both and require min < max.
Without them, the output remains `0.0`–`1.0`. Leave `value_type` unset;
`analog_in` always sends float.

For a non-centering analog control mapped to a VRChat axis, a binding may set
`"output_min": -1.0` and `"output_max": 1.0` (for example
`/input/Horizontal`). The control must be returned to its electrical midpoint
to send zero; a spring-centered joystick or thumbstick is better for axes.

A rotary encoder binding uses `pin` for A and `pin_b` for B. It reports the
initial counter value, then one integer per detent; `inverted: true` reverses
the direction. Configure `min_value` and `max_value` together to set the
saturating count range. `steps_per_detent` defaults to 4 and may be set from 1
to 4 for encoder variants with a different number of quadrature transitions per
click. Set `pull` to `up` or `down` if the encoder outputs need pull resistors.
`debounce_ms` and `interval_ms` must be zero; quadrature transition decoding
rejects invalid two-bit changes and cancels partial steps when direction
reverses.
For a bare mechanical encoder, connect its common pin to GND and its A/B outputs
to the configured GPIOs; internal pull-ups keep both inputs high at rest. Use
3.3 V logic, never 5 V.

For example, add this binding to the existing `bindings` array (an avatar must
have a compatible integer parameter for the path):

```json
{
  "pin": 6,
  "pin_b": 7,
  "mode": "rotary_encoder",
  "pull": "up",
  "osc_path": "/avatar/parameters/Knob",
  "min_value": 0,
  "max_value": 100
}
```

Connect a potentiometer's outer pins to GND and 3V3, and its wiper to the ADC
pin. For a test without a potentiometer, connect the configured ADC input to
GND, then to the board's 3V3 (never 5V). The ADC may saturate below 3.3 V.

`transport_mode`:
- `oscquery`: discovers `_oscjson._tcp` services using mDNS, reads each
  candidate's OSCQuery `HOST_INFO`, then sends OSC directly over UDP. The ESP32
  does not need a PC relay.
  - Omit `osc_query_service_name` or set it to `""` to keep the default behavior:
    use the first compatible discovered service.
  - Set `osc_query_service_name` to an exact mDNS service instance name to
    select only that target. The name is case-sensitive. If it is absent or
    does not advertise compatible UDP `HOST_INFO`, OscForge sends no network
    OSC; it does not select another service or fall back to Direct UDP.
- `direct_udp`: unchanged; sends to the configured `osc_target_host` /
  `osc_target_port`. The OSCQuery name filter is ignored in this mode.

Example `device` settings for OSCQuery discovery without a name filter:

```json
{
  "device": {
    "transport_mode": "oscquery",
    "osc_query_service_name": ""
  }
}
```

To select one discovered OSCQuery target, use its exact mDNS instance name
(for example, `VRChat`):

```json
{
  "device": {
    "transport_mode": "oscquery",
    "osc_query_service_name": "VRChat"
  }
}
```

For a fixed UDP endpoint, keep using Direct UDP; it does not use mDNS:

```json
{
  "device": {
    "transport_mode": "direct_udp",
    "osc_target_host": "192.168.10.20",
    "osc_target_port": 9000
  }
}
```

### VRChat compatibility notes

- **VRChat on Windows PC:** Use `direct_udp` and the PC's LAN IP with UDP port
  `9000` (unless changed in VRChat's launch arguments). VRChat's Windows
  OSCQuery HTTP service is only reachable by applications on that same PC, so
  an ESP32 cannot use OSCQuery discovery to read its `HOST_INFO`. Allow the
  incoming UDP port through the Windows firewall if needed.
- **VRChat on Quest/Android:** OSCQuery discovery can be used over the local
  network. Select the exact service instance name advertised on that network,
  or leave `osc_query_service_name` empty to use the first compatible service.
- **VRChat sending values to the ESP32:** Set the ESP32 `osc_local_port` to
  `9001`, then configure VRChat's startup argument as
  `--osc=9000:<ESP32-LAN-IP>:9001`. Windows OSCQuery's local-only HTTP
  limitation does not prevent this explicit UDP receive path.

Example `config.json`:

```json
{
  "device": {
    "device_name": "OscForge-01",
    "transport_mode": "direct_udp",
    "osc_target_host": "192.168.10.20",
    "osc_target_port": 9000,
    "osc_local_port": 8000,
    "osc_query_service_name": ""
  },
  "wifi": {
    "ssid": "my-wifi",
    "password": "my-password",
    "use_dhcp": true,
    "static_ip": "",
    "subnet_mask": "",
    "gateway": ""
  }
}
```

## Dependency and license note

This repository keeps embedded runtime dependencies minimal:

- [Nanopb](https://github.com/nanopb/nanopb) for embedded Protobuf support
- [PlatformIO](https://platformio.org/) for firmware builds
- Python-side helper tools are only used through the uv development environment

Before distribution, verify the license terms of every bundled or transitive dependency again, especially if new transport or HTTP-related libraries are introduced.
