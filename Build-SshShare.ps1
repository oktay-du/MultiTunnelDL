param(
    [Parameter(Mandatory)][string]$VcpkgRoot,
    [ValidateSet('x64-windows','x86-windows','arm64-windows')][string]$Triplet='x64-windows'
)
$ErrorActionPreference = 'Stop'
$vcpkg = (Resolve-Path -LiteralPath $VcpkgRoot).ProviderPath
$installed = Join-Path $vcpkg "installed/$Triplet"
$header = Join-Path $installed 'include/libssh/libssh_version.h'
$toolchain = Join-Path $vcpkg 'scripts/buildsystems/vcpkg.cmake'
if (!(Test-Path -LiteralPath $header -PathType Leaf) -or !(Test-Path -LiteralPath $toolchain -PathType Leaf)) {
    throw "Select the existing libssh development library for $Triplet."
}
$versionText = Get-Content -LiteralPath $header -Raw
$versionParts = foreach ($component in @('MAJOR','MINOR','MICRO')) {
    if ($versionText -notmatch "(?m)^\s*#\s*define\s+LIBSSH_VERSION_$component\s+(\d+)") {
        throw 'The version of the libssh development library could not be determined.'
    }
    $Matches[1]
}
$version = [version]($versionParts -join '.')
if ($version -lt [version]'0.12.2') { throw 'libssh at least 0.12.2 is required.' }
$source = Join-Path $PSScriptRoot 'src/SshShareBridge'
$intermediate = Join-Path $source 'obj'
$destination = Join-Path $PSScriptRoot 'dist/Windows/Protocols/SshShare'
foreach ($path in @($intermediate,$destination)) {
    if ([IO.DriveInfo]::new([IO.Path]::GetPathRoot($path)).AvailableFreeSpace -lt 300MB) {
        throw 'Too little free memory for the private SSH runtime.'
    }
}
$architecture = switch ($Triplet) { 'x86-windows' {'x86'} 'arm64-windows' {'arm64'} default {'x64'} }
$generatorArchitecture = switch ($architecture) { 'x86' {'Win32'} 'arm64' {'ARM64'} default {'x64'} }
$cache = Join-Path $intermediate 'CMakeCache.txt'
if ((Test-Path -LiteralPath $cache) -and !(Select-String -LiteralPath $cache -Pattern ("VCPKG_TARGET_TRIPLET:.*="+$Triplet+"$") -Quiet)) {
    throw 'The existing SSH build folder uses a different architecture, and retains the target type of the existing build.'
}
& cmake -S $source -B $intermediate -A $generatorArchitecture "-DCMAKE_TOOLCHAIN_FILE=$toolchain" "-DVCPKG_TARGET_TRIPLET=$Triplet" '-DVCPKG_MANIFEST_MODE=OFF' '-DVCPKG_APPLOCAL_DEPS=ON'
if ($LASTEXITCODE -ne 0) { throw 'SSH bridge configuration failed.' }
& cmake --build $intermediate --config Release --target MultiTunnelDL.SshShare
if ($LASTEXITCODE -ne 0) { throw 'SSH bridge could not be built.' }
$release = Join-Path $intermediate 'Release'
$binary = Join-Path $release 'MultiTunnelDL.SshShare.dll'
if (!(Test-Path -LiteralPath $binary -PathType Leaf)) { throw 'SSH bridge is missing.' }
$files = @(Get-ChildItem -LiteralPath $release -File -Filter '*.dll')
if ($files.Count -lt 2 -or $files.Count -gt 32) { throw 'The libssh runtime dependencies are missing or incomplete.' }
New-Item -ItemType Directory -Force -Path $destination | Out-Null
$manifestFiles = foreach ($file in $files) {
    Copy-Item -LiteralPath $file.FullName -Destination $destination -Force
    @{
        name = $file.Name
        sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    }
}
@{
    version = $version.ToString()
    architecture = $architecture
    files = @($manifestFiles)
} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $destination 'sshshare.runtime.json') -Encoding utf8
foreach ($package in @('libssh','openssl','zlib')) {
    $license = Join-Path $installed "share/$package/copyright"
    if (Test-Path -LiteralPath $license -PathType Leaf) {
        Copy-Item -LiteralPath $license -Destination (Join-Path $destination "$package-LICENSE.txt") -Force
    }
}
