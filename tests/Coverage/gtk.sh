#!/usr/bin/env bash
set -euo pipefail
root=$(cd ../.. && pwd)
d="$1"
mkdir -p "$d/gtk"
cp "$2"/LinuxDesktop/bin/Release/net10.0/*.{dll,pdb,json} "$d/gtk/"
cp "$root"/src/Cli/bin/Release/net10.0-windows/multitunneldl-cli.{dll,pdb,deps.json,runtimeconfig.json} "$d/gtk/"
cp "$root"/src/LinuxDesktop/{desktop.py,labels.json,multitunneldl.svg} "$d/gtk/"
export COVERAGE_FILE="$d/gtk.data"
cat > "$d/gtk.ini" <<CONF
[run]
branch = True
include = $d/gtk/desktop.py
CONF
export COVERAGE_RCFILE="$d/gtk.ini"
export PYTHONPATH="${MTDL_GTK_COVERAGE:-}"
export GTK_A11Y=none NO_AT_BRIDGE=1
Xvfb -displayfd 3 -screen 0 1500x1000x24 -nolisten tcp 3>"$d/display" >"$d/x.log" 2>&1 &
xp=$!
trap 'kill "$xp" || true' EXIT
for _ in {1..80};do [[ -s "$d/display" ]] && break;sleep .1;done
export DISPLAY=":$(cat "$d/display")"
coverlet "$d/gtk/multitunneldl-transfer.dll" --include-test-assembly --target /usr/bin/python3 --targetargs "-B -m coverage run ../../tools/linux_desktop_smoke.py $d/gtk" -f json -o "$d/native.json" --diag "$d/gtk.diag"
cmp "$root/src/LinuxDesktop/desktop.py" "$d/gtk/desktop.py"
