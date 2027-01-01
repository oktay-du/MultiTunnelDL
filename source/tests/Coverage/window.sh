#!/usr/bin/env bash
set -euo pipefail
d="$1/ui"
mkdir -p "$d"
root=$(cd ../.. && pwd)
ref=$(echo "$DOTNET_ROOT"/packs/Microsoft.NETCore.App.Ref/10.*/ref/net10.0)
sdk="$DOTNET_ROOT/sdk/$(dotnet --version)"
cp "$root"/src/Desktop/bin/Release/net10.0-windows/MultiTunnelDL.{dll,pdb,runtimeconfig.json} "$d/"
cp "$root"/tests/DownloadIntake/bin/Release/net10.0-windows/*.dll "$d/"
cp "$root"/dist/Windows/QRCoder.dll "$d/"
cp "$NUGET_PACKAGES"/microsoft.windowsdesktop.app.ref/10.0.16/ref/net10.0/*.dll "$d/"
refs=()
for lib in "$ref"/*.dll "$d"/{System.Windows.Forms,System.Windows.Forms.Primitives,System.Drawing.Common,System.Private.Windows.Core,Core}.dll;do refs+=("-r:$lib");done
dotnet "$sdk/Roslyn/bincore/csc.dll" -nologo -target:exe -nostdlib+ "${refs[@]}" -out:"$d/DownloadIntake.dll" "$root/tests/Coverage/Window.cs"
# Resolve reference assemblies during instrumentation. Use runtime assemblies under Wine.
export UI_STAGE="$d" UI_RESULTS="$1"
coverlet "$d/DownloadIntake.dll" --target bash --targetargs ../../tests/Coverage/wine.sh -f json -o "$1/windows.json" --diag "$1/win.diag"
