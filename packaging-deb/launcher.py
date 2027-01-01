#!/usr/bin/python3 -I
"""Use the installed payload. No elevated setup or system service at first launch."""

import os
import sys
from pathlib import Path

sys.dont_write_bytecode = True
os.umask(0o077)
args = sys.argv[1:] or ["commands"]
data = Path(__file__).resolve().parents[1] / "lib" / "multitunneldl"

import argparse
import json
import subprocess

if args in (["-h"], ["--help"]):
    print(
        "multitunneldl commands | mcp | schema | capabilities\n"
        "multitunneldl download (--direct | --proxy URI) [--folder DIR] < url.txt\n"
        "multitunneldl playlist-preview - < channels.m3u\n"
        "multitunneldl search-text-preview QUERY\n"
        "Use the Debian package manager for updates. Windows setup is unavailable."
    )
    raise SystemExit(0)
if args == ["commands"]:
    native = subprocess.check_output(
        [str(data / "multitunneldl-cli"), "schema"], text=True
    )
    schema = json.loads(native)
    schema["operations"] = [
        o
        for o in schema["operations"]
        if not o.get("cli", "").startswith("app.update.")
    ]
    schema["operations"].append(
        {
            "cli": "download",
            "mcp": None,
            "input": "--direct or --proxy URI, optional --folder DIR, HTTP(S) URL on stdin",
        }
    )
    print(json.dumps(schema, indent=2))
    raise SystemExit(0)
if args[0] != "download":
    cli = data / "multitunneldl-cli"
    os.execv(cli, [str(cli), *args])

parser = argparse.ArgumentParser(
    prog="multitunneldl download",
    description="Read one HTTP(S) URL from standard input. No direct fallback on proxy errors.",
)
route = parser.add_mutually_exclusive_group(required=True)
route.add_argument("--direct", action="store_true")
route.add_argument(
    "--proxy", metavar="PROXY", help="HTTP or SOCKS5 proxy with numeric host and port"
)
parser.add_argument("--folder", type=Path, default=Path.home() / "Downloads")
parser.add_argument("--connections", type=int, default=1, choices=range(1, 9))
parser.add_argument("--limit", type=int, default=0)
job = parser.parse_args(args[1:])
url = sys.stdin.readline(8194).strip()
if not url or len(url) > 8192:
    parser.error("Supply one URL via stdin")
payload = dict(
    url=url,
    folder=str(job.folder.resolve()),
    route="direct" if job.direct else "proxy",
    proxy=job.proxy,
    limit=job.limit,
    connections=job.connections,
)
# Keep the transfer control pipe open until completion. EOF cancels a running job.
with subprocess.Popen(
    [str(data / "multitunneldl-transfer")], stdin=subprocess.PIPE, text=True
) as child:
    child.stdin.write(json.dumps(payload) + "\n")
    child.stdin.flush()
    try:
        raise SystemExit(child.wait())
    except KeyboardInterrupt:
        child.stdin.close()
        raise SystemExit(130)
