# Optional native player worker. Set -Sdk to an NVIDIA/DLSS SDK checkout or
# use the SDK headers and x64 release import library in the existing obj folder.
param([string]$Sdk,[string]$RuntimeSource,[string]$PresentationSdk,[string]$StreamlineSdk,[string]$FfmpegSdk)
$ErrorActionPreference='Stop'
if((Get-PSDrive -Name C).Free -lt 2GB){throw 'Not enough free space for the compiler.'}
$base=Join-Path $PSScriptRoot 'src\Desktop'
$obj=Join-Path $base 'obj\Release\net10.0-windows'
$destination=Join-Path $PSScriptRoot 'dist\Windows'
$inc=if($Sdk){Join-Path $Sdk 'include'}else{$obj}
$lib=if($Sdk){Join-Path $Sdk 'lib\Windows_x86_64\x64\nvsdk_ngx_s.lib'}else{Join-Path $obj 'nvsdk_ngx_s.lib'}
if(!(Test-Path $lib) -or !(Test-Path $destination)){throw 'NVIDIA DLSS SDK or production folder is missing.'}
$kit=Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10'
$include=Get-ChildItem -LiteralPath "$kit\Include" -Directory|Where-Object {Test-Path "$($_.FullName)\um\d3d12.h"}|Sort-Object {[version]$_.Name} -Descending|Select-Object -First 1
$vc=(Get-ChildItem -Path "$env:ProgramFiles\Microsoft Visual Studio\*\*\VC\Tools\MSVC\*" -Directory -ErrorAction SilentlyContinue|Where-Object {Test-Path "$($_.FullName)\bin\Hostx64\x64\cl.exe"}|Sort-Object {[version]$_.Name} -Descending|Select-Object -First 1).FullName
if(!$vc -or !$include){throw 'MSVC x64 and Windows SDK are required.'}
$h=$include.FullName
$l="$kit\Lib\$($include.Name)"
# Compile in obj and only update the local player once the matching pins
# in VideoRtx.cs have been reviewed. Never stage a mod collection wholesale.
$exe=Join-Path $obj 'MultiTunnelDL.VideoRTX.exe'
$pins=@{}
$managed=Get-Content -LiteralPath (Join-Path $base 'VideoRtx.cs') -Raw
foreach($match in [regex]::Matches($managed,'\("([a-zA-Z0-9._]+)","([A-F0-9]{64})"\)')){
    $pins[$match.Groups[1].Value]=$match.Groups[2].Value
}
# Optional local presentation_helper SDK tree. Keep the modern FG headers
# separate from the FidelityFX 3.1 upscaler ABI in the same build folder.
if($PresentationSdk){
    foreach($relative in 'amd\ffx_api.h','amd\ffx_api_types.h','amd\dx12\ffx_api_dx12.h',
            'amd\fg\ffx_framegeneration.h','amd\fg\ffx_api_framegeneration_dx12.h','amd\fg\ffx_framegeneration_api_types.h',
            'intel\xefg_swapchain.h','intel\xefg_swapchain_d3d12.h','intel\xell.h','intel\xell_d3d12.h'){
        $header=Join-Path $PresentationSdk $relative
        $name=Split-Path -Leaf $header
        $text=[IO.File]::ReadAllText($header).Replace("`r`n","`n")
        if($name.StartsWith('ffx_')){
            $text=$text -replace '#include ".*?(ffx_[^/"]+\.h)"','#include "present_$1"'
            $name="present_$name"
        }
        [IO.File]::WriteAllText((Join-Path $obj $name),$text,[Text.UTF8Encoding]::new($false))
    }
}
# Optional developer validation only. Runtime DLLs are never copied into build outputs.
if($RuntimeSource){
function Resolve-PlayerAsset([string]$Name){
    $source=Join-Path $RuntimeSource $Name
    if(Test-Path -LiteralPath $source -PathType Leaf){return $source}
    $sub=switch -Wildcard ($Name){
        'amd_fidelityfx_dx12.dll' {'upscaler-versions\fsr-3.1.4'}
        'amd_fidelityfx_framegeneration*' {'fg-amd'}
        'amd_fidelityfx_loader*' {'fg-amd'}
        'libxell.dll' {'fg-intel'}
        'libxess_fg.dll' {'fg-intel'}
        'nvngx*' {'streamline'}
        default {throw "Missing graphics file $Name"}
    }
    return Join-Path (Join-Path $RuntimeSource $sub) $Name
}
$assets=@('nvngx_dlss.dll','nvngx_dlssg.dll','amd_fidelityfx_dx12.dll','amd_fidelityfx_upscaler_dx12.dll','libxess.dll','amd_fidelityfx_framegeneration_dx12.dll','amd_fidelityfx_loader_dx12.dll','libxell.dll','libxess_fg.dll')
foreach($leaf in $assets){
    $path=Resolve-PlayerAsset $leaf
    if(!(Test-Path -LiteralPath $path -PathType Leaf) -or
       ((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
       (Get-FileHash -LiteralPath $path).Hash -ne $pins[$leaf]){throw "The $leaf graphics file is missing or has another checksum."}
}
}
if($StreamlineSdk){
    $slPath=Join-Path $StreamlineSdk 'include'
    foreach($header in (Get-ChildItem -LiteralPath $slPath -Filter 'sl*.h' -File)){
        $copy=Join-Path $obj $header.Name
        if(!(Test-Path -LiteralPath $copy)){Copy-Item -LiteralPath $header.FullName -Destination $copy}
        elseif((Get-FileHash $copy).Hash -ne (Get-FileHash $header.FullName).Hash){throw "Incompatible $copy"}
    }
}
# Keep mpv and D3D12 on the same local detail network.
$shader=Get-Content -LiteralPath "$base\PlaybackShader.Motion.cs" -Raw
$weights=[regex]::Match($shader,'(?s)double\[,\]\s+weights\s*=\s*(\{[^;]+\});').Groups[1].Value
if(!$weights -or ([regex]::Matches($weights,'-?\d+\.\d+')).Count -ne 48){throw 'Detail filter has an unknown format.'}
[IO.File]::WriteAllText("$obj\VideoRTX.Weights.hlsli","static const float weights[8][6]=$weights;",[Text.Encoding]::ASCII)
& "$kit\bin\$($include.Name)\x64\fxc.exe" /nologo /O3 /T cs_5_0 /E main /Vn RTX_FILTER /I $obj /Fh "$obj\VideoRTX.Filter.h" "$base\VideoRTX.hlsl"
if($LASTEXITCODE){throw 'D3D12 filter could not be translated.'}
& "$kit\bin\$($include.Name)\x64\fxc.exe" /nologo /O3 /T cs_5_0 /E main /Vn RTX_NR_COLOR /Fh "$obj\VideoRTX.NrColor.h" "$base\VideoRTX.NrColor.hlsl"
if($LASTEXITCODE){throw 'D3D12-NR color filter could not be translated.'}
if(!$FfmpegSdk){
    $ffmpeg=Get-Command ffmpeg.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if($ffmpeg){$FfmpegSdk=Join-Path (Split-Path (Split-Path $ffmpeg.Source)) 'include'}
}
$decoderIncludes=@()
if($FfmpegSdk -and (Test-Path -LiteralPath (Join-Path $FfmpegSdk 'libavutil/hwcontext_d3d12va.h'))){
    $decoderIncludes=@("/I$FfmpegSdk")
    foreach($pass in @('convert','flow')){
        $id='RTX_DECODE_'+$pass.ToUpperInvariant()
        & "$kit\bin\$($include.Name)\x64\fxc.exe" /nologo /O3 /T cs_5_0 /E $pass /Vn $id /Fh "$obj\VideoRTX.Decode.$pass.h" "$base\VideoRTX.Decode.hlsl"
        if($LASTEXITCODE){throw "D3D12VA shader could not be translated ($pass)."}
    }
}
$argsCl=@('/nologo','/std:c++20','/utf-8','/EHsc','/MT','/O2','/GL','/guard:cf','/permissive-',"/I$vc\include","/I$h\ucrt","/I$h\um","/I$h\shared","/I$h\winrt","/I$inc","/I$obj",
 "/Fo$obj\")+$decoderIncludes+@("$base\VideoRTX.cpp","$base\VideoRTX.Present.cpp",'/link','/LTCG','/Brepro','/NXCOMPAT','/DYNAMICBASE','/guard:cf','/INCREMENTAL:NO',
 "/out:$exe","/libpath:$vc\lib\x64","/libpath:$l\um\x64","/libpath:$l\ucrt\x64",$lib,'dxgi.lib','d3d12.lib','uuid.lib','kernel32.lib','user32.lib','advapi32.lib','ole32.lib','shell32.lib','version.lib','shlwapi.lib','wintrust.lib','crypt32.lib','bcrypt.lib')
& "$vc\bin\Hostx64\x64\cl.exe" @argsCl
if($LASTEXITCODE){throw 'Build of the video component failed.'}
$digest=(Get-FileHash -LiteralPath $exe).Hash
if($digest -ne $pins['MultiTunnelDL.VideoRTX.exe']){
    throw "New build checksum $digest in obj. Check before deployment in VideoRtx.cs."
}
$target=Join-Path $destination 'MultiTunnelDL.VideoRTX.exe'
if((Test-Path -LiteralPath $target) -and ((Get-Item -LiteralPath $target).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Invalid objective.'}
if(!(Test-Path -LiteralPath $target) -or (Get-FileHash -LiteralPath $target).Hash -ne $digest){
    Copy-Item -LiteralPath $exe -Destination $target -Force
}
$digest
