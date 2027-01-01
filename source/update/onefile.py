"""MultiTunnelDL private standalone updater. No process launch, no dependency installation."""

import argparse
import os
import platform
import sys
import uuid
import zipfile
from pathlib import Path

import adapter as a
import channel
import psutil
from adapter import (
    Conflict,
    checked,
    digest,
    encode,
    old_hash,
    parse,
    put,
    read,
    require,
)

# Only the three known private offline packages may migrate within version 0.8.33.
# This does not relax signed channel version checks.
OLD_OFFLINE = {
    "0.8.33-av1.4": "3d0fa05e5eb6d2fc84ae29147e0088fece69be6ed9f72d09dfbe0708958cca20",
    "0.8.33-av1.2": "a6346b851edd63c95223aff3ae6b9c123acb9f4bee3c85215e89f744d53d06e4",
    "0.8.33-av1.3": "45f28a05de5a1a25a032517595142c56764d17a875b00cf93d050ee2e5d6776b",
}


def bundled(archive):
    with zipfile.ZipFile(archive) as z:
        require(len(set(z.namelist())) == len(z.namelist()), "duplicate_files")
        meta = parse(z.read("bundle.json"))
        m = channel.authenticate(meta["release"], "offline/mtdl", meta["public"])
        blob, manifest = channel.validate(z.read(channel.ASSET), m)
        return blob, manifest, meta["previous"]


def possible(candidates, kind):
    matches = []
    for p in candidates:
        if p is None:
            continue
        p = checked(p)
        if not p.is_dir():
            continue
        if kind == "root":
            if not checked(p / "dist/Windows/MultiTunnelDL.exe").is_file():
                continue
        elif not any(
            checked(p / n).is_file() for n in ("state.bin", "benutzer-v1.bin")
        ):
            continue
        if p not in matches:
            matches.append(p)
    return matches


def choose(candidates, kind, ask):
    options = possible(candidates, kind)
    require(options, "missing_" + kind)
    if len(options) == 1:
        return options[0]
    for i, p in enumerate(options, 1):
        print(i, p, file=sys.stderr)
    selected = ask("Selection --" + kind + " (number): ").strip()
    require(
        selected.isdigit() and 1 <= int(selected) <= len(options), "ambiguous_" + kind
    )
    return options[int(selected) - 1]


def detect(opts, local, ask):
    env = os.environ
    roots = [
        Path.cwd(),
        Path(sys.argv[0]).absolute().parent,
        local / "Programs" / "MultiTunnelDL",
    ]
    for k in ("MULTITUNNELDL_ROOT", "ProgramFiles", "USERPROFILE"):
        if env.get(k):
            p = Path(env[k])
            roots.extend(
                [p]
                if k == "MULTITUNNELDL_ROOT"
                else [
                    p / "MultiTunnelDL",
                    p / "Documents" / "MultiTunnelDL",
                    p / "Desktop" / "MultiTunnelDL",
                ]
            )
    if os.name == "nt" and not opts.root:
        import winreg

        for hive in (winreg.HKEY_CURRENT_USER, winreg.HKEY_LOCAL_MACHINE):
            try:
                with winreg.OpenKey(
                    hive,
                    r"Software\Microsoft\Windows\CurrentVersion\Uninstall\MultiTunnelDL",
                ) as key:
                    roots.append(Path(winreg.QueryValueEx(key, "InstallLocation")[0]))
            except FileNotFoundError:
                pass
    for p in opts.search or []:
        p = checked(p)
        roots.append(p)
        roots.extend(sorted(p.iterdir()))
    root = choose([opts.root] if opts.root else roots, "root", ask)
    data = [local / "MultiTunnelDL"]
    if env.get("MULTITUNNELDL_DATA"):
        override = checked(Path(env["MULTITUNNELDL_DATA"]))
        require(possible([override], "data"), "data_override_missing")
        data.insert(0, override)
    return root, choose([opts.data] if opts.data else data, "data", ask)


def check_processes(rows):
    for row in rows:
        name = (row.get("name") or "").lower().removesuffix(".exe")
        require(name not in {p.lower() for p in a.PROGRAMS}, "app_running")
        if name == "dotnet":
            require(
                row.get("cmdline")
                and not any(
                    Path(x).name.lower() in {p.lower() + ".dll" for p in a.PROGRAMS}
                    for x in row["cmdline"]
                ),
                "dotnet_busy_or_unknown",
            )


def windows_check():
    require(
        os.name == "nt"
        and sys.maxsize > 2**32
        and platform.machine().lower() in ("amd64", "x86_64"),
        "windows_x64_required",
    )
    check_processes(p.info for p in psutil.process_iter(["name", "cmdline"]))
    import winreg

    try:
        with winreg.OpenKey(
            winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\dotnet\Setup\InstalledVersions\x64"
        ) as k:
            folder = Path(winreg.QueryValueEx(k, "InstallLocation")[0])
    except FileNotFoundError:
        folder = Path(os.environ["ProgramFiles"]) / "dotnet"
    for component in (
        "Microsoft.NETCore.App",
        "Microsoft.WindowsDesktop.App",
        "Microsoft.AspNetCore.App",
    ):
        runtime = checked(folder / "shared" / component)
        require(
            runtime.is_dir()
            and any(
                a.re.fullmatch(r"10\.0\.\d+", x.name)
                and checked(x).is_dir()
                and checked(x / (component + ".deps.json")).is_file()
                for x in runtime.iterdir()
            ),
            "runtime_missing_" + component,
        )


def show(phase, status, **details):
    print(
        encode(
            dict(
                app_id="mtdl",
                schema=a.SCHEMA,
                no_start=True,
                started=False,
                installation_ready=False,
                phase=phase,
                status=status,
                **details,
            )
        )
        .decode()
        .strip(),
        flush=True,
    )


def phase(tx, action):
    tx.phase = action
    r = a.execute(tx)
    show(action, **r)
    return r


# Older packages did not track these scripts. Only replace known versions.
LEGACY_SCRIPTS = {
    "Install-PlayerGPU.ps1": "8154482a07ebf7aa3a9933518de3523bfaf52302620af97980d2f37ae359ad6c",
    "Install-PlayerMFG.ps1": "d9e6f69238d91b585171291a14b46114a64ff087e552f12143328e8c31f139ee",
    "Install-PlayerRTX.ps1": "f3c3f6f3604c63ba8ef443b19996ac07144d49e38dfafb7456bf41e143be18a4",
    "Install-WebRTC.ps1": "57852f49acff07bfb3ca5aa9eb398df8558ad14838f67de28ac0a0b581204e1b",
}


def fingerprint(folder):
    return {n: old_hash(folder / n) for n in sorted(a.PAYLOAD_FILES)}


def review(tx, known):
    folder = a.guard_roots(tx.root, tx.data, tx.stage)
    current = fingerprint(folder)
    _, payload = a.package(tx.archive, tx.sha256, tx.release)
    future = {n: digest(buf) for n, buf in payload.items()}
    for name, previous in LEGACY_SCRIPTS.items():
        require(
            current[name] in {None, previous, future[name]}
            or any(current[name] == old.get(name) for old in known),
            "unrecognized_local_build",
        )
    require(
        any(
            all(
                (
                    h == baseline[n]
                    or h is None
                    and n.startswith(("multitunneldl-api.", "multitunneldl-recovery."))
                )
                for n, h in current.items()
                if n in a.BINARIES
            )
            for baseline in [*known, future]
        ),
        "unrecognized_local_build",
    )
    preview = phase(tx, "plan")
    require(current == fingerprint(folder), "preview_changed")
    changes = [n for n, h in current.items() if h and h != future[n]]
    additions = [n for n, h in current.items() if h is None]
    show(
        "preview",
        "review",
        build=tx.release["build"],
        revision=tx.release["revision"],
        sha256=tx.sha256,
        replace=changes,
        add=additions,
        settings=preview["config_change"],
        default_model="jarvis",
        hermes="optional",
    )
    return preview


def approved(ask, word):
    require(
        ask("For confirmation " + word + " eingeben: ").strip() == word, "cancelled"
    )


def transaction(root, data, stage, blob, m, versions):
    links = {
        name: {
            "target": str(root / spec["target"]),
            "cwd": str(root / spec["cwd"]),
            "args": spec["args"],
        }
        for name, spec in a.START.items()
    }
    links["data_root"] = str(data)
    return argparse.Namespace(
        root=root,
        data=data,
        stage=stage,
        bindings=links,
        archive=blob,
        sha256=m["sha256"],
        release=m,
        versions=versions,
        receipt=None,
        confirm_stopped=False,
        confirm_prerequisites=False,
    )


def directory(p):
    checked(p).mkdir(mode=0o700, exist_ok=True)
    require(checked(p).is_dir(), "private_directory")


def run(opts, archive, local, ask=input, preflight=windows_check):
    blob, m, known = bundled(archive)
    if opts.inspect:
        show("inspect", "valid", release=m)
        return
    preflight()
    work = checked(local / "MultiTunnelDL-Updater")
    channel_path = checked(work / "github.json")
    if opts.connect:
        cfg = channel.binding(*opts.connect)
        require(not channel_path.exists(), "channel_exists")
        print(
            "Public repository and independently confirmed Ed25519 key:",
            *opts.connect,
            file=sys.stderr,
        )
        approved(ask, "VERBINDEN")
        directory(work)
        put(channel_path, encode(cfg))
        show("connect", "configured_offline")
        return
    root, data = detect(opts, local, ask)
    print("Installation:", root, "\nDaten:", data, file=sys.stderr)
    require(
        not any(p.is_relative_to(work) or work.is_relative_to(p) for p in (root, data)),
        "overlapping_roots",
    )
    directory_id = a.identity(root, data)
    space = checked(work / directory_id)
    pointer = checked(space / "journal.json")
    prior = old_hash(pointer)
    journal = parse(read(pointer, 32768)) if prior else None
    embedded = m
    floor = m
    versions = set(a.BASE_VERSIONS)
    if journal:
        require(
            journal["identity"] == directory_id
            and a.re.fullmatch("[0-9a-f]{32}", journal["id"]),
            "wrong_journal",
        )
        require(
            journal["state"] in ("pending", "installed", "restored"), "invalid_journal"
        )
        versions.update(journal["versions"])
        floor = journal["floor"]
    previous_private = (
        floor["repository"] == "offline/mtdl"
        and floor["version"] == "0.8.33"
        and floor["build"] in OLD_OFFLINE
        and OLD_OFFLINE[floor["build"]] == floor["sha256"]
    )
    require(
        previous_private
        or channel.version(floor["version"]) >= channel.version(m["version"]),
        "journal_version",
    )
    if opts.rollback or opts.resume:
        require(not previous_private, "use_previous_updater_for_old_transaction")
        require(journal and journal["state"] != "restored", "no_transaction")
        stage = checked(space / journal["id"])
        m = journal["release"]
        require(not opts.resume or journal["state"] == "pending", "not_pending")
        blob = read(stage / "original.zip") if opts.resume else None
        if opts.resume:
            if m["repository"] == "offline/mtdl":
                require(m == embedded, "wrong_offline_release")
            else:
                cfg = parse(read(channel_path, 4096))
                require(
                    channel.authenticate(
                        journal["envelope"], cfg["repository"], cfg["key"], floor
                    )
                    == m,
                    "wrong_release",
                )
            channel.validate(blob, m)
        tx = transaction(root, data, stage, blob, m, versions)
        tx.receipt = journal["receipt"]
        tx.phase = "rollback"
        targets = a.target_map(a.guard_roots(root, data, stage), data)
        rec = a.validated(tx, targets, {})
        for k, p in targets.items():
            require(old_hash(p) in rec[k], "local_changes")
        show(
            "preview",
            "rollback" if opts.rollback else "resume",
            build=m["build"],
            sha256=tx.sha256,
            files=[k for k, (b, c) in rec.items() if b != c],
        )
        approved(ask, "ZURUECK" if opts.rollback else "UPDATE")
        tx.resume = opts.resume
    else:
        require(not journal or journal["state"] != "pending", "resume_or_rollback")
        signed = []
        if channel_path.exists():
            blob, m = channel.latest(
                parse(read(channel_path, 4096)), floor, save=signed.append
            )
        else:
            require(floor["sha256"] == m["sha256"] or previous_private, "downgrade")
        versions.add(m["version"])
        if journal and journal["state"] == "installed":
            old = checked(space / journal["id"] / "snapshot.json")
            snap = read(old, 2 * 1024**2)
            require(digest(snap) == journal["receipt"], "wrong_receipt")
            last = parse(snap)["files"]
            if previous_private:
                if floor["build"] == "0.8.33-av1.3":
                    require(
                        "windows/" + a.VISION not in last, "unexpected_legacy_inventory"
                    )
                    last["windows/" + a.VISION] = [a.OLD_VISION_SHA, a.OLD_VISION_SHA]
                # Preserve the trusted baseline check even with a local journal.
                expected = {n: last["windows/" + n][1] for n in a.BINARIES}
                require(
                    any(all(expected[n] == v for n, v in old.items()) for old in known),
                    "unknown_legacy_inventory",
                )
            known = [
                {
                    n: last["windows/" + n][1]
                    for n in a.PAYLOAD_FILES
                    if n in a.BINARIES or "windows/" + n in last
                }
            ]
        uid = uuid.uuid4().hex
        tx = transaction(root, data, space / uid, blob, m, versions)
        # Plan needs an existing parent for its free-space check. Use a sibling
        # placeholder on the same volume for read-only previews before first use.
        tx.stage = local / uid
        preview = review(tx, known)
        if opts.check or not preview["changed_files"]:
            return
        approved(ask, "UPDATE")
        preflight()
        directory(work)
        directory(space)
        tx.stage = space / uid
        tx.planned = preview["receipt"]
        tx.receipt = phase(tx, "stage")["receipt"]
        phase(tx, "migrate")
        phase(tx, "verify")
        put(tx.stage / "original.zip", blob)
        journal = {
            "id": uid,
            "identity": directory_id,
            "state": "pending",
            "receipt": tx.receipt,
            "release": m,
            "floor": m,
            "versions": sorted(versions),
            "envelope": signed[0] if signed else None,
        }
        put(pointer, encode(journal), prior)
        prior = digest(encode(journal))
    preflight()
    require(old_hash(pointer) == prior, "concurrent_transaction")
    if opts.rollback:
        require(all(old_hash(p) in rec[k] for k, p in targets.items()), "local_changes")
    tx.confirm_stopped = tx.confirm_prerequisites = True
    if opts.rollback:
        phase(tx, "rollback")
        journal["state"] = "restored"
    else:
        phase(tx, "apply")
        phase(tx, "verify")
        journal["state"] = "installed"
    put(pointer, encode(journal), prior)
    show("complete", journal["state"], build=m["build"], sha256=m["sha256"])


def cli():
    parser = argparse.ArgumentParser(
        allow_abbrev=False,
        description="MultiTunnelDL · Windows x64 · no program launch",
    )
    group = parser.add_mutually_exclusive_group()
    for option in ("check", "rollback", "resume", "inspect"):
        group.add_argument("--" + option, action="store_true")
    group.add_argument("--connect", nargs=2, metavar=("OWNER/REPO", "PUBLIC_KEY_HEX"))
    for name in ("root", "data"):
        parser.add_argument("--" + name, type=Path)
    parser.add_argument("--search", type=Path, action="append")
    opts = parser.parse_args()
    try:
        with a.public_errors():
            run(
                opts,
                Path(sys.argv[0]).absolute(),
                Path(os.environ.get("LOCALAPPDATA", ".")),
            )
    except (Conflict, KeyboardInterrupt) as e:
        code = str(e) if isinstance(e, Conflict) else "invalid_or_inaccessible"
        hint = {
            "missing_root": "Install folder with -- specify root. No new installation.",
            "missing_data": "Specify existing data folders with --data.",
            "vision_missing_or_changed": "The required local image library is missing or deviates.",
            "app_running": "MultiTunnelDL is still running. All components are closed regularly first.",
            "unrecognized_local_build": "Unknown or locally changed status.",
            "resume_or_rollback": "Interrupted takeover. --resume or --rollback use.",
            "windows_x64_required": "Windows x64 and CPython 3.14.11 x64 are required.",
            "local_changes": "Later changes found. Keep backup.",
            "cancelled": "Canceled.",
        }.get(code, "Check runtimes, paths, access rights and checksums. Keep backup.")
        show("updater", "blocked", conflicts=[code], message=hint)
        return 1
    return 0
