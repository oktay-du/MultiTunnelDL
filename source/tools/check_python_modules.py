"""Offline ABI, import provenance, wheel inventory and dependency smoke checks."""

import importlib.metadata
import json
import os
import re
import sys
import sysconfig
from pathlib import Path


def main() -> None:
    import _cffi_backend
    import coverage
    import cryptography
    import psutil
    import yaml
    from cryptography.hazmat.primitives.asymmetric.ed25519 import Ed25519PrivateKey

    lock = (
        Path(__file__).parent
        / "python314"
        / ("windows.lock" if os.name == "nt" else "linux.lock")
    )
    expected = dict(re.findall(r"^([\w.-]+)==(\S+)", lock.read_text(), re.MULTILINE))
    installed = {
        re.sub(r"[-_.]+", "-", d.name).lower(): d.version
        for d in importlib.metadata.distributions()
    }
    assert expected == installed, "Unexpected or missing distributions"
    assert not any("cp313" in p or "python313" in p.lower() for p in sys.path)
    assert sys._is_gil_enabled() and sys._jit.is_available()
    assert sys._jit.is_enabled() == (os.environ["PYTHON_JIT"] == "1")
    assert not sysconfig.get_config_var("Py_GIL_DISABLED")
    assert Path.cwd().resolve() not in [Path(p).resolve() for p in sys.path]
    key = Ed25519PrivateKey.generate()
    key.public_key().verify(key.sign(b"fixture"), b"fixture")
    assert yaml.safe_load("sample: true") == {"sample": True}
    assert psutil.Process().pid == os.getpid()
    assert _cffi_backend.__version__ == expected["cffi"]
    assert cryptography.__version__ == expected["cryptography"]
    assert coverage.__version__ == expected["coverage"]
    binaries = []
    for mod in list(sys.modules.values()):
        path = getattr(mod, "__file__", None)
        if not path or not path.endswith((".pyd", ".so")):
            continue
        file = Path(path).resolve()
        assert any(file.is_relative_to(Path(p).resolve()) for p in sys.path)
        assert "cp313" not in file.name and "cp314t" not in file.name
        binaries.append(file.name)
    print(
        json.dumps(
            {
                "platform": sysconfig.get_platform(),
                "packages": installed,
                "loadedNative": sorted(set(binaries)),
                "gil": sys._is_gil_enabled(),
                "jitAvailable": sys._jit.is_available(),
                "jitEnabled": sys._jit.is_enabled(),
            }
        )
    )


if __name__ == "__main__":
    main()
