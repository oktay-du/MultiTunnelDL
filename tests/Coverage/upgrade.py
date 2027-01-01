"""Test only the signed release in disposable copies of pinned 0.8.36, 0.8.37 and 0.8.38 layouts."""

import hashlib
import runpy
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

base, history = (Path(x).resolve() for x in sys.argv[1:])
repo = Path(__file__).resolve().parents[2]
verify = runpy.run_path(str(repo / "tools/package_desktops.py"))
version = verify["VERSION"]
exe = history / f"Matrix-{version}" / f"MultiTunnelDL-{version}-x64.exe"
verify["verify_installer"](exe, "v" + version)


def check_layouts(classic, flat):
    with tempfile.TemporaryDirectory() as tmp:
        root = Path(tmp)
        for folder, (name, expected) in (("classic", classic), ("desktop", flat)):
            archive = history / name
            if hashlib.sha256(archive.read_bytes()).hexdigest() != expected:
                raise ValueError(name)
            with zipfile.ZipFile(archive) as f:
                f.extractall(root / folder)
        subprocess.run(
            [
                "dotnet",
                "exec",
                "--runtimeconfig",
                base / "app/DownloadIntake.runtimeconfig.json",
                base / "verify/DownloadIntake.dll",
                exe,
                root / "classic/MultiTunnelDL",
                root / "desktop",
            ],
            check=True,
        )


check_layouts(
    (
        "Matrix-0.8.36/MultiTunnelDL-0.8.36-Windows-x64.zip",
        "148fc049de4be84ae7578318fb2219b800452f7ee639627193b23d5a67c18cfa",
    ),
    (
        "Desktop-0.8.36/MultiTunnelDL-0.8.36-windows-x64.zip",
        "18e5e30292ea25e68f26e8e9f8abdc28cfcc1fa6702bdca4cd48a489552d3f32",
    ),
)
check_layouts(
    (
        "Matrix-0.8.37/mtdl-0.8.37-Matrix-Updater-1.1.3-win-x64.exe",
        "fe6593e38ace2b6dce6b0fd9c3d81755c1509eaae008e397a9025876b4d55c76",
    ),
    (
        "Desktop-0.8.37/MultiTunnelDL-0.8.37-windows-x64.zip",
        "8ff730b7aaa30000857126d03a70fca55aaffaa22cf83e4eab6862946ad575ab",
    ),
)
check_layouts(
    (
        "Matrix-0.8.38/MultiTunnelDL-0.8.38-x64.exe",
        "6b776e7aafd9e5a2f860694c6aeb1a5a487708e9f9812e5bf8d316a9b30f5eba",
    ),
    (
        "Desktop-0.8.38/MultiTunnelDL-0.8.38-windows-x64.zip",
        "ffb55d3332d5f093d51af8fcd2e27ab4de6b36f95e2206a47a9c3d33a91380a4",
    ),
)
