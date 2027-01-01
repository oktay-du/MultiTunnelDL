# MultiTunnelDL

[![Latest release](https://img.shields.io/github/v/release/oktay-du/MultiTunnelDL)](https://github.com/oktay-du/MultiTunnelDL/releases/latest) [![Downloads](https://img.shields.io/github/downloads/oktay-du/MultiTunnelDL/total)](https://github.com/oktay-du/MultiTunnelDL/releases) [![Windows installer](https://github.com/oktay-du/MultiTunnelDL/actions/workflows/sharedsetup.yml/badge.svg?branch=main)](https://github.com/oktay-du/MultiTunnelDL/actions/workflows/sharedsetup.yml) [![Security policy](https://img.shields.io/badge/security-policy-475569)](https://github.com/oktay-du/MultiTunnelDL/security/policy)

**Choose a connection for each download**

Route a transfer through a VPN tunnel or use your direct connection. Track the queue, save location and progress of each job.

[Windows x64 · EXE](https://github.com/oktay-du/MultiTunnelDL/releases/download/v0.8.42-build.5/MultiTunnelDL-0.8.42-x64.exe) · [Debian · DEB](https://github.com/oktay-du/MultiTunnelDL/releases/download/v0.8.42-build.5/multitunneldl_0.8.42-5_amd64.deb)

[Website](https://oktay-du.github.io/MultiTunnelDL/) · [Release v0.8.42-build.5](https://github.com/oktay-du/MultiTunnelDL/releases/tag/v0.8.42-build.5) · [SHA-256](https://github.com/oktay-du/MultiTunnelDL/releases/download/v0.8.42-build.5/SHA256SUMS.txt) · [Deutsch](README.de.md)

[![MultiTunnelDL · Windows](docs/images/mt-view-1.png)](https://oktay-du.github.io/MultiTunnelDL/#tour)

## Windows

Run the EXE and review the destination and licenses in SharedSetup. The installer includes the desktop, CLI and MCP server. To update, back up your settings, close the app and run the new EXE. Clear **SharedSetup Network** if you do not want its optional per-user startup component.

Add a URL, choose the folder and confirm the route. A direct connection bypasses the VPN. Some media sources require FFmpeg or yt-dlp.

Run these separately in PowerShell from the installation folder. The second command starts the app’s stdio MCP server.

```powershell
& ".\dist\Windows\multitunneldl-cli.exe" schema
& ".\dist\Windows\multitunneldl-cli.exe" mcp
```

## Debian

The x64 CLI downloads files directly or through an HTTP proxy. The MCP server can preview playlists but cannot run downloads. Windows tunnel drivers are separate.

```sh
sudo apt install ./multitunneldl_0.8.42-5_amd64.deb
multitunneldl commands
multitunneldl mcp
```

[Debian · CLI & MCP](packaging-deb/HOWTO.md)

<details>
<summary>Install or update from the CLI or an MCP client</summary>

From the download folder, review the plan for an empty destination.

```powershell
$setup = ".\MultiTunnelDL-0.8.42-x64.exe"
$ziel = "$env:LOCALAPPDATA\Programs\MultiTunnelDL"
$env:SHAREDSETUP_REPORT = "$env:TEMP\mt-plan.txt"
Start-Process $setup -Wait -ArgumentList "--plan install `"$ziel`" --no-network"
Get-Content $env:SHAREDSETUP_REPORT
```

Run the next command only after reviewing the plan and accepting the licenses shown in the wizard.

```powershell
Start-Process $setup -Wait -PassThru -ArgumentList "--apply install `"$ziel`" --confirm --accept --no-network"
```

To update, use the registered directory and replace `install` with `update` in both commands. For MCP, launch the downloaded installer with `--setup-mcp`. `setup_plan` identifies the operation. `setup_install` / `setup_update` apply it after local review and confirmation.

</details>

<details>
<summary>Source and packaging</summary>

Every Windows release must be an installable SharedSetup EXE. Validate the desktop, CLI, MCP and runtime files against the pinned [SharedSetup catalog](https://github.com/oktay-du/SharedSetup/tree/fa5fb37b516e22ccc8295265cbfc7be0e0c46109/catalog). The Debian builder reads the same repository using `SHAREDSETUP_COMMIT=fa5fb37b516e22ccc8295265cbfc7be0e0c46109`.

[Source build](source/BUILD.md)

</details>

[License](LICENSE) · [Issues](https://github.com/oktay-du/MultiTunnelDL/issues) · [Security](https://github.com/oktay-du/MultiTunnelDL/security/policy)
