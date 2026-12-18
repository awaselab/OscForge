import argparse
import json
import threading
import unittest
from http.server import ThreadingHTTPServer
from urllib.error import HTTPError
from urllib.request import urlopen

from tools.oscquery_test_receiver import create_handler, local_ipv4, port_number, service_name


class ReceiverTest(unittest.TestCase):
    def test_host_info_and_unknown_path(self):
        server = ThreadingHTTPServer(("127.0.0.1", 0), create_handler("Test", "192.168.10.6", 19000))
        thread = threading.Thread(target=server.serve_forever)
        thread.start()
        try:
            url = f"http://127.0.0.1:{server.server_port}"
            with urlopen(url + "/?HOST_INFO") as response:
                self.assertEqual(json.load(response), {
                    "NAME": "Test",
                    "OSC_IP": "192.168.10.6",
                    "OSC_PORT": 19000,
                    "OSC_TRANSPORT": "UDP",
                    "EXTENSIONS": {},
                })
            with self.assertRaises(HTTPError) as error:
                urlopen(url + "/missing")
            self.assertEqual(error.exception.code, 404)
        finally:
            server.shutdown()
            thread.join()
            server.server_close()

    def test_rejects_bad_addresses_ports_and_names(self):
        for value in ("127.0.0.1", "0.0.0.0", "not-an-address"):
            with self.subTest(address=value), self.assertRaises(argparse.ArgumentTypeError):
                local_ipv4(value)
        for value in ("0", "65536", "bad"):
            with self.subTest(port=value), self.assertRaises(argparse.ArgumentTypeError):
                port_number(value)
        for value in ("", "a.b", "a" * 64):
            with self.subTest(name=value), self.assertRaises(argparse.ArgumentTypeError):
                service_name(value)


if __name__ == "__main__":
    unittest.main()
