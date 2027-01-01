# Native, offline x64 build using existing MSVC and Windows SDK. Run before Build.ps1.
$ErrorActionPreference='Stop'
if((Get-PSDrive -Name C).Free -lt 2GB){throw "Not enough free space for the compiler."}
$kit=Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10'
$include=(Get-ChildItem -LiteralPath "$kit\Include" -Directory|Where-Object {Test-Path "$($_.FullName)\cppwinrt\winrt\Windows.AI.MachineLearning.h"}|Sort-Object {[version]$_.Name} -Descending|Select-Object -First 1)
$vc=(Get-ChildItem -Path "${env:ProgramFiles(x86)}\Microsoft Visual Studio\*\*\VC\Tools\MSVC\*","$env:ProgramFiles\Microsoft Visual Studio\*\*\VC\Tools\MSVC\*" -Directory -ErrorAction SilentlyContinue|Where-Object {Test-Path "$($_.FullName)\bin\Hostx64\x64\cl.exe"}|Sort-Object {[version]$_.Name} -Descending|Select-Object -First 1).FullName
if(!$vc -or !$include){throw "MSVC x64 and Windows SDK with C++/WinRT required."}
$headers=$include.FullName
$libs="$kit\Lib\$($include.Name)"
$base=Join-Path $PSScriptRoot 'src\Core'
$obj=Join-Path $base 'obj\Release\net10.0-windows'
if(!(Test-Path $obj)){throw 'First compile Core for release.'}
$argsCl=@('/nologo','/std:c++20','/utf-8','/EHsc','/LD','/MT','/O2','/GL','/guard:cf','/bigobj','/permissive-',
 "/I$vc\include","/I$headers\ucrt","/I$headers\um","/I$headers\shared","/I$headers\winrt","/I$headers\cppwinrt",
 "/Fo$obj\WindowsVision.obj","WindowsVision.cpp",'/link','/LTCG','/Brepro','/NXCOMPAT','/DYNAMICBASE','/guard:cf','/INCREMENTAL:NO',
 "/out:$obj\MultiTunnelDL.Vision.dll","/IMPLIB:$obj\WindowsVision.lib","/libpath:$vc\lib\x64","/libpath:$libs\um\x64","/libpath:$libs\ucrt\x64",'mfuuid.lib','uuid.lib','windowsapp.lib','runtimeobject.lib','kernel32.lib','user32.lib')
Push-Location -LiteralPath $base
try { & "$vc\bin\Hostx64\x64\cl.exe" @argsCl } finally { Pop-Location }
if($LASTEXITCODE){throw 'Error in the native build.'}
$binary = Join-Path $obj 'MultiTunnelDL.Vision.dll'
$bytes = [IO.File]::ReadAllBytes($binary)
# UTF-16 strings can start at odd byte offsets in a PE section.
$absolute = '(?i)(?:[a-z]:[\\/]|/(?:home|users|workspace)/)'
$ascii = [Text.Encoding]::ASCII.GetString($bytes)
if ($ascii -match $absolute -or [Text.Encoding]::Unicode.GetString($bytes) -match $absolute -or
    [Text.Encoding]::Unicode.GetString($bytes,1,$bytes.Length-1) -match $absolute) {
    throw 'Absolute path in build. No takeover.'
}
$expected = foreach ($file in @('WindowsVision.cpp','WindowsDevices.inc','WindowsBluetooth.inc',
        'WindowsRfcomm.inc','NativeAwdlTun.inc','WindowsMiracastDiagnostics.inc')) {
    $text = [IO.File]::ReadAllText((Join-Path $base $file))
    foreach ($entry in [regex]::Matches($text,'dllexport\)[^\r\n]+?\b__stdcall\s+(\w+)\s*\(')) {
        $entry.Groups[1].Value
    }
}
$exports = & "$vc\bin\Hostx64\x64\dumpbin.exe" /nologo /exports $binary
if ($LASTEXITCODE) { throw 'Export verification failed.' }
$actual = foreach ($line in $exports) {
    if ($line -match '^\s*\d+\s+[\da-f]+\s+[\da-f]+\s+(\w+)') { $Matches[1] }
}
if ($expected.Count -lt 65 -or !$actual -or (Compare-Object $expected $actual -CaseSensitive)) {
    throw 'Export list differs from the source code.'
}
$hash=(Get-FileHash -LiteralPath $binary -Algorithm SHA256).Hash
$source=Join-Path $base 'LocalVision.cs'
$cs=[IO.File]::ReadAllText($source)
if ([regex]::Matches($cs,'NativeHash="[A-F0-9]{64}"').Count -ne 1) { throw 'No unique hash in LocalVision.cs.' }
$pin=$cs -replace 'NativeHash="[A-F0-9]{64}"',('NativeHash="'+$hash+'"')
Copy-Item -LiteralPath $binary -Destination "$base\MultiTunnelDL.Vision.dll" -Force
if($pin -ne $cs){ [IO.File]::WriteAllText($source,$pin) }
$hash
