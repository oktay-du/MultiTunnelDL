"""Private SharedSetup integration. Never use an installed tree as build input."""

import argparse
import hashlib
import json
import os
import re
import shutil
import subprocess
import tempfile
import urllib.request
import xml.etree.ElementTree as ET
import zipfile
from pathlib import Path, PureWindowsPath

ROOT = Path(__file__).resolve().parents[1]
PROFILE = ROOT / "packaging/multitunneldl.json"
VERSION = ET.parse(ROOT / "Directory.Build.props").findtext(".//Version")
TAG = "v2"
REPO = "oktay-du/SharedSetup"
ZIP = "20f0a15ff538a1cf357650c1f1ef338d671fe5a5f34de6fb9a9b8a8bc17f5398"
ENGINE = "ae4ee28c659efdd6b86be05d7963a298085c35e5c28c849826bf063a462ddeeb"
BASE = PROFILE.with_name("baseline.json")
PIN = "380c4e0a08528429086d13bc5ce060ee114d1fe929bc48a753c3715e213b0e26"
OPTS = " -Baseline $env:APP_BASE -BaselineSha256 $env:APP_PIN -SetupTag v2 -ReleaseSha256 $env:APP_ZIP -EngineSha256 $env:APP_ENGINE"
ASSET = "SharedSetup-win-x64.zip"
NOTICES = ["LICENSE", "DESKTOP-LICENSE.txt", "DOTNET-LICENSE.txt", "DOTNET-NOTICES.txt"]
NAME = f"MultiTunnelDL-{VERSION}-x64.exe"


def check(condition, message):
    if not condition:
        raise ValueError(message)


def sha(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def source_digest(work):
    # Fixed ordering, timestamps and permissions. Includes pins for external dependencies.
    paths = [
        p
        for p in ROOT.iterdir()
        if p.is_file()
        and (
            p.name in {"LICENSE", ".python-version"}
            or p.suffix in {".sh", ".props", ".cmd", ".ps1", ".py", ".md", ".txt"}
        )
    ]
    for directory in (
        "src",
        "tools",
        "update",
        "licenses",
        "packaging",
        "docs",
        "browser",
    ):
        for p in (ROOT / directory).rglob("*"):
            if set(p.relative_to(ROOT).parts) & {
                "obj",
                "bin",
                "__pycache__",
                ".ruff_cache",
                ".mono",
            }:
                continue
            check(not p.is_symlink(), "Source link")
            if p.is_file():
                paths.append(p)
    target = work / "source.zip"
    with zipfile.ZipFile(target, "x") as z:
        for p in sorted(paths):
            check(not p.is_symlink(), "Source link")
            info = zipfile.ZipInfo(p.relative_to(ROOT).as_posix())
            info.create_system = 3
            z.writestr(info, p.read_bytes())
    return sha(target)


def fetch(work):
    archive = work / ASSET
    local = os.getenv("MTDL_SHAREDSETUP_ZIP")
    if local:
        shutil.copyfile(local, archive)
    else:
        url = f"https://github.com/{REPO}/releases/download/{TAG}/{ASSET}"
        with urllib.request.urlopen(url, timeout=90) as r, archive.open("xb") as f:
            shutil.copyfileobj(r, f)
    check(sha(archive) == ZIP, "Unapproved SharedSetup archive")
    with zipfile.ZipFile(archive) as z:
        for name in [
            "SharedSetup.exe",
            "Pack.ps1",
            "Resolve.ps1",
            "CheckBuild.ps1",
            *NOTICES,
        ]:
            check(z.namelist().count(name) == 1, "Missing or duplicate engine asset")
            (work / name).write_bytes(z.read(name))
    check(sha(work / "SharedSetup.exe") == ENGINE, "Unapproved SharedSetup engine")


def powershell(work, cmd, source, dest):
    env = dict(
        os.environ,
        APP_PROFILE=str(PROFILE),
        APP_BASE=str(BASE),
        APP_PIN=PIN,
        APP_ZIP=ZIP,
        APP_ENGINE=ENGINE,
        APP_OUTPUT=str(dest),
        APP_SOURCE=source,
        APP_CONTENT=str(work / "payload"),
    )
    env.pop("MTDL_SIGNING_KEY", None)
    if os.name != "nt":
        env.setdefault("LOCALAPPDATA", str(work / "cache"))
    script = "$ErrorActionPreference='Stop'; " + cmd + " | ConvertTo-Json -Compress"
    result = subprocess.check_output(
        ["pwsh", "-NoProfile", "-NonInteractive", "-Command", script],
        cwd=work,
        env=env,
        text=True,
        timeout=600,
    )
    return json.loads(result)


def verify_lock(last):
    from cryptography.hazmat.primitives.asymmetric.ed25519 import Ed25519PublicKey

    pub = Ed25519PublicKey.from_public_bytes(
        bytes.fromhex((ROOT / "tools/WindowsUpdate/public.hex").read_text().strip())
    )
    pub.verify(last.with_suffix(".json.sig").read_bytes(), last.read_bytes())


def assess(work, source, dest):
    check(sha(BASE) == PIN, "Inventory digest mismatch")
    last = dest.with_suffix(".exe.lock.json")
    if last.exists():
        verify_lock(last)
        record = json.loads(last.read_bytes())
        check(
            record["repository"] == REPO and record["appId"] == "multitunneldl",
            "Unexpected previous lock",
        )
        if record["setupVersion"] == TAG:
            check(
                record["setupDigest"].lower() == ENGINE
                and record["releaseDigest"].lower() == ZIP,
                "Engine drift",
            )
    choice = powershell(work, "& ./Resolve.ps1", source, dest)
    check(
        choice["setupVersion"] == TAG
        and choice["releaseDigest"].lower() == ZIP
        and choice["setupDigest"].lower() == ENGINE
        and sha(Path(choice["engine"])) == ENGINE,
        "Stable engine changed. Review the new pins before rebuilding.",
    )
    check_result = powershell(
        work,
        "& ./CheckBuild.ps1 -AppProfile $env:APP_PROFILE -SourceSha256 $env:APP_SOURCE -Installer $env:APP_OUTPUT"
        + OPTS,
        source,
        dest,
    )
    check(check_result["setupVersion"] == TAG, "Stable release changed during build")
    return check_result


def engine(work, action, *paths, installed=None):
    exe = work / "SharedSetup.exe"
    check(sha(exe) == ENGINE, "Engine changed")
    if installed is not None:
        with installed.open("rb") as stream:
            check(
                hashlib.sha256(stream.read(exe.stat().st_size)).hexdigest() == ENGINE,
                "Unexpected executable prefix",
            )
        exe = installed
    env = dict(os.environ)
    for k in [
        "MTDL_SIGNING_KEY",
        "DOTNET_ROOT",
        "DOTNET_CLI_HOME",
        "LOCALAPPDATA",
        "TMPDIR",
    ]:
        env.pop(k, None)
    if os.name == "nt":
        env["SHAREDSETUP_REPORT"] = str(work / "report.txt")
        subprocess.run(
            [str(exe), action, *map(str, paths)],
            cwd=ROOT / "dist/Windows",
            env=env,
            check=True,
            timeout=420,
        )
        return
    check(
        env.get("WINEPREFIX") and Path(env["WINEPREFIX"]).is_absolute(),
        "Set a private WINEPREFIX",
    )
    # Wine exposes tmpfs as a reparse point on Z:. Stage actual files in private C:.
    drive = Path(env["WINEPREFIX"]) / "drive_c"
    check(
        drive.is_dir() and not drive.is_symlink(),
        "Expected an isolated local Wine drive",
    )
    with tempfile.TemporaryDirectory(dir=drive, prefix="Build-") as tmp:
        trial = Path(tmp)
        prefix = "C:\\" + trial.name + "\\"
        env["SHAREDSETUP_REPORT"] = prefix + "report.txt"
        local = trial / "engine.exe"
        shutil.copyfile(exe, local)
        check(sha(local) == sha(exe), "Wine staging failed")
        if action == "--pack":
            profile, folder, target = paths
            shutil.copyfile(profile, trial / "app.json")
            shutil.copytree(folder, trial / "payload")
            shutil.copyfile(BASE, trial / "baseline.json")
            args = ["app.json", "payload", "output.exe", "baseline.json"]
            outputs = [
                ("output.exe", target),
                ("output.exe.lock.json", target.with_suffix(".exe.lock.json")),
            ]
        else:
            check(action == "--info" and len(paths) == 1, "Unknown operation")
            args = ["inventory.json"]
            outputs = [("inventory.json", paths[0])]
        cmd = [
            os.getenv("MTDL_WINE", "wine64"),
            str(local),
            action,
            *[prefix + x for x in args],
            *([PIN] if action == "--pack" else []),
        ]
        subprocess.run(cmd, cwd=ROOT / "dist/Windows", env=env, check=True, timeout=420)
        for name, target in outputs:
            shutil.copyfile(trial / name, target)


def extract(archive, payload, profile):
    files = {}
    names = set()
    with zipfile.ZipFile(archive) as z:
        for entry in z.infolist():
            name = entry.filename.removeprefix("MultiTunnelDL/")
            parts = name.split("/")
            check(
                entry.orig_filename == entry.filename
                and name != entry.filename
                and not entry.is_dir()
                and "\\" not in name
                and ":" not in name
                and all(p not in ("", ".", "..") and p == p.rstrip(" .") for p in parts)
                and not PureWindowsPath(name).drive
                and name.casefold() not in names,
                "Invalid payload path",
            )
            names.add(name.casefold())
            check(
                not re.search(
                    r"(?i)(?:setup|updater|multitunneldl-\d).*\.exe$|\.(gguf|safetensors|onnx|ovpn|key|pfx|nzb|torrent)$",
                    name,
                ),
                "Unexpected content",
            )
            f = payload / name
            f.parent.mkdir(exist_ok=True, parents=True)
            with z.open(entry) as src, f.open("xb") as dst:
                shutil.copyfileobj(src, dst)
            files[name] = sha(f).upper()
    required = [
        profile["Entry"],
        *profile["Licenses"],
        "dist/Windows/runtime/dotnet.exe",
        "dist/Windows/Core.dll",
    ]
    check(all(n in files for n in required), "Entry, runtime or license missing")
    check(
        all(
            n in profile["Licenses"]
            for n in files
            if "license" in n.lower()
            or "thirdparty" in n.lower()
            or "third_party" in n.lower()
        ),
        "Unlisted terms",
    )
    return files


def sign_lock(lock):
    from cryptography.hazmat.primitives.asymmetric.ed25519 import Ed25519PrivateKey

    secret = Path(os.environ["MTDL_SIGNING_KEY"]).resolve()
    check(not secret.is_relative_to(ROOT), "External key required")
    key = Ed25519PrivateKey.from_private_bytes(secret.read_bytes())
    lock.with_suffix(".json.sig").write_bytes(key.sign(lock.read_bytes()))
    verify_lock(lock)


def package(work, archive, dest, source, profile):
    # The signed legacy installer binds exactly this build ZIP. Never extract its EXE.
    signed = archive.parent / NAME
    import runpy

    runpy.run_path(str(ROOT / "tools/package_desktops.py"))["verify_installer"](
        signed, "v" + VERSION
    )
    check(archive.read_bytes() in signed.read_bytes(), "Unbound payload")
    old = dest.with_suffix(".exe.lock.json")
    if old.exists():
        verify_lock(old)
        check(
            json.loads(old.read_bytes())["appArchiveDigest"] == sha(archive),
            "Same version, changed payload",
        )
    files = extract(archive, work / "payload", profile)
    stage = work / "release"
    stage.mkdir()
    exe = stage / NAME
    if os.name == "nt":
        previous = dest.with_suffix(".exe.lock.json")
        if previous.exists():
            shutil.copyfile(previous, exe.with_suffix(".exe.lock.json"))
        powershell(
            work,
            "& ./Pack.ps1 -AppProfile $env:APP_PROFILE -SourceSha256 $env:APP_SOURCE -Payload $env:APP_CONTENT -Output $env:APP_OUTPUT"
            + OPTS,
            source,
            exe,
        )
    else:
        # Linux cannot launch a PE via ProcessStartInfo. Use the published CLI under Wine.
        engine(work, "--pack", PROFILE, work / "payload", exe)
    lock = exe.with_suffix(".exe.lock.json")
    data = json.loads(lock.read_bytes())
    check(
        data["setupVersion"] == TAG
        and data["setupDigest"].lower() == ENGINE
        and data["baselineDigest"].lower() == PIN
        and data["profileDigest"].lower() == sha(PROFILE)
        and data["installerDigest"].lower() == sha(exe),
        "Build identity mismatch",
    )
    inventory = work / "inventory.json"
    engine(work, "--info", inventory, installed=exe)
    info = json.loads(inventory.read_bytes())
    check(
        info["Files"] == files
        and info["Engine"].lower() == ENGINE
        and all(info["App"][k] == v for k, v in profile.items()),
        "Inventory mismatch",
    )
    data.update(
        releaseDigest=ZIP,
        appId=profile["Id"],
        appVersion=VERSION,
        appSourceDigest=source,
        repository=REPO,
        appArchiveDigest=sha(archive),
        legacyInstallerDigest=sha(signed),
        fileCount=len(files),
        licenseCount=len(profile["Licenses"]),
    )
    lock.write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8", newline="\n")
    sign_lock(lock)
    from cryptography.hazmat.primitives.asymmetric.ed25519 import (
        Ed25519PrivateKey,
        Ed25519PublicKey,
    )

    key = Ed25519PrivateKey.from_private_bytes(
        Path(os.environ["MTDL_SIGNING_KEY"]).read_bytes()
    )
    signature = key.sign(exe.read_bytes())
    Ed25519PublicKey.from_public_bytes(
        bytes.fromhex((ROOT / "tools/WindowsUpdate/public.hex").read_text().strip())
    ).verify(signature, exe.read_bytes())
    exe.with_suffix(".exe.sig").write_bytes(signature)
    shutil.copyfile(BASE, stage / BASE.name)
    shutil.copyfile(inventory, stage / "inventory.json")
    shutil.copyfile(PROFILE, stage / PROFILE.name)
    (stage / "SharedSetup-LICENSES.txt").write_bytes(
        b"\n\n".join(n.encode() + b"\n" + (work / n).read_bytes() for n in NOTICES)
    )
    check(not assess(work, source, exe)["rebuild"], "Final lock rejected")
    check(source_digest_again(work) == source, "Source changed during packaging")
    dest.parent.mkdir(parents=True, exist_ok=True)
    # Keep the validated predecessor together until every output is installed.
    previous = work / "previous"
    previous.mkdir()
    moved = []
    try:
        for f in sorted(stage.iterdir(), key=lambda p: p == exe):
            target = dest.parent / f.name
            if target.exists():
                os.replace(target, previous / f.name)
            moved.append(target)
            os.replace(f, target)
    except BaseException:
        for target in reversed(moved):
            if (previous / target.name).exists():
                os.replace(previous / target.name, target)
            else:
                target.unlink(missing_ok=True)
        raise
    print("Verified SharedSetup", TAG, VERSION, len(files), data["installerDigest"])


def source_digest_again(work):
    (work / "source.zip").unlink()
    return source_digest(work)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("action", choices=["pack", "check"])
    parser.add_argument("archive", nargs="?", type=Path)
    parser.add_argument(
        "output", nargs="?", type=Path, default=ROOT / "dist/SharedSetup"
    )
    opts = parser.parse_args()
    check(
        VERSION and re.fullmatch(r"\d+\.\d+\.\d+", VERSION), "Invalid product version"
    )
    profile = json.loads(PROFILE.read_bytes())
    check(
        profile["Id"] == "multitunneldl"
        and profile["Version"] == VERSION
        and profile["Entry"] == "MultiTunnelDL starten.exe",
        "Profile mismatch",
    )
    dest = opts.output.resolve() / NAME
    dest.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=dest.parent, prefix=".shared-") as d:
        work = Path(d)
        source = source_digest(work)
        fetch(work)
        result = assess(work, source, dest)
        print(json.dumps(result), flush=True)
        if opts.action == "pack":
            check(opts.archive is not None, "Build archive required")
            package(work, opts.archive.resolve(strict=True), dest, source, profile)
        elif result["rebuild"]:
            raise SystemExit(3)


if __name__ == "__main__":
    main()
