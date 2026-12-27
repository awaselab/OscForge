import csv
import hashlib
from pathlib import Path
from urllib.request import urlopen
from zipfile import ZIP_DEFLATED, ZipFile

Import("env")


def package_licenses(output, project, toolchain):
    idf = "espressif/esp-idf/357290093430e41e7e3338227a61ef5162f2deed"
    upstream = {
        "Arduino-ESP32-LICENSE.md": "espressif/arduino-esp32/44da992b774f76777bb2e931dd76cfcf12b9fe70/LICENSE.md",
        "Nanopb-LICENSE.txt": "nanopb/nanopb/cad3c18ef15a663e30e3e43e3a752b66378adec1/LICENSE.txt",
        "ESP-IDF-LICENSE.txt": f"{idf}/LICENSE",
        "ESP-IDF-FreeRTOS-LICENSE.md": f"{idf}/components/freertos/LICENSE.md",
        "ESP-IDF-newlib-COPYING.txt": f"{idf}/components/newlib/COPYING.NEWLIB",
        "ESP-IDF-wpa_supplicant-COPYING.txt": f"{idf}/components/wpa_supplicant/COPYING",
        "Espressif-WiFi-LICENSE.txt": "espressif/esp32-wifi-lib/a9f72f895dd74bb763f1ff9146203ff57846ab5d/LICENSE",
        "Espressif-PHY-LICENSE.txt": "espressif/esp-phy-lib/32583f98f229ab9b3c48aa3a10f954fcdddfe4d1/LICENSE",
        "Espressif-Bluetooth-LICENSE.txt": "espressif/esp32c3-bt-lib/0cfac1b21ebc995e8e9aa040ab1ab29deee4f580/LICENSE",
        "Mbed-TLS-LICENSE.txt": "espressif/mbedtls/1d7033af30e20ccb2a0c0a114d3a08e372430f34/LICENSE",
        "lwIP-COPYING.txt": "espressif/esp-lwip/4f24c9baf9101634b7c690802f424b197b3bb685/COPYING",
        "cJSON-LICENSE.txt": "DaveGamble/cJSON/d348621ca93571343a56862df7de4ff3bc9b5667/LICENSE",
        "protobuf-c-LICENSE.txt": "protobuf-c/protobuf-c/abc67a11c6db271bedbb9f58be85d6f4e2ea8389/LICENSE",
        "esp_littlefs-LICENSE.txt": "joltwallet/esp_littlefs/v1.10.0/LICENSE",
        "littlefs-LICENSE.md": "littlefs-project/littlefs/f77214d1f0a8ccd7ddc7e1204fedd25ee5a41534/LICENSE.md",
    }
    licenses = output / "licenses" / "firmware"
    licenses.mkdir(parents=True, exist_ok=True)
    files = []
    for name, source in upstream.items():
        with urlopen(f"https://raw.githubusercontent.com/{source}", timeout=30) as response:
            path = licenses / name
            path.write_bytes(response.read())
        files.append(path)
    for name in ("COPYING3", "COPYING.RUNTIME"):
        path = licenses / f"GCC-{name}.txt"
        path.write_bytes((toolchain / "share/licenses/gcc" / name).read_bytes())
        files.append(path)
    for name in ("LICENSE", "THIRD-PARTY-NOTICES.md"):
        path = output / name
        path.write_bytes((project / name).read_bytes())
        files.append(path)
    return files


def package_arduino_source(destination, framework, output, project):
    with ZipFile(destination, "w", compression=ZIP_DEFLATED) as archive:
        licenses = output / "licenses/firmware"
        archive.write(licenses / "Arduino-ESP32-LICENSE.md", "LICENSE.md")
        archive.write(licenses / "ESP-IDF-LICENSE.txt", "licenses/Apache-2.0.txt")
        archive.write(project / "docs/firmware-rebuild.md", "REBUILD.md")
        for name in ("package.json", "CMakeLists.txt", "Kconfig.projbuild", "boards.txt", "platform.txt",
                     "tools/sdk/esp32c3/sdkconfig"):
            archive.write(framework / name, name)
        directories = ["cores/esp32", "variants/XIAO_ESP32C3"]
        directories += [f"libraries/{name}/src" for name in
                        ("ESPmDNS", "FS", "HTTPClient", "LittleFS", "WiFi", "WiFiClientSecure")]
        for directory in directories:
            files = sorted(path for path in (framework / directory).rglob("*") if path.is_file())
            if not files:
                raise ValueError(f"Missing Arduino source under {directory}")
            for path in files:
                archive.write(path, path.relative_to(framework))
        build_files = sorted((framework / "tools").glob("*.py"))
        build_files += sorted((framework / "tools/partitions").glob("*.csv"))
        for path in build_files:
            archive.write(path, path.relative_to(framework))


def package_firmware(source, target, env):
    build = Path(env.subst("$BUILD_DIR"))
    project = Path(env.subst("$PROJECT_DIR"))
    app = build / "firmware.bin"
    images = {
        int(offset, 0): Path(env.subst(path))
        for offset, path in env["FLASH_EXTRA_IMAGES"]
    }
    images[int(env.subst("$ESP32_APP_OFFSET"), 0)] = app
    expected = {
        0x0000: ("bootloader.bin", 0x8000),
        0x8000: ("partitions.bin", 0x1000),
        0xE000: ("boot_app0.bin", 0x2000),
        0x10000: ("firmware.bin", 0x140000),
    }
    if {offset: path.name for offset, path in images.items()} != {
        offset: name for offset, (name, _) in expected.items()
    }:
        raise ValueError(f"Unexpected XIAO ESP32C3 upload layout: {images}")

    with Path(env.subst("$PARTITIONS_TABLE_CSV")).open() as partition_table:
        rows = csv.reader(line for line in partition_table if line.strip() and not line.lstrip().startswith("#"))
        partitions = {
            row[0].strip(): (row[1].strip(), row[2].strip(), int(row[3], 0), int(row[4], 0))
            for row in rows
        }
    if partitions != {
        "nvs": ("data", "nvs", 0x9000, 0x5000),
        "otadata": ("data", "ota", 0xE000, 0x2000),
        "app0": ("app", "ota_0", 0x10000, 0x140000),
        "app1": ("app", "ota_1", 0x150000, 0x140000),
        "spiffs": ("data", "spiffs", 0x290000, 0x160000),
        "coredump": ("data", "coredump", 0x3F0000, 0x10000),
    }:
        raise ValueError(f"Partition layout changed; review flash plan and settings retention: {partitions}")

    output = build / "firmware-package"
    output.mkdir(exist_ok=True)
    checksums = []
    for offset, (name, maximum) in expected.items():
        data = images[offset].read_bytes()
        if not 0 < len(data) <= maximum:
            raise ValueError(f"{name} exceeds its flash range or is empty: {len(data)} bytes")
        (output / name).write_bytes(data)
        checksums.append(f"{hashlib.sha256(data).hexdigest()}  {name}\n")
    (output / "SHA256SUMS").write_text("".join(checksums), encoding="ascii")

    platform = env.PioPlatform()
    framework = Path(platform.get_package_dir("framework-arduinoespressif32"))
    toolchain = Path(platform.get_package_dir("toolchain-riscv32-esp"))
    notices = package_licenses(output, project, toolchain)
    package_arduino_source(build / "firmware-arduino-source.zip", framework, output, project)

    with ZipFile(output.with_suffix(".zip"), "w", compression=ZIP_DEFLATED) as archive:
        for name in ["SHA256SUMS", *(name for name, _ in expected.values())]:
            archive.write(output / name, name)
        for path in notices:
            archive.write(path, path.relative_to(output))


if env["PIOENV"] == "seeed_xiao_esp32c3":
    env.AddCustomTarget(
        "firmware-package",
        ["$BUILD_DIR/firmware.bin", "$BUILD_DIR/bootloader.bin", "$BUILD_DIR/partitions.bin"],
        package_firmware,
        title="Package OscForge firmware",
    )
