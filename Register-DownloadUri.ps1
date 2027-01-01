param([switch]$Remove, [switch]$Gopeed)
$ErrorActionPreference = 'Stop'
$scheme = if ($Gopeed) { 'gopeed' } else { 'multitunneldl' }
$key = "HKCU:\Software\Classes\$scheme"
$marker = 'MultiTunnelDLProtocol'
if ($Remove) {
    if (Test-Path -LiteralPath $key) {
        if ((Get-ItemProperty -LiteralPath $key -Name $marker -ErrorAction SilentlyContinue).$marker -ne 'MultiTunnelDL') {
            throw 'This log entry belongs to another installation.'
        }
        if ((Get-Item -LiteralPath $key).Name -ne "HKEY_CURRENT_USER\Software\Classes\$scheme") {
            throw 'The protocol path does not match the local registration.'
        }
        Remove-Item -LiteralPath $key -Recurse
    }
    return
}
if ($Gopeed -and ((Test-Path -LiteralPath 'HKLM:\Software\Classes\gopeed') -or
    (Test-Path -LiteralPath 'HKCU:\Software\Microsoft\Windows\Shell\Associations\UrlAssociations\gopeed\UserChoice'))) {
    throw 'Windows hat bereits eine Gopeed-Zuordnung. Diese bleibt erhalten.'
}
$exe = Get-Item -LiteralPath (Join-Path $PSScriptRoot 'Windows/MultiTunnelDL.exe')
if (Test-Path -LiteralPath $key) {
    if ((Get-ItemProperty -LiteralPath $key -Name $marker -ErrorAction SilentlyContinue).$marker -ne 'MultiTunnelDL') {
        throw 'The protocol is already registered for another program.'
    }
}
New-Item -Path $key -Force | Out-Null
Set-Item -LiteralPath $key -Value 'URL:MultiTunnelDL'
New-ItemProperty -LiteralPath $key -Name 'URL Protocol' -Value '' -PropertyType String -Force | Out-Null
New-ItemProperty -LiteralPath $key -Name $marker -Value 'MultiTunnelDL' -PropertyType String -Force | Out-Null
$command = Join-Path $key 'shell\open\command'
New-Item -Path $command -Force | Out-Null
Set-Item -LiteralPath $command -Value ('"{0}" --uri "%1"' -f $exe.FullName)
Write-Output "$scheme for MultiTunnelDL registered in this Windows account."
