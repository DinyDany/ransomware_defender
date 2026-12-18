"""Repeated starts reuse only the matching workspace and preserve port owners."""
from __future__ import annotations

from contextlib import contextmanager, redirect_stderr, redirect_stdout
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import io
import json
import socket
import threading
import unittest
from unittest.mock import patch

from controller_identity import APPLICATION, PROTOCOL, workspace_id
from controller_launcher import ROOT, existing_controller, launch_controller


@contextmanager
def identity_server(payload, status=200, location=None):
    paths = []

    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            paths.append(self.path)
            body = json.dumps(payload).encode() if not isinstance(payload, bytes) else payload
            self.send_response(status)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(body)))
            if location:
                self.send_header("Location", location)
            self.end_headers()
            self.wfile.write(body)

        def log_message(self, *args):
            pass

    server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    try:
        yield server.server_address[1], paths
    finally:
        server.shutdown()
        server.server_close()
        thread.join(timeout=3)


class ControllerLauncherTests(unittest.TestCase):
    def identity(self, root=ROOT):
        return {"application": APPLICATION, "protocol": PROTOCOL, "workspace_id": workspace_id(root)}

    def test_second_start_opens_existing_controller_without_starting_another_server(self):
        with identity_server(self.identity()) as (port, _), patch("controller_launcher.serve_controller") as serve, \
                patch("controller_launcher.webbrowser.open") as browser, redirect_stdout(io.StringIO()) as output:
            self.assertEqual(launch_controller(port), 0)
            browser.assert_called_once_with(f"http://127.0.0.1:{port}")
            self.assertIn("már fut", output.getvalue())
            self.assertTrue(existing_controller(f"http://127.0.0.1:{port}"))
            browser.reset_mock()
            self.assertEqual(launch_controller(port, no_browser=True), 0)
            browser.assert_not_called()
            serve.assert_not_called()

    def test_other_workspace_is_not_reused_or_stopped(self):
        with identity_server(self.identity(ROOT.parent / "different-project")) as (port, _), \
                patch("controller_launcher.serve_controller") as serve, patch("controller_launcher.webbrowser.open") as browser, \
                redirect_stderr(io.StringIO()) as output:
            self.assertEqual(launch_controller(port), 2)
            self.assertIn("-Port", output.getvalue())
            browser.assert_not_called()
            serve.assert_not_called()
            # The original listener remains available.
            with socket.create_connection(("127.0.0.1", port), timeout=1):
                pass

    def test_malformed_identity_is_treated_as_an_unknown_service(self):
        with identity_server(b"not-json") as (port, _), redirect_stderr(io.StringIO()):
            self.assertEqual(launch_controller(port, no_browser=True), 2)

    def test_identity_probe_does_not_follow_redirects(self):
        with identity_server({}, status=302, location="/elsewhere") as (port, paths):
            self.assertFalse(existing_controller(f"http://127.0.0.1:{port}"))
            self.assertEqual(paths, ["/api/identity"])

    def test_first_start_keeps_the_reserved_socket_until_the_server_exits(self):
        with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as available:
            available.bind(("127.0.0.1", 0))
            port = available.getsockname()[1]

        def serve(listener, url, no_browser):
            self.assertEqual(listener.getsockname(), ("127.0.0.1", port))
            with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as competitor:
                with self.assertRaises(OSError):
                    competitor.bind(("127.0.0.1", port))

        with patch("controller_launcher.serve_controller", side_effect=serve) as server:
            self.assertEqual(launch_controller(port, no_browser=True), 0)
            server.assert_called_once()
        # A normal shutdown releases the port.
        with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as released:
            released.bind(("127.0.0.1", port))


if __name__ == "__main__":
    unittest.main()
