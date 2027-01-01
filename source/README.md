# MultiTunnelDL

**Windows desktop (default) · Linux desktop via Wine · CLI and MCP · Work in progress**

Manage downloads, choose a route for each transfer, and browse local media from one desktop. MultiTunnelDL also exposes a command line and an MCP interface for automation.

[Interface gallery](docs/media/settings-en.png) · [Security](SECURITY.md) · [Third-party notices](THIRD_PARTY.md) · [License](LICENSE)

![Desktop tour recorded from an isolated Windows build under Wine](docs/media/tour.gif)

## Start the app

- **Windows x64 (default)** — Run the signed `MultiTunnelDL-<version>-x64.exe` for both installation and updates. Select the existing app folder to retain your settings or confirm an empty folder for a new installation. The portable ZIP also supports `Start.cmd`. The private bundle includes .NET Desktop and ASP.NET Core 10 x64. Framework-dependent developer builds need these runtimes installed separately. Use `Windows\multitunneldl-cli.exe capabilities` or `Windows\multitunneldl-cli.exe mcp` for automation.
- **Linux x64** — Install 64-bit Wine 10 or later. Extract the tar.gz and run `./MultiTunnelDL` in its folder. Use `./MultiTunnelDL --cli capabilities` or `./MultiTunnelDL --mcp`. See [Linux setup and feature coverage](docs/Linux.md) for dependencies and limits.

The two releases use identical desktop, CLI and MCP binaries. Windows drivers, protection mechanisms and native integrations depend on the host. Use `--native` for the smaller Linux GTK edition with nine portable operations.

## What you can try on Windows

- Queue downloads, set bandwidth limits and monitor progress.
- Choose between direct connections and tunnels. The public feed updater is separate from your own VPN profiles.
- Browse a media library or open live TV and radio. Some playback and GPU features require optional components.
- Open **Settings → General** to choose English, German, Turkish or Arabic. Save and restart the app. English is the default. These translations are still under review.

![Settings in four languages](docs/media/languages.gif)

## Optional graphics downloads on Windows

Open **GPU and effects** in Settings. Select the components you need and choose **Download selected components**. The app downloads the selected files directly from their upstream releases, verifies the archive and checks each installed file against its SHA-256 digest. The installer leaves conflicting files in place and reports the mismatch.

- NVIDIA DLSS runs separately from community add-ons. RTX 40 multi-frame generation and RankFTW neural rendering require explicit selection.
- Playback requires the compatible VideoRTX worker. Neural rendering also requires the GITC helper. A successful download alone does not enable an effect.
- See [component licenses and limitations](docs/native-licenses.md) before using any third-party modules. No Streamline, RankFTW or AMD runtime DLLs are included.

## Developer build

Use the .NET 10 SDK. On Windows, run the following commands from the repository root to build the managed desktop and command line.

```powershell
dotnet build src/Desktop -c Release
dotnet build src/Cli -c Release
```

For a portable Windows package with one shared runtime, publish Desktop, Cli, Api and Recovery with `-r win-x64 --self-contained false -p:AppHostRelativeDotNet=runtime`. Merge the four outputs into `Windows` alongside a `runtime` subdirectory containing the matching official ASP.NET Core and Windows Desktop runtime ZIP contents for win-x64. Verify both SHA-512 hashes against Microsoft release metadata before extraction. Put `Start.cmd` next to the Windows folder. Repackage with patched runtimes for security updates.

This build does not install native dependencies. To rebuild Vision, use Windows x64, MSVC and the Windows SDK with C++/WinRT. Build Core in Release first, then run `Build-WindowsVision.ps1` and rebuild Desktop. Password hashing requires the verified libsodium binary and the Microsoft x64 Visual C++ runtime. See [native dependencies](THIRD_PARTY.md) for provenance.

### Build both desktop releases

Set the three local [installer build paths](tools/WindowsUpdate/README.md) first. On Linux x64 with .NET SDK 10, OpenSSL 3, CPython 3.14.11 with cryptography (see [isolated tooling](tools/python314/README.md)) and Windows targeting support, run `bash Build-Desktops.sh /path/to/runtimes`. Supply the Microsoft win-x64 ASP.NET Core and Windows Desktop runtime ZIPs for 10.0.16 named `aspnetcore-runtime.zip` and `windowsdesktop.zip`. The packager pins SHA-512 values. It publishes the desktop once, verifies the app versions, compares every shared file across the two archives and runs the private data scan before replacing the paired outputs under dist. To change runtime versions, review the pins and license notices together. The Windows build stays the default.

For the separate native GTK edition with portable CLI and MCP, run

```sh
bash Build-Linux.sh --bundle-runtime
dist/Linux/MultiTunnelDL
```

Test both launchers after extraction. Run `tools/control_smoke.py` for the shared CLI/MCP contract. Device support requires testing on real hardware.

## Before sharing

Use a new source export. Never publish a working directory, an old backup or a local installation. See the [release checklist](SECURITY.md). This preview has no installer or public release channel.

The MIT license covers the project's own code. Other software, data, models, lists and feeds have separate terms.
