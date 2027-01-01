#!/usr/bin/env bash
# Use only in a clean private unpack, from a shell with the offline dependencies configured.
set -euo pipefail
umask 077
root=$(cd "$(dirname "$0")"/../.. && pwd)
cd "$root"
history=$(realpath "${2:?Specify the parent of Updates and historic test packages}")
d=$(realpath -m "${1:?Specify a new output directory}")
[[ "$d/" != "$root/"* && "$d" != *" "* && -f SHA256SUMS && -z ${PYTHONOPTIMIZE:-} ]]
sha256sum --check --quiet SHA256SUMS
(cd "$history" && sha256sum --check --quiet "$root/reports/fixtures.sha256")
mkdir "$d"
mkdir "$d"/{tmp,home}
export COV_OUT="$d" MTDL_HISTORY="$history/Updates/MultiTunnelDL" MTDL_CLEAN_SOURCE="$d/scan"
export HOME="$d/home" TMPDIR="$d/tmp" MULTITUNNELDL_DATA="$d/home/profile" XDG_DATA_HOME="$d/home/share"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 POWERSHELL_TELEMETRY_OPTOUT=1 POWERSHELL_UPDATECHECK=Off GOTELEMETRY=off GOTOOLCHAIN=local
export DOTNET_PROCESSOR_COUNT=2
cp -a . "$d/scan"
flags=(-c Release -m:1 -p:EnableWindowsTargeting=true -p:DebugType=portable -p:DebugSymbols=true -p:UseSharedCompilation=false "-p:RestoreSources=${NUGET_PACKAGES:?}")
t=../../tests/Coverage
(
 cd dist/Windows
 bash "$t/python.sh" "$d/python" "$history" extended
 bash "$t/pack.sh" "$d/python"
) >"$d/python.log" 2>&1 &
py=$!
(
 dotnet build src/LinuxDesktop "${flags[@]}" -p:MTDLPortable=true "-p:DNA_BUILD_ROOT=$d/linuxbuild"
) >"$d/linux.log" 2>&1 &
linux=$!
(
 cd dist/Windows
 node "$t/browser.cjs" "$d/js.json" extended
 python3 -ISB ../../tools/python314.py "$t/java_cases.py" "$d"
 bash "$t/go.sh" "$d"
) >"$d/helpers.log" 2>&1 &
helpers=$!
dotnet build tests/DownloadIntake "${flags[@]}" >"$d/runner.log" 2>&1
for p in Cli Recovery Desktop VideoScale;do
 args=()
 if [[ $p == VideoScale ]];then args+=(-t:Compile);fi
 dotnet build "src/$p" "${flags[@]}" -p:BuildProjectReferences=false "${args[@]}" >"$d/$p.log" 2>&1
done
cd dist/Windows
python3 -ISB ../../tools/python314.py ../../tests/check_offline.py --built
python3 -ISB ../../tools/python314.py "$t/compile.py" "$d/app" "$MTDL_NET48_REFS"
(
 coverlet "$d/app/DownloadIntake.dll" --target bash --targetargs "$t/managed.sh" --diag "$d/diag" -f json -o "$d/dotnet.json"
 grep -Fxq 'MANAGED COMPLETE' "$d/run.log"
) >"$d/run.log" 2>&1 &
managed=$!
bash "$t/window.sh" "$d" >"$d/windows.log" 2>&1
wait "$linux"
bash "$t/gtk.sh" "$d" "$d/linuxbuild" >"$d/gtk.log" 2>&1
quality=0
bash "$t/audit.sh" "$d/audit" || quality=$?
wait "$py"
wait "$helpers"
wait "$managed"
python3 -ISB ../../tools/python314.py "$t/measure.py" "$d" "$d/report"
cd "$root"
sha256sum --check --quiet SHA256SUMS
python3 -IB - "$d/report/metrics.json" "$quality" <<'PY'
import json,sys
with open(sys.argv[1]) as f:
    data=json.load(f)
print("Suite finished. Quality exit",sys.argv[2],"Coverage complete", data["complete"])
sys.exit(0 if data["complete"] and sys.argv[2]=="0" else 2)
PY
