# Rebuilding with a modified Arduino core

Get both **Source code** (the OscForge project) and
`OscForge-Firmware-Arduino-Source.zip` from the same
[release](https://github.com/awaselab/OscForge/releases) as the firmware.
The Arduino ZIP contains the Arduino ESP32 source used to build for the Seeed
XIAO ESP32C3. The ESP-IDF SDK and the toolchain are installed separately by
PlatformIO; their pinned versions and build configuration are in the project.

1. Extract the OscForge project and open a terminal in its root. Install the
   pinned PlatformIO dependencies:

   ```bash
   uv run --locked platformio pkg install -e seeed_xiao_esp32c3
   ```

2. Copy the installed `framework-arduinoespressif32` package to a separate
   directory, for example `/home/me/arduino-oscforge`. It is in the `packages`
   directory under the PlatformIO Core directory shown by
   `uv run --locked platformio system info`. Keep this copy's `tools/sdk`
   directory: it supplies the ESP-IDF binaries and headers. Extract the Arduino
   source ZIP over the copy and edit the library or core files there.
3. In the extracted OscForge project's `platformio.ini`, replace the
   `platform_packages` line under `[env:seeed_xiao_esp32c3]` with the local
   path to that copy:

   ```ini
   platform_packages = framework-arduinoespressif32 @ symlink:///home/me/arduino-oscforge
   ```

4. Recompile and relink the firmware. This does not write to the board:

   ```bash
   uv run --locked platformio run -e seeed_xiao_esp32c3 -t clean
   uv run --locked platformio run -e seeed_xiao_esp32c3
   ```

   The resulting `firmware.bin` is under `.pio/build/seeed_xiao_esp32c3/`.
   If you want to test it on a XIAO ESP32C3, use PlatformIO's `-t upload`;
   the desktop Firmware page only flashes its bundled images.
