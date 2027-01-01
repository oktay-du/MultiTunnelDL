param(
    [Parameter(Mandatory=$true)][string]$LocalSource,
    [string]$Output=(Join-Path $PSScriptRoot 'dist/Windows/Protocols/AirPlayBridge/MultiTunnelDL.FairPlayReceive.exe'),
    [string]$Compiler='gcc.exe'
)
$ErrorActionPreference='Stop'
# Use a reviewed, local RPiPlay tree. No downloader or installation is invoked.
$lib=Join-Path (Resolve-Path -LiteralPath $LocalSource).Path 'lib'
$adapter=Join-Path $PSScriptRoot 'src/AirPlayBridge/mtdl_fairplay_receive.c'
$fairplay=Join-Path $lib 'fairplay_playfair.c'
$playfair=Join-Path $lib 'playfair'
if(!(Test-Path -LiteralPath $fairplay -PathType Leaf) -or !(Test-Path -LiteralPath $playfair -PathType Container)){
    throw 'The local RPiPlay source tree is missing its FairPlay implementation.'
}
$sources=@(Get-ChildItem -LiteralPath $playfair -File -Filter '*.c' | Sort-Object Name | ForEach-Object FullName)
if($sources.Count -lt 1 -or $sources.Count -gt 32){throw 'Unexpected PlayFair source layout.'}
$destination=[IO.Path]::GetFullPath($Output)
if(!(Test-Path -LiteralPath ([IO.Path]::GetDirectoryName($destination)) -PathType Container)){
    throw 'Select an existing output directory for the receiver helper.'
}
$tool=(Get-Command $Compiler -CommandType Application -ErrorAction Stop).Source
& $tool '-std=gnu11' '-O2' '-I' $lib '-I' $playfair $adapter $fairplay @sources '-o' $destination
if($LASTEXITCODE -ne 0){throw 'FairPlay receiver helper compilation failed.'}
Get-Item -LiteralPath $destination
