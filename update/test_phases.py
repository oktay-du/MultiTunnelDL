"""Invoke only the five reviewed no-start wrappers via a trusted pwsh."""

import hashlib
import json
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path


def check(test):
    if not test:
        raise RuntimeError("phase check failed")


def main(archive, pwsh):
    with tempfile.TemporaryDirectory(prefix="Handover test Ü ") as temp:
        base = Path(temp).resolve()
        root = base / "MultiTunnelDL"
        folder = root / "dist/Windows"
        folder.mkdir(parents=True)
        data = base / "Data"
        data.mkdir()
        stage = base / "Stage"
        (data / "state.bin").write_bytes(b"opaque")
        original = b'{"localDisabled":true,"onlineDisabled":true,"futureKey":42}'
        (data / "ai-privacy.json").write_bytes(original)
        names = ["InvokeUpdate", "Plan", "Stage", "Migrate", "Verify", "Rollback"]
        with zipfile.ZipFile(archive) as z:
            scripts = base / "package" / "update"
            scripts.mkdir(parents=True)
            for name in [n + ".ps1" for n in names] + ["adapter.py"]:
                content = z.read("update/" + name)
                check(content == (Path(__file__).parent / name).read_bytes())
                (scripts / name).write_bytes(content)
            listing = z.read("files.sha256")
            (scripts.parent / "files.sha256").write_bytes(listing)
            for n in z.namelist():
                if n.startswith("payload/dist/Windows/"):
                    (folder / Path(n).name).write_bytes(z.read(n))
            (folder / "Core.dll").write_bytes(b"prior")
            (folder / "Install-PlayerMFG.ps1").write_bytes(b"# previous installer")
        (folder / "MultiTunnelDL.Vision.dll").write_bytes(
            (
                Path(__file__).resolve().parents[1]
                / "src/Core/MultiTunnelDL.Vision.dll"
            ).read_bytes()
        )
        sha = hashlib.sha256(archive.read_bytes()).hexdigest()
        args = [
            "-InstallRoot",
            str(root),
            "-StageRoot",
            str(stage),
            "-DataRoot",
            str(data),
            "-PythonExe",
            sys.executable,
            "-Archive",
            str(archive),
            "-ArchiveSha256",
            sha,
        ]
        key = hashlib.sha256(listing).hexdigest()
        receipt = None
        for phase in [
            "BadHash",
            "Plan",
            "Stage",
            "Migrate",
            "Migrate",
            "Verify",
            "Rollback",
            "Closed",
        ]:
            negative = phase in ("BadHash", "Closed")
            script = {"BadHash": "Plan", "Closed": "Verify"}.get(phase, phase)
            params = [
                str(pwsh),
                "-NoProfile",
                "-NonInteractive",
                "-File",
                str(scripts / (script + ".ps1")),
                *args,
                "-FilesSha256",
                "a" * 64 if phase == "BadHash" else key,
            ]
            if receipt:
                params += ["-Receipt", receipt]
            r = subprocess.run(params, capture_output=True, timeout=60, check=False)
            if not r.stdout:
                raise RuntimeError(r.stderr.decode(errors="replace")[:300])
            report = json.loads(r.stdout)
            print(phase, report["status"], report["conflicts"], flush=True)
            check(
                r.returncode == int(negative)
                and report["ok"] != negative
                and not report["installation_ready"]
            )
            if phase == "Stage":
                receipt = report["receipt"]
            if phase == "Migrate":
                check(
                    (stage / "candidate/windows/Install-PlayerMFG.ps1").read_bytes()
                    == (
                        Path(__file__).resolve().parents[1] / "Install-PlayerMFG.ps1"
                    ).read_bytes()
                )
            if phase == "Rollback":
                check(
                    (stage / "restored/windows/Install-PlayerMFG.ps1").read_bytes()
                    == b"# previous installer"
                )
                check((stage / "restored/windows/Core.dll").read_bytes() == b"prior")
            check((folder / "Core.dll").read_bytes() == b"prior")
            check((data / "ai-privacy.json").read_bytes() == original)
            check((data / "state.bin").read_bytes() == b"opaque")


if __name__ == "__main__":
    main(Path(sys.argv[1]).resolve(), Path(sys.argv[2]).resolve())
