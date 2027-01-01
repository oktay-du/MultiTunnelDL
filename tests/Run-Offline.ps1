[CmdletBinding()]
param(
    [ValidatePattern('^[a-z0-9-]+$')][string]$Case,
    [switch]$List
)
$ErrorActionPreference = 'Stop'
if ($Case -and $List) { throw 'Choose exactly one action.' }
$root = Split-Path -Parent $PSScriptRoot
$build = Join-Path $PSScriptRoot 'DownloadIntake\bin\Release\net10.0-windows'
$stage = Join-Path $root 'dist\Windows\Protocols'
# This existing helper directory keeps test libraries away from the production Core.dll.
foreach ($path in @($root, (Join-Path $root 'dist'), (Join-Path $root 'dist\Windows'), $stage, $build)) {
    if ((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "Refusing linked directory $path"
    }
}
& python -ISB (Join-Path $PSScriptRoot '../tools/python314.py') (Join-Path $PSScriptRoot 'check_offline.py') --built
if ($LASTEXITCODE) { throw 'Offline guard failed. No assembly was started.' }
$files = 'DownloadIntake.dll','DownloadIntake.deps.json','DownloadIntake.runtimeconfig.json',
    'Core.dll','multitunneldl-api.dll','Jint.dll','Acornima.dll','SharpCompress.dll'
$created = [System.Collections.Generic.Dictionary[string,string]]::new()
try {
    foreach ($file in $files) {
        $source = Join-Path $build $file
        $target = Join-Path $stage $file
        $hash = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
        [IO.File]::Copy($source, $target, $false)
        $created.Add($target,$hash)
        if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $hash) { throw 'Staging mismatch.' }
    }
    $runner = Join-Path $stage 'DownloadIntake.dll'
    if ($List) { & dotnet $runner --list }
    elseif ($Case) { & dotnet $runner --case $Case }
    else { & dotnet $runner --offline }
    if ($LASTEXITCODE) { throw "Offline test failed ($LASTEXITCODE)." }
} finally {
    foreach ($pair in $created.GetEnumerator()) {
        if ([IO.File]::Exists($pair.Key) -and (Get-FileHash -LiteralPath $pair.Key -Algorithm SHA256).Hash -eq $pair.Value) {
            Remove-Item -LiteralPath $pair.Key
        }
    }
}
