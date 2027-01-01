#!/usr/bin/env bash
set -euo pipefail
out=$1
export COVERAGE_FILE="$out/pycov" COVERAGE_RCFILE="$out/coverage.ini"
version=$(python3 -IB -c 'import xml.etree.ElementTree as ET;print(ET.parse("../../Directory.Build.props").findtext(".//Version"))')
exe="$MTDL_HISTORY/Matrix-$version/MultiTunnelDL-$version-x64.exe"
desktop="$MTDL_HISTORY/Desktop-$version"
name="MultiTunnelDL-$version-windows-x64.zip"
(cd "$desktop" && sha256sum --check --quiet SHA256SUMS.txt)
sha=$(awk -v n="$name" '$2==n{print $1}' "$desktop/SHA256SUMS.txt")
[[ "$sha" =~ ^[0-9a-f]{64}$ ]]
python3 -ISB ../../tools/python314.py --coverage run ../../tools/package_desktops.py --verify-installer "v$version" "$exe"
python3 -ISB ../../tools/python314.py --coverage run ../../tools/WindowsStart/pack.py "$MTDL_NET48_REFS" "$out/start.zip" --desktop "$desktop/$name" --desktop-sha256 "$sha"
python3 -IB - "$out/start.zip" "$exe" <<'PY'
import sys
import zipfile
from pathlib import Path

with zipfile.ZipFile(sys.argv[1]) as z, zipfile.ZipFile(sys.argv[2]) as signed:
    assert len(z.namelist()) == 695 and z.namelist() == signed.namelist()
    assert all(z.read(n) == signed.read(n) for n in z.namelist())
print("PASS all 695 payload files match the signed release")
Path(sys.argv[1]).unlink()
PY
python3 -ISB ../../tools/python314.py --coverage run ../../tests/Coverage/release_cases.py
python3 -ISB ../../tools/python314.py --coverage combine --append "$out"
