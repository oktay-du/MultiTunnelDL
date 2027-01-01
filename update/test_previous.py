"""Exercise the adapter CLI against a private prior build in an isolated directory."""

import hashlib
import json
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path


def check(ok):
    if not ok:
        raise RuntimeError("previous build verification failed")


def sha(p):
    return hashlib.sha256(p.read_bytes()).hexdigest()


def verify(archive, previous, pinned):
    check(sha(previous) == pinned)
    base = archive.parent
    with tempfile.TemporaryDirectory(prefix="Checking the pre-version version ") as tmp:
        tmp = Path(tmp).resolve()
        root = tmp / "Program in Windows"
        data = tmp / "Users Separately"
        binaries = root / "dist" / "Windows"
        binaries.mkdir(parents=True)
        data.mkdir()
        with zipfile.ZipFile(previous) as z:
            for item in z.infolist():
                parts = item.filename.split("/")
                check(
                    parts[0] == "Windows"
                    and all(
                        p not in ("", ".", "..") and ":" not in p and "\\" not in p
                        for p in parts
                    )
                )
                dst = root / "dist" / item.filename
                dst.parent.mkdir(exist_ok=True, parents=True)
                with dst.open("xb") as f:
                    f.write(z.read(item))
        (data / "state.bin").write_bytes(b"opaque data fixture")
        (data / "ai-privacy.json").write_bytes(
            b'{"onlineDisabled":true,"localDisabled":false,"custom":"keep"}'
        )
        links = tmp / "links.json"
        links.write_text(
            json.dumps(
                {
                    "production": {
                        "target": str(binaries / "MultiTunnelDL.exe"),
                        "cwd": str(binaries),
                        "args": [],
                    },
                    "hermes": {
                        "target": str(binaries / "multitunneldl-cli.exe"),
                        "cwd": str(root),
                        "args": ["hermes-local"],
                    },
                    "data_root": str(data),
                }
            ),
            encoding="utf-8",
        )

        def snapshot():
            return {
                p.relative_to(tmp): sha(p)
                for d in [root, data]
                for p in d.rglob("*")
                if p.is_file()
            }

        start = snapshot()
        common = [
            "--root",
            str(root),
            "--stage",
            str(tmp / "Staging"),
            "--data",
            str(data),
            "--archive",
            str(archive),
            "--sha256",
            sha(archive),
            "--bindings",
            str(links),
        ]
        receipt = None
        for phase, status in [
            ("plan", "planned"),
            ("stage", "staged"),
            ("migrate", "migrated_copy"),
            ("migrate", "migrated_copy"),
            ("verify", "verified_staging"),
            ("apply", "installed_stopped"),
            ("verify", "verified_installed"),
            ("rollback", "restored_stopped"),
        ]:
            cmd = [sys.executable, "-ISB", str(base / "adapter.py"), phase, *common]
            if phase in ("apply", "rollback"):
                cmd += ["--confirm-stopped", "--confirm-prerequisites"]
            if receipt:
                cmd += ["--receipt", receipt]
            result = subprocess.run(cmd, capture_output=True, timeout=60, check=False)
            report = json.loads(result.stdout)
            check(
                result.returncode == 0
                and report["status"] == status
                and report["started"] is False
            )
            check(str(tmp) not in str(report))
            if receipt:
                check(report["receipt"] == receipt)
            receipt = report["receipt"]
            if phase == "apply":
                check(
                    snapshot() != start
                    and sha(data / "state.bin")
                    == start[(data / "state.bin").relative_to(tmp)]
                )
            if status not in ("verified_installed", "installed_stopped"):
                check(snapshot() == start)
            print("OK", phase, status)


if __name__ == "__main__":
    verify(Path(sys.argv[1]).resolve(), Path(sys.argv[2]).resolve(), sys.argv[3])
