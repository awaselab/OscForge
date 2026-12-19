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
  operation mode, busy flag, status line, and the active PC relay sender.
  Pages run device operations through `DeviceContext.RunAsync`.
- `ViewModels/` has one view model per page (`Network`, `Gpio`, `Monitor`,
  `RelayRules`) plus `MainWindowViewModel` for the port selector, navigation,
  and the 100 ms monitor poll.
- `Views/` has the window shell (sidebar, connection bar, status bar) and one
  `UserControl` per page. Keep views free of device logic; code-behind is
  limited to view-only concerns such as focus.
- `Styles/Theme.axaml` defines the light and dark brushes, card, typography,
  and navigation styles. The app follows the OS theme.

## Automated desktop packages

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

## Dependency and license note

This repository keeps embedded runtime dependencies minimal:

- [Nanopb](https://github.com/nanopb/nanopb) for embedded Protobuf support
- [PlatformIO](https://platformio.org/) for firmware builds
- Python-side helper tools are only used through the uv development environment

Before distribution, verify the license terms of every bundled or transitive dependency again, especially if new transport or HTTP-related libraries are introduced.
