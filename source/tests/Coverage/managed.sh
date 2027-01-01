#!/usr/bin/env bash
# The process is launched by Coverlet from dist/Windows.
set -euo pipefail
d="$COV_OUT/app"
config="$d/DownloadIntake.runtimeconfig.json"
export MULTITUNNELDL_DATA="$COV_OUT/temporary-profile"
unset MULTITUNNELDL_UPDATE_REPOSITORY
dotnet "$d/DownloadIntake.dll" --offline
dotnet exec --runtimeconfig "$config" "$COV_OUT/gpu/MultiTunnelDL.FixtureCli.dll"
python3 -ISB ../../tools/python314.py ../../tools/control_smoke.py "$d/multitunneldl-cli.dll" --inventory
python3 -ISB ../../tools/python314.py ../../tests/Coverage/entry.py "$d"
dotnet exec --runtimeconfig "$config" "$COV_OUT/extra/DownloadIntake.dll" "$MTDL_RUNTIME_ZIPS"
python3 -ISB ../../tools/python314.py ../../tests/Coverage/upgrade.py "$COV_OUT" "$MTDL_HISTORY"
echo 'MANAGED COMPLETE'
