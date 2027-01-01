#!/usr/bin/env bash
# Build a clean portable GTK desktop and the existing CLI/MCP from the same sources.
set -euo pipefail
umask 077
cd -- "$(dirname -- "$0")"
[[ $(uname -s) == Linux ]] || { echo 'Run this build on Linux.' >&2; exit 1; }
bundle=no
if [[ ${1:-} == --bundle-runtime ]]; then bundle=yes; shift; fi
mkdir -p dist
stage=$(mktemp -d "$PWD/dist/.linux-XXXXXXXX")
trap 'if [[ $stage == "$PWD"/dist/.linux-* ]]; then find "$stage" -depth -delete; fi' EXIT
out=$stage/MultiTunnelDL
mkdir "$out"
for project in Cli LinuxDesktop; do
    dotnet publish "src/$project" -c Release -p:MTDLPortable=true -p:DebugType=None -p:DebugSymbols=false \
        --self-contained false -o "$out" "$@"
done
for file in MultiTunnelDL desktop.py labels.json multitunneldl.svg; do
    [[ -s "src/LinuxDesktop/$file" ]] || { echo "Missing or empty asset: $file" >&2; exit 1; }
    cp "src/LinuxDesktop/$file" "$out"
done
chmod 700 "$out/MultiTunnelDL"
cp LICENSE THIRD_PARTY.md docs/Linux.md "$out"
mkdir "$out/licenses"
cp licenses/{Acornima,BouncyCastle,DotNet-Logging,Jint,SSH.NET,SharpCompress,NPVT-Terminal-Converter}.txt "$out/licenses/"
if [[ $bundle == yes ]]; then
    # Only the installed .NET runtime, never NuGet caches, the SDK or a user's profile.
    runtime=$(dotnet --list-runtimes | awk '/^Microsoft.NETCore.App 10\.0\.[0-9]+ / {print $2}' | sort -V | tail -1)
    base=$(dirname "$(readlink -f "$(command -v dotnet)")")
    [[ $runtime =~ ^10\.0\.[0-9]+$ ]] || exit 1
    mkdir -p "$out/runtime/host/fxr" "$out/runtime/shared/Microsoft.NETCore.App"
    cp "$base"/{dotnet,LICENSE.txt,ThirdPartyNotices.txt} "$out/runtime/"
    cp -R "$base/host/fxr/$runtime" "$out/runtime/host/fxr/"
    cp -R "$base/shared/Microsoft.NETCore.App/$runtime" "$out/runtime/shared/Microsoft.NETCore.App/"
fi
"${MTDL_PYTHON:-python3}" -ISB tools/python314.py tools/release_guard.py --source "$out"
mkdir -p dist/Linux
cp -R "$out/." dist/Linux/
archive="MultiTunnelDL-linux-$(uname -m).tar.gz"
tar -C "$stage" -czf "$stage/$archive" MultiTunnelDL
mv "$stage/$archive" dist/
(cd dist; sha256sum "$archive" > "$archive.sha256")
echo "Desktop: dist/Linux/MultiTunnelDL"
