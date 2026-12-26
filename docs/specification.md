# OscForge specification

This describes the current observable behavior. For configuration and desktop
workflows, see the [user guide](user-guide.md); for build and test procedures,
see [development](development.md).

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

### USB operating modes

| Mode | Direct OSC from the ESP32 | Values over USB |
| --- | --- | --- |
| Standalone (default, no host) | Yes | No |
| Hybrid (`request_usb_mode`, Wi-Fi SSID set) | Yes | Yes |
| USB direct (`request_usb_mode`, no Wi-Fi SSID) | No | Yes |
| PC relay (`request_pc_relay`) | No | Yes |

- `SyncRequest.request_pc_relay` selects PC relay; the `SyncResponse` confirms
  `MODE_PC_RELAY`. Firmware that predates this field ignores it and answers
  with USB direct or Hybrid, so a host must not send OSC unless the response is
  `MODE_PC_RELAY`.
- Every non-Standalone mode needs a USB `Ping` at least every 3 seconds. After
  3 seconds without one (USB unplugged, host app closed or hung), the firmware
  returns to Standalone and resumes direct OSC with its stored settings.
- `Pong.mode` reports the device's current mode so a host can detect that the
  device has already fallen back.
- The desktop relay never overlaps with direct OSC: it stops forwarding before
  it sends any mode change, forwards only values received while the latest
  acknowledged keepalive is less than 2 seconds old, and stops the USB session
  if a `Pong` reports a mode other than PC relay. Values emitted before the
  device confirmed PC relay, or while disconnected, are not replayed, and no
  release or zero values are synthesized after a disconnect.
- Without a matching rule, the relay sends each USB value as one OSC message
  with the same address, argument types (`i`, `f`, `s`, `T`/`F`), values, and
  argument order. Vector3 values become `,fff`. Incoming OSC (for example
  digital outputs) is still received by the ESP32 on `localPort`.

### Wi-Fi relay

The desktop app can also relay OSC that reaches the PC over the network, with
no USB connection (for example when the device must stay electrically
isolated from the PC). The ESP32 uses `direct_udp` with `osc_target_host` set
to the PC's LAN address and `osc_target_port` set to the desktop listen port
(default `9100`).

- The desktop listens on the selected UDP port on every IPv4 interface. Each
  datagram must be one OSC message with `i`, `f`, `s`, `T`, or `F` arguments;
  bundles, other argument types, messages without arguments, and malformed
  packets are counted as unsupported and not sent.
- Each message goes through the saved relay rules and is sent to the relay
  target (shared with the USB relay), like a USB value. Received values also
  appear on the Monitor page.
- The relay does not start when the target is this PC's listen port. If an
  OSCQuery target later resolves to the listener, packets the relay sent to
  itself are discarded and counted, so values never loop.
- There is no keepalive or fallback: if the app stops, values sent to the PC
  are lost until it relays again. The ESP32 keeps its own settings and mode;
  the USB and Wi-Fi relays can run at the same time.
- Incoming OSC (for example digital outputs) is still sent directly to the
  ESP32's `localPort`.

### PC relay target

The desktop relays (USB and Wi-Fi) send to either a manually entered host and
port (default `127.0.0.1:9000`) or an OSCQuery service selected from a search.
The target type, manual host and port, last OSCQuery service name, and Wi-Fi
listen port are remembered after a relay starts:

- A search browses `_oscjson._tcp` over mDNS (IPv4) for about 3 seconds, then
  reads each instance's `HOST_INFO` over HTTP with the firmware's rules: a
  missing or empty `OSC_TRANSPORT` or `UDP` (any case) is accepted; an
  `OSC_PORT` that is not an integer from 1 to 65535 uses the mDNS port; a
  missing or empty `OSC_IP` uses the address that answered; an invalid
  `OSC_IP` or a non-IPv4 target rejects the service. A service on the
  same PC is asked over `127.0.0.1` first, because VRChat on Windows answers
  only local applications. Services without usable `HOST_INFO` are listed by
  name as unresolved. OscForge devices, including the one being relayed, also
  advertise this service; do not select them as a relay target.
- Nothing is selected automatically. The PC stores only the last service name
  used for a relay; after a search, it is preselected only if exactly one
  service has that exact (case-sensitive) name. Addresses are never stored.
- Starting a relay searches again and starts only if exactly one service still
  has the selected name; otherwise the USB relay leaves the ESP32 mode
  unchanged.
- While relaying, the name is searched for every 30 seconds. A changed UDP
  endpoint for the same name is used from then on. If the name is missing or
  not unique in two consecutive searches, the PC stops sending, keeps the ESP32
  in PC relay, and searches every 5 seconds until the same name returns. Values
  received meanwhile are counted as not sent and are never resent. The relay
  never switches to another service or to the manual target, and does not
  return the ESP32 to Standalone, which would fall back to the ESP32's own
  target. Until a search notices a change, values still go to the last
  endpoint.

### PC relay rules

Relay rules are stored only on the PC as JSON (`format_version` 1) and are
applied by the desktop app before sending. Each rule matches one exact
address; addresses must start with `/` and cannot contain whitespace, control
characters, or `# * , ? [ ] { }`. At most one rule may match an address.

| Field | Effect |
| --- | --- |
| `address` | Incoming OSC address to match. |
| `output_address` | Replacement address; empty keeps `address`. |
| `drop` | Do not send the message. |
| `scale`, `in_min`, `in_max`, `out_min`, `out_max` | Linear map, clamped to the output range. `in_min` and `in_max` must differ and all limits must be finite. |
| `output_type` | `Keep`, `Bool`, `Int`, or `Float`. |
| `invert` | Negate Boolean output. |

Each int, float, or Boolean argument is converted to a number (`true` = 1,
`false` = 0), scaled if enabled, then converted to the output type. `Keep`
uses the incoming argument type; `Bool` is true at 0.5 or more, and `Int`
rounds half away from zero and saturates to the int32 range. String arguments
pass through unchanged.
- Wi-Fi and transport configuration are persisted in LittleFS.

Multi-argument OSC support currently covers Vector3 messages only; OSC bundles
with time tags are not supported.

## Generic firmware (no code)

### Desktop installation and updates

Desktop releases bundle the generic `seeed_xiao_esp32c3` firmware. The Firmware
page requires explicit confirmation of the board and firmware replacement;
it can run without an active OscForge session. It checks all four bundled
images against their SHA-256 manifest and downloads a pinned, SHA-256-verified
standalone esptool for the host OS. After preparation, it closes any active USB
session and writes the bootloader (`0x0000`), partition table (`0x8000`),
OTA boot metadata (`0xE000`), and application (`0x10000`).

Default writes do not erase NVS or the LittleFS partition
(`0x290000`–`0x3EFFFF`); saved Wi-Fi and GPIO settings survive updates from
compatible layouts when the filesystem is intact. Other layouts or corrupt
filesystems are not supported for settings retention. The explicit full-erase
option wipes all flash data before writing. Preparation is cancelable;
active flashing is not. The app leaves the connection closed and prompts for
manual reconnection after success, or BOOT-mode recovery after failure.

### Runtime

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

## GPIO bindings and transport configuration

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
  - Discovery runs in a background task and never blocks `update()`, so USB
    keepalive, serial handling, and GPIO sampling continue during mDNS and HTTP
    waits. It is retried every 30 seconds; the previous target is kept until a
    new result arrives (an empty result clears it). Wi-Fi disconnect, stopping
    the network, or changing the mode or name filter cancels the in-flight
    search and discards its result.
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
(for example, the diagnostic receiver's default `OscForge-Test`):

```json
{
  "device": {
    "transport_mode": "oscquery",
    "osc_query_service_name": "OscForge-Test"
  }
}
```

VRChat advertises itself as `VRChat-Client-` followed by a suffix that changes
each time VRChat starts, so a fixed name stops matching after VRChat restarts.
For VRChat, leave the name empty.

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

## VRChat compatibility notes

- **VRChat on Windows PC:** Use `direct_udp` and the PC's LAN IP with UDP port
  `9000` (unless changed in VRChat's launch arguments). VRChat's Windows
  OSCQuery HTTP service is only reachable by applications on that same PC, so
  an ESP32 cannot use OSCQuery discovery to read its `HOST_INFO`. Allow the
  incoming UDP port through the Windows firewall if needed. Alternatively, run
  the OscForge Desktop PC relay on the VRChat PC: its OSCQuery target search
  reads `HOST_INFO` locally (see [PC relay target](#pc-relay-target)).
- **VRChat on Quest/Android:** OSCQuery discovery can be used over the local
  network. Leave `osc_query_service_name` empty to use the first compatible
  service: VRChat's `VRChat-Client-…` instance name changes each time it
  starts, so an exact name only works until VRChat restarts.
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
