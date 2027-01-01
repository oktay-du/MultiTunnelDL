#!/usr/bin/env bash
# Publish the desktop once, then export both systems from the same staging tree.
set -euo pipefail
umask 077
cd -- "$(dirname -- "$0")"
[[ $(uname -sm) == 'Linux x86_64' ]] || { echo 'Use a Linux x64 build machine.' >&2; exit 1; }
runtime_dir=${1:?Supply the directory containing the verified Microsoft x64 runtime ZIPs.}
shift
: "${MTDL_NET48_REFS:?Set the path to the .NET Framework 4.8 reference package}"
: "${MTDL_SIGNING_KEY:?Set the external installer signing key path}"
: "${MTDL_RELEASE_HISTORY:?Set the local release history directory}"
mkdir -p dist/Windows
stage=$(mktemp -d "$PWD/dist/.paired-XXXXXXXX")
trap 'if [[ $stage == "$PWD"/dist/.paired-* ]]; then find "$stage" -depth -delete; fi' EXIT
for project in Desktop Cli Api Recovery; do
    dotnet publish "src/$project" -c Release -r win-x64 --self-contained false -o "$stage/local-$project" \
        -p:EnableWindowsTargeting=true -p:DebugType=None -p:DebugSymbols=false \
        -p:AppHostRelativeDotNet=runtime "$@"
done
bash Build-Linux.sh --bundle-runtime "$@"
"${MTDL_PYTHON:-python3}" -ISB tools/python314.py tools/package_desktops.py "$stage" "$runtime_dir" dist
