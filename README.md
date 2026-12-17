# OscForge

OscForge is an ESP32-focused PlatformIO library that hides Wi-Fi, OSC/OSCQuery,
LittleFS, and USB Protobuf handling behind a small sketch-facing API.

## Runtime behavior

- `addNode()` registers the OSC path, type, description, and OSCQuery metadata.
- `send()` emits a standard OSC message over UDP.
- Typed `onReceive()` overloads handle int32, float, string, and boolean messages
  received on `localPort` without lossy conversions.
- In `direct_udp` mode, messages are sent to the configured host and port.
- In `oscquery` mode, OscForge discovers `_oscjson._tcp` services through mDNS,
  reads `?HOST_INFO`, and uses the discovered UDP OSC endpoint.
- The device also advertises its own `_oscjson._tcp` service and serves
  `HOST_INFO` plus its registered node tree over HTTP.
- When a USB host has requested USB or hybrid mode, `send()` mirrors values as
  COBS-framed Protobuf packets. USB remains the config/debug control plane.
- Wi-Fi and transport configuration are persisted in LittleFS.

OSC bundles with multiple arguments are not supported yet.

## Sketch API

```cpp
#include <Arduino.h>
#include <OscForge.h>

OscForge oscForge;

void onOsc(const char* path, float value) {
  // Float input values arrive here.
}

void setup() {
  Serial.begin(115200);
  oscForge.begin(Serial);
  oscForge.addNode("/sensor/distance", OscForge::OscType::Float, "Distance in cm");
  oscForge.addNode("/status/led", OscForge::OscType::Boolean, "LED state");
  oscForge.onReceive(onOsc);
}

void loop() {
  oscForge.update();
  oscForge.send("/sensor/distance", 12.5F);
}
```

`send()` returns `false` when the path/type pair was not registered or when no
enabled output accepted the message.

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

Get current config:

```bash
uv run python tools/serial_client.py --port /dev/tty.usbmodemXXXX config-get --include-sensitive
```

Apply config from JSON:

```bash
uv run python tools/serial_client.py --port /dev/tty.usbmodemXXXX config-set --config-json ./config.json
```

`transport_mode`:
- `direct_udp`: uses `osc_target_host` / `osc_target_port`
- `oscquery`: uses runtime OSCQuery discovery (no persisted OSCQuery endpoint)

Example `config.json`:

```json
{
  "device": {
    "device_name": "OscForge-01",
    "transport_mode": "direct_udp",
    "osc_target_host": "192.168.10.20",
    "osc_target_port": 9000,
    "osc_local_port": 8000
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
