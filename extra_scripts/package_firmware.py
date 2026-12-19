import csv
import hashlib
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile

Import("env")


def package_firmware(source, target, env):
    build = Path(env.subst("$BUILD_DIR"))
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
    with ZipFile(output.with_suffix(".zip"), "w", compression=ZIP_DEFLATED) as archive:
        for name in ["SHA256SUMS", *(name for name, _ in expected.values())]:
            archive.write(output / name, name)


if env["PIOENV"] == "seeed_xiao_esp32c3":
    env.AddCustomTarget(
        "firmware-package",
        ["$BUILD_DIR/firmware.bin", "$BUILD_DIR/bootloader.bin", "$BUILD_DIR/partitions.bin"],
        package_firmware,
        title="Package OscForge firmware",
    )
