# Development

All commands are run from the repository root.

The .NET SDK is pinned in [global.json](../global.json), which is also used by
the desktop packaging workflow. Install that exact SDK for desktop development.
SDK updates can change implicit Native AOT package versions; when updating the
pin, regenerate and commit the desktop NuGet lock files together with it.

## Development setup

```bash
uv sync --dev
uv run python extra_scripts/generate_proto.py
uv run platformio run
```

The USB protocol compatibility version is reported in `BoardInfoResponse`.
Keep `kUsbProtocolVersion` in `src/OscForgeImpl.h` and `ProtocolCompatibility.Version`
in `desktop/OscForge.Usb/ProtocolCompatibility.cs` in sync. Increment both for
an incompatible USB protocol change; preserve Protobuf field numbers and use
additive compatible changes where possible. A missing version means unknown,
not necessarily incompatible. The version is independent of firmware and GPIO
configuration schema versions; it does not advertise individual features.

## Tests

Host-side C++ tests are standalone programs. Run them with a C++11 compiler:

```bash
mkdir -p .pio/host-tests
(
  for source in tests/*_test.cpp; do
    name=$(basename "$source" .cpp)
    c++ -std=c++11 -I src "$source" -o ".pio/host-tests/$name" &&
      ".pio/host-tests/$name" || exit 1
  done
)
```

The C Protobuf compatibility test uses the Nanopb dependency installed by the
firmware build:

```bash
mkdir -p .pio/host-tests
cc -I src -I .pio/libdeps/seeed_xiao_esp32c3/Nanopb \
  tests/io_config_proto_test.c src/proto/osc_forge.pb.c \
  .pio/libdeps/seeed_xiao_esp32c3/Nanopb/pb_common.c \
  .pio/libdeps/seeed_xiao_esp32c3/Nanopb/pb_decode.c \
  .pio/libdeps/seeed_xiao_esp32c3/Nanopb/pb_encode.c \
  -o .pio/host-tests/io_config_proto_test && \
  .pio/host-tests/io_config_proto_test
```

Run the Python and desktop USB tests:

```bash
uv run python -m unittest discover -s tests -p 'test_*.py'
dotnet test desktop/OscForge.Usb.Tests
```

## Hardware Vector3 smoke test

The separate `seeed_xiao_esp32c3_vector3_test` environment sends
`/oscforge/vector3` with `0.125, 0.5, -0.75` once per second using the network
configuration already stored on the device. It does not save or change that
configuration. It prints a status line only while no USB host is synced, and ends
each line with NUL so the desktop app or serial client can still connect. The generic firmware remains the default build target.

```bash
uv run platformio run -e seeed_xiao_esp32c3_vector3_test \
  -t upload --upload-port /dev/cu.usbmodemXXXX
uv run platformio device monitor --port /dev/cu.usbmodemXXXX
```

Inspect the raw OSC message in the Unity-side debugger. This diagnostic path
is not a VRChat avatar parameter, so it tests packet delivery/decoding rather
than avatar movement.

## TGAM1 example

Build or upload the [TGAM1 sketch](../examples/TGAM1/README.md) with:

```bash
uv run platformio run -e seeed_xiao_esp32c3_tgam1
uv run platformio run -e seeed_xiao_esp32c3_tgam1 -t upload --upload-port /dev/cu.usbmodemXXXX
```

The generic firmware remains the default environment. The host-side C++ test
loop above also exercises the example's ThinkGear packet parser.

## PC relay hardware check

Flash the Vector3 smoke-test firmware above for a steady value stream (or the
generic firmware with a digital input or analog binding on a diagnostic path
such as `/oscforge/relay_test`, not a movement parameter), and configure the
ESP32 for Direct UDP to the receiver below. Run the
receiver on the PC (`--ip` is the PC's LAN address) and set the desktop relay
target to that address and the receiver's UDP port (`19000` by default):

```bash
uv run platformio run -t upload --upload-port /dev/cu.usbmodemXXXX
uv run python tools/oscquery_test_receiver.py --ip 192.168.10.6
dotnet run --project desktop/OscForge.Desktop
```

The receiver prints each packet's source address. Check that packets come only
from the ESP32's IP in Standalone/Hybrid and only from the PC's address in
PC relay, with no packet from both, while you start and stop the relay,
unplug USB, force-quit the app, and reconnect (direct OSC returns after about
3 seconds, and reconnecting does not restart the relay). Then repeat with
VRChat as the target.

To check the Wi-Fi relay, set the ESP32 to Direct UDP with the PC's LAN
address and the desktop listen port (`9100` by default), run the receiver
above, set the relay target to the receiver, and click **Start Wi-Fi relay**
with USB disconnected. The receiver should print packets only from the PC's
address, with relay rules applied, and nothing while the Wi-Fi relay is
stopped. Setting the relay target to the PC's own listen port must be refused.
Check that the OS firewall prompt or rule allows the listen port on both
published platforms.

To check the OSCQuery relay target, run two receivers with different names and
ports, select one on **Monitor** with **OSCQuery discovery**, and start the
relay:

```bash
uv run python tools/oscquery_test_receiver.py --ip 192.168.10.6 --name OscForge-Test
uv run python tools/oscquery_test_receiver.py --ip 192.168.10.6 --name OscForge-Other --http-port 18081 --osc-port 19001
```

Only the selected receiver should print OSC packets; the other only logs
`HOST_INFO` requests. Stop the selected receiver: within about 40 seconds the
relay status shows it is waiting and the not-sent count rises, and the other
receiver still gets no OSC. Restart it with the same name: sending resumes
within about 5 seconds, and values from the gap are not resent. The receiver
listens only on the LAN address, so it does not exercise the loopback-only
`HOST_INFO` of VRChat on Windows. On the Windows VRChat PC, also check that
VRChat (OSC enabled) is listed as on this PC with its UDP port, and that values
arrive. After restarting VRChat, check that the relay waits (VRChat's
`VRChat-Client-…` name changes on each start) and that stopping, searching, and
selecting the new name restores sending. Check both
published platforms (`win-x64`, `osx-arm64`), because discovery uses the
system's UDP port 5353.

## OSCQuery test receiver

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

## Desktop app structure

`desktop/OscForge.Desktop` uses MVVM with CommunityToolkit.Mvvm source
generators and compiled bindings, so it stays Native AOT compatible:

- `Services/DeviceContext.cs` owns the USB session, board capabilities,
  operation mode, busy flag, status line, the active USB relay sender, and
  the Wi-Fi relay receiver (`OscUdpReceiver`, independent of USB), each with
  its OSCQuery target tracker. Pages run device operations through
  `DeviceContext.RunAsync`. Network and GPIO need a USB session; Monitor and
  Relay rules stay usable without one for the Wi-Fi relay.
- `ViewModels/` has one view model per page (`Network`, `Gpio`, `Monitor`,
  `RelayRules`, `Firmware`) plus `MainWindowViewModel` for the port selector, navigation,
  and the 100 ms monitor poll.
- `Views/` has the window shell (sidebar, connection bar, status bar) and one
  `UserControl` per page. Keep views free of device logic; code-behind is
  limited to view-only concerns such as focus.
- `Styles/Theme.axaml` defines the light and dark brushes, card, typography,
  and navigation styles. The app follows the OS theme.

## Automated desktop packages

Run **OscForge Desktop packages** manually from the Actions tab to test the
packaging workflow. It builds and checks the XIAO ESP32C3 firmware, runs the USB
tests, and uploads the firmware, corresponding Arduino source, Windows x64,
and Apple Silicon Native AOT ZIPs as workflow artifacts without creating a
release. Debug symbols are uploaded
as separate `OscForge-Symbols-*` artifacts and are not included in the release ZIPs.
The firmware job caches uv downloads, PlatformIO platforms/toolchains, and project
libraries, keyed by the Python and PlatformIO manifests. It does not cache compiled
firmware, so source changes are always built normally.

To prepare a release, tag a commit that contains the workflow and push the tag:

```bash
git tag desktop-v0.1.0
git push origin desktop-v0.1.0
```

Use `desktop-vX.Y.Z` for a desktop release or append a prerelease suffix such
as `-rc.1`. After the firmware and both desktop packages pass their build jobs,
the workflow attaches the ZIPs to a draft GitHub Release. Keep the
`OscForge-Firmware-Arduino-Source.zip` asset and the release's **Source code**
downloads available alongside any ZIP containing the firmware, including
the desktop packages. For macOS distribution, sign
with Developer ID and [notarize the app](https://developer.apple.com/documentation/security/notarizing-macos-software-before-distribution)
before publishing its ZIP.

The desktop projects commit NuGet `packages.lock.json` files, and the workflow
restores in locked mode with the NuGet cache keyed on them. After changing a
package reference or the published RIDs in
[Directory.Build.props](../desktop/Directory.Build.props), regenerate them:

```bash
dotnet restore desktop/OscForge.Usb.Tests/OscForge.Usb.Tests.csproj --force-evaluate
dotnet restore desktop/OscForge.Desktop/OscForge.Desktop.csproj --force-evaluate
```

`PublishAot` is set in the desktop project rather than on the command line, so
the AOT compiler packages are part of the same lock file.

When changing a workflow's action versions, run `gh actions-lock` from the
repository root (install the extension with `gh extension install github/gh-actions-lock`).
Commit the workflow and regenerated [lockfile](../.github/workflows/actions.lock)
together. Use `gh actions-lock --verify` to check the pinned commits.

## Desktop firmware packaging and verification

```bash
uv run --locked platformio run -e seeed_xiao_esp32c3 -t firmware-package
dotnet test desktop/OscForge.Usb.Tests/OscForge.Usb.Tests.csproj -p:JsonSerializerIsReflectionEnabledByDefault=false
dotnet run --project desktop/OscForge.Desktop
```

The generic board environment pins the PlatformIO platform, Arduino
framework, and Nanopb versions. The packaging target validates the upload
offsets and layout and downloads corresponding upstream license texts. It
outputs `firmware-package/`, `firmware-package.zip`, and
`firmware-arduino-source.zip` under `.pio/build/seeed_xiao_esp32c3/`.
The desktop build picks up the firmware images and checksums automatically.
CI attaches the firmware ZIP as `OscForge-Firmware-seeed_xiao_esp32c3.zip`
and bundles the same images, checksums, and notices in each desktop package.
There is no separate firmware download or local image selection in the app.

The package keeps the bootloader, partition table, `boot_app0.bin`, and
application as separate images instead of one merged binary. A merged image
written at `0x0` pads the gap between images, so it would overwrite NVS
(`0x9000`–`0xDFFF`). Separate 4 KiB-aligned writes leave NVS and LittleFS
untouched during a normal update.

[Espressif's standalone esptool](https://github.com/espressif/esptool/releases/tag/v5.2.0)
supports both desktop targets, handles ESP serial resets and write verification,
and does not require Python at runtime. The app downloads and checks the pinned
archive for Windows x64 or macOS (arm64, or amd64 for Intel source builds), extracts only the executable into a temporary directory,
and runs it without a shell. The GPL-2.0-or-later tool is obtained directly from
upstream, not redistributed in our packages. Bundling it would permit offline
flashing but would add redistribution obligations and platform packaging work.
Implementing the protocol in .NET would avoid a subprocess but put reset timing,
ROM compatibility, erase boundaries, and verification on this project.
[espflash](https://github.com/esp-rs/espflash) is a permissively licensed native
alternative; its raw `write-bin` interface takes one image range per invocation,
whereas esptool writes all four ranges with one connection. App-local firmware
avoids matching independently versioned releases or trusting arbitrary offsets.

### Hardware acceptance check

Use a spare **Seeed XIAO ESP32C3** and a USB data cable. Repeat on Windows x64
and Apple Silicon macOS using the packaged apps:

1. With the board disconnected in the app, select its serial port and flash
   without full erase. Check that the progress and verification are visible.
   Refresh ports, reconnect, and confirm the board and firmware shown in the
   connection bar. Repeat with a blank board or a disposable custom sketch
   to check initial installation.
2. Save Wi-Fi (including a password) and at least one GPIO binding, export a
   Profile, and enter USB Monitoring or PC relay. While still connected, open
   **Firmware** and write with **Erase all flash first** off. Confirm the
   app closes the USB connection. Reconnect after flashing, read Network and
   GPIO, and verify those settings and standalone OSC are unchanged.
3. Use a missing or occupied port to check the failure details. Then enter BOOT
   mode as described in the [user guide](user-guide.md#install-or-update-firmware),
   refresh and select the download-mode port, and repeat without full erase.
   Confirm the firmware boots and compare the saved settings again.
4. On the spare board only, turn on **Erase all flash first**. Verify that the
   confirmation changes, flash, reconnect, and confirm Wi-Fi and GPIO settings
   are absent. Import the backup and save it to the board if desired.
5. Cancel during tool download and confirm the original USB session remains
   open if it was connected. Try closing the app while flashing and confirm
   it remains open until esptool exits.

## Dependency and license note

OscForge's own code uses the [MIT License](../LICENSE). See
[third-party notices](../THIRD-PARTY-NOTICES.md) for license terms of the
bundled code and [firmware rebuild instructions](firmware-rebuild.md) for
relinking with a modified Arduino library. `package_firmware.py` includes the
embedded notices and Arduino source; `package_desktop_licenses.ps1` adds the
firmware notices and the desktop notices from restored NuGet packages or their
exact source revisions. When updating firmware or desktop dependencies, review
both scripts and the notices for any changes to the redistributed components.
