# OscForge

OscForge is an ESP32-focused PlatformIO library for USB-first OSC transport experiments.
This phase intentionally focuses on the USB CDC path, Nanopb-based framing, and the sync/ping/pong handshake.

## Scope of this phase

- USB CDC transport with COBS framing
- Protobuf packet definitions generated with Nanopb
- Automatic mode switching between standalone and USB direct
- LittleFS-backed persistence for future network settings
- uv-managed development tooling for code generation and the host-side serial client

The following are intentionally out of scope for now:

- OSCQuery HTTP server support
- Wi-Fi transport implementation
- Full OSC node tree exposure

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
    "osc_target_port": 9000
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
