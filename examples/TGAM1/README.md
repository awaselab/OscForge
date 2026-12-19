# TGAM1 UART example

This sketch reads ThinkGear packets from a TGAM1 over UART and publishes
custom OSC nodes alongside the GPIO bindings configured in OscForge Desktop.
It targets a Seeed XIAO ESP32C3 with USB CDC enabled for `Serial`. USB remains
available for configuration and monitoring; the sensor uses a separate UART.

## Wiring and setup

- Connect TGAM1 TX (`T`) to XIAO D7 (GPIO20), and connect their grounds.
  No TGAM1 RX connection is needed; the sketch sends no commands.
- Power the module according to its own board's specifications. Check its
  supply and TX logic voltage first: the ESP32C3 input is **not 5 V tolerant**.
  Use suitable level conversion if required. Never connect mains-powered,
  non-isolated equipment to electrodes attached to a person.
- The sketch uses 57600 baud, 8N1. Set `kTgamBaud` to match your module
  (some boards use 9600); 57600-baud streams may include raw samples, which
  this example skips. No module configuration is changed.
- Build and upload using the `seeed_xiao_esp32c3_tgam1` environment as shown in
  [Development](../../docs/development.md), or open the sketch in Arduino IDE
  with the OscForge library installed. Enable USB CDC on boot.
- Connect OscForge Desktop, configure Network as usual, then read GPIO bindings.
  Add a Button on another pin, for example D1 (GPIO3), and save. Wire the button
  between D1 and GND; use pull-up and inverted input. Both the button and TGAM1
  values can be viewed on Monitor and sent via the configured OSC transport.

**Do not assign D7 (GPIO20) to any GUI binding**, including an encoder's second
pin. The GUI cannot detect pins used by a sketch and will allow such a conflict.
Remove any existing D7 binding before using the example. Bindings persist across
firmware uploads; changing or saving a conflicting binding can disrupt UART.
The custom paths below are reserved by the sketch and cannot be used for GPIO
bindings. If an existing saved binding uses one of those paths, change or remove
it using the generic firmware before uploading this sketch.

## OSC values

Each received value is sent as an OSC int32 when present in a valid packet:

| Address | Meaning |
| --- | --- |
| `/tgam1/poor_signal` | Signal quality indicator, 0–255; 200 means no electrode contact. |
| `/tgam1/attention` | Attention eSense, 0–100; 0 means unavailable. |
| `/tgam1/meditation` | Meditation eSense, 0–100; 0 means unavailable. |

These are not VRChat avatar parameter addresses. Use compatible receiver
addresses or PC relay rules to rename and, if needed, convert/scale the values.
Values are not synthesized when packets stop arriving. This example ignores raw
wave samples, EEG band powers, extended codes, and unknown rows. Signal quality
and eSense updates depend on the module and electrode contact.

Packet framing, checksum, and row format follow the
[ThinkGear Serial Stream Guide](https://developer.neurosky.com/docs/doku.php?id=thinkgear_communications_protocol#thinkgear_packets).
