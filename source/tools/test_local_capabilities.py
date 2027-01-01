"""Contract checks without external services."""

import runpy
import threading
import time
import unittest
from http.client import HTTPConnection
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from unittest.mock import Mock, call

neural = runpy.run_path(str(Path(__file__).with_name("local_capabilities.py")))[
    "neural"
]


class Loopback(unittest.TestCase):
    def test_metadata_only(self):
        for status, body, ok in [
            (200, b'{"data":[{"id":"local"}]}', True),
            (302, b"{}", False),
            (200, b'{"data":[]}', False),
            (200, b'{"data":[{"id":" "}]}', False),
            (200, b"x" * 65537, False),
            (200, b"{", False),
        ]:
            with self.subTest(status=status, size=len(body)):
                factory = Mock()
                client = factory.return_value
                response = client.getresponse.return_value
                response.status = status
                response.read.return_value = body
                self.assertEqual(neural(factory), ok)
                factory.assert_called_once_with("127.0.0.1", 18092, timeout=2)
                self.assertEqual(
                    client.request.call_args_list, [call("GET", "/v1/models")]
                )
                client.close.assert_called_once()

    def test_offline(self):
        factory = Mock()
        factory.return_value.request.side_effect = TimeoutError()
        self.assertFalse(neural(factory))
        factory.return_value.close.assert_called_once()


class RealLoopback(unittest.TestCase):
    def setUp(self):
        self.seen = []
        self.received = threading.Event()
        self.release = threading.Event()
        case = self

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, *args):
                pass

            def do_GET(self):
                case.seen.append((self.command, self.path, dict(self.headers)))
                self.send_response(case.status)
                self.send_header("Location", "http://127.0.0.1:1/forbidden")
                self.end_headers()
                self.wfile.flush()
                case.received.set()
                if case.hold:
                    case.release.wait(3)
                    return
                self.wfile.write(case.body)

        self.body = b'{"data":[{"id":"fixture"}]}'
        self.status = 200
        self.hold = False
        self.server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.thread = threading.Thread(
            target=self.server.serve_forever, args=(0.02,), daemon=True
        )
        self.thread.start()
        self.addCleanup(self.server.server_close)
        self.addCleanup(self.server.shutdown)
        self.addCleanup(self.release.set)

    def connect(self, host, port, **kw):
        self.assertEqual((host, port), ("127.0.0.1", 18092))
        return HTTPConnection(host, self.server.server_port, **kw)

    def test_exact_anonymous_get(self):
        self.assertTrue(neural(self.connect))
        self.assertEqual(
            self.seen,
            [
                (
                    "GET",
                    "/v1/models",
                    {
                        "Host": f"127.0.0.1:{self.server.server_port}",
                        "Accept-Encoding": "identity",
                    },
                )
            ],
        )

    def test_bad_json(self):
        self.body = b'{"data":'
        self.assertFalse(neural(self.connect))
        self.assertEqual(len(self.seen), 1)

    def test_redirect(self):
        self.status = 302
        self.assertFalse(neural(self.connect))
        self.assertEqual(len(self.seen), 1)

    def test_server_off(self):
        self.server.shutdown()
        self.server.server_close()
        self.assertFalse(neural(self.connect))
        self.assertFalse(self.seen)

    def test_timeout(self):
        self.hold = True
        started = time.monotonic()
        self.assertFalse(neural(self.connect, timeout=0.25))
        self.assertTrue(self.received.is_set())
        self.assertLess(time.monotonic() - started, 1.5)

    def test_cancel_before_connect(self):
        stop = threading.Event()
        stop.set()
        self.assertFalse(neural(self.connect, cancel=stop))
        self.assertFalse(self.seen)

    def test_cancel_blocked_body(self):
        self.hold = True
        started = time.monotonic()
        self.assertFalse(neural(self.connect, cancel=self.received))
        self.assertTrue(self.received.is_set())
        self.assertLess(time.monotonic() - started, 1.5)


if __name__ == "__main__":
    unittest.main()
