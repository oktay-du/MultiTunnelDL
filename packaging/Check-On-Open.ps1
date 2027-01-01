#Requires -Version 7.2
# Local developer workspace only. Never run the installer or request a signing key here.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$entry = Join-Path $root 'dist/Windows'
if (!(Test-Path -LiteralPath $entry -PathType Container)) {
    Write-Warning 'No local desktop build. Run the private desktop build first.'
    exit 3
}
$python = if ($env:MTDL_PYTHON) { $env:MTDL_PYTHON } elseif ($IsWindows) {
    $found = foreach ($hive in 'HKLM:', 'HKCU:') {
        $key = Get-Item -LiteralPath "$hive\Software\Python\PythonCore\3.14\InstallPath" -ErrorAction SilentlyContinue
        if (!$key) { continue }
        $candidate = $key.GetValue('ExecutablePath')
        if (!$candidate -and $key.GetValue('')) { $candidate = Join-Path $key.GetValue('') 'python.exe' }
        if (!$candidate -or ![IO.Path]::IsPathFullyQualified($candidate) -or !(Test-Path -LiteralPath $candidate -PathType Leaf)) { continue }
        if ((Get-Item -LiteralPath $candidate).VersionInfo.ProductVersion -ceq '3.14.11') { $candidate; break }
    }
    if (!$found) { throw 'Register CPython 3.14.11 x64 or set MTDL_PYTHON to an approved interpreter.' }
    $found
} else { 'python3' }
Push-Location -LiteralPath $entry
try {
    & $python -ISB ../../tools/python314.py tools/shared_setup.py check
    $status = $LASTEXITCODE
    if ($status -eq 3) { Write-Warning 'Rebuild MultiTunnelDL and SharedSetup together with Build-Desktops.sh.' }
    exit $status
} finally {
    Pop-Location
}
