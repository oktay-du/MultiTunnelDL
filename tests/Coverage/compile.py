"""Compile isolated instrumentable copies. Do not change release outputs or signing keys."""

import hashlib
import shutil
import subprocess
import sys
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
OUT = Path(sys.argv[1]).resolve()
OUT.mkdir(parents=True, exist_ok=True)
TOOLS = ROOT / "tools"
refs = Path(sys.argv[2])
if (
    hashlib.sha256(refs.read_bytes()).hexdigest()
    != "8a7e348538e7eb91351696911689f49e3d4f63f8bab517432bbe159b8b1104a2"
):
    raise ValueError("Wrong .NET 4.8 reference package")
sdk = subprocess.check_output(["dotnet", "--version"], text=True).strip()
line = next(
    s
    for s in subprocess.check_output(["dotnet", "--list-sdks"], text=True).splitlines()
    if s.startswith(sdk + " [")
)
base = Path(line.split("[")[1][:-1])
compiler = base / sdk / "Roslyn/bincore/csc.dll"
net = next((base.parent / "packs/Microsoft.NETCore.App.Ref").glob("10.*/ref/net10.0"))
runner = ROOT / "tests/DownloadIntake/bin/Release/net10.0-windows"


def compile_program(target, sources, framework, extra=(), debug=False):
    cmd = [
        "dotnet",
        compiler,
        "-nologo",
        "-nostdlib+",
        "-langversion:latest",
        "-target:exe",
        "-optimize+",
        "-out:" + str(target),
    ]
    if debug:
        cmd.append("-debug:portable")
    subprocess.run(
        [*cmd, *["-r:" + str(p) for p in framework], *extra, *sources], check=True
    )


for pattern in ("*.dll", "*.pdb", "*.json", "*.fixture.*"):
    for file in runner.glob(pattern):
        shutil.copyfile(file, OUT / file.name)
for app, name in [
    ("Cli", "multitunneldl-cli"),
    ("Recovery", "multitunneldl-recovery"),
    ("VideoScale", "MultiTunnelDL.VideoScale"),
]:
    folder = ROOT / "src" / app
    match = "obj/Release/*/win-x64/" if app == "VideoScale" else "bin/Release/*/"
    for ext in ("dll", "pdb", "deps.json", "runtimeconfig.json"):
        source = next(folder.glob(match + name + "." + ext), None)
        if source:
            shutil.copyfile(source, OUT / source.name)
        elif ext in ("dll", "pdb"):
            raise FileNotFoundError(name + "." + ext)
# A private input archive with deterministic small synthetic program bytes for error injection.
with zipfile.ZipFile(OUT / "fixture.zip", "w") as z:
    for n in (
        "MultiTunnelDL starten.exe",
        "dist/Windows/MultiTunnelDL.exe",
        "dist/Windows/MultiTunnelDL.dll",
        "late/file",
    ):
        z.writestr("MultiTunnelDL/" + n, b"new")
(OUT / "old").write_text(
    hashlib.sha256(b"old").hexdigest() + "  dist/Windows/MultiTunnelDL.dll\n"
)
libs = []
with zipfile.ZipFile(refs) as z:
    for lib in [
        "mscorlib",
        "System",
        "System.Core",
        "System.Windows.Forms",
        "System.Drawing",
        "System.Net.Http",
        "System.IO.Compression",
    ]:
        path = OUT.parent / (lib + ".dll")
        path.write_bytes(z.read("build/.NETFramework/v4.8/" + path.name))
        libs.append(path)
start = TOOLS / "WindowsStart"
update = TOOLS / "WindowsUpdate"
compile_program(
    OUT / "Starter.dll",
    [start / "Start.cs", start / "Runtime.cs"],
    libs,
    ["-resource:" + str(start / "runtime.sha256") + ",runtime.sha256"],
    True,
)
compile_program(
    OUT / "Setup.dll",
    [update / "Installer.cs", update / "Files.cs"],
    libs,
    [
        "-resource:" + str(OUT / "fixture.zip") + ",app.zip",
        "-resource:" + str(OUT / "old") + ",previous",
    ],
    True,
)
# WinForms is instrumented separately in window.sh using the desktop runtime.
# Test drivers are compiled without symbols and kept outside the instrumented product tree.
global_usings = ROOT / "src/Core/obj/Release/net10.0-windows/Core.GlobalUsings.g.cs"
for driver, name, file in [
    ("gpu", "MultiTunnelDL.FixtureCli", TOOLS / "gpu-tests/Program.cs"),
    ("verify", "DownloadIntake", update / "Check.cs"),
    ("extra", "DownloadIntake", Path(__file__).parent / "Boundary.cs"),
]:
    dst = OUT.parent / driver
    dst.mkdir(exist_ok=True)
    compile_program(
        dst / (name + ".dll"),
        [global_usings, file],
        [*net.glob("*.dll"), OUT / "Core.dll", OUT / "BouncyCastle.Cryptography.dll"],
        ["-nullable:enable"] if driver == "gpu" else [],
    )
    for link in OUT.glob("*.dll"):
        if link.name != "DownloadIntake.dll":
            (dst / link.name).symlink_to(link)
