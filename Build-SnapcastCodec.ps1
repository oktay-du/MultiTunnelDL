param(
    [Parameter(Mandatory)][string]$VcpkgRoot,
    [ValidateSet('x64-windows-static','x86-windows-static','arm64-windows-static')][string]$Triplet='x64-windows-static',
    [string]$Destination=(Join-Path $PSScriptRoot 'dist/Windows/Protocols/Snapcast')
)
$ErrorActionPreference = 'Stop'
$vcpkg = (Resolve-Path -LiteralPath $VcpkgRoot).ProviderPath
$installed = Join-Path $vcpkg "installed/$Triplet"
$toolchain = Join-Path $vcpkg 'scripts/buildsystems/vcpkg.cmake'
foreach ($required in @('include/opus/opus.h','include/ogg/ogg.h','include/vorbis/codec.h','include/vorbis/vorbisenc.h',
        'share/opus/copyright','share/libogg/copyright','share/libvorbis/copyright')) {
    if (!(Test-Path -LiteralPath (Join-Path $installed $required) -PathType Leaf)) {
        throw "Provide existing static opus, ogg and vorbis development packages for $Triplet."
    }
}
if (!(Test-Path -LiteralPath $toolchain -PathType Leaf)) { throw 'Local vcpkg toolchain is missing.' }
$source = Join-Path $PSScriptRoot 'src/SnapcastCodec'
$intermediate = Join-Path $source 'obj'
$Destination = [IO.Path]::GetFullPath($Destination)
foreach ($path in @($intermediate,$Destination)) {
    if ([IO.DriveInfo]::new([IO.Path]::GetPathRoot($path)).AvailableFreeSpace -lt 200MB) {
        throw 'Too little free memory for the snapcast runtime.'
    }
}
$architecture = switch ($Triplet) { 'x86-windows-static' {'x86'} 'arm64-windows-static' {'arm64'} default {'x64'} }
$generatorArchitecture = switch ($architecture) { 'x86' {'Win32'} 'arm64' {'ARM64'} default {'x64'} }
$cache = Join-Path $intermediate 'CMakeCache.txt'
if ((Test-Path -LiteralPath $cache) -and !(Select-String -LiteralPath $cache -Pattern ("VCPKG_TARGET_TRIPLET:.*="+$Triplet+"$") -Quiet)) {
    throw 'The existing Snapcast build uses a different target architecture.'
}
& cmake -S $source -B $intermediate -A $generatorArchitecture "-DCMAKE_TOOLCHAIN_FILE=$toolchain" "-DVCPKG_TARGET_TRIPLET=$Triplet" '-DVCPKG_MANIFEST_MODE=OFF' '-DVCPKG_APPLOCAL_DEPS=OFF'
if ($LASTEXITCODE -ne 0) { throw 'Snapcast configuration failed.' }
& cmake --build $intermediate --config Release --target MultiTunnelDL.SnapcastCodec
if ($LASTEXITCODE -ne 0) { throw 'Snapcast codec could not be built.' }
$binary = Join-Path $intermediate 'Release/MultiTunnelDL.SnapcastCodec.dll'
if (!(Test-Path -LiteralPath $binary -PathType Leaf)) { throw 'Snapcast codec is missing.' }
New-Item -ItemType Directory -Force -Path $Destination | Out-Null
Copy-Item -LiteralPath $binary -Destination $Destination -Force
foreach ($package in @('opus','libogg','libvorbis')) {
    Copy-Item -LiteralPath (Join-Path $installed "share/$package/copyright") -Destination (Join-Path $Destination "$package-LICENSE.txt") -Force
}
@{
    schema = 1
    architecture = $architecture
    sha256 = (Get-FileHash -LiteralPath $binary -Algorithm SHA256).Hash.ToLowerInvariant()
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $Destination 'snapcast-codec.runtime.json') -Encoding utf8
