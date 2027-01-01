#!/usr/bin/env bash
# Run in dist/Windows, against synthetic profiles only.
set -euo pipefail
root=$(cd ../.. && pwd)
unset MULTITUNNELDL_DATA MULTITUNNELDL_ROOT
out=$1
history=$2
prev="$history/MultiTunnelDL-0.8.33-Windows-GPU-Test.zip"
mkdir -p "$out"
export COVERAGE_FILE="$out/pycov" PYTHONDONTWRITEBYTECODE=1
export POWERSHELL_TELEMETRY_OPTOUT=1 POWERSHELL_UPDATECHECK=Off
export COVERAGE_RCFILE="$out/coverage.ini"
cat > "$COVERAGE_RCFILE" <<CONF
[run]
branch = True
parallel = True
include =
    $root/src/**/*.py
    $root/update/*.py
    $root/tools/**/*.py
    $root/Update-BraveFilters.py
    $out/candidate/*.pyz/*.py
omit =
    $root/update/test_*.py
    $root/tools/test_*.py
[paths]
source =
    $root/update
    $out/candidate/*.pyz
CONF
function measure_test() {
    local script=$1
    shift
    python3 -ISB ../../tools/python314.py --coverage run "$root/$script" "$@"
}
echo "967594e057508d9155f1813479dba99e1141f08203576553601ae6a0db25213c  $prev" | sha256sum -c -
measure_test update/package.py "$out/candidate" "$root/TESTBERICHT.md"
archive=$(echo "$out"/candidate/mtdl-*.zip)
measure_test update/build_one.py "$archive" "$prev" "$history/MultiTunnelDL-0.8.33-Windows-Test.zip" "$history"/Updates/MultiTunnelDL/0.8.33-av1.{1,2,3,4}/mtdl-*.zip
for script in tools/test_studio_bridge.py tools/test_optional_graphics.py tools/test_release_guard.py tools/check_locales.py;do
    measure_test "$script"
done
measure_test update/test_update.py "$archive"
measure_test update/test_onefile.py "$out"/candidate/*.pyz "$prev"
measure_test update/test_phases.py "$archive" "$(command -v pwsh)"
measure_test update/test_previous.py "$archive" "$prev" 967594e057508d9155f1813479dba99e1141f08203576553601ae6a0db25213c
if [[ ${3:-} == extended ]];then measure_test tests/Coverage/regression.py "$archive";fi
python3 -ISB ../../tools/python314.py --coverage combine "$out"
