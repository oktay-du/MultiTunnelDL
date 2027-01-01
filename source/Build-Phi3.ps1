# Offline build. Use only the pinned Microsoft NuGet packages, never run any installer.
param([Parameter(Mandatory)][string]$Source)
$ErrorActionPreference='Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='1'
$env:NUGET_CERT_REVOCATION_MODE='offline'
$env:DOTNET_NOLOGO='1'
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

$publisher='9A1B131BEE0605433056A4EA3815478A8E177961A968C6C0027C1093D1FEB630'
function Read-VerifiedPackage([string]$Name,[hashtable]$Parts){
    $pkg=Join-Path $Source $Name
    $check=& dotnet nuget verify $pkg --all --certificate-fingerprint $publisher --verbosity detailed
    if($LASTEXITCODE -or ($check -join ' ') -notmatch 'CN=Microsoft Corporation' -or ($check -join ' ') -notmatch $publisher){throw "Publisher verification failed $Name"}
    "$Name Microsoft SHA256 $((Get-FileHash $pkg).Hash)"
    $z=[IO.Compression.ZipFile]::OpenRead($pkg)
    try{
        foreach($key in $Parts.Keys){
            $entry=$z.GetEntry($key)
            if(!$entry -or $entry.Length -gt 32MB){throw $key}
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,(Join-Path $obj $Parts[$key]),$true)
        }
    }finally{$z.Dispose()}
}
Read-VerifiedPackage 'microsoft.ml.onnxruntimegenai.0.20.0.nupkg' @{
    'build/native/include/ort_genai_c.h'='ort_genai_c.h'
    'runtimes/win-x64/native/onnxruntime-genai.lib'='onnxruntime-genai.lib'
    'runtimes/win-x64/native/onnxruntime-genai.dll'='onnxruntime-genai.dll'
    'LICENSE'='LICENSE.GenAI.txt'
    'ThirdPartyNotices.txt'='NOTICES.GenAI.txt'
}
Read-VerifiedPackage 'microsoft.ml.onnxruntime.1.32.0.nupkg' @{
    'runtimes/win-x64/native/onnxruntime.dll'='onnxruntime.dll'
    'runtimes/win-x64/native/onnxruntime_providers_shared.dll'='onnxruntime_providers_shared.dll'
    'LICENSE'='LICENSE.Runtime.txt'
    'ThirdPartyNotices.txt'='NOTICES.Runtime.txt'
}
$argsCl=@('/nologo','/std:c++20','/utf-8','/EHsc','/MT','/O2','/GL','/guard:cf','/permissive-',
 "/I$vc\include","/I$headers\ucrt","/I$headers\um","/I$headers\shared","/I$obj","/Fo$obj\Phi3Worker.obj","$base\Phi3Worker.cpp",'/link','/LTCG','/Brepro','/NXCOMPAT','/DYNAMICBASE','/guard:cf','/INCREMENTAL:NO',
 "/out:$obj\MultiTunnelDL.Phi3.exe","/libpath:$vc\lib\x64","/libpath:$libs\um\x64","/libpath:$libs\ucrt\x64","$obj\onnxruntime-genai.lib",'kernel32.lib')
& "$vc\bin\Hostx64\x64\cl.exe" @argsCl
if($LASTEXITCODE){throw 'Error in the native build.'}
(Get-FileHash "$obj\MultiTunnelDL.Phi3.exe").Hash
