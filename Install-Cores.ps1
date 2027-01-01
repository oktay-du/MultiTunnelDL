param(
    [string]$Destination = (Join-Path $PSScriptRoot 'Windows'),
    [ValidateSet('player-rtx','all','sing-box','xray','protocols','byedpi')][string]$Core = 'all',
    [string]$ArchiveCache,
    [switch]$Refresh
)
$ErrorActionPreference = 'Stop'
$destinationPath = [IO.Path]::GetFullPath($Destination)
if($Core -eq 'player-rtx'){
    if(!$PSBoundParameters.ContainsKey('Destination')){$destinationPath=Join-Path $PSScriptRoot 'dist/Windows'}
    & (Join-Path $PSScriptRoot 'Install-PlayerRTX.ps1') -Destination $destinationPath
    return
}
$downloadFolder = [IO.Path]::GetTempPath()
$assets = @(
    @{
        Name = 'sing-box'
        Asset = 'sing-box-1.15.0-alpha.17-windows-amd64.zip'
        Url = 'https://github.com/SagerNet/sing-box/releases/download/v1.15.0-alpha.17/sing-box-1.15.0-alpha.17-windows-amd64.zip'
        Hash = '19ab3536df9843b15ef49eee58e2b7903c371c2e4c2509fde9aef08d7bbd540f'
        Entry = 'sing-box-1.15.0-alpha.17-windows-amd64/sing-box.exe'
        License = 'sing-box-1.15.0-alpha.17-windows-amd64/LICENSE'
        Companion = 'sing-box-1.15.0-alpha.17-windows-amd64/libcronet.dll'
    },
    @{
        Name = 'xray'
        Asset = 'Xray-windows-64.zip'
        Url = 'https://github.com/XTLS/Xray-core/releases/download/v26.11.9/Xray-windows-64.zip'
        Hash = '1262522266337b824f07beb8e1375786b437683b3890105469088f8e17e0a69d'
        Entry = 'xray.exe'
        License = 'LICENSE'
    },
    @{
        Name = 'ciadpi'
        Group = 'protocols'
        Selector = 'byedpi'
        Asset = 'byedpi-17.3-x86_64-w64.zip'
        Url = 'https://github.com/hufrea/byedpi/releases/download/v0.17.3/byedpi-17.3-x86_64-w64.zip'
        Hash = '70d2c94147193cb915f9c6eb5144b8d404dacbcfa90bda2383b6b211afafa456'
        Entry = 'ciadpi.exe'
        LocalLicense = 'licenses/ByeDPI.txt'
    },
    @{
        Name = 'juicity-client'
        Group = 'protocols'
        Asset = 'juicity-windows-x86_64.zip'
        Url = 'https://github.com/juicity/juicity/releases/download/v0.5.0/juicity-windows-x86_64.zip'
        Hash = 'd4b7b5c6cd18ef62fe31e899dd32cdc1b64be5492e867203658c85b7095359d2'
        Entry = 'juicity-client.exe'
    },
    @{
        Name = 'juicity-rs'
        Group = 'protocols'
        Asset = 'juicity-x86_64-pc-windows-msvc.zip'
        Url = 'https://github.com/juicity/juicity-rs/releases/download/v1.1.5/juicity-x86_64-pc-windows-msvc.zip'
        Hash = 'e9c25b68ed160c71bd62c3564db5e3bd6365023907e37fc057bf73c5a06349bf'
        Entry = 'juicity-client.exe'
    },
    @{
        Name = 'wgcf'
        Group = 'protocols'
        Asset = 'wgcf_2.3.1_windows_amd64.exe'
        Url = 'https://github.com/ViRb3/wgcf/releases/download/v2.3.1/wgcf_2.3.1_windows_amd64.exe'
        Hash = 'e222fd9443d7cb3264d825a3e86967797fc9c938507c5d93e3cc21e4aed11dcc'
    },
    @{
        Name = 'psiphon'
        Group = 'protocols'
        Asset = 'psiphon-tunnel-core-i686.exe'
        Url = 'https://raw.githubusercontent.com/Psiphon-Labs/psiphon-tunnel-core-binaries/5ef8dc79dc7cb19b0db998bbe6c595e856f49439/windows/psiphon-tunnel-core-i686.exe'
        Hash = '1e211bdd7a584faa9f9bad345595ed57249e6b867d17bb5da4c70a6f0e041db4'
    },
    @{
        Name = 'sing-box'
        Group = 'protocols'
        Subfolder = 'Amnezia'
        Asset = 'sing-box-1.14.7-lx.50-windows-amd64.zip'
        Url = 'https://github.com/Leadaxe/sing-box-lx/releases/download/v1.14.7-lx.50/sing-box-1.14.7-lx.50-windows-amd64.zip'
        Hash = 'f63024fda569d159a1f41e9eb4de3afaaa465823cb76fc9fd9845319ccf74dcb'
        Entry = 'sing-box-1.14.7-lx.50-windows-amd64/sing-box.exe'
        License = 'sing-box-1.14.7-lx.50-windows-amd64/LICENSE'
    },
    @{
        Name = 'goose-client'
        Group = 'protocols'
        Asset = 'GooseRelayVPN-client-v1.7.1-windows-amd64.zip'
        Url = 'https://github.com/Kianmhz/GooseRelayVPN/releases/download/v1.7.1/GooseRelayVPN-client-v1.7.1-windows-amd64.zip'
        Hash = '810538089a7dc12ee89efb2a64143555232e16d26670e5c9b231dda0099aa59b'
        Entry = 'GooseRelayVPN-client-v1.7.1-windows-amd64/goose-client.exe'
    },
    @{
        Name = 'shadowquic'
        Group = 'protocols'
        Asset = 'shadowquic-x86_64-windows.exe'
        Url = 'https://github.com/spongebob888/shadowquic/releases/download/v0.4.15/shadowquic-x86_64-windows.exe'
        Hash = 'e7066210d64efe751a32aea65144ff3d48291404dff61902a5c4bc8dbf22e287'
    },
    @{
        Name = 'mieru'
        Group = 'protocols'
        Asset = 'mieru_3.40.0_windows_amd64.zip'
        Url = 'https://github.com/enfein/mieru/releases/download/v3.40.0/mieru_3.40.0_windows_amd64.zip'
        Hash = 'c0dfebc250678257a61dc371e9bae9be6789ec455d4e78cacbdb3450a32cce38'
        Entry = 'mieru.exe'
    },
    @{
        Name = 'mihomo'
        Group = 'protocols'
        Asset = 'mihomo-windows-amd64-compatible-alpha-8800161.zip'
        Url = 'https://github.com/MetaCubeX/mihomo/releases/download/Prerelease-Alpha/mihomo-windows-amd64-compatible-alpha-8800161.zip'
        Hash = '7861e539a52e5911cbf569f4628dd81f1b1577d7dd42a5ccba304525d678ddb0'
        Entry = 'mihomo-windows-amd64-compatible.exe'
    }
)
Add-Type -AssemblyName System.IO.Compression.FileSystem
foreach ($asset in $assets) {
    $selector = if ($asset.Group) { $asset.Group } else { $asset.Name }
    if ($Core -ne 'all' -and $Core -ne $selector -and $Core -ne $asset.Selector) { continue }
    $target = if ($asset.Group -eq 'protocols') { Join-Path $destinationPath 'Protocols' } else { $destinationPath }
    if ($asset.Subfolder) { $target = Join-Path $target $asset.Subfolder }
    $executable = Join-Path $target ($asset.Name + '.exe')
    if (!$Refresh -and (Test-Path -LiteralPath $executable) -and (!$asset.Companion -or
        (Test-Path -LiteralPath (Join-Path $target ([IO.Path]::GetFileName($asset.Companion)))))) {
        Write-Output "$($asset.Name) already exists."
        continue
    }
    $targetDrive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($destinationPath))
    $cacheDrive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($downloadFolder))
    if ($targetDrive.AvailableFreeSpace -lt 200MB -or $cacheDrive.AvailableFreeSpace -lt 200MB) {
        throw 'Too little space for tunnel core and temporary download.'
    }
    New-Item -ItemType Directory -Force -Path $target | Out-Null
    $cached = if ($ArchiveCache) { Join-Path $ArchiveCache $asset.Asset }
    $useCache = $cached -and (Test-Path -LiteralPath $cached -PathType Leaf)
    $archivePath = if ($useCache) { $cached } else { Join-Path $downloadFolder ([Guid]::NewGuid().ToString() + '-' + $asset.Asset) }
    $staged = $executable + '.new'
    try {
        if (-not $useCache) { Invoke-WebRequest -Uri $asset.Url -OutFile $archivePath }
        if ((Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash -ne $asset.Hash) {
            throw "SHA-256 is not true: $($asset.asset)"
        }
        if (!$asset.Entry) {
            Copy-Item -LiteralPath $archivePath -Destination $staged
        } else {
            $archive = [IO.Compression.ZipFile]::OpenRead($archivePath)
            try {
                $binary = $archive.GetEntry($asset.Entry)
                if ($null -eq $binary) { throw 'Expected program is missing in the archive.' }
                [IO.Compression.ZipFileExtensions]::ExtractToFile($binary, $staged, $false)
                if ($asset.License) {
                    $license = $archive.GetEntry($asset.License)
                    if ($null -eq $license) { throw 'Expected license file is missing in the archive.' }
                    [IO.Compression.ZipFileExtensions]::ExtractToFile($license, (Join-Path $target ($asset.Name + '-LICENSE.txt')), $true)
                }
                if ($asset.Companion) {
                    $companion = $archive.GetEntry($asset.Companion)
                    if ($null -eq $companion) { throw 'Expected accompanying file is missing in the archive.' }
                    [IO.Compression.ZipFileExtensions]::ExtractToFile($companion, (Join-Path $target $companion.Name), $true)
                }
            }
            finally { $archive.Dispose() }
        }
        if ($asset.LocalLicense) {
            Copy-Item -LiteralPath (Join-Path $PSScriptRoot $asset.LocalLicense) -Destination (Join-Path $target ($asset.Name + '-LICENSE.txt'))
        }
        Move-Item -LiteralPath $staged -Destination $executable -Force
    }
    finally {
        $temporaryFiles = @($staged)
        if (-not $useCache) { $temporaryFiles += $archivePath }
        foreach ($temporary in $temporaryFiles) {
            if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary }
        }
    }
}

