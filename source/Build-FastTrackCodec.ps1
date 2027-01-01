param(
    [Parameter(Mandatory)][string]$SourceArchive,
    [string]$Destination = (Join-Path $PSScriptRoot 'src/FastTrackCodec/bin/Release'),
    [switch]$WithSources
)
$ErrorActionPreference = 'Stop'
$archive = (Resolve-Path -LiteralPath $SourceArchive).ProviderPath
$sourceDigest = '910a3b053e50ac149efd1edab8dc5b79e79a67720afc7c81e68c5f6481e2cad1'
if ((Get-Item -LiteralPath $archive).Length -gt 1MB -or
    (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $sourceDigest) {
    throw 'The giFT FastTrack source archive 0.8.9 does not correspond to the expected SHA-256 checksum.'
}
$destinationPath = [IO.Path]::GetFullPath($Destination)
$cache = Join-Path $PSScriptRoot 'src/FastTrackCodec/obj/upstream-0.8.9'
foreach ($directory in @($destinationPath, $cache)) {
    if ([IO.DriveInfo]::new([IO.Path]::GetPathRoot($directory)).AvailableFreeSpace -lt 64MB) {
        throw 'Too little free space for the FastTrack codec.'
    }
}

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$visualStudio = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$visualStudio) { throw 'MSVC for Windows x64 is missing.' }
$msvc = Get-ChildItem (Join-Path $visualStudio 'VC/Tools/MSVC') -Directory |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
$sdk = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10'
$kit = Get-ChildItem (Join-Path $sdk 'Lib') -Directory | Where-Object {
    (Test-Path -LiteralPath (Join-Path $_.FullName 'ucrt/x64/libucrt.lib')) -and
    (Test-Path -LiteralPath (Join-Path $_.FullName 'um/x64/kernel32.lib'))
} | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$kit) { throw 'The Windows SDK for x64 is missing.' }

$selected = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
foreach ($name in @('fst_crypt.c', 'fst_crypt.h', 'enc_type_1.c', 'enc_type_2.c', 'enc_type_20.c', 'enc_type_80.c')) {
    $selected.Add("giFT-FastTrack-0.8.9/src/crypt/$name", $name)
}
foreach ($name in @('md5.c', 'md5.h')) {
    $selected.Add("giFT-FastTrack-0.8.9/src/$name", $name)
}
$selected.Add('giFT-FastTrack-0.8.9/COPYING', 'COPYING')
New-Item -ItemType Directory -Force -Path $cache,$destinationPath | Out-Null
$inputFile = [IO.File]::OpenRead($archive)
try {
    $gzip = [IO.Compression.GZipStream]::new($inputFile, [IO.Compression.CompressionMode]::Decompress, $true)
    try {
        $tar = [System.Formats.Tar.TarReader]::new($gzip, $true)
        try {
            while ($entry = $tar.GetNextEntry()) {
                if (!$selected.ContainsKey($entry.Name)) { continue }
                if (!$entry.DataStream -or $entry.Length -gt 100KB) { throw 'Unexpected tar entry in the codec archive.' }
                $target = Join-Path $cache $selected[$entry.Name]
                $outputFile = [IO.File]::Create($target)
                try { $entry.DataStream.CopyTo($outputFile) } finally { $outputFile.Dispose() }
                [void]$selected.Remove($entry.Name)
            }
        } finally { $tar.Dispose() }
    } finally { $gzip.Dispose() }
} finally { $inputFile.Dispose() }
if ($selected.Count -ne 0) { throw 'Sources for the codec are missing in the archive.' }

$kitHeaders = Join-Path $sdk "Include/$($kit.Name)"
$compiler = Join-Path $msvc.FullName 'bin/Hostx64/x64/cl.exe'
$shim = Join-Path $PSScriptRoot 'src/FastTrackCodec/Codec.c'
$sources = @($shim)
foreach ($name in @('fst_crypt.c', 'enc_type_1.c', 'enc_type_2.c', 'enc_type_20.c', 'enc_type_80.c', 'md5.c')) {
    $sources += (Join-Path $cache $name)
}
$executable = Join-Path $destinationPath 'fasttrack-codec.exe'
$compilerArguments = @(
    '/nologo', '/O2', '/W3', '/MT', '/DNDEBUG', '/std:c17', "/I$cache", "/I$($msvc.FullName)/include",
    "/I$kitHeaders/ucrt", "/I$kitHeaders/shared", "/I$kitHeaders/um", "/Fo$cache/", "/Fe$executable"
)
$linkerArguments = @(
    '/link', "/LIBPATH:$($kit.FullName)/ucrt/x64", "/LIBPATH:$($kit.FullName)/um/x64", "/LIBPATH:$($msvc.FullName)/lib/x64"
)
& $compiler @compilerArguments @sources @linkerArguments
if ($LASTEXITCODE -ne 0) { throw 'The FastTrack codec could not be built.' }

Copy-Item -LiteralPath (Join-Path $cache 'COPYING') -Destination (Join-Path $destinationPath 'fasttrack-codec-GPL.txt')
if ($WithSources) {
    $publishedSource = Join-Path $destinationPath 'fasttrack-codec-sources'
    $publishedShim = Join-Path $publishedSource 'src/FastTrackCodec'
    New-Item -ItemType Directory -Force -Path $publishedShim | Out-Null
    Copy-Item -LiteralPath $archive -Destination (Join-Path $publishedSource 'giFT-FastTrack-0.8.9.tar.gz')
    Copy-Item -LiteralPath $shim -Destination $publishedShim
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Build-FastTrackCodec.ps1'),(Join-Path $PSScriptRoot 'LICENSE') -Destination $publishedSource
}
