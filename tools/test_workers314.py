"""Windows CPython smoke test for the actual embedded media loop, using a synthetic provider."""

import json
import os
import subprocess
import sys
import tempfile
from pathlib import Path


def main() -> None:
    root = Path(__file__).resolve().parents[1] / "src" / "Core"
    server = (
        (root / "LocalAiMedia.cs")
        .read_text()
        .split('const string server="""')[1]
        .split('"""')[0]
    )
    probe = (
        (root / "PythonWorker.cs")
        .read_text()
        .split('const string Probe = """')[1]
        .split('"""')[0]
    )
    if sys.platform != "win32":
        raise SystemExit("Windows CPython required")
    with tempfile.TemporaryDirectory() as name:
        home = Path(name)
        provider = home / "run.py"
        provider.write_text("""
import json,sys
from pathlib import Path
def main(cache,action,*args):
    with (Path(cache)/'calls.jsonl').open('a') as f:
        print(json.dumps([action,*args,sys._jit.is_enabled(),sys._is_gil_enabled()]),file=f)
""")
        for action in ("speech", "cutout", "scale", "erase"):
            rows = []
            for mode in ("1", "0"):
                env = {
                    k: v
                    for k, v in os.environ.items()
                    if not k.upper().startswith("PYTHON")
                }
                env["PYTHON_JIT"] = mode
                reply = subprocess.run(
                    [
                        sys.executable,
                        "-sP",
                        "-B",
                        "-X",
                        "utf8",
                        "-c",
                        probe + "\n" + server,
                        str(provider),
                        str(home),
                        action,
                    ],
                    cwd=home,
                    env=env,
                    capture_output=True,
                    text=True,
                    timeout=45,
                    check=True,
                    input='["first"]\n["second"]\n',
                )
                assert reply.stdout.splitlines() == ['"ok"', '"ok"']
                rows.extend(
                    [[action, arg, mode == "1", True] for arg in ("first", "second")]
                )
            assert [
                json.loads(row)
                for row in (home / "calls.jsonl").read_text().splitlines()
            ] == rows
            (home / "calls.jsonl").unlink()
            print("PASS", action, "simulated media host, two messages per JIT mode")


if __name__ == "__main__":
    main()
