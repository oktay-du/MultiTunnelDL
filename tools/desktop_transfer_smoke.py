"""Opt-in Linux/Wine queue smoke test against an isolated loopback server."""

import json
import os
import subprocess
import sys
import tempfile
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path


def main():
    launcher = Path(sys.argv[1]).resolve()
    payload = bytes(range(256)) * 100
    hits = []

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *_):
            pass

        def do_GET(self):
            hits.append(self.path)
            self.send_response(200)
            self.send_header("Content-Length", str(len(payload)))
            self.end_headers()
            self.wfile.write(payload)

    with (
        tempfile.TemporaryDirectory(prefix="MTDL Test ") as folder,
        ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server,
    ):
        base = Path(folder)
        env = dict(
            os.environ,
            MULTITUNNELDL_DATA=str(base / "profile"),
            XDG_CONFIG_HOME=str(base / "config"),
            HOME=folder,
        )
        threading.Thread(target=server.serve_forever, daemon=True).start()
        url = f"http://localhost:{server.server_port}/example.bin"

        def call(*args, success=True):
            reply = subprocess.run(
                [launcher, "--cli", *args],
                env=env,
                capture_output=True,
                input=b"",
                timeout=120,
                check=False,
            )
            if not reply.stdout:
                raise RuntimeError(reply.stderr.decode(errors="replace")[:300])
            data = json.loads(reply.stdout)
            if reply.returncode != int(not success) or data["ok"] != success:
                raise RuntimeError((args[0], data.get("errorCode")))
            return data.get("result")

        try:
            caps = call("capabilities")
            assert caps["platform"] == "linux" and caps["runtime"] == "wine"
            call("add-via", "direct", url, success=False)
            assert not hits and (base / "profile").is_dir()
            call(
                "routing-safety",
                "unsafe",
                "--allow-public-ip",
                "--app-vpn-optional",
                "--physical-underlay",
            )
            call("add-via", "direct", url, success=False)
            call("direct-service", "http", "on", "--allow-public-ip")
            call("add-via", "direct", url)
            call("run")
            assert hits == ["/example.bin"]
            assert (
                base / "Downloads/MultiTunnelDL/example.bin"
            ).read_bytes() == payload
            call("routing-safety", "safe")
            call("add-via", "direct", url + "?off=1", success=False)
            assert len(hits) == 1
            print("PASS explicit Linux HTTP route, byte integrity and revocation")
        finally:
            server.shutdown()


if __name__ == "__main__":
    main()
