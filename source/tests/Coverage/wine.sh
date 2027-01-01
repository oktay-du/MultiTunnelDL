#!/usr/bin/env bash
set -euo pipefail
unset DOTNET_ROOT DOTNET_CLI_HOME TMPDIR
export WINEPREFIX="${MTDL_WINEPREFIX:?Choose a test-only prefix}" MULTITUNNELDL_DATA="C:\\Test-MTDL-$$"
export WINEDEBUG=-all
Xvfb -displayfd 3 -screen 0 1500x1000x24 -nolisten tcp 3>"$UI_RESULTS/display-wine" >"$UI_RESULTS/xwine.log" 2>&1 &
xp=$!
trap 'kill "$xp" || true' EXIT
for _ in {1..80};do [[ -s "$UI_RESULTS/display-wine" ]] && break;sleep .1;done
export DISPLAY=":$(cat "$UI_RESULTS/display-wine")"
timeout 80 wine64 "$MTDL_WIN_DOTNET" exec --runtimeconfig "$UI_STAGE/MultiTunnelDL.runtimeconfig.json" "$UI_STAGE/DownloadIntake.dll"
