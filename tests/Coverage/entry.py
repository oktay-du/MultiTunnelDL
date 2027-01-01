"""No host shells or remote calls. Exercise the process boundary of the recovery worker."""

import json
import subprocess
import sys
from pathlib import Path

folder = Path(sys.argv[1])
cmd = ["dotnet", str(folder / "multitunneldl-recovery.dll")]
for value in ("", "null", "{", "[]", "0", "X" * 1048577):
    run = subprocess.run(
        cmd, capture_output=True, text=True, input=value, timeout=20, check=False
    )
    assert run.returncode == 1 and not run.stderr, (run.returncode, run.stderr[:100])
    reply = json.loads(run.stdout)
    assert reply["port"] == 0 and not reply.get("password") and reply["error"]
run = subprocess.run(
    cmd + ["--unknown"],
    input="",
    text=True,
    capture_output=True,
    timeout=20,
    check=False,
)
assert run.returncode == 1 and not run.stdout and not run.stderr
print("PASS 7 rejected Recovery requests and arguments")
