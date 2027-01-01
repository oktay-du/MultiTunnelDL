"""Build only the unsigned win-x64 application folder for SharedSetup."""

import json
import os
import runpy
import subprocess
import sys
import tempfile
from pathlib import Path
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
TOOLS = ROOT / "tools"


def main():
    pair = runpy.run_path(str(TOOLS / "package_desktops.py"))
    start = runpy.run_path(str(TOOLS / "WindowsStart/pack.py"))
    profile = json.loads((ROOT / "packaging/multitunneldl.json").read_bytes())
    if (profile["Id"], profile["Version"], profile["Entry"]) != (
        "multitunneldl",
        pair["VERSION"],
        "MultiTunnelDL starten.exe",
    ):
        raise ValueError("SharedSetup profile mismatch")
    refs = Path(os.environ["MTDL_NET48_REFS"]).resolve(strict=True)
    runtimes = Path(os.environ["MTDL_RUNTIME_ZIPS"]).resolve(strict=True)
    start["check"](refs, start["REFS"])
    for name, pin in pair["RUNTIMES"].items():
        if pair["digest"](runtimes / (name + ".zip"), "sha512") != pin:
            raise ValueError("Invalid runtime: " + name)
    dist = ROOT / "dist"
    cwd = dist / "Windows"
    cwd.mkdir(parents=True, exist_ok=True)
    target = dist / "SharedSetupInput"
    if target.exists() or target.is_symlink() or any(cwd.iterdir()):
        raise FileExistsError("Use a fresh extraction with empty dist/Windows")
    with tempfile.TemporaryDirectory(dir=dist) as temp:
        stage = Path(temp)
        for project in ("Desktop", "Cli", "Api", "Recovery"):
            subprocess.run(
                [
                    "dotnet",
                    "publish",
                    str(ROOT / "src" / project),
                    "-c",
                    "Release",
                    "-r",
                    "win-x64",
                    "--self-contained",
                    "false",
                    "-o",
                    str(stage / ("local-" + project)),
                    "-p:EnableWindowsTargeting=true",
                    "-p:AppHostRelativeDotNet=runtime",
                    "-p:DebugType=None",
                    "-p:DebugSymbols=false",
                    "-p:UseSharedCompilation=false",
                    "-p:RestoreLockedMode=true",
                    "-p:CustomAfterMicrosoftCommonTargets="
                    + str(ROOT / "packaging/locks/WinX64.targets"),
                    "-p:PathMap=" + str(ROOT) + "=/_",
                    "-nr:false",
                    "-m:1",
                    "-warnaserror",
                ],
                cwd=cwd,
                check=True,
            )
        shared = stage / "desktop"
        pair["compose"](stage, runtimes, shared)
        desktop = stage / "desktop.zip"
        with ZipFile(desktop, "x") as archive:
            for file in sorted(shared.rglob("*")):
                if file.is_file():
                    archive.write(file, file.relative_to(shared).as_posix())
        payload = stage / "payload.zip"
        start["build"](refs, payload, desktop, pair["digest"](desktop))
        subprocess.run(
            [
                sys.executable,
                "-ISB",
                str(TOOLS / "python314.py"),
                "tools/release_guard.py",
                "--archive",
                str(payload),
            ],
            cwd=cwd,
            check=True,
        )
        result = stage / "output"
        with ZipFile(payload) as archive:
            pair["extract_checked"](archive, result)
        app = result / profile["Folder"]
        inventory = {
            p.relative_to(app).as_posix(): pair["digest"](p).upper()
            for p in sorted(app.rglob("*"))
            if p.is_file()
        }
        for name in [
            profile["Entry"],
            *profile["Licenses"],
            "dist/Windows/MultiTunnelDL.exe",
        ]:
            if name not in inventory:
                raise ValueError("Missing " + name)
        for line in (TOOLS / "WindowsStart/runtime.sha256").read_text().splitlines():
            sha, name = line.split("  ", 1)
            if inventory.get("dist/Windows/runtime/" + name) != sha.upper():
                raise ValueError("Runtime mismatch: " + name)
        if len(inventory) != 695:
            raise ValueError("Unexpected file count for the separate profile starter")
        (result / "files.json").write_text(json.dumps(inventory), encoding="utf-8")
        result.rename(target)
    print("Verified SharedSetup input:", target / profile["Folder"])


if __name__ == "__main__":
    main()
