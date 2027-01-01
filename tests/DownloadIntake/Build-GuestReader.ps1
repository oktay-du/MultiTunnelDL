# Compile only. This program runs exclusively in the disconnected guest, never as a desktop feature.
$ErrorActionPreference='Stop'
if((Get-PSDrive -Name C).Free -lt 2GB){throw "Not enough free space for the compiler."}
$kit=Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10'
$include=(Get-ChildItem -LiteralPath "$kit\Include" -Directory|Where-Object {Test-Path "$($_.FullName)\cppwinrt\winrt\Windows.AI.MachineLearning.h"}|Sort-Object {[version]$_.Name} -Descending|Select-Object -First 1)
$vc=(Get-ChildItem -Path "${env:ProgramFiles(x86)}\Microsoft Visual Studio\*\*\VC\Tools\MSVC\*","$env:ProgramFiles\Microsoft Visual Studio\*\*\VC\Tools\MSVC\*" -Directory -ErrorAction SilentlyContinue|Where-Object {Test-Path "$($_.FullName)\bin\Hostx64\x64\cl.exe"}|Sort-Object {[version]$_.Name} -Descending|Select-Object -First 1).FullName
if(!$vc -or !$include){throw "MSVC x64 and Windows SDK with C++/WinRT required."}
$headers=$include.FullName
$libs="$kit\Lib\$($include.Name)"
$obj=Join-Path $PSScriptRoot 'obj\Release\net10.0-windows'
$target=Join-Path $PSScriptRoot 'bin\Release\net10.0-windows'
if(!(Test-Path $obj) -or !(Test-Path $target)){throw 'Build the test project first.'}
$argsCl=@('/nologo','/std:c++20','/utf-8','/EHsc','/MT','/O2','/guard:cf','/permissive-','/DUNICODE','/D_UNICODE',
 "/I$vc\include","/I$headers\ucrt","/I$headers\um","/I$headers\shared","/I$headers\winrt",
 "/Fo$obj\GuestReader.obj","$PSScriptRoot\GuestReader.fixture.cpp",'/link','/Brepro','/NXCOMPAT','/DYNAMICBASE','/guard:cf','/INCREMENTAL:NO',
 "/out:$target\GuestReader.fixture.exe","/libpath:$vc\lib\x64","/libpath:$libs\um\x64","/libpath:$libs\ucrt\x64",
 'ole32.lib','oleaut32.lib','sapi.lib','user32.lib','uuid.lib','uiautomationcore.lib')
& "$vc\bin\Hostx64\x64\cl.exe" @argsCl
if($LASTEXITCODE){throw 'Offline screen reader build failed.'}
