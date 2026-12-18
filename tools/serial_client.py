from __future__ import annotations

import argparse
import importlib.util
import json
import math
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


def read_frame(ser: serial.Serial, *, deadline: float | None = None) -> bytes:
    buffer = bytearray()
    while True:
        if deadline is not None:
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                raise TimeoutError("Timed out while waiting for a COBS frame.")
            ser.timeout = remaining
        byte = ser.read(1)
        if not byte:
            raise TimeoutError("Timed out while waiting for a COBS frame.")
        if byte == b"\x00":
            if not buffer:
                continue
            return bytes(buffer)
        buffer.extend(byte)


def read_packet(ser: serial.Serial, proto_module, *, deadline: float | None = None):
    return decode_packet(read_frame(ser, deadline=deadline), proto_module)


def print_packet(prefix: str, packet) -> None:
    print(prefix, json.dumps(MessageToDict(packet, preserving_proto_field_name=True), ensure_ascii=False))


def send_handshake(ser: serial.Serial, proto, args: argparse.Namespace) -> None:
    request = proto.OscForgePacket()
    request.sequence = 1
    request.sync_req.client_version = args.client_version
    request.sync_req.request_usb_mode = not args.no_usb_mode
    ser.write(encode_packet(request))
    expect_response(ser, proto, "sync_resp")

    if args.ping:
        time.sleep(args.ping_delay)
        ping = proto.OscForgePacket()
        ping.sequence = 2
        ping.ping.timestamp = int(time.time() * 1000) & 0xFFFFFFFF
        ser.write(encode_packet(ping))
        expect_response(ser, proto, "pong")


def send_config_get(ser: serial.Serial, proto, args: argparse.Namespace) -> None:
    request = proto.OscForgePacket()
    request.sequence = 10
    request.config_get_req.include_sensitive = args.include_sensitive
    ser.write(encode_packet(request))

    expect_response(ser, proto, "config_get_resp")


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
    if isinstance(value, bool) or not isinstance(value, int):
        raise ValueError(f"`{key}` must be an integer.")
    return value


def _require_int32(data: dict, key: str) -> int:
    value = _require_int(data, key, 0)
    if isinstance(value, bool) or not -(2**31) <= value < 2**31:
        raise ValueError(f"`{key}` must fit in a signed 32-bit integer.")
    return value


def _require_finite_number(data: dict, key: str) -> float:
    value = data[key]
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        raise ValueError(f"`{key}` must be a finite number.")
    try:
        converted = float(value)
    except OverflowError as exc:
        raise ValueError(f"`{key}` must fit in a finite 32-bit float.") from exc
    if not math.isfinite(converted):
        raise ValueError(f"`{key}` must be a finite number.")
    if abs(converted) > 3.4028234663852886e38:
        raise ValueError(f"`{key}` must fit in a finite 32-bit float.")
    return converted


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
    elif mode == "oscquery":
        request.config_set_req.device.transport_mode = proto.TRANSPORT_OSCQUERY
    else:
        raise ValueError("`transport_mode` must be `oscquery` or `direct_udp`.")
    request.config_set_req.device.osc_target_host = _require_string(device, "osc_target_host")
    request.config_set_req.device.osc_target_port = _require_port(
        device, "osc_target_port", 9000
    )
    request.config_set_req.device.osc_local_port = _require_port(
        device, "osc_local_port", 8000
    )
    request.config_set_req.device.osc_query_service_name = _require_service_name(device)

    request.config_set_req.wifi.ssid = _require_string(wifi, "ssid")
    request.config_set_req.wifi.password = _require_string(wifi, "password")
    request.config_set_req.wifi.use_dhcp = _require_bool(wifi, "use_dhcp", True)
    request.config_set_req.wifi.static_ip = _require_string(wifi, "static_ip")
    request.config_set_req.wifi.subnet_mask = _require_string(wifi, "subnet_mask")
    request.config_set_req.wifi.gateway = _require_string(wifi, "gateway")

    ser.write(encode_packet(request))
    response = expect_response(ser, proto, "config_set_resp", mutating=True)
    if not response.config_set_resp.ok:
        raise ValueError(response.config_set_resp.message)


IO_MODES = {
    "disabled": "IO_MODE_DISABLED",
    "digital_in": "IO_MODE_DIGITAL_INPUT",
    "digital_out": "IO_MODE_DIGITAL_OUTPUT",
    "analog_in": "IO_MODE_ANALOG_INPUT",
    "rotary_encoder": "IO_MODE_ROTARY_ENCODER",
}
IO_PULLS = {"none": "IO_PULL_NONE", "up": "IO_PULL_UP", "down": "IO_PULL_DOWN"}
IO_VALUE_TYPES = {"bool": "IO_VALUE_BOOL", "int32": "IO_VALUE_INT32"}


def _require_choice(data: dict, key: str, choices: dict, default: str) -> str:
    value = data.get(key, default)
    if not isinstance(value, str) or value not in choices:
        raise ValueError(f"`{key}` must be one of: {', '.join(choices)}.")
    return choices[value]


def _require_timing(data: dict, key: str, default: int) -> int:
    value = _require_int(data, key, default)
    if not 0 <= value <= 60000:
        raise ValueError(f"`{key}` must be between 0 and 60000.")
    return value


def _require_utf8_limit(data: dict, key: str, max_bytes: int) -> str:
    # Mirrors the Nanopb max_size options; oversized frames are dropped by the device.
    value = _require_string(data, key)
    if len(value.encode("utf-8")) > max_bytes:
        raise ValueError(f"`{key}` must be at most {max_bytes} UTF-8 bytes.")
    return value


def _require_service_name(data: dict) -> str:
    value = _require_utf8_limit(data, "osc_query_service_name", 63)
    if any(character in value for character in ("\0", "\r", "\n")):
        raise ValueError("`osc_query_service_name` cannot contain NUL or line breaks.")
    return value


def expect_response(ser: serial.Serial, proto, field: str, *, mutating: bool = False):
    timeout = ser.timeout
    deadline = None if timeout is None else time.monotonic() + timeout
    invalid_frames = 0
    try:
        while True:
            if deadline is not None:
                remaining = deadline - time.monotonic()
                if remaining <= 0:
                    raise TimeoutError("Timed out while waiting for the response.")
                ser.timeout = remaining
            try:
                response = read_packet(ser, proto, deadline=deadline)
            except (cobs.DecodeError, DecodeError) as exc:
                invalid_frames += 1
                print(f"warning: discarded invalid USB frame: {exc}", file=sys.stderr)
                if invalid_frames >= 8:
                    raise DecodeError("Too many invalid USB frames.") from exc
                continue
            if response.HasField("osc_bundle"):
                continue
            if not response.HasField(field):
                raise DecodeError(f"Expected {field}, got {response.WhichOneof('payload')}")
            print_packet(field, response)
            return response
    except (TimeoutError, DecodeError) as exc:
        if mutating:
            message = f"{exc} The update may have been applied; check the current config before retrying."
            if isinstance(exc, TimeoutError):
                raise TimeoutError(message) from exc
            raise DecodeError(message) from exc
        raise
    finally:
        ser.timeout = timeout


def send_board_info(ser: serial.Serial, proto, args: argparse.Namespace) -> None:
    request = proto.OscForgePacket()
    request.sequence = 20
    request.board_info_req.SetInParent()
    ser.write(encode_packet(request))
    expect_response(ser, proto, "board_info_resp")


def send_io_get(ser: serial.Serial, proto, args: argparse.Namespace) -> None:
    request = proto.OscForgePacket()
    request.sequence = 21
    request.io_config_get_req.SetInParent()
    ser.write(encode_packet(request))
    expect_response(ser, proto, "io_config_get_resp")


def send_io_set(ser: serial.Serial, proto, args: argparse.Namespace) -> None:
    payload = load_config_json(args.io_json)
    bindings = payload.get("bindings", [])
    if not isinstance(bindings, list):
        raise ValueError("`bindings` must be an array.")

    request = proto.OscForgePacket()
    request.sequence = 22
    request.io_config_set_req.persist = not args.no_persist
    config = request.io_config_set_req.config
    config.schema_version = 1
    analog_pins = set()
    required_input_pins = set()
    has_rotary_encoder = False
    for index, item in enumerate(bindings):
        if not isinstance(item, dict):
            raise ValueError(f"bindings[{index}] must be an object.")
        binding = config.bindings.add()
        binding.pin = _require_int(item, "pin", -1)
        if binding.pin < 0:
            raise ValueError(f"bindings[{index}].pin is required.")
        binding.mode = getattr(proto, _require_choice(item, "mode", IO_MODES, "digital_in"))
        is_analog = binding.mode == proto.IO_MODE_ANALOG_INPUT
        is_rotary = binding.mode == proto.IO_MODE_ROTARY_ENCODER
        binding.pull = getattr(
            proto,
            _require_choice(item, "pull", IO_PULLS, "up" if is_rotary else "none"),
        )
        value_type_default = "int32" if is_rotary else "bool"
        binding.value_type = getattr(
            proto, _require_choice(item, "value_type", IO_VALUE_TYPES, value_type_default)
        )
        if binding.value_type == proto.IO_VALUE_INT32 and not (
            binding.mode == proto.IO_MODE_DIGITAL_INPUT or is_rotary
        ):
            raise ValueError(
                f"bindings[{index}]: int32 is only supported for digital or rotary input."
            )
        if is_rotary and binding.value_type != proto.IO_VALUE_INT32:
            raise ValueError(f"bindings[{index}]: rotary_encoder requires int32 values.")
        binding.inverted = _require_bool(item, "inverted", False)
        binding.debounce_ms = _require_timing(
            item, "debounce_ms", 0 if is_analog or is_rotary else 20
        )
        binding.interval_ms = _require_timing(item, "interval_ms", 0)
        if is_rotary:
            if binding.debounce_ms != 0 or binding.interval_ms != 0:
                raise ValueError(
                    f"bindings[{index}]: rotary_encoder requires debounce_ms=0 and interval_ms=0."
                )
            binding.encoder_pin_b = _require_int(item, "pin_b", -1)
            if binding.encoder_pin_b < 0:
                raise ValueError(f"bindings[{index}].pin_b is required for rotary_encoder.")
            if binding.encoder_pin_b == binding.pin:
                raise ValueError(f"bindings[{index}]: encoder pins must be different.")
            has_min = "min_value" in item
            has_max = "max_value" in item
            if has_min != has_max:
                raise ValueError(
                    f"bindings[{index}]: min_value and max_value must be specified together."
                )
            if has_min:
                binding.encoder_min = _require_int32(item, "min_value")
                binding.encoder_max = _require_int32(item, "max_value")
                if binding.encoder_min >= binding.encoder_max:
                    raise ValueError(f"bindings[{index}]: min_value must be less than max_value.")
            binding.encoder_steps_per_detent = _require_int(item, "steps_per_detent", 4)
            if not 1 <= binding.encoder_steps_per_detent <= 4:
                raise ValueError(f"bindings[{index}]: steps_per_detent must be between 1 and 4.")
            required_input_pins.update((binding.pin, binding.encoder_pin_b))
            has_rotary_encoder = True
            if "output_min" in item or "output_max" in item:
                raise ValueError(
                    f"bindings[{index}]: analog output range is only supported for analog_in."
                )
        elif any(key in item for key in ("pin_b", "min_value", "max_value", "steps_per_detent")):
            raise ValueError(
                f"bindings[{index}]: encoder settings require rotary_encoder mode."
            )
        if is_analog:
            if binding.pull != proto.IO_PULL_NONE or binding.debounce_ms:
                raise ValueError(f"bindings[{index}]: analog_in does not support pull or debounce.")
            if 0 < binding.interval_ms < 50:
                raise ValueError(f"bindings[{index}]: analog_in interval_ms must be 0 or at least 50.")
            has_min = "output_min" in item
            has_max = "output_max" in item
            if has_min != has_max:
                raise ValueError(
                    f"bindings[{index}]: output_min and output_max must be specified together."
                )
            if has_min:
                binding.analog_min = _require_finite_number(item, "output_min")
                binding.analog_max = _require_finite_number(item, "output_max")
                if binding.analog_min >= binding.analog_max:
                    raise ValueError(f"bindings[{index}]: output_min must be less than output_max.")
                binding.analog_scale_enabled = True
            analog_pins.add(binding.pin)
        elif any(key in item for key in ("output_min", "output_max")):
            raise ValueError(f"bindings[{index}]: output range is only supported for analog_in.")
        binding.osc_path = _require_utf8_limit(item, "osc_path", 47)
        binding.description = _require_utf8_limit(item, "description", 31)

    if analog_pins or required_input_pins:
        info_request = proto.OscForgePacket()
        info_request.board_info_req.SetInParent()
        ser.write(encode_packet(info_request))
        info = expect_response(ser, proto, "board_info_resp").board_info_resp
        analog_supported = {pin.gpio for pin in info.pins if pin.can_analog_input}
        unsupported = analog_pins - analog_supported
        if unsupported:
            pins = ", ".join(str(pin) for pin in sorted(unsupported))
            raise ValueError(f"Firmware does not advertise analog input for GPIO: {pins}.")
        input_supported = {pin.gpio for pin in info.pins if pin.can_input}
        unsupported = required_input_pins - input_supported
        if unsupported:
            pins = ", ".join(str(pin) for pin in sorted(unsupported))
            raise ValueError(f"Firmware does not advertise usable input pins: {pins}.")
        config.schema_version = 3 if has_rotary_encoder else 2

    ser.write(encode_packet(request))
    response = expect_response(ser, proto, "io_config_set_resp", mutating=True)
    if not response.io_config_set_resp.ok:
        raise ValueError(response.io_config_set_resp.message)


def run_monitor(ser: serial.Serial, proto, args: argparse.Namespace) -> None:
    request = proto.OscForgePacket()
    request.sequence = 1
    request.sync_req.client_version = 1
    request.sync_req.request_usb_mode = True
    ser.write(encode_packet(request))
    expect_response(ser, proto, "sync_resp")

    # The device falls back to standalone mode without a ping every few seconds.
    last_ping = time.monotonic()
    sequence = 2
    print("monitoring OSC values (Ctrl+C to stop)")
    try:
        while True:
            if time.monotonic() - last_ping >= 1.0:
                ping = proto.OscForgePacket()
                ping.sequence = sequence
                sequence += 1
                ping.ping.timestamp = int(time.time() * 1000) & 0xFFFFFFFF
                ser.write(encode_packet(ping))
                last_ping = time.monotonic()
            try:
                packet = read_packet(ser, proto)
            except TimeoutError:
                continue
            except (DecodeError, cobs.DecodeError) as exc:
                print(f"warning: discarded invalid USB frame: {exc}", file=sys.stderr)
                continue
            if packet.HasField("osc_bundle"):
                bundle = packet.osc_bundle
                values = [
                    getattr(param, param.WhichOneof("value"))
                    for param in bundle.params
                    if param.WhichOneof("value")
                ]
                print(bundle.address, *values)
    except KeyboardInterrupt:
        pass


def run_command(args: argparse.Namespace) -> int:
    proto = load_proto_module()
    with serial.Serial(args.port, args.baudrate, timeout=args.timeout) as ser:
        if args.command == "handshake":
            send_handshake(ser, proto, args)
        elif args.command == "config-get":
            send_config_get(ser, proto, args)
        elif args.command == "config-set":
            send_config_set(ser, proto, args)
        elif args.command == "board-info":
            send_board_info(ser, proto, args)
        elif args.command == "io-get":
            send_io_get(ser, proto, args)
        elif args.command == "io-set":
            send_io_set(ser, proto, args)
        elif args.command == "monitor":
            run_monitor(ser, proto, args)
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

    subparsers.add_parser("board-info", help="List GPIO pins usable on the device.")
    subparsers.add_parser("io-get", help="Request current GPIO bindings.")

    io_set = subparsers.add_parser("io-set", help="Apply GPIO bindings from JSON file.")
    io_set.add_argument("--io-json", type=Path, required=True)
    io_set.add_argument("--no-persist", action="store_true")

    subparsers.add_parser("monitor", help="Switch to USB mode and print OSC values.")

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
