#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('plan','stage','migrate','verify','rollback')][string]$Phase,
    [Parameter(Mandatory)][string]$InstallRoot,
    [Parameter(Mandatory)][string]$StageRoot,
    [Parameter(Mandatory)][string]$DataRoot,
    [Parameter(Mandatory)][string]$PythonExe,
    [Parameter(Mandatory)][string]$FilesSha256,
    [Parameter(Mandatory)][string]$Archive,
    [Parameter(Mandatory)][string]$ArchiveSha256,
    [string]$Receipt,
    [string]$Bindings
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
try {
    $root = Split-Path -Parent $PSScriptRoot
    $list = Join-Path $root 'files.sha256'
    $entry = Join-Path $PSScriptRoot 'adapter.py'
    if (![IO.Path]::IsPathFullyQualified($PythonExe) -or !(Test-Path -LiteralPath $PythonExe -PathType Leaf) -or
        $FilesSha256 -notmatch '^[0-9a-f]{64}$' -or $ArchiveSha256 -notmatch '^[0-9a-f]{64}$' -or
        (Get-FileHash -Algorithm SHA256 -LiteralPath $list).Hash -ne $FilesSha256) {throw 'Bad input'}
    $record = @(Get-Content -LiteralPath $list | Where-Object {$_ -cmatch '^[0-9a-f]{64}  update/adapter\.py$'})
    if ($record.Count -ne 1 -or (Get-FileHash -Algorithm SHA256 -LiteralPath $entry).Hash -ne $record[0].Substring(0,64)) {throw 'Adapter'}
    $parameters = @('-ISB',$entry,$Phase,'--root',$InstallRoot,'--data',$DataRoot,'--stage',$StageRoot,
        '--archive',$Archive,'--sha256',$ArchiveSha256.ToLowerInvariant(),'--files-sha256',$FilesSha256.ToLowerInvariant())
    if ($Receipt) {$parameters += @('--receipt',$Receipt.ToLowerInvariant())}
    if ($Bindings) {$parameters += @('--bindings',$Bindings)}
    & $PythonExe @parameters
    exit $LASTEXITCODE
} catch {
    [ordered]@{schema='AV-UPDATE-1';app_id='mtdl';version='0.8.39';phase=$Phase;ok=$false;no_start=$true;
        installation_ready=$false;started=$false;status='blocked';conflicts=@('adapter_preflight')} | ConvertTo-Json -Compress
    exit 1
}
