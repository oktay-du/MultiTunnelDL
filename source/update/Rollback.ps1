#requires -Version 7.2
[CmdletBinding()]
param(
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
& (Join-Path $PSScriptRoot 'InvokeUpdate.ps1') -Phase 'rollback' @PSBoundParameters
exit $LASTEXITCODE
