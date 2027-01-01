"""Run the actual worker fragments against inert package trees. No module imports."""
import sys
import tempfile
from pathlib import Path
from types import SimpleNamespace

cs = (Path(__file__).resolve().parents[2] / "src/Core/PythonWorker.cs").read_text()
def snippet(name):
    return cs.split('private const string ' + name + ' = """', 1)[1].split('"""', 1)[0]

for name in ("Sites", "PackageCheck", "Probe"):
    compile(snippet(name), name, "exec")

ai = dict(torch="2.17.0.dev20261228+cu135", unsloth="2024.8", numpy="2", onnxruntime="1")
training = dict(torch="2.14.1+cu132", unsloth="2026.12.17", unsloth_zoo="2026.12.14", unsloth_cli="1")
count = 0

def check(role, packages, accept=False, mismatch="", extra="", duplicate=False):
    global count
    with tempfile.TemporaryDirectory() as tmp:
        base = Path(tmp).resolve() / "Base"
        root = base.parent / "Env"
        host = root / "Scripts" / "python.exe"
        site = root / "Lib" / "site-packages"
        site.mkdir(parents=True)
        for file in (host, base / "python.exe"):
            file.parent.mkdir(exist_ok=True)
            file.touch()
        for name, version in packages.items():
            (site / (name + ".py")).write_text("raise RuntimeError('imported')")
            meta = site / (name + "-1.dist-info")
            meta.mkdir()
            (meta / "METADATA").write_text(f"Name: {name}\nVersion: {version}\n")
        if extra:
            (site / (extra + ".py")).touch()
        if duplicate:
            (site / "torch-2.dist-info").mkdir()
            (site / "torch-2.dist-info/METADATA").write_text("Name: torch\nVersion: 1\n")
        fake = SimpleNamespace(prefix=root, executable=host, flags=sys.flags, path=[],
            _base_executable=base / "python.exe", base_prefix=base,
            argv=["-c", role, str(host), str(base / "python.exe"), "payload"])
        if mismatch:
            setattr(fake, mismatch, base.parent)
        ns = {"sys":fake}
        try:
            exec(snippet("Sites") + "\n" + snippet("PackageCheck"), ns)
        except SystemExit:
            if accept:
                raise
        else:
            if not accept or fake.path != [str(site)] or fake.argv != ["-c", "payload"]:
                raise RuntimeError("Bad role decision")
        count += 1

for role in ("MEDIA","AION"):
    check(role, ai, True)
    check(role, training)
    check(role, ai | {"unsloth_zoo":"2026.12.14"})
    check(role, ai, extra="unsloth_zoo")
    check(role, ai, duplicate=True)
    for name in ai:
        check(role, {k:v for k,v in ai.items() if k != name})
    for name in ("torch","unsloth"):
        check(role, ai | {name:"wrong"})
check("STUDIO", training, True)
check("STUDIO", ai | {"unsloth_cli":"1"})
for name in training:
    check("STUDIO", {k:v for k,v in training.items() if k != name})
for name in ("torch","unsloth","unsloth_zoo"):
    check("STUDIO", training | {name:"wrong"})
for key in ("prefix","base_prefix","executable","_base_executable"):
    check("AION", ai, mismatch=key)
print(f"PASS {count} package and runtime identity checks")

# Simulate ABI facts at the standard-library boundary. No Windows host is started.
import io
def probe(accept=False, version=(3,14,11), platform="win-amd64", gil=True, jit=True):
    global count
    modules = {
        "os":SimpleNamespace(environ={"PYTHON_JIT":"1"}),
        "sys":SimpleNamespace(implementation=SimpleNamespace(name="cpython"), version_info=version,
            flags=sys.flags, _is_gil_enabled=lambda:gil, stderr=io.StringIO(),
            _jit=SimpleNamespace(is_available=lambda:jit,is_enabled=lambda:jit)),
        "sysconfig":SimpleNamespace(get_platform=lambda:platform,get_config_var=lambda key:0)
    }
    def load(name,*args):
        return modules[name]
    try:
        exec(snippet("Probe"), {"__builtins__":{**vars(sys.modules["builtins"]), "__import__":load}})
    except SystemExit:
        if accept:
            raise
    else:
        if not accept:
            raise RuntimeError("Bad ABI accepted")
    count += 1

probe(True)
probe(version=(3,14,10))
probe(platform="win32")
probe(gil=False)
probe(jit=False)
print("PASS 5 simulated ABI checks")
