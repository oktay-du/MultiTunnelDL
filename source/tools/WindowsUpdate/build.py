"""Build a private signed AV-WIN64-1 package. The key stays outside the work tree."""

import hashlib
import json
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

from cryptography.hazmat.primitives.asymmetric.ed25519 import Ed25519PrivateKey
from cryptography.hazmat.primitives.serialization import Encoding, PublicFormat

here = Path(__file__).resolve().parent
import re
import xml.etree.ElementTree as XML

release = XML.parse(here.parents[1] / "Directory.Build.props").findtext(".//Version")
if not release:
    raise ValueError("Missing desktop version")


def version(text):
    if not re.fullmatch(r"\d+\.\d+\.\d+", text):
        raise ValueError("Expected a numeric desktop version")
    return tuple(map(int, text.split(".")))


current = version(release)
refs, keyfile, bundle, olddir, output = (Path(x).resolve() for x in sys.argv[1:])
digest = lambda data: hashlib.sha256(data).hexdigest()
if (
    digest(refs.read_bytes())
    != "8a7e348538e7eb91351696911689f49e3d4f63f8bab517432bbe159b8b1104a2"
):
    raise ValueError("Unexpected reference assemblies")
key = Ed25519PrivateKey.from_private_bytes(keyfile.read_bytes())
if (
    key.public_key().public_bytes(Encoding.Raw, PublicFormat.Raw).hex()
    != (here / "public.hex").read_text().strip()
):
    raise ValueError("Signing key mismatch")
previous = set()
with zipfile.ZipFile(bundle) as z:
    if z.testzip() or not z.read("MultiTunnelDL/MultiTunnelDL starten.exe").startswith(
        b"MZ"
    ):
        raise ValueError("Invalid payload")
    deps = json.loads(z.read("MultiTunnelDL/dist/Windows/MultiTunnelDL.deps.json"))
    if "MultiTunnelDL/" + release not in deps["libraries"]:
        raise ValueError("Unexpected version")
for file, sha, prefix in [
    (
        "Matrix-0.8.36/MultiTunnelDL-0.8.36-Windows-x64.zip",
        "148fc049de4be84ae7578318fb2219b800452f7ee639627193b23d5a67c18cfa",
        "MultiTunnelDL/",
    ),
    (
        "Desktop-0.8.36/MultiTunnelDL-0.8.36-windows-x64.zip",
        "18e5e30292ea25e68f26e8e9f8abdc28cfcc1fa6702bdca4cd48a489552d3f32",
        "",
    ),
    (
        "Matrix-0.8.35/MultiTunnelDL-0.8.35-Windows-x64.zip",
        "6c0d3052007cb3ec41444d41163c6e709ae8acab788dbe00b61e1f0891ed6880",
        "MultiTunnelDL/",
    ),
    (
        "Matrix-0.8.34/MultiTunnelDL-0.8.34-Windows-x64.zip",
        "14383a4e293f39d0afd9b18b95cad8d361b3fd0433f938513aef84d2513624da",
        "MultiTunnelDL/",
    ),
    (
        "Startpaket-av1.5/MultiTunnelDL-Windows-x64-Start.zip",
        "71e2f3526eb5db4232a183253630bceaa1975a672bda89640bcef024513def43",
        "MultiTunnelDL/",
    ),
    (
        "Build-Pruefung-av1.5/MultiTunnelDL-0.8.33-av1.5-Windows.zip",
        "3757719dee1a8b616211f8e50f27151d434e2d31614fb71d4cf236f1e718b9ca",
        "Windows/",
    ),
]:
    archive = olddir / file
    if digest(archive.read_bytes()) != sha:
        raise ValueError("Unexpected baseline")
    with zipfile.ZipFile(archive) as z:
        for name in z.namelist():
            if name.startswith(prefix) and not name.endswith("/"):
                previous.add(
                    digest(z.read(name))
                    + "  "
                    + ("dist/" + name if prefix == "Windows/" else name[len(prefix) :])
                )
# Trust old program bytes only after verifying the entire prior signed installer.
# Desktop archives use Windows/ where classic installations use dist/Windows/.
prior_installers = [
    *olddir.glob("Matrix-*/mtdl-*-Matrix-Updater-*-win-x64.exe"),
    *olddir.glob("Matrix-*/MultiTunnelDL-*-x64.exe"),
]
for prior in sorted(prior_installers):
    v = prior.parent.name.removeprefix("Matrix-")
    if not (version("0.8.37") <= version(v) < current):
        continue
    data = prior.read_bytes()
    key.public_key().verify(data[-64:], data[-320:-64])
    if json.loads(data[-320:-64]) != {
        "format": "AV-WIN64-1",
        "app": "multitunneldl",
        "version": v,
        "sha256": digest(data[:-320]),
    }:
        raise ValueError("Unexpected previous installer: " + prior.name)
    with zipfile.ZipFile(prior) as z:
        for name in z.namelist():
            if not name.startswith("MultiTunnelDL/"):
                raise ValueError("Unexpected installer layout")
            path = name.removeprefix("MultiTunnelDL/")
            sha = digest(z.read(name))
            previous.add(sha + "  " + path)
            if path.startswith("dist/Windows/"):
                previous.add(sha + "  " + path[5:])
with tempfile.TemporaryDirectory() as d:
    temp = Path(d)
    libraries = []
    with zipfile.ZipFile(refs) as z:
        for lib in [
            "mscorlib",
            "System",
            "System.Core",
            "System.Windows.Forms",
            "System.IO.Compression",
            "System.Drawing",
        ]:
            dll = temp / (lib + ".dll")
            dll.write_bytes(z.read("build/.NETFramework/v4.8/" + dll.name))
            libraries.append("-r:" + str(dll))
    sdk = subprocess.check_output(["dotnet", "--version"], text=True).strip()
    row = next(
        r
        for r in subprocess.check_output(
            ["dotnet", "--list-sdks"], text=True
        ).splitlines()
        if r.startswith(sdk + " [")
    )
    csc = Path(row.split("[", 1)[1][:-1]) / sdk / "Roslyn/bincore/csc.dll"
    (temp / "previous").write_text("\n".join(sorted(previous)) + "\n")
    exe = temp / "Updater.exe"
    installer = (
        (here / "Installer.cs")
        .read_text()
        .replace("MultiTunnelDL   @VERSION@", "MultiTunnelDL   " + release)
    )
    if "MultiTunnelDL   " + release not in installer:
        raise ValueError("Missing installer version")
    (temp / "Installer.cs").write_text(installer)
    subprocess.run(
        [
            "dotnet",
            str(csc),
            "-nologo",
            "-nostdlib+",
            "-langversion:latest",
            "-platform:x64",
            "-target:winexe",
            "-o+",
            "-deterministic",
            "-warnaserror",
            "-resource:" + str(temp / "previous") + ",previous",
            "-resource:" + str(bundle) + ",app.zip",
            "-out:" + str(exe),
            *libraries,
            "Files.cs",
            str(temp / "Installer.cs"),
        ],
        cwd=here,
        check=True,
    )
    content = exe.read_bytes()
    message = (
        json.dumps(
            {
                "format": "AV-WIN64-1",
                "app": "multitunneldl",
                "version": release,
                "sha256": digest(content),
            },
            separators=(",", ":"),
        )
        .encode("ascii")
        .ljust(256)
    )
    signature = key.sign(message)
    key.public_key().verify(signature, message)
    payload = content + message + signature
    name = f"MultiTunnelDL-{release}-x64.exe"
    with (output / name).open("xb") as f:
        f.write(payload)
    print(name, len(payload), digest(payload))
