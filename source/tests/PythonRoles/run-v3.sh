#!/usr/bin/env bash
# Offline client checks. Use an existing local NuGet cache and CPython 3.14.11.
set -euo pipefail
umask 077
root=$(cd "$(dirname "$0")/../.." && pwd)
mkdir -p "$root/dist/Windows"
cd "$root/dist/Windows"
export MULTITUNNELDL_OFFLINE=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
cache=${NUGET_PACKAGES:-"$HOME/.nuget/packages"}
test -d "$cache"
scratch=$(mktemp -d "${MTDL_TEST_BUILD_PARENT:-${TMPDIR:-/tmp}}/mtdl-v3.XXXXXXXX")
trap 'rm -r -- "$scratch"' EXIT
export MULTITUNNELDL_DATA="$scratch/profile"
flags=(-c Release -p:EnableWindowsTargeting=true -p:RestoreSources="$cache" -p:UseSharedCompilation=false -warnaserror -m:1 -nr:false)
dotnet build ../../tests/PythonRoles "${flags[@]}" -p:DNA_BUILD_ROOT="$scratch/obj"
dotnet "$scratch/obj/Roles/bin/Release/net10.0-windows/MultiTunnelDL.FixtureCli.dll"
py=${MTDL_PYTHON:-python3.14}
"$py" -ISB ../../tests/PythonRoles/checks.py
"$py" -ISB ../../tests/PythonRoles/archive_checks.py
"$py" -ISB ../../tools/check_locales.py
dotnet build ../../src/Cli "${flags[@]}" -p:MTDLPortable=true -p:DNA_BUILD_ROOT="$scratch/portable"
"$py" -ISB ../../tools/control_smoke.py "$scratch/portable/Cli/bin/Release/net10.0/multitunneldl-cli.dll" --inventory
