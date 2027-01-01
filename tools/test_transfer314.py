"""Test the extracted Windows CLI under Wine with disposable data and loopback HTTP."""

import json
import os
import re
import subprocess
import sys
import tempfile
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path


def windows(path: Path) -> str:
    return "Z:" + str(path.resolve()).replace("/", "\\")


def main() -> None:
    cli = Path(sys.argv[1]).resolve(strict=True)
    payload = bytes(range(251)) * 18000
    cut = 524288
    tag = '"fixture-v1"'
    hits: list[tuple[str, str, str]] = []

    replacement = payload[::-1]
    both = threading.Barrier(2)
    overlap = threading.Event()
    allow_changed = threading.Event()

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *_):
            pass

        def do_GET(self):
            interval = self.headers.get("Range", "")
            hits.append((self.path, interval, self.headers.get("If-Range", "")))
            match = re.fullmatch(r"bytes=(\d+)-(\d*)", interval)
            first, last = (
                (int(match[1]), int(match[2] or len(payload) - 1))
                if match
                else (0, len(payload) - 1)
            )
            body, etag, advertised = payload, tag, "bytes"
            if self.path == "/changed.bin" and allow_changed.is_set():
                body, etag = replacement, '"fixture-v2"'
                match, first, last = None, 0, len(body) - 1
            elif self.path == "/changed.bin" and interval:
                self.send_error(503)
                return
            if self.path in ("/a.bin", "/b.bin"):
                advertised = "none"
                try:
                    both.wait(timeout=25)
                    overlap.set()
                except threading.BrokenBarrierError:
                    pass
            if self.path == "/ignored.bin" and interval:
                match, first, last = None, 0, len(body) - 1
            self.send_response(206 if match else 200)
            if match:
                self.send_header(
                    "Content-Range", f"bytes {first}-{last}/{len(payload)}"
                )
            self.send_header("Accept-Ranges", advertised)
            self.send_header("ETag", etag)
            self.send_header("Content-Length", str(last - first + 1))
            self.end_headers()
            if (self.path == "/resume.bin" and len(hits) == 1) or (
                self.path == "/changed.bin" and not allow_changed.is_set()
            ):
                last = cut - 1
                self.close_connection = True
            try:
                self.wfile.write(body[first : last + 1])
            except (ConnectionResetError, BrokenPipeError):
                pass

    with (
        tempfile.TemporaryDirectory(prefix="MTDL 314 ") as tmp,
        ThreadingHTTPServer(("127.0.0.1", 0), Handler) as srv,
    ):
        base = Path(tmp)
        profile = base / "custom profile"
        downloads = base / "custom downloads"
        profile.mkdir()
        downloads.mkdir()
        env = dict(
            os.environ,
            MULTITUNNELDL_DATA=windows(profile),
            MULTITUNNELDL_LINUX_DOWNLOADS=windows(downloads),
        )
        url = f"http://127.0.0.1:{srv.server_port}/"
        thread = threading.Thread(target=srv.serve_forever, daemon=True)
        thread.start()

        def call(*args, success=True):
            result = subprocess.run(
                ["wine64", str(cli), *args],
                env=env,
                capture_output=True,
                check=False,
                input=b"",
                timeout=100,
            )
            data = json.loads(result.stdout)
            if data["ok"] != success or result.returncode != int(not success):
                raise ValueError((args[0], data.get("errorCode"), data.get("message")))
            return data.get("result")

        try:
            call("add-via", "direct", url + "resume.bin", success=False)
            assert not hits
            call(
                "routing-safety",
                "unsafe",
                "--allow-public-ip",
                "--app-vpn-optional",
                "--physical-underlay",
            )
            call("direct-service", "http", "on", "--allow-public-ip")
            for name, connections in [("resume", 1), ("pieces", 2)]:
                call("set", "http-connections", str(connections))
                call("add-via", "direct", url + name + ".bin")
                assert not any(h[0] == "/" + name + ".bin" for h in hits)
                call("run")
                if name == "resume" and not list(downloads.rglob("resume.bin")):
                    state = call("status")
                    job = state["jobs"][0]
                    assert any(
                        f.stat().st_size == cut for f in downloads.rglob("*.part")
                    )
                    call("job", "retry", str(job["id"]))
                    call("run")
                found = list(downloads.rglob(name + ".bin"))
                assert len(found) == 1 and found[0].read_bytes() == payload, (
                    name,
                    hits,
                )
            assert ("/resume.bin", f"bytes={cut}-", tag) in hits, hits
            n = len(payload) // 2
            for interval in (f"bytes=0-{n - 1}", f"bytes={n}-{len(payload) - 1}"):
                assert ("/pieces.bin", interval, tag) in hits, hits
            assert not list(downloads.rglob("*.part")) and list(
                profile.rglob("state.bin")
            )
            # Each call starts a separate CLI process. Include an uncommitted tail.
            call("set", "http-connections", "1")
            call("add-via", "direct", url + "changed.bin")
            call("run")
            partials = list(downloads.rglob("*.part"))
            assert len(partials) == 1 and partials[0].read_bytes() == payload[:cut], (
                hits
            )
            with partials[0].open("ab") as stream:
                stream.write(b"uncommitted")
            allow_changed.set()
            job = next(j for j in call("status")["jobs"] if "changed.bin" in j["url"])
            call("job", "retry", str(job["id"]))
            call("run")
            assert ("/changed.bin", f"bytes={cut}-", tag) in hits, hits
            assert [
                p.read_bytes() == replacement for p in downloads.rglob("changed.bin")
            ] == [True]
            call("set", "parallel", "2")
            call("set", "per-host", "2")
            call("set", "http-connections", "2")
            for filename in ("a.bin", "b.bin"):
                call("add-via", "direct", url + filename)
            call("run")
            assert overlap.is_set(), hits
            assert all(not r for p, r, _ in hits if p in ("/a.bin", "/b.bin"))
            call("add-via", "direct", url + "ignored.bin")
            call("run")
            assert any(p == "/ignored.bin" and r for p, r, _ in hits)
            for filename in ("a.bin", "b.bin", "ignored.bin"):
                assert [
                    p.read_bytes() == payload for p in downloads.rglob(filename)
                ] == [True]
            assert not list(downloads.rglob("*.part"))
            print(
                "PASS restarted changed ETag, uncommitted tail, parallel, no ranges, ignored ranges"
            )
            call("routing-safety", "safe")
            before = len(hits)
            call("add-via", "direct", url + "blocked.bin", success=False)
            assert before == len(hits)
            print(
                "PASS queue, interrupted body, If-Range resume, two ranges, custom paths, route revocation",
                hits,
            )
        finally:
            srv.shutdown()
            thread.join()


if __name__ == "__main__":
    main()
