$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
    $path='dist/Windows/Models/VideoScale'
    dotnet build src/VideoScale/VideoScale.csproj -c Release --nologo
    if($LASTEXITCODE){throw 'VideoScale build failed'}
    New-Item -ItemType Directory -Force -Path $path | Out-Null
    Copy-Item 'src/VideoScale/bin/Release/net10.0-windows10.0.26100.0/win-x64/*.*' $path -Force
    Copy-Item 'src/VideoScale/VideoScale.png' $path -Force
    $current=Get-AppxPackage MultiTunnelDL.VideoScale
    if(!$current -or $current.Version -ne '0.8.33.4' -or $current.InstallLocation -ne (Resolve-Path $path).Path){
        Add-AppxPackage -Register (Resolve-Path "$path/AppxManifest.xml").Path
    }
    Get-FileHash "$path/MultiTunnelDL.VideoScale.dll","$path/MultiTunnelDL.VideoScale.exe" | Format-List Path,Hash
} finally { Pop-Location }
