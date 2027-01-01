# Build the local Windows AI bridge using the existing Windows SDK and MSVC.
param([Parameter(Mandatory)][string]$Package)
$ErrorActionPreference='Stop'
if((Get-PSDrive C).Free -lt 2GB){throw 'Not enough storage space'}
if((Get-FileHash -LiteralPath $Package).Hash -ne '84EBDFFF8BC32873FD0227BC2B50B6E8D869B0CF96773D5027FD67FAF0952ACC'){throw 'Microsoft.WindowsAppSDK.AI 2.7.2 is required.'}
$base=Join-Path $PSScriptRoot 'src\Core'
$obj=Join-Path $base 'obj\Release\net10.0-windows'
if(!(Test-Path -LiteralPath $obj)){throw 'Building Core First'}
$kit='C:\Program Files (x86)\Windows Kits\10'
$version='10.0.26100.0'
$bin="$kit\bin\$version\x64"
$headers="$kit\Include\$version"
$libs="$kit\Lib\$version"
$vc=(Get-ChildItem -Path 'C:\Program Files (x86)\Microsoft Visual Studio\*\*\VC\Tools\MSVC\*','C:\Program Files\Microsoft Visual Studio\*\*\VC\Tools\MSVC\*' -Directory -ErrorAction SilentlyContinue|Where-Object {Test-Path "$($_.FullName)\bin\Hostx64\x64\cl.exe"}|Sort-Object {[version]$_.Name} -Descending|Select-Object -First 1).FullName
if(!$vc){throw 'MSVC x64 is missing.'}
$z=[IO.Compression.ZipFile]::OpenRead($Package)
try{
$inputFiles=@(foreach($f in $z.Entries){
 if($f.FullName -notmatch '^metadata/[\w.]+\.winmd$'){continue}
 $path=Join-Path $obj $f.Name
 [IO.Compression.ZipFileExtensions]::ExtractToFile($f,$path,$true)
 $path
})
}finally{$z.Dispose()}
& "$bin\cppwinrt.exe" -input @inputFiles -reference "$kit\UnionMetadata\$version\Windows.winmd" -output $obj -include Microsoft.Windows.AI
if($LASTEXITCODE){throw "Projection failed"}

$argsCl=@('/nologo','/std:c++20','/utf-8','/EHsc','/MT','/O2','/GL','/guard:cf','/bigobj','/permissive-',
 "/I$obj","/I$vc\include","/I$headers\ucrt","/I$headers\um","/I$headers\shared","/I$headers\winrt","/I$headers\cppwinrt",
 "/Fo$obj\WindowsSilica.obj","$base\WindowsSilica.cpp",'/link','/LTCG','/Brepro','/NXCOMPAT','/DYNAMICBASE','/guard:cf','/INCREMENTAL:NO',
 '/MANIFEST:EMBED',"/MANIFESTINPUT:$base\WindowsSilica.manifest",
 "/out:$obj\MultiTunnelDL.Silica.exe","/libpath:$vc\lib\x64","/libpath:$libs\um\x64","/libpath:$libs\ucrt\x64",'windowsapp.lib','runtimeobject.lib','kernel32.lib','user32.lib')
$previous=$env:PATH
try{$env:PATH="$bin;$previous"; & "$vc\bin\Hostx64\x64\cl.exe" @argsCl}finally{$env:PATH=$previous}
if($LASTEXITCODE){throw 'Windows AI bridge build failed.'}
(Get-FileHash "$obj\MultiTunnelDL.Silica.exe").Hash

if((Get-FileHash "$obj\MultiTunnelDL.Silica.exe").Hash -ne '0C3EC9EDDA7B0F910938AB287F82060CFEF1986E796532F07BBB527FFFF325F4'){throw 'The new build deviates from the shared helper. Check separately before an update.'}
Copy-Item -LiteralPath "$base\Silica.AppxManifest.xml" -Destination "$obj\AppxManifest.xml" -Force
Copy-Item -LiteralPath "$base\Silica.png" -Destination "$obj\Silica.png" -Force
if((Get-FileHash "$obj\AppxManifest.xml").Hash -ne '4311D51374F1E7AFDC2B7F578713261984F0E990FAB5AE8D37A6D33487EA2BE1'){throw 'Manifest does not match the desktop.'}
# An XML lookup alone missed a dropped systemAIModels declaration on Windows 11.
# Check what the native Windows package reader actually reports before packaging.
if ([Environment]::OSVersion.Version.Build -ge 26226) {
    & (Join-Path $PSScriptRoot 'Test-SilicaManifest.ps1') -Manifest "$obj\AppxManifest.xml"
} else {
    Write-Warning 'The native control of the AI authorization is still pending on this build.'
}
$parts=@('AppxManifest.xml','MultiTunnelDL.Silica.exe','Silica.png')
$mapping=@('[Files]')+@($parts|ForEach-Object {'"{0}\{1}" "{1}"' -f $obj,$_})
$mapping|Set-Content "$obj\silica-files.txt" -Encoding utf8
& "$bin\makeappx.exe" pack /f "$obj\silica-files.txt" /p "$obj\MultiTunnelDL.Silica.msix" /o
if($LASTEXITCODE){throw 'MSIX test failed'}
