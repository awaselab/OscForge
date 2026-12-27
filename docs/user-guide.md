# User guide

Using VRChat on Windows? Start with the
[Japanese one-button quickstart](vrchat-quickstart-ja.md).

All commands are run from the repository root.
Install the tools with `uv sync --dev` before using the serial client. See the
[specification](specification.md) for GPIO binding fields and transport modes.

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
([tools/examples/io_button_led.json](../tools/examples/io_button_led.json)):

```bash
uv run python tools/serial_client.py --port /dev/tty.usbmodemXXXX board-info
uv run python tools/serial_client.py --port /dev/tty.usbmodemXXXX io-set --io-json tools/examples/io_button_led.json
uv run python tools/serial_client.py --port /dev/tty.usbmodemXXXX io-get
```

Watch values live over USB (keeps the device in USB/hybrid mode with pings):

```bash
uv run python tools/serial_client.py --port /dev/tty.usbmodemXXXX monitor
```

## OscForge Desktop (Windows and macOS)

The Avalonia desktop app needs a USB connection only when configuring or monitoring
the board. The ESP32 sends OSC directly to VRChat over the network; you can close
the app and unplug the USB data connection once the ESP32 has another power source.
The desktop app does not send OSC or run in the background unless you start
**PC relay** (step 6).

Download the ZIP for your computer from [GitHub Releases](https://github.com/awaselab/OscForge/releases)
when a desktop release is available. These Native AOT packages do not require
a separate .NET runtime install:

- **Windows x64:** Extract `OscForge-Desktop-win-x64.zip` and run
  `OscForge.Desktop.exe` from the extracted folder.
- **macOS (Apple Silicon):** Extract `OscForge.app` from
  `OscForge-Desktop-osx-arm64.zip`. On an Intel Mac, use the
  source build below; the Firmware page also works there.
  The current builds are ad hoc signed for bundle integrity, not Developer ID
  signed or notarized. Gatekeeper can still block a downloaded app; use the
  source build below until a Developer ID-signed and notarized release is available.

To build from source with the .NET 11 SDK:

```bash
dotnet run --project desktop/OscForge.Desktop
dotnet test desktop/OscForge.Usb.Tests
```

### Install or update firmware

The **Firmware** page supports only the **Seeed XIAO ESP32C3** and writes
the generic OscForge firmware bundled with the desktop release. Use USB data
and an internet connection: the app downloads a verified Espressif flashing
tool without installing Python, VS Code, or PlatformIO. A source build needs
the [firmware package target](development.md#desktop-firmware-packaging-and-verification)
before running the app. The bundled firmware matches that desktop release; it
is not downloaded or checked for updates online.

On connection, the app warns if the device reports a different USB protocol
version or does not report one. Older firmware does not report this version,
so its compatibility cannot be determined. Update the desktop from GitHub
Releases if the device reports a newer protocol; for an older or unknown
protocol, the Firmware page can install the bundled generic firmware on a
supported board. A custom sketch must instead be rebuilt with a compatible
OscForge library if you want to keep it. The warning does not block operations,
and matching protocol versions do not guarantee that every feature is supported.
If the board cannot answer the initial board-info request, the app cannot
determine its protocol version; check the port and firmware, or use the
Firmware page without connecting.

1. For an update, read both Network and GPIO settings, then use
   **Profile** → **Export profile** from **GPIO**. Profiles never contain
   Wi-Fi credentials; have them available to re-enter if needed. Normal
   flashing keeps the Wi-Fi and GPIO settings of a compatible OscForge
   installation; it cannot recover settings from a corrupt or differently
   laid-out filesystem.
2. Close other serial tools and select the board's port in the top bar. You
   do not need to click **Connect**. If an OscForge session is open, the app
   closes it before writing. Open **Firmware** and confirm the board and
   overwrite warning. A custom sketch will be replaced. Leave **Erase all
   flash first** off unless you want to delete all flash data, including
   Wi-Fi credentials and GPIO settings.
3. Click **Write firmware**. Preparation (checks and download) can be
   canceled; once it ends, the write cannot be canceled. Keep the USB cable
   connected until the app reports success or failure.
4. After success, press RESET or power-cycle without holding BOOT if the
   board remains in download mode. Click **Refresh ports**, select the port
   (it can change), and click **Connect** to continue to Network and GPIO.

If flashing fails or no normal port appears, unplug USB, hold **BOOT** while
plugging the board back in, then release **BOOT**. Click **Refresh ports** and
select the download-mode port, tick **Board is already in BOOT download mode**,
confirm, and retry. A failed write does not require a full erase. If no port
appears, check the cable and try another USB port.

### Configure and use the board

1. Connect the ESP32 by USB, select its serial port (`COM…` on Windows or
   `/dev/cu.usbmodem…` on macOS), and click **Connect**. Close any other serial
   monitor or CLI using that port first. Use **Refresh ports** after plugging in.
   The bar at the top shows the board, firmware, port, and current mode
   (Standalone, Monitoring, or PC relay); use the sidebar to switch between the
   **Network**, **GPIO**, **Monitor**, and **Relay rules** pages.
   **About OscForge** (at the bottom of the sidebar, or in the application
   menu on macOS) shows the app version.
2. On **Network**, click **Read from device** to load Wi-Fi and OSC settings, then
   **Save to device** to apply and persist your edits. The Wi-Fi password is
   transferred over USB for editing, masked in the form, and not saved by the app.
   The static IP, subnet mask, and gateway fields are editable only when
   **Use DHCP** is off.
3. On **GPIO**, read the bindings first; saving replaces the full list. Add,
   duplicate, or remove entries, then choose a pin and mode from the form.
   The Button, Analog, and Rotary encoder templates add a ready-to-edit binding.
   Pin choices are filtered using the connected board's capabilities, and
   boot-strapping pins are marked. The form only shows settings relevant to
   the selected mode and reports invalid values inline. Schema version is
   selected automatically based on whether analog inputs (v2) or rotary
   encoders (v3) are configured.
4. After reading both Network and GPIO settings, use **Profile** → **Export profile** to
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
6. To send OSC from the PC instead of the ESP32, choose the relay target on
   **Monitor** and click **Start USB relay**. **Manual host and port** (default
   `127.0.0.1` port `9000`, VRChat on the same PC) sends to a fixed address.
   **OSCQuery discovery** searches this PC and the local network (about 3
   seconds; **Search** repeats it) and lists each service's name, UDP target,
   and whether it is on this PC. This works with VRChat on the same Windows PC,
   which the ESP32 cannot discover itself. Select a service yourself; do not
   select an OscForge device, which also appears. The last service name you
   relayed to is preselected after a search when exactly one service has that
   name. The target type, manual host and port, service name (never its
   address), and Wi-Fi listen port are stored in `relay-target.json` next to
   the relay rules file described in step 7 when a relay starts. Starting the relay checks the service again and does not start if it
   is gone. While relaying, if the service stops being found the counter shows
   **waiting** and the PC sends nothing until the same name returns; it never
   switches to another service. VRChat advertises a new `VRChat-Client-…`
   name each time it starts, so after restarting VRChat, stop the relay,
   search, and select the new name.
   The ESP32 stops its own OSC output and the app sends each
   USB value unchanged; the monitor keeps updating and the counter shows sent
   and failed messages. **Stop USB relay** or **Disconnect** stops the PC first and
   then returns the ESP32 to direct OSC. If USB is unplugged or the app quits or
   hangs, the PC stops sending and the ESP32 resumes direct OSC about 3 seconds
   later (it needs power and its Wi-Fi network for that). Reconnecting does not
   restart the relay automatically. Values from that gap are not resent, so a
   button held during a disconnect can stay pressed in VRChat until it changes
   again. Older firmware without PC relay support only starts the monitor and
   keeps its own OSC output; flash the current firmware to use PC relay.
   **Wi-Fi relay** does the same without USB, which helps when the device
   should not share a USB ground with the PC. Wi-Fi only removes the USB
   connection to the PC; it does not make the device or anything connected
   to mains power safe, so isolate those separately. On **Network**, set the
   ESP32 to Direct UDP with the PC address shown on the Wi-Fi relay card as
   the target host and the listen port (default `9100`) as the target port,
   then disconnect USB if you like. Choose the relay target and click **Start
   Wi-Fi relay**; allow the port through the firewall if asked. **Monitor**
   and **Relay rules** work without a USB connection, and the counter shows
   received, unsupported, and sent messages. Unlike the USB relay, there is
   no fallback: while the app is stopped, the ESP32 keeps sending to the PC
   and those values are lost. VRChat-to-ESP32 messages still go directly to
   the ESP32's local port.
7. On **Relay rules**, change values before the PC relays them. Select a row
   on **Monitor** first to prefill **Add rule** with its address. Each rule
   matches one exact address; addresses without a rule are sent unchanged.
   - **Send as** renames the address (leave empty to keep it).
   - **Drop** stops sending that address.
   - **Scale** maps input min/max linearly to output min/max and clamps to the
     output range. Swap the output limits to reverse the direction.
   - **Output type** keeps the incoming type or converts to Boolean (on at
     0.5 or more after scaling), Integer (rounded), or Float. With **Keep**,
     an integer input stays an integer, so choose Float for fractional output.
   - **Invert boolean output** negates Boolean results.

   The rules apply to every numeric or Boolean argument, including each
   Vector3 component; strings are only renamed or dropped. **Save rules**
   validates and stores them on this PC (`%LOCALAPPDATA%\OscForge\relay-rules.json`
   on Windows, `~/Library/Application Support/OscForge/relay-rules.json` on macOS)
   and applies them to a running relay immediately. Unsaved edits are not
   applied; **Revert** discards them. The Monitor page and GPIO rows always show
   the values received from the ESP32, before rules.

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
