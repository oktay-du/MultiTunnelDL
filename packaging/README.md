# Private Windows desktop job

The complete private release job is `Build-Desktops.sh`. Use Linux x64, .NET 10 SDK,
PowerShell 7.2+, the project's CPython 3.14.11 environment, OpenSSL 3, Wine x64,
an isolated WINEPREFIX and the verified inputs described in tools/WindowsUpdate/README.md.
Use a stable absolute build directory and SDK. File-local generated types can vary
between directories even with PathMap. Never replace an archived release on a mismatch.

```bash
bash Build-Desktops.sh "$MTDL_RUNTIME_ZIPS" -warnaserror
pwsh -NoProfile -File packaging/Check-On-Open.ps1
```

The private development workspace MultiTunnelDL.code-workspace requests the same
read-only comparison at folder open when VS Code allows automatic tasks.
No scheduled task, app launch, installer or publisher is involved in that check.
Exit 3 means rebuild. A verification error stops the job. External release metadata
is required. MTDL_SHAREDSETUP_ZIP optionally selects a local copy of the pinned
release archive. The package scripts are extracted only after its hash matches.
Verify an engine upgrade centrally and update the approved tag and both digests
in tools/shared_setup.py. Always rebuild the app and installer, including engine-only
changes. Keep the last signed .lock.json, .sig and installer in dist/SharedSetup.
The v2 lock and engine have independent identities from the app version.

The build composes a clean desktop from four publish directories. It checks runtime
and media pins, scans the package, and retains AV-WIN64-1 verification for the
existing in-app update channel. The separate SharedSetup consumer reads only
the clean app ZIP authenticated by that channel. The Windows adapter calls the
original Pack.ps1. Linux runs the verified Windows CLI under Wine and uses
the original Resolve.ps1 and CheckBuild.ps1 through PowerShell. The source
digest covers a canonical ZIP of application and build inputs, including the pins.
Do not embed a second installer. Never append a signature to the engine footer.
The detached Ed25519 signature covers the actual lock bytes including the installer
hash. Verify the signature with tools/WindowsUpdate/public.hex before trusting the
lock. Keep the engine's noncommercial license and runtime notices alongside the EXE.

For private testing, the SharedSetup EXE lives under dist/SharedSetup, separate
from the signed legacy artifact in dist. Do not publish these private files or
redirect the in-app AV-WIN64-1 channel. The developer Windows compile workflow
does not have release secrets and cannot substitute for the signed private build.
Close all app processes and back up user data separately. Preserve MULTITUNNELDL_DATA
or the per-user LocalAppData MultiTunnelDL folder. No automatic profile import,
driver installation or launch. Use update for unregistered earlier versions.
Verified Windows/ and classic layouts can be updated via the pinned baseline.
Move is disabled pending a test of absolute paths and external configuration.
PATH uses the main launcher directory. CLI and MCP use dist/Windows explicitly.

Build the historical reference only in an empty disposable Wine prefix.
Run tools/shared_inventory.py through tools/python314.py with MTDL_HISTORY pointing to
the trusted release store and T/engine containing the verified v2 engine. Compare the
result with the reviewed baseline digest in tools/shared_setup.py. The engine requires
an exact match. Keep the detached .exe.sig and verify against the existing trusted key.
Use tools/local_capabilities.py via the same launcher for read-only PATH diagnostics.
Only --probe-neuralsplice requests local /v1/models. No generation or routing is enabled.
MTDL_PYTHON_JIT=0 opts out. Ollama requires MTDL_ENABLE_OLLAMA=1 and explicit selection.
