import argparse
import contextlib
import io
import unittest
from unittest.mock import patch

from cobs import cobs

from tools import serial_client


class FakeSerial:
    def __init__(self, data: bytes):
        self.data = bytearray(data)
        self.timeout = 1.0
        self.writes = []

    def read(self, size: int) -> bytes:
        result = bytes(self.data[:size])
        del self.data[:size]
        return result

    def write(self, data: bytes) -> int:
        self.writes.append(data)
        return len(data)


class SerialResponseTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.proto = serial_client.load_proto_module()

    def test_bad_frame_before_response_is_reported_and_skipped(self):
        response = self.proto.OscForgePacket()
        response.config_get_resp.ok = True
        stream = FakeSerial(b"\x05\x01\x00" + serial_client.encode_packet(response))
        stderr = io.StringIO()
        with contextlib.redirect_stderr(stderr), contextlib.redirect_stdout(io.StringIO()):
            actual = serial_client.expect_response(stream, self.proto, "config_get_resp")
        self.assertTrue(actual.config_get_resp.ok)
        self.assertIn("invalid", stderr.getvalue().lower())

    def test_write_is_not_resent_when_response_is_corrupt(self):
        stream = FakeSerial(cobs.encode(b"\xff") + b"\x00")
        args = argparse.Namespace(io_json=None, no_persist=True)
        with patch.object(serial_client, "load_config_json", return_value={"bindings": []}):
            with contextlib.redirect_stderr(io.StringIO()):
                with self.assertRaisesRegex(TimeoutError, "may have been applied"):
                    serial_client.send_io_set(stream, self.proto, args)
        self.assertEqual(len(stream.writes), 1)

    def test_streamed_osc_before_response_is_skipped(self):
        streamed = self.proto.OscForgePacket()
        streamed.osc_bundle.address = "/test"
        response = self.proto.OscForgePacket()
        response.io_config_get_resp.ok = True
        stream = FakeSerial(serial_client.encode_packet(streamed) + serial_client.encode_packet(response))
        with contextlib.redirect_stdout(io.StringIO()):
            actual = serial_client.expect_response(stream, self.proto, "io_config_get_resp")
        self.assertTrue(actual.io_config_get_resp.ok)

    def test_invalid_frame_limit_fails_explicitly(self):
        stream = FakeSerial(b"\x05\x01\x00" * 8)
        with contextlib.redirect_stderr(io.StringIO()):
            with self.assertRaisesRegex(serial_client.DecodeError, "Too many invalid"):
                serial_client.expect_response(stream, self.proto, "config_get_resp")
        self.assertEqual(stream.timeout, 1.0)

    def test_io_set_encodes_default_bool_and_explicit_int32(self):
        response = self.proto.OscForgePacket()
        response.io_config_set_resp.ok = True
        stream = FakeSerial(serial_client.encode_packet(response))
        args = argparse.Namespace(io_json=None, no_persist=True)
        bindings = [
            {"pin": 3, "osc_path": "/old"},
            {"pin": 4, "osc_path": "/input/Jump", "value_type": "int32"},
        ]
        with patch.object(serial_client, "load_config_json", return_value={"bindings": bindings}):
            with contextlib.redirect_stdout(io.StringIO()):
                serial_client.send_io_set(stream, self.proto, args)
        request = self.proto.OscForgePacket.FromString(cobs.decode(stream.writes[0][:-1]))
        actual = request.io_config_set_req.config.bindings
        self.assertEqual(actual[0].value_type, self.proto.IO_VALUE_BOOL)
        self.assertEqual(actual[1].value_type, self.proto.IO_VALUE_INT32)

    def test_old_binding_without_value_type_decodes_as_bool(self):
        binding = self.proto.IoBinding.FromString(b"\x08\x03")
        self.assertEqual(binding.pin, 3)
        self.assertEqual(binding.value_type, self.proto.IO_VALUE_BOOL)

    def test_invalid_value_type_is_rejected_before_writing(self):
        args = argparse.Namespace(io_json=None, no_persist=True)
        for binding in (
            {"pin": 3, "value_type": "float"},
            {"pin": 3, "value_type": []},
            {"pin": 3, "mode": "digital_out", "value_type": "int32"},
            {"pin": 3, "mode": "disabled", "value_type": "int32"},
        ):
            with self.subTest(binding=binding):
                stream = FakeSerial(b"")
                with patch.object(serial_client, "load_config_json", return_value={"bindings": [binding]}):
                    with self.assertRaisesRegex(ValueError, "value_type|int32"):
                        serial_client.send_io_set(stream, self.proto, args)
                self.assertEqual(stream.writes, [])

    def test_analog_input_requires_advertised_adc_support(self):
        args = argparse.Namespace(io_json=None, no_persist=True)
        bindings = [{"pin": 4, "mode": "analog_in", "osc_path": "/knob"}]
        for supported in (False, True):
            with self.subTest(supported=supported):
                board = self.proto.OscForgePacket()
                board.board_info_resp.pins.add(gpio=4, can_analog_input=supported)
                response = self.proto.OscForgePacket()
                response.io_config_set_resp.ok = True
                stream = FakeSerial(serial_client.encode_packet(board) + serial_client.encode_packet(response))
                with patch.object(serial_client, "load_config_json", return_value={"bindings": bindings}):
                    with contextlib.redirect_stdout(io.StringIO()):
                        if supported:
                            serial_client.send_io_set(stream, self.proto, args)
                        else:
                            with self.assertRaisesRegex(ValueError, "GPIO: 4"):
                                serial_client.send_io_set(stream, self.proto, args)
                requests = [
                    self.proto.OscForgePacket.FromString(cobs.decode(frame[:-1]))
                    for frame in stream.writes
                ]
                self.assertTrue(requests[0].HasField("board_info_req"))
                if supported:
                    config = requests[1].io_config_set_req.config
                    self.assertEqual(config.schema_version, 2)
                    self.assertEqual(config.bindings[0].mode, self.proto.IO_MODE_ANALOG_INPUT)
                    self.assertEqual(config.bindings[0].debounce_ms, 0)
                else:
                    self.assertEqual(len(requests), 1)

    def test_analog_output_range_is_encoded_and_validated(self):
        args = argparse.Namespace(io_json=None, no_persist=True)

        def make_stream():
            board = self.proto.OscForgePacket()
            board.board_info_resp.pins.add(gpio=4, can_analog_input=True)
            response = self.proto.OscForgePacket()
            response.io_config_set_resp.ok = True
            return FakeSerial(
                serial_client.encode_packet(board) + serial_client.encode_packet(response)
            )

        for binding, expected in (
            ({"pin": 4, "mode": "analog_in", "osc_path": "/knob"}, None),
            (
                {
                    "pin": 4,
                    "mode": "analog_in",
                    "osc_path": "/axis",
                    "output_min": -1,
                    "output_max": 1,
                },
                (-1.0, 1.0),
            ),
        ):
            with self.subTest(binding=binding):
                stream = make_stream()
                with patch.object(serial_client, "load_config_json", return_value={"bindings": [binding]}):
                    with contextlib.redirect_stdout(io.StringIO()):
                        serial_client.send_io_set(stream, self.proto, args)
                config = self.proto.OscForgePacket.FromString(
                    cobs.decode(stream.writes[-1][:-1])
                ).io_config_set_req.config
                analog = config.bindings[0]
                self.assertEqual(analog.analog_scale_enabled, expected is not None)
                if expected is not None:
                    self.assertEqual((analog.analog_min, analog.analog_max), expected)

        invalid_bindings = (
            {"pin": 4, "mode": "analog_in", "output_min": 0},
            {"pin": 4, "mode": "analog_in", "output_min": 1, "output_max": 1},
            {"pin": 4, "mode": "analog_in", "output_min": float("nan"), "output_max": 1},
            {"pin": 4, "mode": "analog_in", "output_min": 1e100, "output_max": 1e101},
            {"pin": 4, "mode": "analog_in", "output_min": 10**400, "output_max": 1},
            {"pin": 4, "mode": "digital_in", "output_min": 0, "output_max": 1},
        )
        for binding in invalid_bindings:
            with self.subTest(binding=binding):
                stream = FakeSerial(b"")
                with patch.object(serial_client, "load_config_json", return_value={"bindings": [binding]}):
                    with self.assertRaises(ValueError):
                        serial_client.send_io_set(stream, self.proto, args)
                self.assertEqual(stream.writes, [])

    def test_rotary_encoder_binding_defaults_and_custom_range(self):
        args = argparse.Namespace(io_json=None, no_persist=True)
        bindings = (
            {"pin": 4, "pin_b": 5, "mode": "rotary_encoder", "osc_path": "/encoder"},
            {
                "pin": 4,
                "pin_b": 5,
                "mode": "rotary_encoder",
                "osc_path": "/encoder",
                "min_value": -10,
                "max_value": 10,
                "steps_per_detent": 2,
            },
        )
        for binding, expected_range, expected_steps in zip(
            bindings, ((0, 0), (-10, 10)), (4, 2)
        ):
            with self.subTest(binding=binding):
                board = self.proto.OscForgePacket()
                board.board_info_resp.pins.add(gpio=4, can_input=True)
                board.board_info_resp.pins.add(gpio=5, can_input=True)
                response = self.proto.OscForgePacket()
                response.io_config_set_resp.ok = True
                stream = FakeSerial(
                    serial_client.encode_packet(board) + serial_client.encode_packet(response)
                )
                with patch.object(serial_client, "load_config_json", return_value={"bindings": [binding]}):
                    with contextlib.redirect_stdout(io.StringIO()):
                        serial_client.send_io_set(stream, self.proto, args)
                requests = [
                    self.proto.OscForgePacket.FromString(cobs.decode(frame[:-1]))
                    for frame in stream.writes
                ]
                config = requests[1].io_config_set_req.config
                encoder = config.bindings[0]
                self.assertEqual(config.schema_version, 3)
                self.assertEqual(encoder.mode, self.proto.IO_MODE_ROTARY_ENCODER)
                self.assertEqual(encoder.value_type, self.proto.IO_VALUE_INT32)
                self.assertEqual(encoder.pull, self.proto.IO_PULL_UP)
                self.assertEqual(encoder.debounce_ms, 0)
                self.assertEqual(encoder.encoder_pin_b, 5)
                self.assertEqual((encoder.encoder_min, encoder.encoder_max), expected_range)
                self.assertEqual(encoder.encoder_steps_per_detent, expected_steps)

    def test_rotary_encoder_rejects_bad_range_or_step_count_before_writing(self):
        args = argparse.Namespace(io_json=None, no_persist=True)
        for binding in (
            {"pin": 4, "mode": "rotary_encoder"},
            {"pin": 4, "mode": "rotary_encoder", "pin_b": 4},
            {
                "pin": 4,
                "mode": "rotary_encoder",
                "pin_b": 5,
                "min_value": 3,
                "max_value": 3,
            },
            {
                "pin": 4,
                "mode": "rotary_encoder",
                "pin_b": 5,
                "steps_per_detent": 5,
            },
            {
                "pin": 4,
                "mode": "rotary_encoder",
                "pin_b": 5,
                "value_type": "bool",
            },
        ):
            with self.subTest(binding=binding):
                stream = FakeSerial(b"")
                with patch.object(serial_client, "load_config_json", return_value={"bindings": [binding]}):
                    with self.assertRaises(ValueError):
                        serial_client.send_io_set(stream, self.proto, args)
                self.assertEqual(stream.writes, [])

    def test_rotary_encoder_requires_two_supported_input_pins(self):
        args = argparse.Namespace(io_json=None, no_persist=True)
        board = self.proto.OscForgePacket()
        board.board_info_resp.pins.add(gpio=4, can_input=True)
        board.board_info_resp.pins.add(gpio=5, can_input=False)
        stream = FakeSerial(serial_client.encode_packet(board))
        binding = {"pin": 4, "pin_b": 5, "mode": "rotary_encoder", "osc_path": "/encoder"}
        with patch.object(serial_client, "load_config_json", return_value={"bindings": [binding]}):
            with contextlib.redirect_stdout(io.StringIO()):
                with self.assertRaisesRegex(ValueError, "usable input pins: 5"):
                    serial_client.send_io_set(stream, self.proto, args)
        self.assertEqual(len(stream.writes), 1)


if __name__ == "__main__":
    unittest.main()
