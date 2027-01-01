param(
    [Parameter(Mandatory)][string]$WdkContent,
    [string]$Destination = (Join-Path $PSScriptRoot 'dist/WindowsSplitDriver'),
    [string]$KitVersion = '10.0.26100.0'
)
$ErrorActionPreference = 'Stop'
$wdk = (Resolve-Path -LiteralPath $WdkContent).ProviderPath
$sdk = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10'
$km = Join-Path $wdk "Include/$KitVersion/km"
$lib = Join-Path $wdk "Lib/$KitVersion/km/x64"
$shared = Join-Path $sdk "Include/$KitVersion/shared"
$kitUm = Join-Path $sdk "Include/$KitVersion/um"
$kitUcrt = Join-Path $sdk "Include/$KitVersion/ucrt"
$sdkLibraries = Join-Path $sdk "Lib/$KitVersion/um/x64"
$ucrtLibraries = Join-Path $sdk "Lib/$KitVersion/ucrt/x64"
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$visualStudio = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$visualStudio) { throw 'MSVC for Windows x64 is missing.' }
$msvc = Get-ChildItem (Join-Path $visualStudio 'VC/Tools/MSVC') -Directory | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
$tools = Join-Path $msvc.FullName 'Bin/Hostx64/x64'
$compilerHeaders = Join-Path $msvc.FullName 'include'
$source = Join-Path $PSScriptRoot 'src/WindowsSplitDriver'
$destinationPath = [IO.Path]::GetFullPath($Destination)
foreach ($required in @((Join-Path $km 'ntddk.h'), (Join-Path $lib 'fwpkclnt.lib'), (Join-Path $shared 'fwpstypes.h'))) {
    if (!(Test-Path -LiteralPath $required -PathType Leaf)) { throw "Windows driver package incomplete. file missing $required" }
}
New-Item -ItemType Directory -Force -Path $destinationPath | Out-Null
$object = Join-Path $destinationPath 'Driver.obj'
$driver = Join-Path $destinationPath 'MultiTunnelDL-Split.sys'
& (Join-Path $tools 'cl.exe') /nologo /c /O2 /W4 /WX /wd4324 /kernel /GS /Zl /std:c17 /D_AMD64_ /DAMD64 /D_WIN64 /DNTDDI_VERSION=0x0A000008 /D_WIN32_WINNT=0x0A00 "/I$km" "/I$km/crt" "/I$shared" "/I$compilerHeaders" "/Fo$object" (Join-Path $source 'Driver.c')
if ($LASTEXITCODE -ne 0) { throw 'Drivers could not be compiled.' }
& (Join-Path $tools 'link.exe') /nologo /driver /subsystem:native /machine:x64 /entry:GsDriverEntry /nodefaultlib /dynamicbase /nxcompat "/out:$driver" $object (Join-Path $lib 'ntoskrnl.lib') (Join-Path $lib 'fwpkclnt.lib') (Join-Path $lib 'bufferoverflowfastfailk.lib')
if ($LASTEXITCODE -ne 0) { throw 'Drivers could not be linked.' }
$scope = Join-Path $destinationPath 'MultiTunnelDL-SplitScope.exe'
& (Join-Path $tools 'cl.exe') /nologo /O2 /W4 /WX /MT /std:c17 /D_WIN32_WINNT=0x0A00 "/I$shared" "/I$kitUm" "/I$kitUcrt" "/I$compilerHeaders" "/Fo$destinationPath/" "/Fe$scope" (Join-Path $source 'Scope.c') (Join-Path $source 'Guard.c') /link "/LIBPATH:$sdkLibraries" "/LIBPATH:$ucrtLibraries" "/LIBPATH:$($msvc.FullName)/lib/x64" fwpuclnt.lib bcrypt.lib iphlpapi.lib ws2_32.lib
if ($LASTEXITCODE -ne 0) { throw 'WFP test tool could not be built.' }
$probe = Join-Path $destinationPath 'MultiTunnelDL-GuardProbe.exe'
& (Join-Path $tools 'cl.exe') /nologo /O2 /W4 /WX /MT /std:c17 /D_WIN32_WINNT=0x0A00 "/I$shared" "/I$kitUm" "/I$kitUcrt" "/I$compilerHeaders" "/Fo$destinationPath/" "/Fe$probe" (Join-Path $source 'GuardProbe.c') /link "/LIBPATH:$sdkLibraries" "/LIBPATH:$ucrtLibraries" "/LIBPATH:$($msvc.FullName)/lib/x64" ws2_32.lib
if ($LASTEXITCODE -ne 0) { throw 'WFP test client could not be built.' }
Get-FileHash -LiteralPath $driver -Algorithm SHA256
