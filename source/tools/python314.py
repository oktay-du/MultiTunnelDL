"""Trusted project entry point. Invoke with CPython -ISB. Never run an inventory command."""

import hashlib
import json
import os
import platform
import re
import subprocess
import sys
import sysconfig
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
VERSION = "3.14.11"


def check_interpreter():
    if (
        sys.implementation.name != "cpython"
        or platform.python_version() != VERSION
        or sys.maxsize != 2**63 - 1
        or platform.machine().lower() not in {"amd64", "x86_64"}
        or sysconfig.get_config_var("Py_GIL_DISABLED")
        or not sys._is_gil_enabled()
    ):
        raise SystemExit("Requires regular CPython 3.14.11 x64 with the GIL enabled.")


def packages() -> dict[str, str]:
    from importlib.metadata import distributions

    found: dict[str, str] = {}
    for dist in distributions():
        name = re.sub(r"[-_.]+", "-", dist.name).lower()
        if name in found:
            raise ValueError("duplicate distribution")
        found[name] = dist.version
    return found


def match_inventory(file: Path, installed: dict[str, str]) -> bool:
    # A reference is never authority to start a different interpreter or install packages.
    if (
        not file.is_file()
        or file.is_symlink()
        or file.is_junction()
        or file.stat().st_size > 1048576
    ):
        return False
    data = json.loads(file.read_text(encoding="utf-8-sig"))
    if not isinstance(data, dict):
        return False
    sha = hashlib.sha256(Path(sys.executable).read_bytes()).hexdigest()

    def exact_path(row):
        # Never resolve, probe, stat or execute an inventory-provided path.
        value = row.get("executable", row.get("pythonExe", row.get("path")))
        return isinstance(value, str) and os.path.normcase(value) == os.path.normcase(
            sys.executable
        )

    if data.get("schema") == "mtdl-probe-1":
        return isinstance(data.get("python"), list) and any(
            isinstance(row, dict)
            and exact_path(row)
            and row.get("sha256") == sha
            and row.get("version") == VERSION
            and row.get("packages") == installed
            for row in data["python"]
        )
    rows = data.get("environments")
    refs = data.get("sharedSetupV1Paths")
    if not isinstance(rows, list) or not isinstance(refs, list):
        return False
    for row in rows:
        if not isinstance(row, dict) or not exact_path(row):
            continue
        identity = row.get("id")
        if (
            not isinstance(identity, str)
            or not identity
            or row.get("version") != VERSION
        ):
            continue
        if row.get("packages", installed) != installed or row.get(
            "sha256", sha
        ) not in (sha, sha.upper()):
            continue
        for ref in refs:
            if (
                not isinstance(ref, dict)
                or ref.get("id") != identity
                or not exact_path(ref)
            ):
                continue
            if ref.get("sha256", ref.get("SHA256")) == sha.upper():
                return True
    return False


def probe(argv):
    check_interpreter()
    if (
        sys.flags.optimize
        or not sys.flags.safe_path
        or not sys.flags.no_user_site
        or not sys.flags.no_site
    ):
        raise SystemExit("Unsafe worker configuration")
    jit = getattr(sys, "_jit", None)
    wanted = os.environ["PYTHON_JIT"] == "1"
    state = {
        "version": VERSION,
        "architecture": platform.machine(),
        "gil": sys._is_gil_enabled(),
        "available": bool(jit and jit.is_available()),
        "enabled": bool(jit and jit.is_enabled()),
    }
    print(json.dumps(state), file=sys.stderr, flush=True)
    if state["enabled"] != wanted:
        raise SystemExit("Unexpected JIT state")
    if not argv or argv[0] == "--inventory":
        installed = packages()
        local = os.environ.get("LOCALAPPDATA")
        file = (
            Path(argv[1])
            if len(argv) > 1
            else (
                Path(local) / "App-Verbund/SharedSetup/inventory.json"
                if local
                else None
            )
        )
        try:
            matched = bool(
                file and file.is_absolute() and match_inventory(file, installed)
            )
        except (ValueError, TypeError, OSError):
            matched = False
        print(
            json.dumps(
                {"packages": installed, "inventoryMatch": matched}, sort_keys=True
            )
        )
        if argv and not matched:
            raise SystemExit(3)
        return
    import runpy

    if argv[0] == "--coverage":
        sys.argv = ["coverage", *argv[1:]]
        runpy.run_module("coverage", run_name="__main__", alter_sys=True)
        return
    if argv[0] == "--pyz" and len(argv) >= 3:
        path = Path(argv[2]).resolve(strict=True)
        if (
            path.suffix != ".pyz"
            or hashlib.sha256(path.read_bytes()).hexdigest() != argv[1]
        ):
            raise SystemExit("Wrong archive hash")
        sys.argv = [str(path), *argv[3:]]
    else:
        path = (ROOT / argv[0]).resolve(strict=True)
        if path.suffix != ".py" or (
            path != ROOT / "Update-BraveFilters.py"
            and not any(
                path.is_relative_to(ROOT / d) for d in ("tools", "tests", "update")
            )
        ):
            raise SystemExit("Expected trusted project script")
        if path.parent == ROOT / "update":
            sys.path.insert(0, str(path.parent))
        sys.argv = [str(path), *argv[1:]]
    runpy.run_path(str(path), run_name="__main__")


def main():
    if not (sys.flags.isolated and sys.flags.no_site):
        raise SystemExit("Use python -ISB tools/python314.py")
    check_interpreter()
    mode = os.environ.get("MTDL_PYTHON_JIT", "1")
    if mode not in ("0", "1"):
        raise SystemExit("MTDL_PYTHON_JIT must be 0 or 1")
    # -I ignores PYTHON_JIT. Bootstrap with isolated stdlib paths, disable site,
    # user packages, .pth startup and cwd imports, and strip all Python overrides.
    paths = [p for p in sys.path if os.path.isabs(p)]
    for key in ("purelib", "platlib"):
        folder = sysconfig.get_path(key)
        if (
            folder not in paths
            and os.path.isdir(folder)
            and sys.prefix != sys.base_prefix
        ):
            paths.append(folder)
    env = {
        k: v
        for k, v in os.environ.items()
        if not k.upper().startswith(("PYTHON", "__PYVENV_LAUNCHER__"))
    }
    env["PYTHON_JIT"] = mode
    bootstrap = (
        f"import sys;sys.path[:]={paths!r};import runpy;"
        f"runpy.run_path({str(Path(__file__).resolve())!r})['probe'](sys.argv[1:])"
    )
    raise SystemExit(
        subprocess.call(
            [sys.executable, "-sPSB", "-X", "utf8", "-c", bootstrap, *sys.argv[1:]],
            env=env,
        )
    )


if __name__ == "__main__":
    main()
