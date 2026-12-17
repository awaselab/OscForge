from __future__ import annotations

import argparse
import importlib.util
import json
import sys
import time
from pathlib import Path

import serial
from cobs import cobs
from google.protobuf.json_format import MessageToDict
from google.protobuf.message import DecodeError

ROOT = Path(__file__).resolve().parents[1]
PROTO_MODULE_PATH = ROOT / "tools" / "generated" / "proto" / "osc_forge_pb2.py"


def load_proto_module():
    if not PROTO_MODULE_PATH.exists():
        raise FileNotFoundError(
            f"Generated protobuf module not found: {PROTO_MODULE_PATH}. "
            "Run `uv run python extra_scripts/generate_proto.py` first."
        )

    spec = importlib.util.spec_from_file_location("osc_forge_pb2", PROTO_MODULE_PATH)
    if spec is None or spec.loader is None:
        raise RuntimeError("Failed to load generated protobuf module.")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def encode_packet(packet) -> bytes:
    return cobs.encode(packet.SerializeToString()) + b"\x00"


def decode_packet(frame: bytes, proto_module):
    packet = proto_module.OscForgePacket()
    packet.ParseFromString(cobs.decode(frame))
    return packet


def read_frame(ser: serial.Serial) -> bytes:
    buffer = bytearray()
    while True:
        byte = ser.read(1)
        if not byte:
            raise TimeoutError("Timed out while waiting for a COBS frame.")
        if byte == b"\x00":
            if not buffer:
                continue
            return bytes(buffer)
        buffer.extend(byte)


def read_packet(ser: serial.Serial, proto_module):
    return decode_packet(read_frame(ser), proto_module)


def print_packet(prefix: str, packet) -> None:
    print(prefix, json.dumps(MessageToDict(packet, preserving_proto_field_name=True), ensure_ascii=False))


def send_handshake(ser: serial.Serial, proto, args: argparse.Namespace) -> None:
    request = proto.OscForgePacket()
    request.sequence = 1
    request.sync_req.client_version = args.client_version
    request.sync_req.request_usb_mode = not args.no_usb_mode
    ser.write(encode_packet(request))
    response = read_packet(ser, proto)
    if not response.HasField("sync_resp"):
        raise DecodeError(f"Expected sync_resp, got {response.WhichOneof('payload')}")
    print_packet("sync_resp", response)

    if args.ping:
        time.sleep(args.ping_delay)
        ping = proto.OscForgePacket()
        ping.sequence = 2
        ping.ping.timestamp = int(time.time() * 1000) & 0xFFFFFFFF
        ser.write(encode_packet(ping))
        pong = read_packet(ser, proto)
        if not pong.HasField("pong"):
            raise DecodeError(f"Expected pong, got {pong.WhichOneof('payload')}")
        print_packet("pong", pong)


def send_config_get(ser: serial.Serial, proto, args: argparse.Namespace) -> None:
    request = proto.OscForgePacket()
    request.sequence = 10
    request.config_get_req.include_sensitive = args.include_sensitive
    ser.write(encode_packet(request))

    response = read_packet(ser, proto)
    if not response.HasField("config_get_resp"):
        raise DecodeError(f"Expected config_get_resp, got {response.WhichOneof('payload')}")
    print_packet("config_get_resp", response)


def load_config_json(path: Path) -> dict:
    with path.open("r", encoding="utf-8") as handle:
        payload = json.load(handle)
    if not isinstance(payload, dict):
        raise ValueError("Config JSON must be an object.")
    return payload


def _require_string(data: dict, key: str) -> str:
    value = data.get(key, "")
    if not isinstance(value, str):
        raise ValueError(f"`{key}` must be a string.")
    return value


def _require_int(data: dict, key: str, default: int) -> int:
    value = data.get(key, default)
    if not isinstance(value, int):
        raise ValueError(f"`{key}` must be an integer.")
    return value


def _require_port(data: dict, key: str, default: int) -> int:
    value = _require_int(data, key, default)
    if not 1 <= value <= 65535:
        raise ValueError(f"`{key}` must be between 1 and 65535.")
    return value


def _require_bool(data: dict, key: str, default: bool) -> bool:
    value = data.get(key, default)
    if not isinstance(value, bool):
        raise ValueError(f"`{key}` must be a boolean.")
    return value


def send_config_set(ser: serial.Serial, proto, args: argparse.Namespace) -> None:
    payload = load_config_json(args.config_json)
    device = payload.get("device", {})
    wifi = payload.get("wifi", {})
    if not isinstance(device, dict) or not isinstance(wifi, dict):
        raise ValueError("`device` and `wifi` must be objects.")

    request = proto.OscForgePacket()
    request.sequence = 11
    request.config_set_req.persist = not args.no_persist

    request.config_set_req.device.device_name = _require_string(device, "device_name")
    mode = _require_string(device, "transport_mode")
    if mode == "direct_udp":
        request.config_set_req.device.transport_mode = proto.TRANSPORT_DIRECT_UDP
    else:
        request.config_set_req.device.transport_mode = proto.TRANSPORT_OSCQUERY
    request.config_set_req.device.osc_target_host = _require_string(device, "osc_target_host")
    request.config_set_req.device.osc_target_port = _require_port(
        device, "osc_target_port", 9000
    )
    request.config_set_req.device.osc_local_port = _require_port(
        device, "osc_local_port", 8000
    )

    request.config_set_req.wifi.ssid = _require_string(wifi, "ssid")
    request.config_set_req.wifi.password = _require_string(wifi, "password")
    request.config_set_req.wifi.use_dhcp = _require_bool(wifi, "use_dhcp", True)
    request.config_set_req.wifi.static_ip = _require_string(wifi, "static_ip")
    request.config_set_req.wifi.subnet_mask = _require_string(wifi, "subnet_mask")
    request.config_set_req.wifi.gateway = _require_string(wifi, "gateway")

    ser.write(encode_packet(request))
    response = read_packet(ser, proto)
    if not response.HasField("config_set_resp"):
        raise DecodeError(f"Expected config_set_resp, got {response.WhichOneof('payload')}")
    print_packet("config_set_resp", response)


def run_command(args: argparse.Namespace) -> int:
    proto = load_proto_module()
    with serial.Serial(args.port, args.baudrate, timeout=args.timeout) as ser:
        if args.command == "handshake":
            send_handshake(ser, proto, args)
        elif args.command == "config-get":
            send_config_get(ser, proto, args)
        elif args.command == "config-set":
            send_config_set(ser, proto, args)
        else:
            raise ValueError(f"Unsupported command: {args.command}")
    return 0


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(description="OscForge USB protobuf test client")
    parser.add_argument("--port", required=True, help="Serial port to open")
    parser.add_argument("--baudrate", type=int, default=115200)
    parser.add_argument("--timeout", type=float, default=1.0)

    subparsers = parser.add_subparsers(dest="command", required=True)

    handshake = subparsers.add_parser("handshake", help="Send SyncRequest and optional Ping.")
    handshake.add_argument("--client-version", type=int, default=1)
    handshake.add_argument("--no-usb-mode", action="store_true")
    handshake.add_argument("--ping", action="store_true")
    handshake.add_argument("--ping-delay", type=float, default=0.1)

    config_get = subparsers.add_parser("config-get", help="Request current configuration.")
    config_get.add_argument("--include-sensitive", action="store_true")

    config_set = subparsers.add_parser("config-set", help="Apply configuration from JSON file.")
    config_set.add_argument("--config-json", type=Path, required=True)
    config_set.add_argument("--no-persist", action="store_true")

    return parser


def main() -> int:
    parser = build_parser()
    args = parser.parse_args()
    try:
        return run_command(args)
    except (
        DecodeError,
        FileNotFoundError,
        RuntimeError,
        TimeoutError,
        ValueError,
        serial.SerialException,
        json.JSONDecodeError,
    ) as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
