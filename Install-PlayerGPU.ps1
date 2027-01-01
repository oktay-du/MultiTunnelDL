# MultiTunnelDL Windows x64. Run next to MultiTunnelDL.VideoRTX.exe.
# Install only the official DLSS runtime by default. Use -IncludeMfg for the RTX 40 community add-on.
# Add -IncludeNeural for the separate optional third-party NR module.
[CmdletBinding()]
param([switch]$IncludeMfg,[switch]$IncludeNeural,[switch]$CheckOnly)
$ErrorActionPreference='Stop'
function Resolve-PlayerSetup([string]$Leaf,[string]$Digest){
    $path=Join-Path $PSScriptRoot $Leaf
    if(((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
       (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $Digest){throw "Setup mismatch: $Leaf"}
    return $path
}
$mfg=Resolve-PlayerSetup 'Install-PlayerMFG.ps1' '185712E4AA88E096E9F788EE56DE14B4BBCAA3A540CAF7D935CC8CAD3818870F'
if($IncludeNeural){
    $nr=Resolve-PlayerSetup 'Install-PlayerRTX.ps1' '23A10E932C73B5CBDC088C204FE47419AD74F85D7D4E221D4E59C8983C2EB307'
}
& $mfg -CheckOnly:$CheckOnly -RuntimeOnly:(!$IncludeMfg)
if($IncludeNeural){
    if(!$CheckOnly){& $nr}
    $ref=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'MultiTunnelDL\VideoRTX.nr.path'
    if((Get-Item -LiteralPath $ref).Length -gt 4096){throw 'Invalid NR pointer.'}
    $file=[IO.File]::ReadAllText($ref).Trim()
    if($file -notmatch '^[A-Za-z]:\\' -or $file.Substring(2).Contains(':') -or
       [IO.DriveInfo]::new($file.Substring(0,3)).DriveType -ne 'Fixed' -or
       [IO.Path]::GetFileName($file) -ne 'nvngx_dlssnr.dll' -or
       ((Get-Item -LiteralPath $file).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
       (Get-FileHash -LiteralPath $file).Hash -notin @('CDFA6C1EC784867182164C7836F324F087B5C9F374D0C9FE46F54999FEABF3ED','A8A237A967469C455A84654932B513AB656FBAA1E0C44504B1E1BF0890F902B8')){
       throw 'Invalid local NR library.'
    }
    Write-Output 'Neural Rendering library verified.'
}
