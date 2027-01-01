"""Build a private desktop pair from clean publish outputs. Run from the project root."""

import hashlib
import json
import ntpath
import os
import shutil
import stat
import subprocess
import sys
import tarfile
import xml.etree.ElementTree as XML
from pathlib import Path
from tempfile import TemporaryDirectory
from zipfile import ZIP_DEFLATED, ZipFile

ROOT = Path(__file__).resolve().parents[1]
VERSION = XML.parse(ROOT / "Directory.Build.props").findtext(".//Version")
RUNTIMES = {
    # Microsoft .NET 10.0.16 win-x64, SHA-512 from Microsoft's release metadata.
    "aspnetcore-runtime": "f269067d5c062825b6fde8a098fe04454827dc33f61a553214526b436199d717dd800e601e4c357deb49662614ce30a1cc7e809b6d12ee0e6c8bacf94beb6c8f",
    "windowsdesktop": "081637c3a6da892d79d44b7590bbfb5d773788999b91b56dc3a944bc292f5c52a158861b3d71f685037702604aec89e48b2d938407d44b582eb80513de361a76",
}
OPTIONAL = {
    "datachannel.dll": "2c80edaf1900e09d62a8cc71c5495f91c2a2b4606565a49b4c0c248ddf5bf2bc",
    "datachannel.runtime.json": "d323268e83f8d59e37be8a65e47fdc9bcdf955f693c85b55e32b715d4d7ccdfe",
    "msvcp140.dll": "0f885b509a685d2bbfa652fed26b5fb31d88fbdab0a978c641d1c7b8aa460aa9",
    "vcruntime140_1.dll": "1f2d41c4aa5db0bc33ebf7b66d72943a817d7ce6cbe880502a9403823633093f",
}


def digest(file, algorithm="sha256"):
    with file.open("rb") as stream:
        return hashlib.file_digest(stream, algorithm).hexdigest()


def require(ok, message):
    if not ok:
        raise ValueError(message)


def extract_checked(archive, root):
    # Preflight the complete member set before creating any files.
    seen = set()
    files = []
    for item in archive.infolist():
        parts = item.filename.removesuffix("/").split("/")
        key = item.filename.removesuffix("/").casefold()
        require(
            item.orig_filename == item.filename
            and all(
                part
                and part not in (".", "..")
                and not ntpath.isreserved(part)
                and ":" not in part
                and chr(92) not in part
                and part.rstrip(". ") == part
                for part in parts
            )
            and key not in seen
            and not stat.S_ISLNK(item.external_attr >> 16),
            "Unsafe or duplicate archive member",
        )
        seen.add(key)
        target = root.joinpath(*parts)
        require(target.resolve().is_relative_to(root.resolve()), "Archive redirection")
        if not item.is_dir():
            files.append((item, target))
    for member, target in files:
        target.parent.mkdir(parents=True, exist_ok=True)
        with archive.open(member) as source, target.open("xb") as dest:
            shutil.copyfileobj(source, dest)


def compose(stage, runtimes, shared):
    windows = shared / "Windows"
    windows.mkdir(parents=True)
    for project in ("Desktop", "Cli", "Api", "Recovery"):
        for source in (stage / ("local-" + project)).iterdir():
            require(
                source.is_file()
                and not source.is_symlink()
                and source.suffix in (".exe", ".dll", ".txt", ".config", ".json"),
                source.name,
            )
            target = windows / source.name
            require(
                not target.exists() or digest(source) == digest(target),
                "Mixed builds: " + source.name,
            )
            shutil.copyfile(source, target)
    for name in (
        "MultiTunnelDL",
        "multitunneldl-cli",
        "multitunneldl-api",
        "multitunneldl-recovery",
    ):
        require(
            b"\x00runtime\x00" in (windows / (name + ".exe")).read_bytes(),
            "Missing app-relative host",
        )
        deps = json.loads((windows / (name + ".deps.json")).read_text())["libraries"]
        require(
            name + "/" + VERSION in deps and "Core/" + VERSION in deps,
            "Mismatched version for " + name,
        )
    for filename in (
        "Install-PlayerGPU.ps1",
        "Install-PlayerMFG.ps1",
        "Install-PlayerRTX.ps1",
        "Install-WebRTC.ps1",
        "THIRD_PARTY.md",
        "LICENSE",
        "MFG-Unlocker-LICENSE.txt",
        "VideoRTX-Ezio-LICENSE.txt",
    ):
        shutil.copyfile(ROOT / filename, windows / filename)
    (windows / "licenses").mkdir()
    for license in (ROOT / "licenses").glob("*.txt"):
        shutil.copyfile(license, windows / "licenses" / license.name)
    optional = ROOT / "dist/Windows"
    if all((optional / name).is_file() for name in OPTIONAL):
        for name, sha in OPTIONAL.items():
            require(
                digest(optional / name) == sha, "Unexpected optional component: " + name
            )
            shutil.copyfile(optional / name, windows / name)
    for name, sha in RUNTIMES.items():
        path = runtimes / (name + ".zip")
        require(digest(path, "sha512") == sha, "Wrong runtime: " + name)
        with ZipFile(path) as archive:
            extract_checked(archive, windows / "runtime")
    (shared / "docs").mkdir()
    shutil.copyfile(
        ROOT / "docs/native-licenses.md", shared / "docs/native-licenses.md"
    )
    shutil.copyfile(ROOT / "Start.cmd", shared / "Start.cmd")
    (shared / "Start.txt").write_text(
        f"MultiTunnelDL {VERSION} - private desktop pair\n"
        "Extract the entire package. Windows x64: run Start.cmd. Linux x64: run ./MultiTunnelDL with Wine 10+.\n"
        "Includes .NET 10.0.16. Keep the runtime folder intact. Optional external tools and models are separate.\n"
        "Windows CLI: Windows\\multitunneldl-cli.exe capabilities or Windows\\multitunneldl-cli.exe mcp\n"
        "Linux CLI: ./MultiTunnelDL --cli capabilities or ./MultiTunnelDL --mcp\n"
        "Windows network filters and Windows VPN drivers cannot protect Linux traffic.\n",
        encoding="utf8",
    )


def compare(zip_path, tar_path):
    with ZipFile(zip_path) as z, tarfile.open(tar_path, "r|gz") as t:
        reference = {n: hashlib.sha256(z.read(n)).digest() for n in z.namelist()}
        require(len(reference) == len(z.namelist()), "Duplicate ZIP entry")
        count = len(reference)
        for entry in t:
            if entry.isdir():
                continue
            require(
                entry.isfile() and entry.name.startswith("MultiTunnelDL/"),
                "Invalid archive member",
            )
            name = entry.name.removeprefix("MultiTunnelDL/")
            if name.startswith("Native/") or name in ("MultiTunnelDL", "Linux.md"):
                continue
            require(
                hashlib.sha256(t.extractfile(entry).read()).digest()
                == reference.pop(name),
                name,
            )
        require(not reference, "Missing Linux files")
        print(f"PASS: {count} identical shared files", flush=True)


def add_linux(base, shared, zip_path, tar_path):
    for name in (
        "MultiTunnelDL",
        "multitunneldl-cli",
        "multitunneldl-api",
        "multitunneldl-recovery",
    ):
        app = shared / "Windows" / name
        require(app.with_suffix(".exe").is_file(), "Missing " + name)
        deps = json.loads(
            app.with_suffix(".deps.json").read_text(encoding="utf-8-sig")
        )["libraries"]
        require(
            name + "/" + VERSION in deps and "Core/" + VERSION in deps,
            "Stale release: " + name,
        )
    native = ROOT / "dist/MultiTunnelDL-linux-x86_64.tar.gz"
    require(
        digest(native) == Path(str(native) + ".sha256").read_text().split()[0],
        "Native archive digest",
    )
    with tarfile.open(native) as t:
        require(
            all(
                m.name.split("/")[0] == "MultiTunnelDL" and (m.isdir() or m.isfile())
                for m in t
            ),
            "Native layout",
        )
        t.extractall(base / "extra", filter="data")
    (base / "extra/MultiTunnelDL").rename(shared / "Native")
    deps = json.loads((shared / "Native/multitunneldl-cli.deps.json").read_text())[
        "libraries"
    ]
    require("multitunneldl-cli/" + VERSION in deps, "Stale native edition")
    shutil.copyfile(ROOT / "src/LinuxDesktop/FullDesktop", shared / "MultiTunnelDL")
    shutil.copyfile(ROOT / "docs/Linux.md", shared / "Linux.md")
    shutil.copyfile(ROOT / "docs/Linux.md", shared / "Native/Linux.md")
    for exe in ("MultiTunnelDL", "Native/MultiTunnelDL", "Native/runtime/dotnet"):
        (shared / exe).chmod(0o700)
    # Windows CI produces self-contained binaries, private builds use an app-relative runtime.
    runtime = shared / "Windows/runtime/dotnet.exe"
    if not runtime.is_file():
        require((shared / "Windows/coreclr.dll").is_file(), "Missing Windows runtime")
        launcher = shared / "MultiTunnelDL"
        check = "$here/Windows/runtime/dotnet.exe"
        script = launcher.read_text()
        require(script.count(check) == 1, "Launcher runtime check changed")
        launcher.write_text(script.replace(check, "$here/Windows/coreclr.dll"))
    with tarfile.open(tar_path, "w:gz", compresslevel=5) as t:

        def neutral(info):
            info.uname = info.gname = ""
            info.uid = info.gid = 0
            return info

        t.add(shared, arcname=shared.name, filter=neutral)
    compare(zip_path, tar_path)


def from_windows(zip_path, out):
    # Validate the original ZIP as a package, including its optional public feed.
    subprocess.run(
        [
            sys.executable,
            "-ISB",
            str(ROOT / "tools/python314.py"),
            str(ROOT / "tools/release_guard.py"),
            "--archive",
            str(zip_path),
        ],
        check=True,
    )
    out.mkdir(parents=True, exist_ok=True)
    with TemporaryDirectory(dir=out, prefix=".linux-release-") as tmp:
        base = Path(tmp)
        shared = base / "MultiTunnelDL"
        tar_path = base / f"MultiTunnelDL-{VERSION}-linux-x64.tar.gz"
        with ZipFile(zip_path) as archive:
            extract_checked(archive, shared)
        add_linux(base, shared, zip_path, tar_path)
        os.replace(tar_path, out / tar_path.name)


def verify_installer(exe, tag):
    require(
        tag == "v" + VERSION and exe.name == f"MultiTunnelDL-{VERSION}-x64.exe",
        "Wrong installer version",
    )
    data = exe.read_bytes()
    require(len(data) > 320 and data.startswith(b"MZ"), "Missing installer")
    message = data[-320:-64]
    # Use only the public key on CI. OpenSSL 3 expects SubjectPublicKeyInfo.
    key = bytes.fromhex((ROOT / "tools/WindowsUpdate/public.hex").read_text())
    with TemporaryDirectory() as tmp:
        pub, sig, msg = (
            Path(tmp) / name for name in ("public.der", "signature", "message")
        )
        pub.write_bytes(bytes.fromhex("302a300506032b6570032100") + key)
        sig.write_bytes(data[-64:])
        msg.write_bytes(message)
        subprocess.run(
            [
                "openssl",
                "pkeyutl",
                "-verify",
                "-pubin",
                "-inkey",
                pub,
                "-keyform",
                "DER",
                "-rawin",
                "-in",
                msg,
                "-sigfile",
                sig,
            ],
            check=True,
        )
    require(
        json.loads(message)
        == {
            "format": "AV-WIN64-1",
            "app": "multitunneldl",
            "version": VERSION,
            "sha256": hashlib.sha256(data[:-320]).hexdigest(),
        },
        "Installer digest mismatch",
    )
    with ZipFile(exe) as z:
        require(
            z.testzip() is None
            and "MultiTunnelDL/MultiTunnelDL starten.exe" in z.namelist()
            and "MultiTunnelDL/dist/Windows/runtime/dotnet.exe" in z.namelist(),
            "Incomplete installer",
        )
        deps = json.loads(z.read("MultiTunnelDL/dist/Windows/MultiTunnelDL.deps.json"))
        require("MultiTunnelDL/" + VERSION in deps["libraries"], "Wrong app version")


def installer(base, zip_path):
    refs, key, history = (
        Path(os.environ[name]).resolve()
        for name in ("MTDL_NET48_REFS", "MTDL_SIGNING_KEY", "MTDL_RELEASE_HISTORY")
    )
    require(
        key.is_file() and not key.is_relative_to(ROOT),
        "Use a signing key outside the source tree",
    )
    payload = base / f"MultiTunnelDL-{VERSION}-Windows-x64.zip"
    # Keep the ZIP in a separate directory even on case-insensitive volumes.
    private = base / "installer"
    private.mkdir()
    payload = private / payload.name

    def run(tool, *args):
        subprocess.run(
            [
                sys.executable,
                "-ISB",
                str(ROOT / "tools/python314.py"),
                str(ROOT / "tools" / tool),
                *args,
            ],
            check=True,
        )

    run(
        "WindowsStart/pack.py",
        refs,
        payload,
        "--desktop",
        zip_path,
        "--desktop-sha256",
        digest(zip_path),
    )
    run("release_guard.py", "--archive", payload)
    run("WindowsUpdate/build.py", refs, key, payload, history, private)
    exe = private / f"MultiTunnelDL-{VERSION}-x64.exe"
    require(payload.read_bytes() in exe.read_bytes(), "Wrong installer payload")
    verify_installer(exe, "v" + VERSION)
    return exe


def archive_installer(exe, history):
    # Preserve the exact bytes for subsequent upgrades. Never replace an older release.
    folder = history / ("Matrix-" + VERSION)
    folder.mkdir(parents=True, exist_ok=True)
    target = folder / exe.name
    if not target.exists():
        with TemporaryDirectory(dir=folder, prefix=".pending-") as tmp:
            staged = Path(tmp) / exe.name
            shutil.copyfile(exe, staged)
            require(digest(staged) == digest(exe), "Installer archive mismatch")
            os.link(staged, target)
    require(
        digest(target) == digest(exe),
        "Different installer already archived for this version",
    )
    return target


def pair(stage, runtimes, out):
    out.mkdir(parents=True, exist_ok=True)
    with TemporaryDirectory(dir=out, prefix=".pair-") as tmp:
        base = Path(tmp)
        shared = base / "MultiTunnelDL"
        compose(stage, runtimes, shared)
        zip_path = base / f"MultiTunnelDL-{VERSION}-windows-x64.zip"
        tar_path = base / f"MultiTunnelDL-{VERSION}-linux-x64.tar.gz"
        with ZipFile(zip_path, "w", ZIP_DEFLATED, compresslevel=5) as z:
            for file in sorted(shared.rglob("*")):
                if file.is_file():
                    z.write(file, file.relative_to(shared).as_posix())
        add_linux(base, shared, zip_path, tar_path)
        subprocess.run(
            [
                sys.executable,
                "-ISB",
                str(ROOT / "tools/python314.py"),
                str(ROOT / "tools/release_guard.py"),
                "--source",
                str(shared),
            ],
            check=True,
        )
        exe = installer(base, zip_path)
        archive_installer(exe, Path(os.environ["MTDL_RELEASE_HISTORY"]).resolve())
        # Hand over the guarded build ZIP, never the legacy installer or an installed tree.
        payload = exe.parent / f"MultiTunnelDL-{VERSION}-Windows-x64.zip"
        subprocess.run(
            [
                sys.executable,
                "-ISB",
                str(ROOT / "tools/python314.py"),
                "tools/shared_setup.py",
                "pack",
                str(payload.resolve()),
                str((out / "SharedSetup").resolve()),
            ],
            cwd=ROOT / "dist/Windows",
            check=True,
        )
        sums = base / "SHA256SUMS.txt"
        sums.write_text(
            "".join(f"{digest(p)}  {p.name}\n" for p in (exe, zip_path, tar_path))
        )
        for p in (exe, zip_path, tar_path, sums):
            os.replace(p, out / p.name)


if __name__ == "__main__":
    os.umask(0o077)
    if sys.argv[1:2] == ["--verify-installer"]:
        if len(sys.argv) != 4:
            raise SystemExit("Expected one release tag and exactly one installer")
        verify_installer(Path(sys.argv[3]), sys.argv[2])
    elif sys.argv[1:2] == ["--from-windows"]:
        from_windows(*map(Path, sys.argv[2:]))
    else:
        pair(*map(Path, sys.argv[1:]))
