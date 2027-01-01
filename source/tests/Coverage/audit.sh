#!/usr/bin/env bash
# Commands start in dist/Windows. Record issues separately, never turn a failing tool into a pass.
set -eu
out=$1
mkdir -p "$out"
root=$(cd ../.. && pwd)
: > "$out/status.tsv"
function record_check(){
  local name=$1 code=0
  shift
  "$@" >"$out/$name.txt" 2>&1 || code=$?
  printf '%s\t%s\n' "$name" "$code" >> "$out/status.tsv"
}
mapfile -t python_files < <(find "$root/src" "$root/update" "$root/tools" "$root/tests" -type f -name '*.py' -not -path '*/obj/*' -not -path '*/bin/*' | sort)
python_files+=("$root/Update-BraveFilters.py")
record_check python-syntax python3 -IB -c 'import ast,sys,tokenize
for p in sys.argv[1:]:
 with tokenize.open(p) as f: ast.parse(f.read(),filename=p)' "${python_files[@]}"
record_check python-lint ruff check --no-cache --statistics "${python_files[@]}"
record_check python-format ruff format --no-cache --check "${python_files[@]}"
record_check python-types mypy --cache-dir "$out/cache" --explicit-package-bases "${python_files[@]}"
for f in "$root"/browser/*.js "$root"/src/Core/*.js "$root"/tests/*.cjs "$root"/tests/Coverage/*.cjs;do record_check "node-$(basename "$f")" node --check "$f";done
for f in "$root"/*.sh "$root"/tests/Coverage/*.sh "$root"/src/LinuxDesktop/{MultiTunnelDL,FullDesktop};do record_check "shell-$(basename "$f")" bash -n "$f";done
record_check powershell pwsh -NoProfile -NonInteractive -Command '
$ErrorActionPreference="Stop"
$bad=0
Get-ChildItem -LiteralPath ../.. -Recurse -Filter *.ps1 | Where-Object { $_.FullName -notmatch "/(bin|obj|dist)/" } | ForEach-Object {
  $errors=$null
  $null=[System.Management.Automation.Language.Parser]::ParseFile($_.FullName,[ref]$null,[ref]$errors)
  if($errors.Count){$bad++;Write-Output $_.Name}
}
if($bad){exit 1}'
record_check go-format bash -ec 'unformatted=$(gofmt -l "$@"); echo "$unformatted"; test -z "$unformatted"' _ "$root"/src/JuicityUnderlay/*.go "$root"/tests/Coverage/*.go
record_check offline-policy python3 -ISB ../../tools/python314.py "$root/tests/check_offline.py" --built
for name in Core Api Cli Recovery Desktop VideoScale LinuxDesktop;do
  record_check "format-$name" dotnet format whitespace "$root/src/$name/$name.csproj" --no-restore --verify-no-changes --verbosity quiet
done
record_check privacy python3 -ISB ../../tools/python314.py "$root/tools/release_guard.py" --source "${MTDL_CLEAN_SOURCE:?Use a clean source tree without intermediates}"
awk '$2!=0{print;bad=1}END{exit bad}' "$out/status.tsv"
