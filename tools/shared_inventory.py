import hashlib
import json
import os
import re
import shutil
import subprocess
import zipfile
from pathlib import Path

base = Path(__file__).resolve().parents[1] / "packaging"
drive = Path(os.environ["WINEPREFIX"]) / "drive_c"
engine = Path(os.environ["T"]) / "engine/SharedSetup.exe"


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


if digest(engine) != "ae4ee28c659efdd6b86be05d7963a298085c35e5c28c849826bf063a462ddeeb":
    raise ValueError("engine")
a = []
for i, (name, pin) in enumerate(
    json.loads((base / "history.json").read_bytes()).items()
):
    path = Path(os.environ["MTDL_HISTORY"]) / name
    if digest(path) != pin:
        raise ValueError(name)
    if path.suffix == ".exe":
        from cryptography.hazmat.primitives.asymmetric.ed25519 import Ed25519PublicKey

        key = Ed25519PublicKey.from_public_bytes(
            bytes.fromhex(
                (base.parent / "tools/WindowsUpdate/public.hex").read_text().strip()
            )
        )
        data = path.read_bytes()
        key.verify(data[-64:], data[-320:-64])
        if json.loads(data[-320:-64]) != {
            "format": "AV-WIN64-1",
            "app": "multitunneldl",
            "version": path.parent.name.removeprefix("Matrix-"),
            "sha256": hashlib.sha256(data[:-320]).hexdigest(),
        }:
            raise ValueError("Invalid signed history")
    dst = drive / ("verified" + str(i))
    dst.mkdir()
    with zipfile.ZipFile(path) as z:
        for f in z.namelist():
            if f.endswith("/"):
                continue
            t = dst / f.removeprefix("MultiTunnelDL/")
            if not t.resolve().is_relative_to(dst):
                raise ValueError(f)
            t.parent.mkdir(exist_ok=True, parents=True)
            with t.open("xb") as out:
                out.write(z.read(f))
    profile = json.loads((base / "multitunneldl.json").read_bytes())
    profile["Entry"] = (
        "MultiTunnelDL starten.exe"
        if (dst / "MultiTunnelDL starten.exe").exists()
        else "Windows/MultiTunnelDL.exe"
    )
    profile["Version"] = (re.findall(r"0\.8\.\d+", name) or ["0.8.33"])[0]
    profile["Licenses"] = [
        f.relative_to(dst).as_posix()
        for f in dst.rglob("*")
        if f.is_file() and "license" in f.name.lower()
    ]
    print(i, name, profile["Entry"], len(profile["Licenses"]), flush=True)
    (drive / "prior.json").write_text(json.dumps(profile))
    subprocess.run(
        [
            "wine64",
            str(engine),
            "--inventory",
            r"C:\prior.json",
            "C:\\" + dst.name,
            r"C:\inv.json",
        ],
        check=True,
    )
    obj = json.loads((drive / "inv.json").read_bytes())
    a.extend(obj if isinstance(obj, list) else [obj])
    (drive / "inv.json").unlink()
    if i not in (4, 5, 10, 11, 12):
        shutil.rmtree(dst)
(base / "baseline.json").write_text(
    json.dumps(a, separators=(",", ":"), sort_keys=True)
)
