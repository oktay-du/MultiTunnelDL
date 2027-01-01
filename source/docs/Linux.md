# MultiTunnelDL on Linux x64

Windows is the primary build. The Linux archive includes the same desktop program, settings, translations, core, CLI, API, recovery utility and MCP implementation. The main Linux launcher runs the shared .NET desktop under 64-bit Wine. Both runtimes are packaged. Wine itself must be installed on Linux. Tested with Wine 10 on X11.

## Start

1. Extract the entire tar.gz into a folder you own. Keep the Windows and Native subfolders.
2. Run `./MultiTunnelDL` inside the extracted MultiTunnelDL folder. The first launch creates a dedicated Wine prefix. Allow approximately 1 GiB of additional free space.
3. For a desktop entry, run `./MultiTunnelDL --install-menu` with system Python 3 installed. Repeat after moving the folder.

On Debian, use a complete Wine 10+ x64 installation including its recommended dependencies. With a graphical session the Windows UI runs directly. For automation on a headless machine use Xvfb as needed. Do not run as root.

## Automation

- `./MultiTunnelDL --cli capabilities` reports the host, runtime and shared commands.
- `./MultiTunnelDL --cli schema` lists the full desktop command catalog.
- `./MultiTunnelDL --mcp` starts the same stdio server as `Windows\\multitunneldl-cli.exe mcp`. Use an absolute launcher path as the command and one argument, `--mcp`. For available operations request `tools/list`.
- Use Wine paths such as `Z:\\home\\user\\Downloads` for explicit file arguments to the full desktop. Default downloads use the system Downloads folder under MultiTunnelDL.

## Platform limits

The shared menus and commands include Windows-specific operations. Tool discovery alone does not prove that a device, driver or external program works on Linux. Windows Filtering Platform, Windows VPN drivers and the Windows update installer are unavailable under Wine. Windows VPN protection is never reported as active. Jobs requiring that protection may remain blocked. No automatic direct fallback is added. Windows GPU, capture, browser, media and external service integrations need validation on the target machine.

Safe routing stays enabled by default. A plain guest HTTP(S) transfer on Linux can use the system connection only after explicit permission in routing settings and selection of the direct route. This exposes your IP address. The Linux system route does not provide a VPN, kill switch, or protected P2P service. Do not enable it for work requiring a tunnel.

The dedicated prefix lives at `$XDG_DATA_HOME/multitunneldl/wine-x64` (normally under `~/.local/share`). This keeps user settings outside the release folder. Wine is not a security sandbox. Its profile protection is not equivalent to native Windows DPAPI. Keep this folder private. Do not copy Windows profiles into it or include it in release packages. To update, extract the new Linux archive separately. Keep your existing prefix.

## Native GTK alternative

`./MultiTunnelDL --native` opens the smaller GTK edition without Wine. Use `--native --cli capabilities` or `--native --mcp` for the nine portable operations. The standalone native-only archive created by Build-Linux.sh omits the --native prefix. This edition needs Python 3.10+, GTK 3 and PyGObject (Debian: python3-gi gir1.2-gtk-3.0). Its own .NET runtime is included in the paired release.

The GTK edition offers HTTP(S) downloads, explicit routes, HTTP/SOCKS5 proxies, queue controls, local playlist previews and model tools. It has separate settings. Its queue and route selection last for the current session. It never automatically switches a failed proxy to direct mode.
