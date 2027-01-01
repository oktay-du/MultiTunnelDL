"""Pack only reviewed generic files. Offline signing uses a new transient key for each private artifact."""

import sys
import zipfile
from pathlib import Path

import adapter as a
import channel
from cryptography.hazmat.primitives.asymmetric.ed25519 import Ed25519PrivateKey

BASELINES = {
    "3d0fa05e5eb6d2fc84ae29147e0088fece69be6ed9f72d09dfbe0708958cca20": a.PREFIX,
    "a6346b851edd63c95223aff3ae6b9c123acb9f4bee3c85215e89f744d53d06e4": a.PREFIX,
    "45f28a05de5a1a25a032517595142c56764d17a875b00cf93d050ee2e5d6776b": a.PREFIX,
    "920d68c326cb6d05250e80068484780b5c03e25732156ad0bbd4621a4d4b5c84": "Windows/",
    "967594e057508d9155f1813479dba99e1141f08203576553601ae6a0db25213c": "Windows/",
    "27c1ff30a62143a5947df8402c2a848f49c9f79c23984319e78655c29dbf3c10": a.PREFIX,
}
MAIN = b"""import sys
import platform, sysconfig
if (sys.implementation.name!="cpython" or platform.python_version()!="3.14.11" or sys.maxsize!=2**63-1
    or platform.machine().lower() not in ("amd64","x86_64") or sysconfig.get_config_var("Py_GIL_DISABLED") or not sys._is_gil_enabled()):
    sys.exit("Please use CPython 3.14.11 x64.")
try:
    jit=getattr(sys,"_jit",None)
    enabled=bool(jit and jit.is_enabled())
    print(f"PYZ JIT available={bool(jit and jit.is_available())} enabled={enabled}",file=sys.stderr)
    if enabled and __import__("os").environ.get("MTDL_PYTHON_JIT")=="0":
        sys.exit("Unexpected JIT activation.")
    import onefile, cryptography
    if int(cryptography.__version__.split(".")[0]) < 42 or onefile.psutil.version_info < (6,0):
        sys.exit("Bitte cryptography >= 42 und psutil >= 6 verwenden.")
except ImportError as err:
    sys.exit("Abhaengigkeiten fehlen. Python 3.14.11 x64 mit cryptography >= 42 und psutil >= 6 erforderlich. "+str(err.name))
sys.exit(onefile.cli())
"""


def build(archive, previous):
    folder = archive.parent
    prior = []
    for f in previous:
        sha = a.digest(a.read(f))
        with zipfile.ZipFile(f) as z:
            # av1.3 retained the already installed Vision DLL by its exact digest.
            prior.append(
                {
                    n: (
                        a.OLD_VISION_SHA
                        if n == a.VISION
                        and sha
                        == "45f28a05de5a1a25a032517595142c56764d17a875b00cf93d050ee2e5d6776b"
                        else a.digest(z.read(BASELINES[sha] + n))
                    )
                    for n in sorted(a.BINARIES)
                }
            )
    a.require(
        len(prior) == len(BASELINES)
        and {a.digest(a.read(p)) for p in previous} == set(BASELINES),
        "baseline_count",
    )
    raw = a.read(archive)
    m = channel.metadata(raw, "offline/mtdl")
    channel.validate(raw, m)
    key = Ed25519PrivateKey.generate()
    pub = key.public_key().public_bytes_raw().hex()
    release = {"signed": m, "signature": key.sign(a.encode(m)).hex()}
    parts = {
        "__main__.py": MAIN,
        "bundle.json": a.encode({"public": pub, "release": release, "previous": prior}),
        channel.ASSET: raw,
    }
    for n in ("adapter.py", "channel.py", "onefile.py"):
        parts[n] = a.read(Path(__file__).resolve().with_name(n))
    dst = folder / "MultiTunnelDL-Updater-1.0.3.pyz"
    with zipfile.ZipFile(dst, "x") as z:
        for n, b in sorted(parts.items()):
            z.writestr(zipfile.ZipInfo(n, (2026, 12, 28, 0, 0, 0)), b)
    a.put(folder / "mtdl-release.json", a.encode(release))
    a.put(folder / "offline-ed25519.pub", (pub + "\n").encode())
    sha = a.digest(a.read(dst))
    a.put(folder / (dst.name + ".sha256"), (sha + "  " + dst.name + "\n").encode())
    print(dst.name, dst.stat().st_size, sha)


if __name__ == "__main__":
    build(Path(sys.argv[1]).resolve(), [Path(p).resolve() for p in sys.argv[2:]])
