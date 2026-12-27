# Third-party notices

OscForge's own code is licensed under the [MIT License](LICENSE). The desktop
and firmware packages contain third-party software under separate terms. The
packages include the applicable license texts and notices under `licenses/`
(in `OscForge.app/Contents/Resources/licenses/` on macOS).

## Desktop

The desktop binaries include [Avalonia](https://github.com/AvaloniaUI/Avalonia),
[CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet),
[Google.Protobuf](https://github.com/protocolbuffers/protobuf),
[MeaMod.DNS](https://github.com/MeaMod/MeaMod.DNS),
[MicroCom](https://github.com/kekekeks/MicroCom),
[SkiaSharp, HarfBuzzSharp and their native dependencies](https://github.com/mono/SkiaSharp),
and the [.NET Native AOT runtime and System.IO.Ports](https://github.com/dotnet/runtime).
The notices also cover Avalonia's dependencies
[Tmds.DBus](https://github.com/tmds/Tmds.DBus) and
[ANGLE for Windows](https://github.com/AvaloniaUI/angle).

[Espressif esptool](https://github.com/espressif/esptool) (GPL-2.0-or-later) is
downloaded from Espressif when flashing. It is not included in an OscForge ZIP.

## Seeed XIAO ESP32C3 firmware

The firmware, including the copy inside the desktop packages, is built with and
statically links [Arduino ESP32 2.0.14](https://github.com/espressif/arduino-esp32/tree/2.0.14)
(LGPL-2.1-or-later) and [Nanopb 0.4.9.1](https://github.com/nanopb/nanopb/tree/0.4.9.1)
(Zlib). It includes the ESP32-C3 libraries and boot images from the PlatformIO
Arduino framework package `3.20014.231204`, based on
[ESP-IDF 4.4.6](https://github.com/espressif/esp-idf/tree/v4.4.6). The ESP-IDF,
its bundled components, and the toolchain runtime have their own license terms.

Get the matching OscForge **Source code** archive and
`OscForge-Firmware-Arduino-Source.zip` from the same
[release](https://github.com/awaselab/OscForge/releases) as the binary.
The Arduino archive contains the corresponding Arduino core, libraries, board
variant, and build files used for the XIAO ESP32C3. Follow the
[firmware rebuild instructions](docs/firmware-rebuild.md)
to rebuild and relink with a modified library. Modification for your own use
and reverse engineering to debug such modifications are permitted under the
LGPL terms.
