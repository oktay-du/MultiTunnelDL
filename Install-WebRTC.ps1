[CmdletBinding()]
param(
    [string]$Destination = $PSScriptRoot,
    [ValidateSet('x64','x86','arm64')][string]$Architecture = 'x64',
    [string]$Archive
)
$ErrorActionPreference = 'Stop'
$version = 'v0.25.0'
$hashes = @{
    x64 = '9B7B0BC1446AF329290ADCDE2BC17034991B09EC23321E64115AC8FD9330E52'
    x86 = '3700841EDE72C60C114D71C93F56DF756835A35958C5A254416A4BC5024C2C48'
    arm64 = '6D241725F9EA071630B71D3AE0A590C819E0606EA63B7640AC264980295DDCD6'
}
$target = (Resolve-Path -LiteralPath $Destination).ProviderPath
if (!(Test-Path -LiteralPath $target -PathType Container)) { throw 'Select an existing MultiTunnelDL program folder.' }
$drive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($target))
if ($drive.AvailableFreeSpace -lt 64MB) { throw 'Too little free memory for WebRTC.' }
$downloaded = !$Archive
$tempFile = if ($downloaded) { Join-Path $env:TEMP ('mtdl-webrtc-' + [Guid]::NewGuid().ToString('N') + '.zip') } else { (Resolve-Path -LiteralPath $Archive).ProviderPath }
$staging = Join-Path $target ('datachannel.dll.' + [Guid]::NewGuid().ToString('N') + '.tmp')
try {
    if ($downloaded) {
        $url = "https://github.com/paullouisageneau/libdatachannel/releases/download/$version/libdatachannel-$version-windows-$Architecture.zip"
        Invoke-WebRequest -Uri $url -OutFile $tempFile -TimeoutSec 90
    }
    if ((Get-FileHash -LiteralPath $tempFile -Algorithm SHA256).Hash -ne $hashes[$Architecture]) {
        throw 'The SHA-256 verification of the official WebRTC package failed.'
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($tempFile)
    try {
        $entries = @($zip.Entries | Where-Object { $_.FullName.Replace('\','/') -match '(^|/)datachannel\.dll$' })
        if ($entries.Count -ne 1 -or $entries[0].Length -lt 1KB -or $entries[0].Length -gt 32MB) { throw 'WebRTC-DLL is missing in the package.' }
        $input = $entries[0].Open()
        try {
            $output = [IO.File]::Open($staging, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
            try { $input.CopyTo($output); $output.Flush($true) } finally { $output.Dispose() }
        } finally { $input.Dispose() }
    } finally { $zip.Dispose() }
    $dll = Join-Path $target 'datachannel.dll'
    if (Test-Path -LiteralPath $dll) { [IO.File]::Replace($staging, $dll, $null) }
    else { [IO.File]::Move($staging, $dll) }
    $manifest = @{ version=$version; architecture=$Architecture; archiveSha256=$hashes[$Architecture]; binarySha256=(Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash } | ConvertTo-Json
    [IO.File]::WriteAllText((Join-Path $target 'datachannel.runtime.json'), $manifest, [Text.UTF8Encoding]::new($false))
    Write-Output "WebRTC $version set up: $dll"
} finally {
    if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Force }
    if ($downloaded -and (Test-Path -LiteralPath $tempFile)) { Remove-Item -LiteralPath $tempFile -Force }
}
