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


if __name__ == "__main__":
    unittest.main()
