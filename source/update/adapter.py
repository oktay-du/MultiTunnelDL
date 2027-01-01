"""AV-UPDATE-1 · mtdl. Offline only. Never imports or invokes packaged programs."""

import argparse
import hashlib
import io
import json
import os
import re
import shutil
import stat
import sys
import tempfile
import zipfile
from contextlib import contextmanager
from pathlib import Path

VERSION = "0.8.42"
BASE_VERSIONS = ("0.8.33", "0.8.36", "0.8.37", "0.8.38", "0.8.39", "0.8.40", VERSION)
BUILD = "0.8.42-av1.12"
SCHEMA = "AV-UPDATE-1"
PROGRAMS = (
    "MultiTunnelDL",
    "multitunneldl-cli",
    "multitunneldl-api",
    "multitunneldl-recovery",
)
BINARIES = {
    n + suffix
    for n in PROGRAMS
    for suffix in (".dll", ".exe", ".deps.json", ".runtimeconfig.json")
}
BINARIES.update(
    [
        "Acornima.dll",
        "BouncyCastle.Cryptography.dll",
        "Core.dll",
        "Jint.dll",
        "Microsoft.Extensions.DependencyInjection.Abstractions.dll",
        "Microsoft.Extensions.Logging.Abstractions.dll",
        "QRCoder.dll",
        "Renci.SshNet.dll",
        "SharpCompress.dll",
        "libsodium.dll",
        "vcruntime140.dll",
        "multitunneldl-api.staticwebassets.endpoints.json",
    ]
)
VISION = "MultiTunnelDL.Vision.dll"
BINARIES.add(VISION)
# Installers are inert payload files. Never run them during an update.
INSTALLERS = {
    "Install-PlayerGPU.ps1": "20ba3a5ac5f5ca98b28d28b81c58888da13cdf3022a6fdd2cb0cd804c735e557",
    "Install-PlayerMFG.ps1": "185712e4aa88e096e9f788ee56de14b4bbcaa3a540caf7d935cc8cad3818870f",
    "Install-PlayerRTX.ps1": "23a10e932c73b5cbdc088c204fe47419ad74f85d7d4e221d4e59c8983c2eb307",
    "Install-WebRTC.ps1": "1fc0fd62479a47109890f93b14fb9c9a952ca7d1dc5d467b1a8d311ee09f7565",
}
PAYLOAD_FILES = BINARIES | INSTALLERS.keys()
VISION_SHA = "6505e191ab54be84cdac80df5c070498f02c44a958103b03be0eacc7604f2903"
OLD_VISION_SHA = "39f1ac087d859be852131dab536066032853801fc94c9537186c7c8b2cb04391"
PREFIX = "payload/dist/Windows/"
START = {
    "production": {
        "target": "dist/Windows/MultiTunnelDL.exe",
        "cwd": "dist/Windows",
        "args": [],
    },
    "hermes": {
        "target": "dist/Windows/multitunneldl-cli.exe",
        "cwd": ".",
        "args": ["hermes-local"],
    },
}
PHASES = ("plan", "stage", "migrate", "verify", "apply", "rollback")
RESERVED = re.compile(r"^(con|aux|nul|prn|com[1-9]|lpt[1-9])($|\.)", re.IGNORECASE)


class Conflict(Exception):
    pass


def require(ok, code):
    if not ok:
        raise Conflict(code)


def digest(data):
    return hashlib.sha256(data).hexdigest()


def encode(obj):
    return (
        json.dumps(
            obj,
            sort_keys=True,
            ensure_ascii=False,
            separators=(",", ":"),
            allow_nan=False,
        )
        + "\n"
    ).encode()


def parse(raw):
    def pairs(items):
        seen = set()
        obj = {}
        for key, val in items:
            require(key.casefold() not in seen, "duplicate_key")
            seen.add(key.casefold())
            obj[key] = val
        return obj

    value = json.loads(
        raw.decode("utf-8-sig"),
        object_pairs_hook=pairs,
        parse_constant=lambda _: require(False, "invalid_number"),
    )
    require(isinstance(value, dict), "object_required")
    return value


def check_name(name):
    require(
        isinstance(name, str)
        and 0 < len(name) <= 200
        and all(
            re.fullmatch(r"[A-Za-z0-9_.-]+", s)
            and not s.endswith(".")
            and not RESERVED.match(s)
            for s in name.split("/")
        ),
        "unsafe_member",
    )


def checked(path):
    path = Path(path)
    require(
        path.is_absolute()
        and ".." not in path.parts
        and not str(path).startswith(("//", "\\\\")),
        "absolute_local_path",
    )
    for part in (*reversed(path.parents), path):
        if part.name:
            require(
                ":" not in part.name
                and not part.name.endswith((" ", "."))
                and not RESERVED.match(part.name),
                "invalid_path",
            )
        try:
            info = part.lstat()
        except FileNotFoundError:
            continue
        require(
            not stat.S_ISLNK(info.st_mode)
            and not getattr(info, "st_file_attributes", 0) & 1024,
            "link_or_reparse",
        )
        if part == path and stat.S_ISREG(info.st_mode):
            require(info.st_nlink == 1, "linked_file")
        else:
            require(stat.S_ISDIR(info.st_mode), "unexpected_file_type")
    return path


def read(p, limit=256 * 1024**2):
    p = checked(p)
    require(p.is_file() and p.stat().st_size <= limit, "missing_or_oversized")
    return p.read_bytes()


def old_hash(p):
    return digest(read(p)) if checked(p).exists() else None


def put(p, data, expected=None):
    # New files use exclusive creation, replacements stay on the same filesystem.
    checked(p)
    require(checked(p.parent).is_dir(), "missing_parent")
    if expected is None:
        with p.open("xb") as f:
            f.write(data)
            f.flush()
            os.fsync(f.fileno())
    else:
        fd, tmp = tempfile.mkstemp(dir=p.parent, prefix=".mtdl-update-")
        try:
            with os.fdopen(fd, "wb") as f:
                f.write(data)
                f.flush()
                os.fsync(f.fileno())
            require(old_hash(p) == expected, "concurrent_change")
            os.replace(tmp, p)
        finally:
            Path(tmp).unlink(missing_ok=True)
    require(old_hash(p) == digest(data), "write_failed")


def pe64(buf):
    require(buf[:2] == b"MZ" and len(buf) > 64, "bad_launcher")
    i = int.from_bytes(buf[60:64], "little")
    require(buf[i : i + 6] == b"PE\x00\x00\x64\x86", "not_windows_x64")


def package(path, expected, release=None):
    raw = path if isinstance(path, bytes) else read(path, 96 * 1024**2)
    require(len(raw) <= 96 * 1024**2, "size_limit")
    require(digest(raw) == expected, "archive_sha256")
    entries = {}
    seen = set()
    with zipfile.ZipFile(io.BytesIO(raw)) as z:
        require(
            len(z.infolist()) <= 96
            and sum(f.file_size for f in z.infolist()) <= 128 * 1024**2,
            "size_limit",
        )
        for f in z.infolist():
            check_name(f.filename)
            require(
                f.orig_filename == f.filename
                and f.filename.casefold() not in seen
                and stat.S_IFMT(f.external_attr >> 16) in (0, stat.S_IFREG)
                and not (f.external_attr & 1024)
                and not (f.flag_bits & 1),
                "invalid_member",
            )
            seen.add(f.filename.casefold())
            entries[f.filename] = z.read(f)
    require(
        {"app-update.json", "files.sha256", "update/adapter.py"} <= entries.keys()
        and sum(k.lower().endswith("app-update.json") for k in entries) == 1,
        "missing_metadata",
    )
    listing = entries.pop("files.sha256")
    require(
        listing
        == "".join(
            digest(v) + "  " + k + "\n" for k, v in sorted(entries.items())
        ).encode(),
        "file_hashes",
    )
    manifest = parse(entries["app-update.json"])
    require(
        manifest.get("app_id") == "mtdl"
        and manifest.get("schema") == SCHEMA
        and manifest.get("version") == (release["version"] if release else VERSION)
        and manifest.get("build") == (release["build"] if release else BUILD)
        and manifest.get("retained_files") == {}
        and manifest.get("native_vision_sha256") == VISION_SHA
        and manifest.get("start_allowed") is False
        and manifest.get("payload_root") == PREFIX.rstrip("/")
        and manifest.get("config_schema")
        == {"read": ["state.bin+ai-privacy/v1"], "write": "state.bin+ai-privacy/v1"}
        and manifest.get("platform") == "windows-x64"
        and manifest.get("no_start") is True
        and manifest.get("launch_contract") == START
        and manifest.get("files_manifest") == "files.sha256"
        and re.fullmatch("[a-f0-9]{64}", manifest.get("revision", "")),
        "package_identity",
    )
    local = (
        __loader__.get_data(__file__)
        if hasattr(__loader__, "archive")
        else read(Path(__file__).absolute())
    )
    require(entries["update/adapter.py"] == local, "different_adapter")
    expected_names = {"app-update.json", "TESTS.md", "README.md", "update/adapter.py"}
    expected_names.update(
        "licenses/" + n
        for n in ("LICENSE", "THIRD_PARTY.md", "hyperclix.txt", "libsodium.txt")
    )
    expected_names.update(
        "update/" + n + ".ps1"
        for n in ("Plan", "Stage", "Migrate", "Verify", "Rollback", "InvokeUpdate")
    )
    require(
        entries.keys() == expected_names | {PREFIX + n for n in PAYLOAD_FILES},
        "unexpected_payload",
    )
    if release:
        require(
            digest(listing) == release["files_sha256"]
            and digest(entries["app-update.json"]) == release["manifest_sha256"]
            and manifest["revision"] == release["revision"],
            "metadata_hash",
        )
    payload = {k[len(PREFIX) :]: v for k, v in entries.items() if k.startswith(PREFIX)}
    require(payload.keys() == PAYLOAD_FILES, "unexpected_payload")
    require(
        all(digest(payload[n]) == sha for n, sha in INSTALLERS.items()),
        "wrong_installer_payload",
    )
    require(digest(payload[VISION]) == VISION_SHA, "wrong_vision_payload")
    pe64(payload[VISION])
    for name in PROGRAMS:
        pe64(payload[name + ".exe"])
        deps = parse(payload[name + ".deps.json"])
        require(
            any(
                k.casefold() == (name + "/" + manifest["version"]).casefold()
                for k in deps["libraries"]
            ),
            "payload_version_conflict",
        )
        target = deps["runtimeTarget"]["name"]
        require(
            target.endswith("/win-x64")
            and parse(payload[name + ".runtimeconfig.json"])["runtimeOptions"]["tfm"]
            == "net10.0",
            "wrong_runtime",
        )
        for lib in deps["targets"][target].values():
            for kind in ("native", "runtime"):
                for filename in lib.get(kind, {}):
                    require(filename.split("/")[-1] in BINARIES, "dependency_missing")
    return manifest, payload


def prefs(raw):
    require(
        2 <= len(raw) <= 1024 and not raw.startswith(b"\xef\xbb\xbf"),
        "policy_encoding_or_size",
    )
    cfg = parse(raw)
    fields = {k.lower(): v for k, v in cfg.items()}
    for version in ("schema", "schemaversion", "version"):
        if version in fields:
            require(
                type(fields[version]) is int and fields[version] in (0, 1),
                "unsupported_schema",
            )
    require(
        len({fields[k] for k in ("schema", "schemaversion", "version") if k in fields})
        <= 1,
        "schema_conflict",
    )
    require(
        all(type(fields.get(k)) is bool for k in ("onlinedisabled", "localdisabled")),
        "invalid_privacy",
    )
    for k in (
        "schedulegpu",
        "useunsloth",
        "parallelvideoandtext",
        "enhancevideo",
        "wandoverlay",
        "videodenoise",
        "videosupersample",
        "videolight",
        "videosmooth",
        "enhanceposters",
    ):
        require(k not in fields or type(fields[k]) is bool, "invalid_setting")
    require(
        type(fields.get("textmodel", "auto")) is str
        and type(fields.get("videostrength", 75)) is int,
        "invalid_setting",
    )
    if "schedulegpu" in fields:
        return raw
    # Add only the backwards-compatible default. Do not reserialize other keys or numbers.
    index = raw.rindex(b"}")
    migrated = raw[:index] + b',"scheduleGpu":false' + raw[index:]
    require(
        len(migrated) <= 1024 and parse(migrated) == {**cfg, "scheduleGpu": False},
        "migration_conflict",
    )
    return migrated


def state_names(home):
    folders = [home]
    for p in home.iterdir():
        if re.fullmatch("user-[a-f0-9]{32}", p.name):
            require(checked(p).is_dir(), "profile_invalid")
            folders.append(p)
    require(
        checked(home / "benutzer-v1.bin").is_file()
        or (len(folders) == 1 and checked(home / "state.bin").is_file()),
        "data_root_not_recognized",
    )
    result = {}
    for folder in folders:
        for name in ("state.bin", "ai-privacy.json", "benutzer-v1.bin"):
            path = folder / name
            require(not checked(folder / (name + ".tmp")).exists(), "pending_write")
            if checked(path).exists():
                key = "data/" + path.relative_to(home).as_posix()
                check_name(key)
                result[key] = path
    return result


def verify_links(file, root, data):
    notes = []
    if not file:
        return ["local_bindings_pending"]
    item = file if isinstance(file, dict) else parse(read(file, 131072))
    require(checked(item["data_root"]) == data, "data_root_mismatch")
    for key, contract in START.items():
        link = item[key]
        require(
            checked(link["target"]) == root / contract["target"]
            and checked(link["cwd"]) == root / contract["cwd"]
            and link["args"] == contract["args"],
            "shortcut_mismatch",
        )
    for field in ("hermes_profile", "studio", "omniroute", "omniroute_expected"):
        if not item.get(field) or not checked(item[field]).is_file():
            notes.append(field + "_missing")
    if (
        item.get("omniroute")
        and item.get("omniroute_expected")
        and checked(item["omniroute"]) != checked(item["omniroute_expected"])
    ):
        notes.append("omniroute_path_mismatch")
    return notes


def unlocked(path):
    if not checked(path).exists():
        return
    require(path.is_file() and path.stat().st_mode & stat.S_IWUSR, "target_blocked")
    if os.name == "nt":
        import ctypes as c
        from ctypes import wintypes as w

        openfile = c.windll.kernel32.CreateFileW
        openfile.argtypes = [
            w.LPCWSTR,
            w.DWORD,
            w.DWORD,
            w.LPVOID,
            w.DWORD,
            w.DWORD,
            w.HANDLE,
        ]
        openfile.restype = w.HANDLE
        h = openfile(str(path), 0x80000000, 0, None, 3, 0, None)
        require(h != c.c_void_p(-1).value, "target_busy")
        c.windll.kernel32.CloseHandle(w.HANDLE(h))
    else:
        import fcntl

        with path.open("rb") as f:
            try:
                fcntl.flock(f, fcntl.LOCK_EX | fcntl.LOCK_NB)
            except BlockingIOError:
                raise Conflict("target_busy")


def guard_roots(root, home, stage):
    for path in (root, home, stage):
        checked(path)
        require(path.parent != path, "volume_root")
    require(root.is_dir() and home.is_dir() and stage.parent.is_dir(), "root_missing")
    for a, b in ((root, home), (root, stage), (home, stage)):
        require(
            not a.is_relative_to(b) and not b.is_relative_to(a), "overlapping_roots"
        )
    folder = checked(root / "dist" / "Windows")
    require(folder.is_dir(), "production_missing")
    return folder


def screen(folder, home, targets, versions=BASE_VERSIONS):
    require(
        old_hash(folder / VISION) in {OLD_VISION_SHA, VISION_SHA},
        "vision_missing_or_changed",
    )
    unlocked(home / "engine.lock")
    for p in targets.values():
        unlocked(p)
    for name in PROGRAMS[:2]:
        pe64(read(folder / (name + ".exe")))
    require(checked(folder / "Core.dll").is_file(), "core_missing")
    for n in PROGRAMS[:2]:
        require(
            all(
                checked(folder / (n + s)).is_file()
                for s in (".dll", ".deps.json", ".runtimeconfig.json")
            ),
            "baseline_incomplete",
        )
    # Do not silently mix a framework-dependent build with a private runtime.
    for lib in ("hostfxr.dll", "coreclr.dll", "hostpolicy.dll"):
        require(not checked(folder / lib).exists(), "self_contained_conflict")
    common_versions = set(versions)
    for n in PROGRAMS:
        cfg = checked(folder / (n + ".runtimeconfig.json"))
        if cfg.exists():
            options = parse(read(cfg, 131072))["runtimeOptions"]
            require(
                options.get("tfm") == "net10.0"
                and not options.get("includedFrameworks"),
                "runtime_conflict",
            )
        deps = checked(folder / (n + ".deps.json"))
        if deps.exists():
            libs = parse(read(deps))["libraries"]
            common_versions = {
                v
                for v in common_versions
                if any(name.casefold() == (n + "/" + v).casefold() for name in libs)
            }
            require(common_versions, "baseline_version_conflict")


def target_map(folder, home):
    result = {"windows/" + name: folder / name for name in sorted(PAYLOAD_FILES)}
    result.update(state_names(home))
    return result


def candidate(name, original, payload):
    if name.startswith("windows/"):
        return payload[name.split("/")[1]]
    if name.endswith("/ai-privacy.json"):
        return prefs(original)
    return original


def identity(root, home):
    return digest(encode([os.path.normcase(str(p)) for p in (root, home)]))


def make_snapshot(a, targets, payload):
    sizes = [p.stat().st_size for p in targets.values() if p.exists()]
    need = 2 * sum(sizes) + sum(map(len, payload.values())) + 32 * 1024**2
    require(shutil.disk_usage(a.stage.parent).free >= need, "insufficient_space")
    require(not a.stage.exists(), "stage_exists")
    if a.phase == "stage":
        a.stage.mkdir(mode=0o700)
        for d in ("backup", "candidate"):
            (a.stage / d).mkdir(mode=0o700)
    records = {}
    for name, path in targets.items():
        original = read(path) if path.exists() else None
        new = candidate(name, original, payload)
        before = digest(original) if original is not None else None
        after = digest(new)
        records[name] = [before, after]
        if a.phase == "stage":
            for d, buf in (
                ("backup", original),
                ("candidate", original if name.startswith("data/") else new),
            ):
                if buf is None:
                    continue
                p = checked(a.stage / d / name)
                p.parent.mkdir(parents=True, mode=0o700, exist_ok=True)
                put(p, buf)
    require(
        all(old_hash(p) == records[k][0] for k, p in targets.items()), "source_changed"
    )
    snap = encode(
        {
            "schema": SCHEMA,
            "root": identity(a.root, a.data),
            "archive": a.sha256,
            "files": records,
        }
    )
    if a.phase == "stage":
        require(
            not getattr(a, "planned", None) or digest(snap) == a.planned,
            "preview_changed",
        )
        put(a.stage / "snapshot.json", snap)
    return digest(snap), records


def validated(a, targets, payload):
    raw = read(a.stage / "snapshot.json", 2 * 1024**2)
    require(digest(raw) == a.receipt, "wrong_receipt")
    snap = parse(raw)
    require(
        snap["archive"] == a.sha256
        and snap["schema"] == SCHEMA
        and snap["root"] == identity(a.root, a.data)
        and snap["files"].keys() == targets.keys(),
        "wrong_baseline",
    )
    records = snap["files"]
    for name, (before, after) in records.items():
        backup = a.stage / "backup" / name
        require(old_hash(backup) == before, "backup_changed")
        original = read(backup) if before is not None else None
        if a.phase == "rollback":
            continue
        new = candidate(name, original, payload)
        require(digest(new) == after, "candidate_mismatch")
        p = a.stage / "candidate" / name
        present = old_hash(p)
        if (
            a.phase == "migrate"
            and present == before
            and before != after
            and name.endswith("/ai-privacy.json")
        ):
            put(p, new, before)
        require(old_hash(p) == after, "staged_change_or_migration_pending")
    return records


def replace_target(path, buf, old):
    require(old_hash(path) == old, "concurrent_change")
    if buf is None:
        path.unlink()
    elif old is None:
        # Publish a complete new file without replacing any concurrently created file.
        fd, tmp = tempfile.mkstemp(dir=path.parent, prefix=".mtdl-new-")
        try:
            with os.fdopen(fd, "wb") as f:
                f.write(buf)
                f.flush()
                os.fsync(f.fileno())
            if os.name == "nt":
                os.rename(tmp, path)
            else:
                os.link(tmp, path)
        finally:
            Path(tmp).unlink(missing_ok=True)
    else:
        put(path, buf, old)
    require(old_hash(path) == (None if buf is None else digest(buf)), "replace_failed")


def reconcile(a, targets, records, undo):
    # Snapshot is the write-ahead record. Every destination must match old or new.
    idx = 0 if undo else 1
    for k, p in targets.items():
        require(old_hash(p) in records[k], "local_changes")
    names = sorted(records, key=lambda k: k.endswith(".exe"), reverse=undo)
    for k in names:
        path = targets[k]
        desired = records[k][idx]
        if old_hash(path) == desired:
            continue
        unlocked(path)
        buf = (
            read(a.stage / ("backup" if undo else "candidate") / k) if desired else None
        )
        require(desired is None or digest(buf) == desired, "source_changed")
        replace_target(path, buf, records[k][1 - idx])
    require(
        all(old_hash(p) == records[k][idx] for k, p in targets.items()),
        "postcheck_failed",
    )


def execute(a):
    folder = guard_roots(a.root, a.data, a.stage)
    # Rollback can use the pinned local snapshot even if the update ZIP has become unreadable.
    if a.phase != "rollback" or not a.confirm_stopped:
        manifest, payload = package(a.archive, a.sha256, getattr(a, "release", None))
        if getattr(a, "files_sha256", None):
            with zipfile.ZipFile(
                io.BytesIO(a.archive) if isinstance(a.archive, bytes) else a.archive
            ) as zip_file:
                require(
                    digest(zip_file.read("files.sha256")) == a.files_sha256, "list_hash"
                )
        notes = verify_links(a.bindings, a.root, a.data)
    else:
        payload = {}
        notes = []
    if a.phase != "rollback":
        require(not checked(a.stage / "restored").exists(), "transaction_closed")
    targets = target_map(folder, a.data)
    if a.phase in ("plan", "stage", "apply", "verify", "migrate"):
        screen(folder, a.data, targets, getattr(a, "versions", BASE_VERSIONS))
    else:
        unlocked(a.data / "engine.lock")
        for path in targets.values():
            unlocked(path)
    if a.phase in ("plan", "stage"):
        receipt, records = make_snapshot(a, targets, payload)
        status = "planned" if a.phase == "plan" else "staged"
    else:
        receipt = a.receipt
        records = validated(a, targets, payload)
        before = all(old_hash(p) == records[k][0] for k, p in targets.items())
        after = all(old_hash(p) == records[k][1] for k, p in targets.items())
        if a.phase == "rollback" and not a.confirm_stopped:
            require(before, "live_rollback_requires_coordinator")
            destination = checked(a.stage / "restored")
            destination.mkdir(mode=0o700, exist_ok=True)
            for k, (h, _) in records.items():
                if h is None:
                    continue
                out = checked(destination / k)
                if not out.exists():
                    out.parent.mkdir(parents=True, exist_ok=True, mode=0o700)
                    buf = read(a.stage / "backup" / k)
                    require(digest(buf) == h, "backup_changed")
                    put(out, buf)
                require(old_hash(out) == h, "restore_changed")
            status = "verified_restore_copy"
        elif a.phase == "migrate":
            require(before, "local_changes")
            status = "migrated_copy"
        elif a.phase == "verify":
            require(before or after, "local_changes_or_partial")
            status = "verified_staging" if before else "verified_installed"
        else:
            require(a.confirm_stopped, "stopped_confirmation_required")
            if a.phase == "apply":
                require(
                    shutil.disk_usage(folder).free
                    >= max(map(len, payload.values())) + sum(map(len, payload.values()))
                    and shutil.disk_usage(a.data).free >= 1024**2,
                    "insufficient_space",
                )
                require(a.bindings and a.confirm_prerequisites, "local_review_required")
                require(
                    before or after or getattr(a, "resume", False),
                    "local_changes_or_partial",
                )
                if not after:
                    try:
                        reconcile(a, targets, records, False)
                    except Exception as apply_error:
                        try:
                            reconcile(a, targets, records, True)
                        except Exception as rollback_error:
                            raise Conflict("rollback_required") from rollback_error
                        raise Conflict("apply_failed_restored") from apply_error
                status = "installed_stopped"
            else:
                reconcile(a, targets, records, True)
                status = "restored_stopped"
    changes = sum(v[0] != v[1] for v in records.values())
    policy_change = any(
        k.endswith("/ai-privacy.json") and v[0] != v[1] for k, v in records.items()
    )
    return dict(
        status=status,
        receipt=receipt,
        warnings=notes,
        changed_files=changes,
        config_change="add_missing_scheduleGpu_false" if policy_change else "preserve",
        test="hashes_and_structure",
        conflicts=[],
        rollback="snapshot+receipt",
        **({"revision": manifest["revision"]} if a.phase != "rollback" else {}),
    )


@contextmanager
def public_errors():
    """Keep unexpected filesystem and provider errors out of public JSON."""
    try:
        yield
    except Conflict:
        raise
    except Exception as exc:
        raise Conflict("invalid_or_inaccessible") from exc


def main():
    parser = argparse.ArgumentParser(allow_abbrev=False)
    parser.add_argument("phase", choices=PHASES)
    for k in ("root", "data", "stage"):
        parser.add_argument("--" + k, type=Path, required=True)
    parser.add_argument("--archive", type=Path)
    parser.add_argument("--sha256", required=True)
    parser.add_argument("--receipt")
    parser.add_argument("--files-sha256")
    parser.add_argument("--bindings", type=Path)
    parser.add_argument("--confirm-stopped", action="store_true")
    parser.add_argument("--confirm-prerequisites", action="store_true")
    a = parser.parse_args()
    report = {
        "app_id": "mtdl",
        "version": VERSION,
        "build": BUILD,
        "schema": SCHEMA,
        "phase": a.phase,
        "schema_before": "state.bin+ai-privacy/v1",
        "schema_after": "state.bin+ai-privacy/v1",
        "no_start": True,
        "started": False,
        "installation_ready": False,
        "change_type": a.phase,
    }
    try:
        require(a.archive or a.phase == "rollback", "archive_required")
        with public_errors():
            report.update(execute(a), ok=True)
    except Conflict as exc:
        code = str(exc)
        report.update(
            ok=False,
            conflicts=[code],
            status="blocked",
            test="incomplete",
            rollback="keep_snapshot",
        )
    print(encode(report).decode(), end="")
    return 0 if report["ok"] else 1


def isolated_entry() -> int:
    # Keep the signed adapter self-contained. Its CLI uses the standard library only.
    import platform
    import sysconfig

    if (
        sys.implementation.name != "cpython"
        or platform.python_version() != "3.14.11"
        or sys.maxsize != 2**63 - 1
        or platform.machine().lower() not in ("amd64", "x86_64")
        or sysconfig.get_config_var("Py_GIL_DISABLED")
        or not sys._is_gil_enabled()
    ):
        raise SystemExit("Expected regular CPython 3.14.11 x64")
    mode = os.environ.get("MTDL_PYTHON_JIT", "1")
    if mode not in ("0", "1"):
        raise SystemExit("Invalid JIT mode")
    if sys.flags.isolated:
        import subprocess

        env = {
            k: v
            for k, v in os.environ.items()
            if not k.upper().startswith(("PYTHON", "__PYVENV_LAUNCHER__"))
        }
        env["PYTHON_JIT"] = mode
        # The parent supplies only its own absolute, isolated stdlib paths.
        roots = [p for p in sys.path if os.path.isabs(p)]
        code = (
            f"import sys;sys.path[:]={roots!r};import runpy;sys.argv.pop(0);"
            "runpy.run_path(sys.argv[0],run_name='__main__')"
        )
        return subprocess.call(
            [
                sys.executable,
                "-sPSB",
                "-X",
                "utf8",
                "-c",
                code,
                str(Path(__file__).resolve()),
                *sys.argv[1:],
            ],
            env=env,
        )
    if (
        not (sys.flags.no_site and sys.flags.safe_path and sys.flags.no_user_site)
        or sys.flags.optimize
    ):
        raise SystemExit("Start the adapter with -ISB")
    jit = getattr(sys, "_jit", None)
    enabled = bool(jit and jit.is_enabled())
    print(
        f"adapter JIT available={bool(jit and jit.is_available())} enabled={enabled}",
        file=sys.stderr,
    )
    if enabled and mode == "0":
        raise SystemExit("Unexpected adapter JIT activation")
    return main()


if __name__ == "__main__":
    sys.exit(isolated_entry())
