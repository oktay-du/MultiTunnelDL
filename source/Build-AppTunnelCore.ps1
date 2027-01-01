param(
    [Parameter(Mandatory = $true)]
    [string]$SourceDirectory,
    [string]$GoExecutable = 'go',
    [string]$Destination = (Join-Path $PSScriptRoot 'dist/Windows/Protocols/AppTunnel')
)
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath $SourceDirectory).Path
$destination = [IO.Path]::GetFullPath($Destination)
$patch = Join-Path $PSScriptRoot 'src/AppTunnel/sing-box-wintun-owner.patch'
$revision = git -C $source rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $revision -ne 'fcb5e9cd7eff1c0db45843c2e446783df2f7683e') {
    throw 'The working directory shall contain the sing-box source level v1.15.0-alpha.17.'
}
$drive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($destination))
if ($drive.AvailableFreeSpace -lt 2GB) { throw 'Too little space for the sing-box build.' }

git -C $source apply --check $patch 2>$null
if ($LASTEXITCODE -eq 0) {
    git -C $source apply $patch
    if ($LASTEXITCODE -ne 0) { throw 'The local Wintun patch could not be applied.' }
} else {
    git -C $source apply --reverse --check $patch
    if ($LASTEXITCODE -ne 0) { throw 'The Wintun patch does not fit the working directory.' }
}
New-Item -ItemType Directory -Force -Path $destination | Out-Null
$previousCgo = $env:CGO_ENABLED
$env:CGO_ENABLED = '0'
Push-Location $source
try {
    & $GoExecutable build -mod=readonly -tags with_gvisor -trimpath '-ldflags=-s -w' -o (Join-Path $destination 'sing-box.exe') ./cmd/sing-box
    if ($LASTEXITCODE -ne 0) { throw 'The sing-box app tunnel core could not be built.' }
    Copy-Item -LiteralPath (Join-Path $source 'LICENSE'),$patch -Destination $destination
} finally {
    Pop-Location
    $env:CGO_ENABLED = $previousCgo
}
