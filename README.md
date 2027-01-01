# MultiTunnelDL

[![Latest release](https://img.shields.io/github/v/release/oktay-du/MultiTunnelDL)](https://github.com/oktay-du/MultiTunnelDL/releases/latest) [![Downloads](https://img.shields.io/github/downloads/oktay-du/MultiTunnelDL/total)](https://github.com/oktay-du/MultiTunnelDL/releases) [![Windows installer](https://github.com/oktay-du/MultiTunnelDL/actions/workflows/sharedsetup.yml/badge.svg?branch=main)](https://github.com/oktay-du/MultiTunnelDL/actions/workflows/sharedsetup.yml) [![Security policy](https://img.shields.io/badge/security-policy-475569)](https://github.com/oktay-du/MultiTunnelDL/security/policy)

**Choose a connection for each download**

Route a transfer through a VPN tunnel or use your direct connection. Track the queue, save location and progress of each job.

[Windows x64 · EXE](https://github.com/oktay-du/MultiTunnelDL/releases/download/v0.8.42-build.5/MultiTunnelDL-0.8.42-x64.exe) · [Debian · DEB](https://github.com/oktay-du/MultiTunnelDL/releases/download/v0.8.42-build.5/multitunneldl_0.8.42-5_amd64.deb)

[Website](https://oktay-du.github.io/MultiTunnelDL/) · [Release v0.8.42-build.5](https://github.com/oktay-du/MultiTunnelDL/releases/tag/v0.8.42-build.5) · [SHA-256](https://github.com/oktay-du/MultiTunnelDL/releases/download/v0.8.42-build.5/SHA256SUMS.txt) · [Deutsch](README.de.md)

[![MultiTunnelDL · Windows](docs/images/mt-view-1.png)](https://oktay-du.github.io/MultiTunnelDL/#tour)

## Features · What you can do on Windows

Use one queue for web downloads, torrents and Usenet jobs. The Windows desktop also organizes media, channels and connection profiles. The Debian package has a smaller command set.

<details>
<summary>Collect links, schedule transfers and cap bandwidth</summary>

Paste a group of links, filter by host or file extension and check the destination before starting. The queue handles HTTP and HTTPS files, FTP and FTPS transfers and HLS streams. MultiTunnelDL skips duplicate links. Weekly schedules can limit upload and download rates. Pause new work while current jobs finish, or stop active transfers.

</details>

<details>
<summary>Choose a tunnel per file and handle free-download limits</summary>

Assign a route to a job or let the app choose among allowed connections. For eligible guest HTTP downloads, optional adaptive routing can pause a busy route and try another available tunnel when it detects a startup problem, congestion or a usage limit. The queue can also wait for capacity. Account downloads and jobs tied to a required route are excluded. Provider quotas and waiting periods still apply.

</details>

<details>
<summary>Import VPN profiles and collect public proxy lists</summary>

The source browser reads supported feeds, GitHub lists and selected public provider pages. It extracts compatible VPN and proxy profiles for review and distinguishes direct imports from manual downloads, account links and web proxies. Keep personal profiles separate. A public listing does not establish the provider’s reliability.

</details>

<details>
<summary>BitTorrent, magnet links and file selection</summary>

Open a local BitTorrent v1 file or add a magnet link or remote torrent. Compare paths and sizes when two files have the same name. Select the files you want and inspect tracker and transfer status. Seeding has its own duration, upload rate and ratio controls. I2P torrents use a separate connection.

</details>

<details>
<summary>Usenet, NZB feeds and external clients</summary>

Review NZB entries from a Newznab indexer or a supported HTTPS feed, filter titles and schedule checks. Send an approved job to a configured SABnzbd or NZBGet client and follow the status it reports. The client needs its own Usenet access. Handing off an NZB alone does not verify the route used for the actual articles.

</details>

<details>
<summary>Classic file-sharing networks and local sharing</summary>

eD2k and Kad have separate controls for discovery, transfers and incoming requests. The app also has tools for Gnutella and OpenNap. WinMX, Ares and FastTrack support selected searches and network functions with configured peers. Features vary by protocol and depend on reachable peers. For local transfers, review a private FTP or FTPS share before opening it.

</details>

<details>
<summary>Free TV, internet radio, playlists and recordings</summary>

Preview M3U and HLS playlists, browse public free-to-air TV and radio sources and associate channels with programme guides. The Windows player has controls for recordings, a mini-player and subtitle search. Availability depends on each broadcaster and the installed player. Some media sources also require yt-dlp or FFmpeg. Use only streams and recordings you have permission to access.

</details>

<details>
<summary>Streaming DLLs, video upscaling and GPU effects</summary>

The integrated streaming player checks for a specific `libmpv-2.dll`. Windows Build 5 does not include that DLL. Full playback requires the matching component. The optional graphics settings cover video upscaling and frame generation. NVIDIA DLSS and Streamline effects require compatible GPU hardware, drivers, runtime files and a matching VideoRTX worker. Installing DLLs alone does not activate these effects.

</details>

<details>
<summary>CLI, MCP and central AI control across home PCs</summary>

From the Windows installation folder, `& ".\dist\Windows\multitunneldl-cli.exe" schema` shows available commands and `& ".\dist\Windows\multitunneldl-cli.exe" status` reads the queue and profile health. `& ".\dist\Windows\multitunneldl-cli.exe" mcp` starts the local stdio server. An MCP client can pass playlist text to `playlist_preview` without contacting the listed stations. Debian provides `multitunneldl commands` and `multitunneldl mcp`. On Debian the CLI runs file transfers and MCP provides previews.

**One AI client for the suite.** [SharedSetup](https://github.com/oktay-du/SharedSetup) provides the optional SharedApps bridge. Use `apps_find` with `multitunneldl` to discover local tools. For paired Windows PCs on the home network, select the target PC explicitly to check app status or request a launch. The target PC’s permissions and confirmations still apply. App-specific MCP calls stay local.

</details>

See the [feature guide in German](source/Funktionen.md) and [optional graphics components](source/docs/native-licenses.md).

## Windows

Run the EXE and review the destination and licenses in SharedSetup. The installer includes the desktop, CLI and MCP server. To update, back up your settings, close the app and run the new EXE. Clear **SharedSetup Network** if you do not want its optional per-user startup component.

Add a URL, choose the folder and confirm the route. A direct connection bypasses the VPN. Some media sources require FFmpeg or yt-dlp.

Run these separately in PowerShell from the installation folder. The second command starts the app’s stdio MCP server.

```powershell
& ".\dist\Windows\multitunneldl-cli.exe" schema
& ".\dist\Windows\multitunneldl-cli.exe" mcp
```

## Debian

The x64 CLI downloads files directly or through an HTTP or SOCKS5 proxy. The MCP server can preview playlists but cannot run downloads. Windows tunnel drivers are separate.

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
