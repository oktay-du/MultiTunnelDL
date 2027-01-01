param([ValidateSet('Edge','Chrome','Both')][string]$Browser = 'Edge')
$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'dist/Windows/multitunneldl-cli.exe'
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { $exe = Join-Path $PSScriptRoot 'Windows/multitunneldl-cli.exe' }
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'The MultiTunnelDL-CLI is missing in the Windows folder.' }
$state = Join-Path $env:LOCALAPPDATA 'MultiTunnelDL'
New-Item -ItemType Directory -Force -Path $state | Out-Null
$manifest = Join-Path $state 'browser-host.json'
@{
    name = 'org.multitunneldl.browser'
    description = 'MultiTunnelDL browser messaging'
    path = (Resolve-Path -LiteralPath $exe).Path
    type = 'stdio'
    allowed_origins = @('chrome-extension://kdbjnlmbmmogemfpmkhjafbkgecnclpf/')
} | ConvertTo-Json | Set-Content -LiteralPath $manifest -Encoding utf8
$roots = @()
if ($Browser -in @('Edge','Both')) { $roots += 'HKCU:\Software\Microsoft\Edge\NativeMessagingHosts' }
if ($Browser -in @('Chrome','Both')) { $roots += 'HKCU:\Software\Google\Chrome\NativeMessagingHosts' }
foreach ($registry in $roots) {
    $key = Join-Path $registry 'org.multitunneldl.browser'
    New-Item -Path $key -Force | Out-Null
    Set-Item -LiteralPath $key -Value $manifest
}
Write-Output 'Native messaging host registered for the MultiTunnelDL extension.'
