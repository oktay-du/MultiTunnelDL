# MultiTunnelDL 0.8.42 · private v3 client preview

This source revision changes the client. The released 0.8.42 SharedSetup v2 executable is unchanged. The version of the installer that packaged the released application remains 2. A new installer is outside this preview.

## Contract

The x64 client reads HKLM\\SOFTWARE\\App-Verbund\\SharedSetup\\v3, 64-bit view, value PythonApproval, REG_SZ. Provision the complete JSON in one write after validating both environments. Do not copy it to a profile or the app directory. Do not use a user-supplied selector to learn the trusted paths or hashes. The administrator must protect the key and the full interpreter, scripts, DLLs and package directories against untrusted writes.

| Object | Exact fields |
|---|---|
| Root | schema number 3, python string 3.14.11, gil true, jit true, base, ai, training |
| base | exe, sha256, dll_sha256 |
| ai | exe, sha256, cfg_sha256, torch 2.17.0.dev20261228+cu135, cuda 13.5 |
| training | exe, sha256, cfg_sha256, torch 2.14.1+cu132, cuda 13.2, unsloth 2026.12.17, unsloth_zoo 2026.12.14 |

Versions including CUDA are strings. All hashes use 64 lowercase hexadecimal digits. Use absolute local Windows paths to three distinct executables. Each virtual environment uses Scripts\\python.exe. Hash python314.dll next to the base interpreter and pyvenv.cfg in each environment root. A matching CPython 3.14 installation registration and the correct home in both configuration files are required. No extra or duplicate JSON fields are accepted.

MEDIA and AION use ai. STUDIO uses training. CPython 3.14.11 x64 GIL with JIT enabled is required for v3 workers. Existing package checks still apply. In particular, AI requires Unsloth 2024.8, NumPy and ONNX Runtime, and must have no Unsloth Zoo. Training requires the Unsloth CLI module. The JSON by itself cannot certify packages, a GPU or a CUDA installation. Existing optional media scripts, models and tools remain separate prerequisites. Normal downloading and built-in non-Python paths do not acquire a Python dependency.

## Reading status

Query capabilities via the CLI or MCP tools/call, or use schema. The separate profile launcher forwards --capabilities and --schema to the verified installation. The public sharedSetupV3 object exposes schema 3, appId multitunneldl, roles [base, ai, training], approval, verified. The possible client states are unsupported on native Linux, missing when the value is absent, invalid when unreadable or malformed, and approved when the policy matches the schema. Wine reads only its own registry.

Discovery does not run code from the selected environment. verified is false for these read-only responses. Each actual worker holds file handles, verifies the relevant files and hashes, rechecks approval before configuring Python, and probes the interpreter and package metadata. Worker verification is scoped to its request. Cached media sessions must also match the policy, script, action, JIT setting, profile and cache directory. No public path or per-user data is included in sharedSetupV3.

## Upgrade and revocation

For older clients maintain HKLM\\SOFTWARE\\MultiTunnelDL\\PythonRoles\\v1, Registry64, with REG_SZ values Base, AI, Training, BaseHash, DllHash, AIHash, TrainingHash, AIConfigHash, TrainingConfigHash. Only an absent v3 value permits the legacy policy. A malformed v3 value blocks Python even with a valid adapter. For revocation, remove or disable the adapter first. Deleting only v3 could re-enable v1. Stop existing workers during a controlled transition. No registry update terminates an already running job. Protect rollback and the adapter against partial updates.

Keep the old flat Windows/web.config under user control. The separate launcher rejects it and any unknown payload. Select a clean destination and keep the previous directory available for rollback. Regenerate the launcher's embedded inventory from the final verified payload on every release. Do not substitute any DLL into an existing installation. No machine policy belongs in this folder.

## Repeat the checks

From the repository root on Linux, run `bash tests/PythonRoles/run-v3.sh` with .NET 10 SDK, its Windows targeting pack, a populated local NuGet cache and CPython 3.14.11. Set MTDL_PYTHON to the interpreter and NUGET_PACKAGES to the cache when needed. Use a fixed local filesystem for temporary profile fixtures. The script runs the role and policy checks, archive tests, translation checks and native CLI/MCP smoke tests. It does not create an installer.

For the additional WinForms fixture, build tests/SharedSetupUi for Windows and run AiSettings.dll from dist/Windows using the .NET 10 Windows Desktop runtime. Set MULTITUNNELDL_DATA to a new empty local directory. With no v3 approval and MULTITUNNELDL_UI_LANGUAGE=en pass the single argument "No Python". Use a fresh directory per run. Pass the corresponding substring of the expected label in other languages. This fixture uses the sealed offline engine. It does not change machine policy.
