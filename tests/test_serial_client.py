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


if __name__ == "__main__":
    unittest.main()
