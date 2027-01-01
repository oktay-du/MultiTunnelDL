#requires -Version 7.2
param([switch]$SkipText,[switch]$SkipVision)
$ErrorActionPreference='Stop'
$previous=$env:MULTITUNNELDL_DATA
$scratch=[IO.Directory]::CreateTempSubdirectory('MultiTunnelDL-AiCheck-').FullName
$failures=0
Push-Location (Join-Path $PSScriptRoot 'dist/Windows')
try {
    $env:MULTITUNNELDL_DATA=$scratch
    if(!$SkipVision){
        $fixture=Join-Path $PSScriptRoot 'tests/LocalAiCheck/ocr-fixture.png'
        dotnet exec --depsfile MultiTunnelDL.deps.json ./LocalAiCheck.dll $fixture
        if($LASTEXITCODE){$failures++}
    }
    if(!$SkipText){
        $policy=Join-Path $scratch 'ai-privacy.json'
        $report=./multitunneldl-cli.exe model-list | ConvertFrom-Json
        if(!$report.ok){throw 'Model discovery failed'}
        foreach($id in 'phi-silica-rtx','aion-webgpu','phi3-ollama'){
            $model=$report.result.models | Where-Object id -eq $id
            if(!$model.available){
                Write-Host "$id unavailable $($model.detail)" -ForegroundColor Yellow
                $failures++
                continue
            }
            @{onlineDisabled=$true;localDisabled=$false;textModel=$id} | ConvertTo-Json | Set-Content $policy
            $response='What is the capital of France? Reply with one word.' | ./multitunneldl-cli.exe model-answer - | ConvertFrom-Json
            if($response.ok -and $response.result.id -eq $id -and $response.result.text -match '\bParis\b'){
                Write-Host "$id OK" -ForegroundColor Green
            }else{Write-Host "$id failed" -ForegroundColor Red; $failures++}
        }
    }
}finally{
    Pop-Location
    $env:MULTITUNNELDL_DATA=$previous
    $file=Join-Path $scratch 'ai-privacy.json'
    if(Test-Path -LiteralPath $file){Remove-Item -LiteralPath $file}
    if(!(Get-ChildItem -LiteralPath $scratch -Force)){Remove-Item -LiteralPath $scratch}
}
if($failures){throw "$failures local AI checks failed."}
