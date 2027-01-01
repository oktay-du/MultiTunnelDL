"""Create the private Windows start ZIP after publishing the four x64 programs."""

import argparse
import hashlib
import subprocess
import tempfile
import xml.etree.ElementTree as XML
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent
WIN = ROOT / "dist/Windows"
ARCHIVE = "c4ff051b5abe355aa58f22ef4328535a95210cf03bce93210122185c74184f09"
REFS = "8a7e348538e7eb91351696911689f49e3d4f63f8bab517432bbe159b8b1104a2"
MANIFEST = "5e8f4cc0c41c6a38cd1781dc7331855c550842e8f9bd00214c3ceba94b0112d4"


def check(file, expected):
    if hashlib.sha256(file.read_bytes()).hexdigest() != expected:
        raise ValueError(f"Prüfsumme falsch für {file.name}")


def build(refs, target, desktop=None, desktop_sha256=None):
    check(refs, REFS)
    check(HERE / "Medien-x64.zip", ARCHIVE)
    check(HERE / "runtime.sha256", MANIFEST)
    extras = {}
    if desktop:
        # Only accept the reviewed desktop release, never an installed user tree.
        check(
            desktop,
            desktop_sha256
            or "8ff730b7aaa30000857126d03a70fca55aaffaa22cf83e4eab6862946ad575ab",
        )
        with ZipFile(desktop) as z:
            files = {n[8:]: z.read(n) for n in z.namelist() if n.startswith("Windows/")}
            extras = {n: z.read(n) for n in ("Start.cmd", "docs/native-licenses.md")}
    else:
        names = [
            "Acornima.dll",
            "BouncyCastle.Cryptography.dll",
            "Core.dll",
            "Jint.dll",
            "QRCoder.dll",
            "Renci.SshNet.dll",
            "SharpCompress.dll",
            "Microsoft.Extensions.DependencyInjection.Abstractions.dll",
            "Microsoft.Extensions.Logging.Abstractions.dll",
            "MultiTunnelDL.Vision.dll",
            "libsodium.dll",
            "vcruntime140.dll",
            "multitunneldl-api.staticwebassets.endpoints.json",
            "web.config",
            "LICENSE",
            "THIRD_PARTY.md",
            "hyperclix.txt",
            "libsodium.txt",
        ]
        for app in (
            "MultiTunnelDL",
            "multitunneldl-api",
            "multitunneldl-cli",
            "multitunneldl-recovery",
        ):
            names.extend(
                app + s for s in (".exe", ".dll", ".deps.json", ".runtimeconfig.json")
            )
        files = {name: (WIN / name).read_bytes() for name in names}
        for name in ("Install-WebRTC.ps1", "licenses/libdatachannel.txt"):
            files[name] = (ROOT / name).read_bytes()
    for name in ("STEUERUNG.md", "GPU-PLANUNG.md"):
        files[name] = (ROOT / name).read_bytes()
    with ZipFile(HERE / "Medien-x64.zip") as z:
        for name in z.namelist():
            if name in files and files[name] != z.read(name):
                raise ValueError(f"Konflikt mit lokaler Komponente {name}")
            files[name] = z.read(name)
    with tempfile.TemporaryDirectory() as temp:
        temp = Path(temp)
        sdk = subprocess.check_output(["dotnet", "--version"], text=True).strip()
        row = next(
            line
            for line in subprocess.check_output(
                ["dotnet", "--list-sdks"], text=True
            ).splitlines()
            if line.startswith(sdk + " [")
        )
        csc = Path(row.split("[", 1)[1][:-1]) / sdk / "Roslyn/bincore/csc.dll"
        exe = temp / "MultiTunnelDL starten.exe"
        libraries = []
        with ZipFile(refs) as z:
            for lib in [
                "mscorlib",
                "System",
                "System.Core",
                "System.Windows.Forms",
                "System.Net.Http",
                "System.IO.Compression",
                "System.Drawing",
            ]:
                path = temp / (lib + ".dll")
                path.write_bytes(z.read("build/.NETFramework/v4.8/" + path.name))
                libraries.append("-r:" + str(path))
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
                "-resource:runtime.sha256,runtime.sha256",
                "-out:" + str(exe),
                *libraries,
                "Start.cs",
                "Runtime.cs",
            ],
            cwd=HERE,
            check=True,
        )
        entries = {"MultiTunnelDL/" + exe.name: exe.read_bytes()}
        entries.update({"MultiTunnelDL/" + name: data for name, data in extras.items()})
        entries.update(
            {"MultiTunnelDL/dist/Windows/" + name: data for name, data in files.items()}
        )
        entries["MultiTunnelDL/Liesmich.txt"] = (
            (HERE / "Liesmich.txt")
            .read_bytes()
            .replace(
                b"@VERSION@",
                XML.parse(ROOT / "Directory.Build.props")
                .findtext(".//Version")
                .encode("ascii"),
            )
        )
        with ZipFile(target, "x") as z:
            for name, data in sorted(entries.items()):
                z.writestr(
                    ZipInfo(name, (2026, 12, 28, 0, 0, 0)),
                    data,
                    compress_type=ZIP_DEFLATED,
                    compresslevel=4,
                )
        with ZipFile(target) as z:
            if z.testzip() or any(
                z.read(name) != data for name, data in entries.items()
            ):
                raise ValueError("Archive review failed")
        print(
            target,
            len(entries),
            target.stat().st_size,
            hashlib.sha256(target.read_bytes()).hexdigest(),
        )


if __name__ == "__main__":
    p = argparse.ArgumentParser()
    p.add_argument(
        "refs",
        type=Path,
        help="Microsoft.NETFramework.ReferenceAssemblies.net48.1.0.3.nupkg",
    )
    p.add_argument("target", type=Path, help="New target ZIP")
    p.add_argument(
        "--desktop",
        type=Path,
        help="Verified paired Windows package with local runtime",
    )
    p.add_argument("--desktop-sha256", help="Digest from the validated release pair")
    opts = p.parse_args()
    build(opts.refs, opts.target, opts.desktop, opts.desktop_sha256)
