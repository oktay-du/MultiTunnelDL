# MultiTunnelDL on Debian

Install the downloaded package from its containing directory. APT resolves the listed runtime dependencies.

```sh
sudo apt install ./multitunneldl_0.8.42-5_amd64.deb
multitunneldl commands
```

For an MCP client, configure `/usr/bin/multitunneldl` as the command and `mcp` as the only argument. This launches the server over standard input and output. No daemon runs at boot.

`multitunneldl download --direct` reads a single HTTP(S) URL from standard input and saves it in `~/Downloads`. Use `--folder` to choose another folder. Use `--proxy http://127.0.0.1:8888` or an explicit SOCKS5 proxy instead of `--direct` for a proxied transfer. A proxy error stops the job. Input URLs are not put in the process arguments. Run `multitunneldl download --help` for limits. Native file transfers use the CLI. MCP offers playlist and search previews, capabilities and model actions. Any Windows updater entries in the shared catalog do not upgrade Debian. Install the next .deb through APT. There is no Windows VPN driver, system split tunneling or Wine desktop in this package.

## Build from this checkout

Use a clean Git checkout on Linux with Python 3.11 or newer, Git and dpkg-dev. Run as an ordinary user. Use an empty destination and install the listed package dependencies before running the isolated CLI and MCP check.

```sh
# The .NET 10 SDK restores the required Linux runtime from NuGet.
out="$PWD/dist/linux-deb"
mkdir -p "$out"
for project in Cli LinuxDesktop; do
  dotnet publish "source/src/$project/$project.csproj" -c Release -r linux-x64 --self-contained true \
    -p:MTDLPortable=true -p:DebugType=None -p:DebugSymbols=false \
    -p:RuntimeFrameworkVersion=10.0.16 -p:DNA_BUILD_ROOT="$out/work" -o "$out/payload"
done
runtime="$HOME/.nuget/packages/microsoft.netcore.app.runtime.linux-x64/10.0.16"
python3 -IB packaging-deb/build.py dist "$out/payload" "$runtime"
python3 -IB packaging-deb/check.py dist/multitunneldl_0.8.42-5_amd64.deb
```

Use `sudo apt remove multitunneldl` to remove the package. Your account's settings and data remain on disk.
