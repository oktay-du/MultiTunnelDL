[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Source,
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-fA-F0-9]{40}$')][string]$Revision,
    [string]$Output=(Join-Path $PSScriptRoot 'dist/Windows/Protocols/AirPlayBridge/MultiTunnelDL.FairPlay.exe')
)
$ErrorActionPreference='Stop'
# Build only when explicitly invoked with a previously obtained and reviewed
# doubletake checkout. Keep the helper separate from the managed application.
$upstream=(Resolve-Path -LiteralPath $Source).Path
$actual=(& git -C $upstream rev-parse HEAD).Trim()
if($LASTEXITCODE -ne 0 -or $actual -ne $Revision){throw 'The selected doubletake revision does not match.'}
$changes=@(& git -C $upstream status --porcelain)
if($LASTEXITCODE -ne 0 -or $changes.Count -ne 0){throw 'Use an unchanged, tested doubletake source version.'}
$sourceModule=Join-Path $upstream 'go.mod'
if(!(Test-Path -LiteralPath $sourceModule) -or !(Select-String -LiteralPath $sourceModule -Pattern '^module doubletake$' -Quiet)){
    throw 'The selected folder is not a doubletake source project.'
}
$sourceApi=Join-Path $upstream 'internal/airplay/fpsap.go'
foreach($member in @('newFPSAPSession','message1','exchangeM3','confirmM4','wrapKey')){
    if(!(Select-String -LiteralPath $sourceApi -SimpleMatch $member -Quiet)){throw "The selected source version does not have the required function $member."}
}
$target=[IO.Path]::GetFullPath($Output)
$targetDirectory=Split-Path -Parent $target
if(!(Test-Path -LiteralPath $targetDirectory -PathType Container)){throw 'Select the existing output folder of the AirPlay component.'}
$temporaryFiles=@(
    @{Template='mtdl_fpsap_bridge.go.txt';Destination=(Join-Path $upstream 'internal/airplay/mtdl_fpsap_bridge.go')},
    @{Template='mtdl_fpsap_main.go.txt';Destination=(Join-Path $upstream 'mtdl_fpsap_main.go')}
)
foreach($entry in $temporaryFiles){if(Test-Path -LiteralPath $entry.Destination){throw 'An adapter source file already exists.'}}
$written=[Collections.Generic.List[string]]::new()
$stage=$target+'.new'
if(Test-Path -LiteralPath $stage){throw 'A helper file that has not yet been published exists.'}
$originalGoProxy=$env:GOPROXY
$originalGoSumDb=$env:GOSUMDB
$originalCgo=$env:CGO_ENABLED
try{
    # Do not trigger dependency downloads implicitly. Populate the standard
    # Go module cache before requesting this build if needed.
    $env:GOPROXY='off'
    $env:GOSUMDB='off'
    $env:CGO_ENABLED='1'
    foreach($entry in $temporaryFiles){
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot ('src/AirPlayBridge/'+$entry.Template)) -Destination $entry.Destination
        $written.Add($entry.Destination)
    }
    Push-Location -LiteralPath $upstream
    try{
        & go build -mod=readonly -trimpath -tags no_gstreamer -o $stage ./mtdl_fpsap_main.go
        if($LASTEXITCODE -ne 0){throw 'The FairPlay component could not be created.'}
    }finally{Pop-Location}
    if(!(Test-Path -LiteralPath $stage -PathType Leaf)){throw 'The FairPlay component is missing after the build.'}
    Move-Item -LiteralPath $stage -Destination $target -Force
    Get-FileHash -LiteralPath $target -Algorithm SHA256
}finally{
    foreach($file in $written){Remove-Item -LiteralPath $file -ErrorAction SilentlyContinue}
    if(Test-Path -LiteralPath $stage){Remove-Item -LiteralPath $stage -ErrorAction SilentlyContinue}
    $env:GOPROXY=$originalGoProxy
    $env:GOSUMDB=$originalGoSumDb
    $env:CGO_ENABLED=$originalCgo
}
