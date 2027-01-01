"""Opt-in local capability check. No prompts, file contents or account details."""

import argparse
import http.client
import io
import json
import select
import shutil
import socket
import sys
import sysconfig
import time


def neural(connection=http.client.HTTPConnection, *, cancel=None, timeout=2):
    if (cancel is not None and cancel.is_set()) or not 0 < timeout <= 2:
        return False
    client = connection("127.0.0.1", 18092, timeout=timeout)
    deadline = time.monotonic() + timeout

    class Interruptible(io.RawIOBase):
        def __init__(self, sock):
            self.sock = sock
            self.raw = sock.makefile("rb", buffering=0)

        def readable(self):
            return True

        def readinto(self, buffer):
            while True:
                left = deadline - time.monotonic()
                if left <= 0 or (cancel is not None and cancel.is_set()):
                    raise TimeoutError
                if select.select([self.sock], [], [], min(left, 0.04))[0]:
                    return self.raw.readinto(buffer)

        def close(self):
            self.raw.close()
            super().close()

    class Reader:
        def __init__(self, sock):
            self.sock = sock

        def makefile(self, mode):
            return io.BufferedReader(Interruptible(self.sock))

    response = None
    try:
        client.request("GET", "/v1/models")
        if isinstance(client.sock, socket.socket):
            # Keep HTTP status, framing and chunk decoding in http.client.
            # Poll the socket so cancellation also works on Windows/Wine.
            client.response_class = lambda sock, *a, **kw: http.client.HTTPResponse(
                Reader(sock), *a, **kw
            )
        response = client.getresponse()
        if response.status != 200:
            return False
        raw = response.read(65537)
        if (
            len(raw) > 65536
            or time.monotonic() >= deadline
            or (cancel is not None and cancel.is_set())
        ):
            return False
        data = json.loads(raw)
        return (
            isinstance(data, dict)
            and isinstance(data.get("data"), list)
            and any(
                isinstance(x, dict) and isinstance(x.get("id"), str) and x["id"].strip()
                for x in data["data"]
            )
        )
    except (ValueError, RecursionError, OSError, http.client.HTTPException):
        return False
    finally:
        if response is not None:
            response.close()
        client.close()


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--probe-neuralsplice", action="store_true")
    args = parser.parse_args()
    print(
        json.dumps(
            {
                "runtime": sys.version.split()[0],
                "abi": sysconfig.get_platform(),
                "gil": sys._is_gil_enabled(),
                "jit": sys._jit.is_enabled(),
                "on_path": {
                    tool: bool(shutil.which(tool))
                    for tool in ("ffmpeg", "yt-dlp", "aria2c")
                },
                "openai_models": neural() if args.probe_neuralsplice else None,
            }
        )
    )
