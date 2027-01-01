param(
    [Parameter(Mandatory)][string]$UpstreamSource,
    [Parameter(Mandatory)][string]$MingwBin
)
$ErrorActionPreference = 'Stop'
$upstream = (Resolve-Path -LiteralPath $UpstreamSource).ProviderPath
$toolchain = (Resolve-Path -LiteralPath $MingwBin).ProviderPath
$source = Join-Path $PSScriptRoot 'src/AirPlayBridge'
$intermediate = Join-Path $source 'obj'
$destination = Join-Path $PSScriptRoot 'dist/Windows/Protocols/AirPlayBridge'
$expectedCommit = '026f9ba0a59d41002958e32f594c50d4be12c687'
$actualCommit = (& git -C $upstream rev-parse HEAD)
if ($LASTEXITCODE -ne 0 -or $actualCommit -ne $expectedCommit) {
    throw "The existing UxPlay source level must correspond to $expectedCommit."
}
& git -C $upstream diff --quiet HEAD
if ($LASTEXITCODE -ne 0) { throw 'The UxPlay source level used contains local changes.' }
foreach ($path in @($intermediate,$destination)) {
    if ([IO.DriveInfo]::new([IO.Path]::GetPathRoot($path)).AvailableFreeSpace -lt 512MB) {
        throw 'Too little free memory for the AirPlay help process.'
    }
}
$cmake = Join-Path $toolchain 'cmake.exe'
$ninja = Join-Path $toolchain 'ninja.exe'
$gcc = Join-Path $toolchain 'gcc.exe'
$gxx = Join-Path $toolchain 'g++.exe'
$objdump = Join-Path $toolchain 'objdump.exe'
foreach ($tool in @($cmake,$ninja,$gcc,$gxx,$objdump)) {
    if (!(Test-Path -LiteralPath $tool -PathType Leaf)) { throw "Build tool missing: $tool" }
}
$previousPath = $env:Path
try {
    $env:Path = "$toolchain;$previousPath"
    $configure = @('-S',$source,'-B',$intermediate,'-G','Ninja',"-DCMAKE_MAKE_PROGRAM=$ninja",
        "-DCMAKE_C_COMPILER=$gcc","-DCMAKE_CXX_COMPILER=$gxx","-DUXPLAY_SOURCE=$upstream",'-DCMAKE_BUILD_TYPE=Release')
    & $cmake @configure
    if ($LASTEXITCODE -ne 0) { throw 'AirPlay configuration failed.' }
    & $cmake --build $intermediate --target MultiTunnelDL.AirPlayBridge
    if ($LASTEXITCODE -ne 0) { throw 'AirPlay assistance process could not be built.' }
    $binary = Join-Path $intermediate 'MultiTunnelDL.AirPlayBridge.exe'
    if (!(Test-Path -LiteralPath $binary -PathType Leaf)) { throw 'AirPlay help process is missing after build.' }
    # Reuse the single production location. Copy only imported toolchain
    # libraries and their dependencies, never the entire MinGW installation.
    $pending = [Collections.Generic.Queue[string]]::new()
    $visited = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $files = [Collections.Generic.List[string]]::new()
    $pending.Enqueue($binary)
    while ($pending.Count -gt 0) {
        $file = $pending.Dequeue()
        if (!$visited.Add($file)) { continue }
        $files.Add($file)
        $imports = & $objdump -p $file
        if ($LASTEXITCODE -ne 0) { throw "DLL dependencies could not be read: $file" }
        foreach ($line in $imports) {
            if ($line -match '^\s*DLL Name:\s*([A-Za-z0-9_.-]+\.dll)\s*$') {
                $dependency = Join-Path $toolchain $Matches[1]
                if (Test-Path -LiteralPath $dependency -PathType Leaf) { $pending.Enqueue($dependency) }
                elseif (!(Test-Path -LiteralPath (Join-Path ([Environment]::SystemDirectory) $Matches[1]) -PathType Leaf) -and
                    $Matches[1] -notmatch '^(api-ms-win-|ext-ms-win-)') {
                    throw "Required runtime file missing: $($Matches[1])"
                }
            }
        }
    }
    New-Item -ItemType Directory -Force -Path $destination | Out-Null
    foreach ($file in $files) { Copy-Item -LiteralPath $file -Destination $destination -Force }
    Copy-Item -LiteralPath (Join-Path $upstream 'LICENSE') -Destination (Join-Path $destination 'UxPlay-LICENSE.txt') -Force
} finally {
    $env:Path = $previousPath
}

