# MultiTunnelDL · CPython 3.14.11

The normal Windows desktop, CLI, MCP, API and combined installer use .NET. They do not require Python, Torch or a CUDA toolkit. The following setup is for development and optional Python operations. It does not replace an external provider or change the global PATH.

## Reproduce the isolated checks

Use a trusted regular CPython 3.14.11 x64 build preferably with experimental JIT support, a new empty test directory outside the source tree and uv 0.14.0. From the project root, in PowerShell 7, point the two variables at the trusted interpreter and the new directory. Never pass an existing shared environment to a sync command.

~~~powershell
$ErrorActionPreference = 'Stop'
$BasePython = (py -3.14 -ISB -c 'import sys; print(sys.executable)')
$TestEnv = Join-Path ([IO.Path]::GetTempPath()) ('mtdl-' + [Guid]::NewGuid().ToString('N'))
uv venv --python $BasePython --no-project $TestEnv
if ($LASTEXITCODE) { throw 'venv failed' }
$Python = Join-Path $TestEnv 'Scripts/python.exe'
uv pip install --python $Python --require-hashes --only-binary :all: -r tools/python314/windows.lock
if ($LASTEXITCODE) { throw 'install failed' }
uv pip check --python $Python
if ($LASTEXITCODE) { throw 'package conflict' }
$Runner = (Resolve-Path tools/python314.py).Path
$OldMode = $env:MTDL_PYTHON_JIT
Push-Location dist/Windows
try {
    foreach ($Mode in '1') {
        $env:MTDL_PYTHON_JIT = $Mode
        foreach ($Test in 'check_python_modules','test_python314','test_workers314','test_studio_bridge','test_release_guard') {
            & $Python -ISB $Runner "tools/$Test.py"
            if ($LASTEXITCODE) { throw "$Test failed" }
        }
    }
} finally {
    Pop-Location
    $env:MTDL_PYTHON_JIT = $OldMode
}
~~~

For Linux x64 use linux.lock and the venv's bin/python. Use the same runner, omitting the Windows-only test_workers314.py. The optional tools/test_transfer314.py expects an extracted Windows CLI EXE, Wine x64 and a disposable prefix. It uses only local synthetic HTTP data. The OS-managed GTK 3 binding stays with the Linux distribution's Python. Do not copy extension modules from a different ABI.

The runner starts under -ISB. Only the worker receives PYTHON_JIT, default 1. The worker uses -sPSB with inherited Python overrides removed, an explicit path list from the isolated parent and no site startup. The worker enforces the interpreter, ABI, GIL and isolated paths. It reports JIT availability and actual state before running code. If the optional JIT is unavailable, normal operations continue in the regular interpreter. The strict qualification check still reports a failed target on an unsupported build. The --pyz mode requires an independently verified SHA-256 of the whole archive. Only launch trusted scripts from a reviewed checkout. Mode 0 is a scoped diagnostic comparison. The existing external provider file pins remain mandatory. Providers with other interpreter versions retain their isolated startup.

## Shared inventory

Use the trusted interpreter itself with -ISB tools/python314.py --inventory to compare its executable and complete distribution set with the local App-Verbund/SharedSetup/inventory.json. A second argument can identify a synthetic inventory by absolute path. A missing, unknown or mismatched record returns 3. No command or interpreter from a catalog is executed. The temporary mtdl-probe-1 schema used by test_python314.py contains a python array of executable, sha256, version and packages records. It is a test contract pending the common schema. A match alone is not a trust decision. Verify the executable's origin, the complete lock, pip check and module smoke tests in an isolated copy first. Never modify a foreign venv.

## Dependency roles

The full developer lock contains the signing, updater, optional bridge test and quality dependencies. The legacy PYZ requires cryptography and psutil. Its PowerShell phase adapter is standard-library only. Studio supplies unsloth_cli and uses PyYAML only for optional Hermes. The Linux GTK 3 type stubs are isolated from both runtime inventories. In a second disposable analysis venv install the platform lock plus typechecks.lock. Install gtk3-stubs.txt there with uv pip install --no-deps --config-setting=config=Gtk3 --require-hashes -r tools/python314/gtk3-stubs.txt. Pass that interpreter to mypy --python-executable. The GTK type stubs are static metadata only. Real PyGObject, GTK and their system dependencies belong to Linux.

The version locks were generated with uv pip compile, --python-platform x86_64-pc-windows-msvc or x86_64-unknown-linux-gnu, --python pointing to 3.14.11, --prerelease allow --only-binary :all: --generate-hashes --no-header. For the private desktop build set MTDL_PYTHON to the verified interpreter path. Keep all credentials and the external signing key outside the checkout.
