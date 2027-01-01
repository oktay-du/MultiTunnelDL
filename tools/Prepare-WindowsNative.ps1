# Recreate native inputs in a fresh Windows x64 runner before publishing.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or !$IsWindows) { throw 'Use a clean Windows CI runner.' }
$root = Split-Path -Parent $PSScriptRoot
$core = Join-Path $root 'src/Core'
$work = Join-Path $env:RUNNER_TEMP ([Guid]::NewGuid().ToString('N'))
New-Item -Type Directory -Path $work | Out-Null
$package = Join-Path $work 'libsodium.1.0.22.nupkg'
Invoke-WebRequest 'https://api.nuget.org/v3-flatcontainer/libsodium/1.0.22/libsodium.1.0.22.nupkg' -OutFile $package
dotnet nuget verify $package --all
if ($LASTEXITCODE) { throw 'NuGet verification failed.' }
$archive = [IO.Compression.ZipFile]::OpenRead($package)
$binary = Join-Path $work 'libsodium.dll'
try {
    $item = $archive.GetEntry('runtimes/win-x64/native/libsodium.dll')
    [IO.Compression.ZipFileExtensions]::ExtractToFile($item, $binary)
} finally { $archive.Dispose() }
if ((Get-FileHash $binary).Hash -ne '64a1f143868309069f0a0a3c8141c0853c4f17243ddf734e92b11c5411739771') {
    throw 'Unexpected libsodium binary.'
}
Copy-Item $binary -Destination $core
# The target needs the Microsoft x64 C++ Redistributable. Do not copy it from the host.
dotnet build $core -c Release --nologo
if ($LASTEXITCODE) { throw 'Core build failed.' }
& (Join-Path $root 'Build-WindowsVision.ps1')
