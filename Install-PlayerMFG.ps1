# MultiTunnelDL x64. Run beside the player, or provide both cached ZIPs.
# The community add-on runs only inside the separate MFG worker.
[CmdletBinding()]
param([string]$StreamlineZip,[string]$UnlockerZip,[switch]$CheckOnly,[switch]$RuntimeOnly,[switch]$PrepareOnly)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
if(![Environment]::Is64BitOperatingSystem -or (!$PrepareOnly -and !(Test-Path -LiteralPath "$PSScriptRoot\MultiTunnelDL.VideoRTX.exe" -PathType Leaf))){throw 'Run this script from the MultiTunnelDL Windows player directory.'}
$pins=@{
 'nvngx_dlss.dll'='D00B5B0AB29C3CA101B70C3A5ECB3A01B7EF33766A3383A28A18623083E6123E'
 'nvngx_dlssg.dll'='8D59D49B36410DD6B62FEF2503A5871D347415BD85D943FA0848563A95DD50C7'
 'sl.common.dll'='38EEA3B4209AFC455636EA372B5933D65FCC13BECEC6C84D101DCFC4D8648F75'
 'sl.dlss_g.dll'='3ED9538DF724993BEA8A050195A6A78B9C8C8A566D5B05ADE477AAB3C390E90F'
 'sl.dlss.dll'='18871EEA87C90345DA97D8109FAA81EA7D5840E8D99B51B55B0E46CFA177F84E'
 'sl.interposer.dll'='B1D7395AEBD7B9722841D64DCF7433680020B6A8E421F851C16D5BA0C2182EDF'
 'sl.pcl.dll'='5698C38E722318681F215C9FE68E45B9BEDD51378ACC699D8EEE26E961E57770'
 'sl.reflex.dll'='443577E869352436FF7EC8F4D9C90418D3E95368436CE219261E0F4F07A38122'
 'MFGUnlocker.dll'='A9B1C01727FA72763BEF8F604E44EC165CE1C98272DE00719572B766A11CF28F'
 'Streamline-LICENSE.txt'='7B6F23E7D6F3AD6292F9308D2B42CDC3D82AE4E9B2ABB55F230279D83BEDD43D'
 'reflex.license.txt'='EBF83C07FB3B2939908C3795D887AFDE3161C89A28BA391724EFC784CE1BDABE'
 'Streamline-DLSS-LICENSE.txt'='3027F23CA5A46DD9CB8183FBD522983A86F64D7DAAC5982912BF9F214671F294'
}
# The two official DLSS runtime libraries can be fetched independently.
if($RuntimeOnly){
    foreach($leaf in @($pins.Keys)){
        if($leaf -notin 'nvngx_dlss.dll','nvngx_dlssg.dll','Streamline-DLSS-LICENSE.txt','Streamline-LICENSE.txt'){
            $pins.Remove($leaf)
        }
    }
}
$need=@()
foreach($leaf in $pins.Keys){
 $target=Join-Path $PSScriptRoot $leaf
 if(Test-Path -LiteralPath $target){
    if(((Get-Item -LiteralPath $target).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
       (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $pins[$leaf]){throw "Unexpected file $leaf. Existing version kept."}
 }else{$need+=$leaf}
}
if(!$need.Count){Write-Output 'Selected graphics files verified.';return}
if($CheckOnly){throw "Missing files: $need"}
if((New-Object IO.DriveInfo ([IO.Path]::GetPathRoot($PSScriptRoot))).AvailableFreeSpace -lt 512MB){throw '512 MiB free space required.'}
$stage=@{}
$installed=@()
function Get-PlayerComponents($archive,$url,$expected,$addon){
 $entries=@($need|Where-Object {($_ -eq 'MFGUnlocker.dll') -eq $addon})
 if(!$entries.Count){return}
 $temp=$false
 try{
  if(!$archive){
    $archive=Join-Path $PSScriptRoot ([IO.Path]::GetRandomFileName())
    $temp=$true
    $ProgressPreference='SilentlyContinue'
    Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $archive -TimeoutSec 900
  }
  $inputFile=[IO.File]::OpenRead((Resolve-Path -LiteralPath $archive).Path)
  if((Get-FileHash -InputStream $inputFile -Algorithm SHA256).Hash -ne $expected){throw 'Archive hash mismatch'}
  $inputFile.Position=0
  $zip=New-Object IO.Compression.ZipArchive($inputFile)
  foreach($leaf in $entries){
    $key=switch($leaf){
        'MFGUnlocker.dll' {'MFGUnlocker.dll'}
        'Streamline-LICENSE.txt' {'license.txt'}
        'Streamline-DLSS-LICENSE.txt' {'bin/x64/nvngx_dlss.license.txt'}
        default {"bin/x64/$leaf"}
    }
    $item=$zip.GetEntry($key)
    if(!$item -or $item.Length -gt 80000000){throw "Invalid entry $leaf"}
    $file=Join-Path $PSScriptRoot ([IO.Path]::GetRandomFileName())
    $stage[$leaf]=$file
    [IO.Compression.ZipFileExtensions]::ExtractToFile($item,$file,$false)
    if((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $pins[$leaf]){throw "Invalid $leaf"}
  }
 }finally{
    if($zip){$zip.Dispose()}
    if($inputFile){$inputFile.Dispose()}
    if($temp -and (Test-Path -LiteralPath $archive)){Remove-Item -LiteralPath $archive -Force}
 }
}
try{
 Get-PlayerComponents $StreamlineZip 'https://github.com/NVIDIA-RTX/Streamline/releases/download/v2.14.16/streamline-sdk-v2.14.16.zip' '32041E51DB0CAB709A271B72A352281B690C2ABBD669A827809401A5DD23956B' $false
 Get-PlayerComponents $UnlockerZip 'https://github.com/dashdogy/MFG-Unlocker/releases/download/v1.7.2/MFGUnlocker-v1.7.2.zip' 'E002D624E3E7BA5CEDAB7211043C096FE8F555C30FF43500235A0686C7893F22' $true
 foreach($leaf in ($need|Sort-Object {$_ -eq 'MFGUnlocker.dll'})){
    $dest=Join-Path $PSScriptRoot $leaf
    [IO.File]::Move($stage[$leaf],$dest)
    $installed+=$leaf
 }
 Write-Output 'Installation complete. Recheck GPU effects in the player.'
}catch{
 foreach($leaf in $installed){
    $dest=Join-Path $PSScriptRoot $leaf
    if((Get-FileHash -LiteralPath $dest).Hash -eq $pins[$leaf]){Remove-Item -LiteralPath $dest}
 }
 throw
}finally{
 foreach($file in $stage.Values){if(Test-Path -LiteralPath $file){Remove-Item -LiteralPath $file -Force}}
}
