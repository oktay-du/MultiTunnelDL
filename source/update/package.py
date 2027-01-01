"""Make a private, reproducible AV-UPDATE-1 overlay from reviewed build outputs."""

import sys
import zipfile
from pathlib import Path

import adapter as a

ROOT = Path(__file__).absolute().parents[1]


def build(out, report):
    out = Path(out).resolve()
    a.require(not out.is_relative_to(ROOT), "output_must_be_external")
    out.mkdir(mode=0o700, exist_ok=False)
    files = {}
    for d in ("src", "tests", "tools", "update", "browser"):
        for p in (ROOT / d).rglob("*"):
            rel = p.relative_to(ROOT)
            if not p.is_file() or set(rel.parts) & {
                "bin",
                "obj",
                "dist",
                "__pycache__",
                ".venv",
                ".mono",
                "node_modules",
                ".vs",
                ".cache",
                ".git",
            }:
                continue
            files[rel.as_posix()] = a.digest(a.read(p))
    for n in (
        *a.INSTALLERS,
        "Build.ps1",
        "Directory.Build.props",
        "STEUERUNG.md",
        "GPU-PLANUNG.md",
        "APP-DESIGN.md",
        "Build-WindowsVision.ps1",
    ):
        files[n] = a.digest(a.read(ROOT / n))
    revision = a.digest(a.encode(files))
    manifest = {
        "schema": a.SCHEMA,
        "app_id": "mtdl",
        "version": a.VERSION,
        "build": a.BUILD,
        "revision": revision,
        "revision_type": "sha256-source-map",
        "platform": "windows-x64",
        "no_start": True,
        "windows_binaries": True,
        "provenance": "Private 0.8.33 source + handover comparison + Jarvis auto routing + offline/GPU fixes + unified desktop navigation + native Vision x64 rebuilt with MSVC and Windows SDK. C# compiler warning fixes and FLAC/PCR regression tests. Linux cross-publish SDK 10.0.405.",
        "baseline": "existing MultiTunnelDL 0.8.33 framework-dependent, local review required",
        "requires": [
            "PowerShell >=7.2 for wrappers",
            "CPython 3.14.11 x64",
            "Microsoft.NETCore.App 10 x64",
            "Microsoft.WindowsDesktop.App 10 x64",
            "Microsoft.AspNetCore.App 10 x64 for API",
        ],
        "config_schema": {
            "read": ["state.bin+ai-privacy/v1"],
            "write": "state.bin+ai-privacy/v1",
        },
        "entrypoints": {
            phase: "update/" + phase.title() + ".ps1"
            for phase in a.PHASES
            if phase != "apply"
        },
        "interpreter": "PowerShell >=7.2 + CPython 3.14.11 x64",
        "launch_contract": a.START,
        "retained_files": {},
        "native_vision_sha256": a.VISION_SHA,
        "model_routing": {
            "default": "jarvis",
            "selection": "auto",
            "hermes": "optional",
            "local_only": True,
        },
        "standalone": {
            "version": "1.0.3",
            "python": "3.14.11 x64",
            "dependencies": ["cryptography>=42", "psutil>=6"],
        },
        "settings": [
            {"id": "ai-privacy", "format": "json", "merge": "preserve-user-values"},
            {
                "id": "state-and-user-index",
                "format": "protected-binary",
                "merge": "preserve-byte-for-byte",
            },
            {
                "id": "hermes-studio-omniroute",
                "format": "external",
                "merge": "reference-only",
            },
        ],
        "files_manifest": "files.sha256",
        "payload_root": "payload/dist/Windows",
        "test_report": "TESTS.md",
        "requires_coordinator_confirmation": True,
        "install_mode": "stopped-overlay",
        "start_allowed": False,
    }
    content = {
        "app-update.json": a.encode(manifest),
        "TESTS.md": Path(report).read_bytes(),
        "update/adapter.py": a.read(ROOT / "update/adapter.py"),
        "README.md": a.read(ROOT / "update/README.md"),
    }
    for n in ("Plan", "Stage", "Migrate", "Verify", "Rollback", "InvokeUpdate"):
        content["update/" + n + ".ps1"] = a.read(ROOT / ("update/" + n + ".ps1"))
    for n in a.PAYLOAD_FILES:
        content[a.PREFIX + n] = a.read(ROOT / "dist/Windows" / n)
    a.require(
        a.old_hash(ROOT / "dist/Windows" / a.VISION) == a.VISION_SHA,
        "vision_pin_changed",
    )
    for name in ("LICENSE", "THIRD_PARTY.md", "hyperclix.txt", "libsodium.txt"):
        content["licenses/" + name] = a.read(ROOT / "dist/Windows" / name)
    content["files.sha256"] = "".join(
        a.digest(v) + "  " + k + "\n" for k, v in sorted(content.items())
    ).encode()
    zipname = "mtdl-" + a.BUILD + "-" + revision[:12] + ".zip"
    archive = out / zipname
    with zipfile.ZipFile(archive, "x") as z:
        for name, raw in sorted(content.items()):
            z.writestr(
                zipfile.ZipInfo(name, (2026, 12, 28, 0, 0, 0)),
                raw,
                compress_type=zipfile.ZIP_DEFLATED,
                compresslevel=7,
            )
    h = a.digest(archive.read_bytes())
    a.package(archive, h)
    for n in (
        "app-update.json",
        "files.sha256",
        "README.md",
        "update/adapter.py",
        "TESTS.md",
    ):
        (out / Path(n).name).write_bytes(content[n])
    (out / "source-map.json").write_bytes(a.encode(files))
    (out / (zipname + ".sha256")).write_text(
        h + "  " + zipname + "\n", encoding="ascii"
    )
    print(revision, zipname, h, len(content), archive.stat().st_size)


if __name__ == "__main__":
    build(*sys.argv[1:])
