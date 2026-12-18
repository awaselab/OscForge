"""Advertise a simple OSCQuery service and print received OSC packets."""

from __future__ import annotations

import argparse
import ipaddress
import json
import socket
import sys
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlsplit

from pythonosc.osc_packet import OscPacket, ParseError
from zeroconf import IPVersion, ServiceInfo, Zeroconf

SERVICE_TYPE = "_oscjson._tcp.local."


def port_number(value: str) -> int:
    try:
        port = int(value)
    except ValueError as exc:
        raise argparse.ArgumentTypeError("port must be an integer") from exc
    if not 1 <= port <= 65535:
        raise argparse.ArgumentTypeError("port must be between 1 and 65535")
    return port


def local_ipv4(value: str) -> ipaddress.IPv4Address:
    try:
        address = ipaddress.IPv4Address(value)
    except ipaddress.AddressValueError as exc:
        raise argparse.ArgumentTypeError("expected an IPv4 address") from exc
    if address.is_loopback or address.is_unspecified or address.is_multicast:
        raise argparse.ArgumentTypeError("use this computer's LAN IPv4 address")
    return address


def service_name(value: str) -> str:
    if not value or len(value.encode("utf-8")) > 63 or any(c in value for c in ".\0\r\n"):
        raise argparse.ArgumentTypeError("name must be 1–63 UTF-8 bytes without dots or control characters")
    return value


def create_handler(name: str, address: str, osc_port: int) -> type[BaseHTTPRequestHandler]:
    host_info = {
        "NAME": name,
        "OSC_IP": address,
        "OSC_PORT": osc_port,
        "OSC_TRANSPORT": "UDP",
        "EXTENSIONS": {},
    }

    class Handler(BaseHTTPRequestHandler):
        def do_GET(self) -> None:
            request = urlsplit(self.path)
            if request.path != "/":
                self.send_error(404)
                return
            data = host_info if "HOST_INFO" in parse_qs(request.query, keep_blank_values=True) else {
                "FULL_PATH": "/",
                "CONTENTS": {},
            }
            body = json.dumps(data).encode("utf-8")
            self.send_response(200)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

        def log_message(self, format: str, *args: object) -> None:
            print(f"HTTP {self.client_address[0]} {format % args}", flush=True)

    return Handler


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--ip", required=True, type=local_ipv4, help="LAN IPv4 address of this computer")
    parser.add_argument("--name", type=service_name, default="OscForge-Test")
    parser.add_argument("--http-port", type=port_number, default=18080)
    parser.add_argument("--osc-port", type=port_number, default=19000)
    args = parser.parse_args()

    address = str(args.ip)
    info = ServiceInfo(
        SERVICE_TYPE,
        f"{args.name}.{SERVICE_TYPE}",
        addresses=[args.ip.packed],
        port=args.http_port,
        properties={b"txtvers": b"1"},
        server="oscforge-test.local.",
    )
    try:
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as udp:
            udp.bind((address, args.osc_port))
            udp.settimeout(0.5)
            with ThreadingHTTPServer((address, args.http_port), create_handler(args.name, address, args.osc_port)) as http:
                thread = threading.Thread(target=http.serve_forever, daemon=True)
                thread.start()
                try:
                    with Zeroconf(interfaces=[address], ip_version=IPVersion.V4Only) as zeroconf:
                        zeroconf.register_service(info)
                        try:
                            print(f"OSCQuery: {args.name} at http://{address}:{args.http_port}/?HOST_INFO", flush=True)
                            print(f"OSC UDP: {address}:{args.osc_port} (Ctrl+C to stop)", flush=True)
                            while True:
                                try:
                                    data, sender = udp.recvfrom(65535)
                                except socket.timeout:
                                    continue
                                try:
                                    packet = OscPacket(data)
                                except ParseError as exc:
                                    print(f"Invalid OSC packet from {sender}: {exc}", file=sys.stderr, flush=True)
                                    continue
                                for timed_message in packet.messages:
                                    message = timed_message.message
                                    print(f"OSC {sender[0]}:{sender[1]} {message.address} {message.params}", flush=True)
                        finally:
                            zeroconf.unregister_service(info)
                finally:
                    http.shutdown()
                    thread.join()
    except KeyboardInterrupt:
        return 0
    except (OSError, ValueError) as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
