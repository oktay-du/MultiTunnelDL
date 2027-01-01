# MultiTunnelDL optional RTX package. An explicit installer call only.
# -Source accepts the existing DLL or the pinned upstream ZIP, wholly offline.
param([string]$Source, [string]$Destination=$PSScriptRoot, [switch]$Veyra, [switch]$PrepareOnly)
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$homeDir=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'MultiTunnelDL'
$pointer=Join-Path $homeDir 'VideoRTX.nr.path'
$target=Join-Path $homeDir 'nvngx_dlssnr.dll'
$known='CDFA6C1EC784867182164C7836F324F087B5C9F374D0C9FE46F54999FEABF3ED'
$alternate='A8A237A967469C455A84654932B513AB656FBAA1E0C44504B1E1BF0890F902B8'
$helper=Join-Path $Destination 'gitc-uplift-helper64.exe'
function Test-NrFile([string]$Name,[switch]$FromPackage) {
    if(!$Name -or $Name -notmatch '^[a-zA-Z]:\\' -or $Name.Length -gt 1023 -or $Name.Substring(2).Contains(':') -or
       [IO.DriveInfo]::new($Name.Substring(0,3)).DriveType -ne 'Fixed' -or [IO.Path]::GetFileName($Name) -cne 'nvngx_dlssnr.dll'){return $false}
    if(!(Test-Path -LiteralPath $Name -PathType Leaf)){return $false}
    $item=Get-Item -LiteralPath $Name
    if($item.Length -ne 276162560 -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){return $false}
    $digest=(Get-FileHash -Algorithm SHA256 -LiteralPath $Name).Hash
    return ($digest -eq $known -or (!$FromPackage -and $digest -eq $alternate))
}
if((!$PrepareOnly -or (Test-Path -LiteralPath $helper)) -and (!(Test-Path -LiteralPath $helper -PathType Leaf) -or
   (Get-FileHash -LiteralPath $helper).Hash -ne '95709062C8D34477C66C54018117D79291E2629FFFDB6482A094A4BAF14F1847')){
    throw 'GITC helper 2.1.0 is missing or incompatible.'
}
if(!(Test-Path -LiteralPath $homeDir)){[void][IO.Directory]::CreateDirectory($homeDir)}
foreach($f in $homeDir,$pointer,$target){
    if((Test-Path -LiteralPath $f) -and ((Get-Item -LiteralPath $f).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Redirected installation target.'}
}
$local=$null
if($Source){
    $sourceFile=(Get-Item -LiteralPath $Source).FullName
    if($sourceFile -notlike '*.zip'){
        if(!(Test-NrFile $sourceFile)){throw 'Unknown NR file. The previous selection remains.'}
        $local=$sourceFile
    }
} elseif((Test-Path -LiteralPath $pointer -PathType Leaf) -and (Get-Item -LiteralPath $pointer).Length -lt 4096){
    $prior=[IO.File]::ReadAllText($pointer).Trim()
    if(Test-NrFile $prior){$local=$prior}
}
if(!$local -and (Test-NrFile $target)){$local=$target}
$id=[Guid]::NewGuid().ToString('N')
$zipPart=Join-Path $homeDir "nr-$id.zip.part"
$dllPart=Join-Path $homeDir "nr-$id.dll.part"
$old=Join-Path $homeDir "nr-$id.previous"
$refPart=Join-Path $homeDir "nr-$id.path.part"
try {
    if(!$local){
        if(Test-Path -LiteralPath $target){throw 'Existing other DLL will not be replaced.'}
        $archiveHash='DBEB1F2790B5C621887DB99B1A56AC8BD5CB35207E8C074CBB806710F7460CAB'
        $url='https://github.com/RankFTW/rhi-repo/releases/download/dlssnr-310.9.16/nvngx_dlssnr_310.9.16.zip'
        if($Veyra){
            $archiveHash='B3DEAF80BCD6CDD060ED99A9A2ACBB0B4CE1C0FAA3FE1D0D8FD46C403AFB9A6B'
            $url='https://github.com/Likely7/Veyra-NRVideo/releases/download/v2.2.4/Veyra-2.2.4-NVIDIA-win64-portable.zip'
        }
        $space=if($Source){400MB}elseif($Veyra){4GB}else{800MB}
        if([IO.DriveInfo]::new([IO.Path]::GetPathRoot($homeDir)).AvailableFreeSpace -lt $space){throw 'Not enough free space in the user profile.'}
        if(!$Source){
            Write-Host 'Downloading Neural Rendering 310.9.16 from GitHub ...'
            Invoke-WebRequest -Uri $url -UseBasicParsing -OutFile $zipPart -TimeoutSec 1200
            $sourceFile=$zipPart
        }
        if((Get-FileHash -LiteralPath $sourceFile).Hash -ne $archiveHash){throw 'Archive hash mismatch.'}
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $archive=[IO.Compression.ZipFile]::OpenRead($sourceFile)
        try {
            $entries=@($archive.Entries | Where-Object {$_.Name -in 'nvngx_dlssnr_310.9.16.dll','nvngx_dlssnr.dll' -and $_.Length -eq 276162560})
            if($entries.Count -ne 1){throw 'No unique NR file in the archive.'}
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entries[0],$dllPart,$false)
        } finally {$archive.Dispose()}
        if((Get-FileHash -LiteralPath $dllPart).Hash -ne $known){throw 'Unexpected DLL in the archive.'}
        [IO.File]::Move($dllPart,$target)
        $local=$target
    }
    [IO.File]::WriteAllText($refPart,$local,[Text.UTF8Encoding]::new($false))
    if(Test-Path -LiteralPath $pointer){[IO.File]::Replace($refPart,$pointer,$old)}
    else{[IO.File]::Move($refPart,$pointer)}
    Write-Host 'Neural Rendering installed. Check the NVIDIA GPU again in the player.'
} finally {
    foreach($tmp in $zipPart,$dllPart,$refPart,$old){
        if([IO.File]::Exists($tmp)){[IO.File]::Delete($tmp)}
    }
}
