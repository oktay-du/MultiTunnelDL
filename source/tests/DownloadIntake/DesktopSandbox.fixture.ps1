# Execute this script exclusively in an already disconnected Windows Sandbox. See tests/Offline-Review.md.
# Mount test outputs, desktop build, CLI build and SDK read-only. Never use a live user profile.
[CmdletBinding()]
param([Parameter(Mandatory)][ValidateSet('access','narrow','tree','cli','speech','profile','startup','reader','ocr','devices','monitors','nvda','sapi','jaws','models','modeltext','modelui')][string]$Case,[switch]$Production)
$ErrorActionPreference='Stop'
if ($PSScriptRoot -ne 'C:\Tests' -or $env:USERNAME -notin @('WDAGUtilityAccount','SYSTEM') -or
    !(Test-Path -LiteralPath 'C:\LabOut') -or !(Test-Path -LiteralPath 'C:\Build\Core.dll') -or
    !(Test-Path -LiteralPath 'C:\Runtime\dotnet.exe')){throw 'Only the isolated test layout is permitted.'}
if ($Case -ne 'cli' -and [Diagnostics.Process]::GetCurrentProcess().SessionId -eq 0){throw 'An interactive guest session is required.'}
$cards=@(Get-CimInstance Win32_NetworkAdapter -Filter 'NetEnabled=true')
if($cards.Count -ne 0){throw 'Networking must be disabled.'}
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_NOLOGO='1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='1'
$env:DOTNET_ROOT='C:\Runtime'
$d='C:\mt\dist\Windows'
[void][IO.Directory]::CreateDirectory($d)
Set-Location -LiteralPath $d
$dot='C:\Runtime\dotnet.exe'
$env:MULTITUNNELDL_DATA='C:\mt\UiData'
[void][IO.Directory]::CreateDirectory($env:MULTITUNNELDL_DATA)
$prefix='p36'
$cli=$dot
$leading=@('multitunneldl-cli.dll')
$deps=@()
if($Production){
    if($Case -eq 'tree'){throw 'Use the separate SDK-based UI Automation client for tree.'}
    $prefix='p36-production'
    $files=Get-ChildItem -Path 'C:\Production\*.dll','C:\Production\MultiTunnelDL.*.json','C:\Production\multitunneldl-cli.*.json','C:\Production\multitunneldl-cli.exe' -File
    foreach($file in $files){
        if($file.Name -eq 'libcronet.dll'){continue}
        Copy-Item -LiteralPath $file.FullName -Destination $d -Force
    }
    foreach($key in 'MultiTunnelDL.dll','Core.dll','MultiTunnelDL.Vision.dll','multitunneldl-cli.dll'){
        $base=if($key -eq 'multitunneldl-cli.dll'){'C:\Cli'}else{'C:\Build'}
        if((Get-FileHash -LiteralPath "$base\$key").Hash -ne (Get-FileHash -LiteralPath "$d\$key").Hash){throw "Production mismatch $key"}
    }
    $deps=@('--depsfile','MultiTunnelDL.deps.json')
    $cli=Join-Path $d 'multitunneldl-cli.exe'
    $leading=@()
}else{
    Copy-Item -Path 'C:\Build\*.dll','C:\Build\MultiTunnelDL.*.json','C:\Cli\multitunneldl-cli.*.json','C:\Cli\multitunneldl-cli.dll' -Destination $d -Force
}
if($Case -in 'models','modeltext','modelui'){
    # Mutate only plain local copies inside the disposable guest.
    $src='C:\Production\Models\Phi3'
    $dst=Join-Path $d 'Models\Phi3'
    foreach($dir in @('C:\mt','C:\mt\dist',$d,"$d\Models",$dst)){
        [void][IO.Directory]::CreateDirectory($dir)
        if((Get-Item -LiteralPath $dir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Redirected test folder'}
    }
    $pack=@(Get-ChildItem -LiteralPath $src -Force)
    if($pack.Count -ne 23){throw 'Expected the installed optional 23-file model pack.'}
    foreach($file in $pack){
        if($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Unexpected pack component'}
        $target=Join-Path $dst $file.Name
        if(!(Test-Path -LiteralPath $target)){[IO.File]::Copy($file.FullName,$target,$false)}
    }
}
if($Case -eq 'modeltext'){
    if(!$Production){throw 'Local model integration requires the isolated production copy.'}
    $log="C:\LabOut\$prefix-modeltext.txt"
    'Isolated guest with no enabled network adapter, synthetic input only'|Set-Content -Encoding utf8 $log
    $OutputEncoding=[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
    $policy=Join-Path $env:MULTITUNNELDL_DATA 'ai-privacy.json'
    function Set-GuestLocalAI([bool]$allow){
        $settings=@{localDisabled=(!$allow);onlineDisabled=$true}|ConvertTo-Json -Compress
        [IO.File]::WriteAllText($policy,$settings)
    }
    $example='The installation requires 12 GB of storage space, and it does not require an Internet connection, so the user can copy the data to a local folder.'
    $msgs=@(
     '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25"}}',
     '{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"ai_models","arguments":{}}}',
     (@{jsonrpc='2.0';id=3;method='tools/call';params=@{name='ai_summary';arguments=@{text=$example}}}|ConvertTo-Json -Depth 5 -Compress)
    )
    function Assert-ModelSummary($result){
        if(!$result.local -or $result.verifiedContent -or $result.model -ne 'phi3-mini-4k-int4' -or $result.summary -notmatch '12\s*GB' -or $result.summary -match 'Instruction|<\||\r?\n\r?\n'){throw 'Synthetic summary assertion failed'}
    }
    try{
        Set-GuestLocalAI $true
        $model=& $cli ai-models | ConvertFrom-Json
        if(!$model.ok -or $model.result[1].files -ne 23 -or $model.result[0].state -ne 'verified' -or $model.result[1].state -ne 'verified'){throw 'CLI manifest'}
        'PASS CLI verified both signatures and all 23 files'|Add-Content $log
        $watch=[Diagnostics.Stopwatch]::StartNew()
        $brief=$example | & $cli ai-summary - | ConvertFrom-Json
        Assert-ModelSummary $brief.result
        "PASS CLI CPU inference fact=12GB no extra task elapsedMs=$($watch.ElapsedMilliseconds)"|Add-Content $log
        $response=$msgs| & $cli mcp
        $items=@($response|ForEach-Object {$_|ConvertFrom-Json}|Sort-Object id)
        if($items.Count -ne 3 -or $items[1].result.structuredContent.result[1].files -ne 23){throw 'MCP manifest'}
        Assert-ModelSummary $items[2].result.structuredContent.result
        'PASS MCP verified package and summarized synthetic input, fact=12GB'|Add-Content $log
        if(Get-Process -Name MultiTunnelDL.Phi3 -ErrorAction SilentlyContinue){throw 'Worker still active'}
        $pi=[Diagnostics.ProcessStartInfo]::new($cli,'ai-summary -')
        $pi.UseShellExecute=$false
        $pi.CreateNoWindow=$true
        $pi.RedirectStandardInput=$pi.RedirectStandardError=$pi.RedirectStandardOutput=$true
        $proc=[Diagnostics.Process]::Start($pi)
        try{
            $answer=$proc.StandardOutput.ReadToEndAsync()
            $errStream=$proc.StandardError.ReadToEndAsync()
            $proc.StandardInput.WriteLine('Testdocument 654767. This is the text for local inference.')
            $proc.StandardInput.Close()
            $watch.Restart()
            do{
                Start-Sleep -Milliseconds 70
                $active=Get-Process -Name MultiTunnelDL.Phi3 -ErrorAction SilentlyContinue
            }while(!$active -and !$proc.HasExited -and $watch.ElapsedMilliseconds -lt 30000)
            if(!$active -or $active.Path -ne "$d\Models\Phi3\MultiTunnelDL.Phi3.exe"){throw 'No local decoder to cancel'}
            $watch.Restart()
            Set-GuestLocalAI $false
            if(!$proc.WaitForExit(10000) -or $proc.ExitCode -eq 0 -or !$active.HasExited -or $answer.Result -match '654767|"summary"' -or $errStream.Result -match '654767'){throw 'Worker survived privacy change or exposed data'}
            "PASS local permission revoked during inference, both processes ended, no reply text, elapsedMs=$($watch.ElapsedMilliseconds)"|Add-Content $log
        }finally{
            if(!$proc.HasExited){$proc.Kill()}
            $proc.Dispose()
        }
        $blocked=$msgs|& $cli mcp
        $refused=@($blocked|ForEach-Object {$_|ConvertFrom-Json}|Where-Object {$_.result.isError})
        if($refused.Count -ne 2 -or ($blocked -join ' ') -match 'Speicherplatz'){throw 'MCP policy'}
        'PASS both MCP tools blocked when local AI disabled'|Add-Content $log
        'exit=0'|Add-Content $log
    }catch{
        $_.Exception.Message,$_.ScriptStackTrace,'exit=1' | Add-Content $log
        exit 1
    }finally{Set-GuestLocalAI $false}
    exit 0
}
if($Case -eq 'cli'){
    $ErrorActionPreference='Stop'
    $OutputEncoding=[Console]::OutputEncoding=New-Object System.Text.UTF8Encoding($false)

    $env:MULTITUNNELDL_DATA="C:\mt\CliDemo25"
    [void][IO.Directory]::CreateDirectory($env:MULTITUNNELDL_DATA)
    $log="C:\LabOut\$prefix-cli.txt"
    'isolated CLI' | Set-Content -Encoding utf8 $log
    $policy=Join-Path $env:MULTITUNNELDL_DATA 'ai-privacy.json'
    [IO.File]::WriteAllText($policy,'{"onlineDisabled":true,"localDisabled":false}')
    function Invoke-MtdlFixture([string[]]$items) {
     if($items[0] -eq 'ai-compare'){
        $ErrorActionPreference='Continue'
        try{$value=& $cli @leading @items 2>$mlLog}finally{$ErrorActionPreference='Stop'}
     }else{$value=& $cli @leading @items}
     if($LASTEXITCODE){throw "CLI failed $($items[0])"}
     $data=$value | ConvertFrom-Json
     if(!$data.ok -or $value -match 'secret-2581'){throw "Bad reply $($items[0])"}
     return $data.result
    }
    $help=(Invoke-MtdlFixture @('actions','Wiederherstellungscode')).actions
    if(@($help).Count -ne 1 -or $help.id -ne 'settings' -or $help.steps.Count -lt 2){throw 'profile steps'}
    'PASS read-only action steps'|Add-Content $log
    $a=Invoke-MtdlFixture @('ai-features')
    $m=Invoke-MtdlFixture @('ui-map')
    $k=Invoke-MtdlFixture @('shortcuts')
    if($a.Count -ne 16 -or $k.Count -ne 124 -or $m.Count -ne 39){throw 'counts'}
    if(@($a | Where-Object {!$_.example -or !$_.demo}).Count){throw 'examples missing'}
    "PASS $($a.Count) examples $($m.Count) screens $($k.Count) shortcuts" | Add-Content $log
    $details=Invoke-MtdlFixture @('shortcuts','details')
    if($details.Count -ne 7 -or $details.code -notcontains 'F3'){throw 'detail keys'}
    foreach($scope in 'intake','files','conflict','sources','source-status','transfer','chat'){
        $short=Invoke-MtdlFixture @('shortcuts',$scope)
        if($short.Count -ne $(if($scope -eq 'conflict'){2}elseif($scope -eq 'source-status'){3}elseif($scope -in 'transfer','chat'){5}else{8}) -or $short.code -notcontains 'F1'){throw $scope}
    }
    'PASS intake, files, conflict, sources, source-status, transfer and chat keyboard scopes' | Add-Content $log
    $profileShort=Invoke-MtdlFixture @('shortcuts','profile')
    if($profileShort.Count -ne 5 -or $profileShort.code -notcontains 'Ctrl+D0'){throw 'profile shortcuts'}
    'PASS five profile keyboard shortcuts'|Add-Content $log
    $doc='SHA-256 secret-2581' 
    foreach($op in 'find','ask'){
     $answer=Invoke-MtdlFixture @('text-analysis',$op,'checksum',$doc)
     if($answer.matches[0].line -ne 1 -or $answer.matches[0].length -ne $doc.Length){throw "match $op"}
    }
    $brief=Invoke-MtdlFixture @('text-analysis','summary',$doc)
    if($brief.matches[0].offset -ne 0){throw 'summary'}
    'PASS CLI find, ask and summary' | Add-Content $log
    $msgs=@(
     '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25"}}',
     '{"jsonrpc":"2.0","id":2,"method":"tools/list"}',
     '{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"text_find","arguments":{"query":"checksum","text":"SHA-256 secret-2581"}}}',
     '{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"text_summary","arguments":{"text":"Achtung secret-2581"}}}',
     '{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"text_ask","arguments":{"query":"checksum","text":"SHA-256 secret-2581"}}}',
     '{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"transcript_find","arguments":{"query":"song","text":"[00:01.00]song secret-2581","format":"lrc","delayMs":123}}}',
     '{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"ai_compare","arguments":{"device":"winml"}}}',
     '{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":"ai_privacy","arguments":{}}}',
     '{"jsonrpc":"2.0","id":9,"method":"tools/call","params":{"name":"text_collection","arguments":{"texts":["Doc1","SHA-256 secret-2581"],"query":"checksum"}}}'
    )
    $msgs+='{"jsonrpc":"2.0","id":10,"method":"tools/call","params":{"name":"keyboard_shortcuts","arguments":{"area":"details"}}}'
    # The native Windows ML runtime emits diagnostics to stderr. Keep this
    # stream separate from JSON and check the actual process exit status.
    $mlLog=Join-Path $env:MULTITUNNELDL_DATA 'onnx.stderr'
    $ErrorActionPreference='Continue'
    try{$reply=$msgs| & $cli @leading mcp 2>$mlLog}finally{$ErrorActionPreference='Stop'}
    if($LASTEXITCODE -or (($reply -join ' ') -match 'secret-2581')){throw 'MCP output'}
    $list=@($reply|ForEach-Object {ConvertFrom-Json -InputObject $_}| Sort-Object id)
    $names=$list[1].result.tools.name
    foreach($name in 'text_ask','text_summary','text_find','ai_privacy','text_collection','desktop_map','transcript_find','ai_compare','ai_models','ai_summary','silica_status','silica_summary','ai_features','ocr_languages','ocr_find','action_suggest','keyboard_shortcuts','task_routes'){
     if($names -notcontains $name){throw "missing $name"}
    }
    if($list.Count -ne 10 -or @($list|Where-Object {$_.error -or $_.result.isError}).Count){throw "MCP failure $(@($list|Where-Object {$_.error -or $_.result.isError}).id)"}
    for($i=2;$i -le 4;$i++){if($list[$i].result.structuredContent.result.matches[0].line -ne 1){throw 'no mark'}}
    if($list[5].result.structuredContent.result.hits[0].startMs -ne 1123){throw 'lyrics'}
    if($list[6].result.structuredContent.result.status -ne 'measured' -or $list[6].result.structuredContent.result.adapter -ne 'cpu'){throw 'image sample'}
    $direct=Invoke-MtdlFixture @('ai-compare','directx')
    if($direct.status -eq 'measured'){
        if($direct.adapter -notin 'hardware','software','remote','unknown'){throw 'DirectX class'}
    }elseif($direct.status -ne 'unavailable' -or $direct.adapter -ne 'unknown' -or $null -ne $direct.modelMs){throw 'DirectX unconfirmed'}
    "PASS CPU measured, DirectX $($direct.status), adapter $($direct.adapter)"|Add-Content $log
    if(!$list[7].result.structuredContent.result.onlineDisabled){throw 'policy'}
    if($list[8].result.structuredContent.result.matches[0].document -ne 2){throw 'source'}
    if($list[9].result.structuredContent.result.Count -ne 7){throw 'detail keys MCP'}
    "PASS MCP $($names.Count) tools, 8 calls, no source text" | Add-Content $log
    $ocrFixture=Join-Path $d 'ocr-sample.json'
    if(Test-Path -LiteralPath $ocrFixture){
        $pixels=[IO.File]::ReadAllText($ocrFixture)
        $tags=Invoke-MtdlFixture @('ocr-languages')
        if($tags -notcontains 'de-DE'){throw 'de-DE pack must be installed for rendered fixture'}
        $answer=$pixels | & $cli @leading ocr-find -
        if($LASTEXITCODE -or (($answer -join ' ') -match 'Paket|2048|gray8|Nummer')){throw 'CLI OCR failed or echoed input'}
        $found=$answer|ConvertFrom-Json
        if(!$found.ok -or ($found.result.matchingLines -join ',') -ne '1'){throw 'CLI OCR position'}
        $pixelCalls=@($msgs[0],'{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"ocr_languages","arguments":{}}}',('{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"ocr_find","arguments":'+$pixels+'}}'))
        $answer=$pixelCalls | & $cli @leading mcp
        if($LASTEXITCODE -or (($answer -join ' ') -match 'Paket|2048|gray8|Nummer')){throw 'MCP OCR failed or echoed input'}
        $found=@($answer|ForEach-Object {ConvertFrom-Json -InputObject $_}|Sort-Object id)
        if($found.Count -ne 3 -or $found[1].result.structuredContent.result -notcontains 'de-DE' -or ($found[2].result.structuredContent.result.matchingLines -join ',') -ne '1'){throw 'MCP OCR position'}
        'PASS CLI stdin and MCP grayscale, language and match line only'|Add-Content $log
    }
    [IO.File]::WriteAllText($policy,'{"onlineDisabled":true,"localDisabled":true}')
    if(Test-Path -LiteralPath $ocrFixture){
        $answer=$pixels | & $cli @leading ocr-find -
        if($LASTEXITCODE -ne 1 -or ($answer|ConvertFrom-Json).ok -or ($answer -join ' ') -match 'Paket|2048|gray8|Nummer'){throw 'CLI did not block OCR'}
        $answer=& $cli @leading ocr-languages
        if($LASTEXITCODE -ne 1 -or ($answer|ConvertFrom-Json).ok){throw 'CLI did not block language list'}
        'PASS CLI OCR and language list blocked without local permission'|Add-Content $log
        $answer=$pixelCalls | & $cli @leading mcp
        $failed=@($answer|ForEach-Object {ConvertFrom-Json -InputObject $_}|Where-Object {$_.result.isError})
        if($failed.Count -ne 2 -or ($answer -join ' ') -match 'Paket|2048|gray8|Nummer'){throw 'local AI did not block OCR'}
        'PASS MCP both OCR tools blocked without local permission'|Add-Content $log
    }
    $denied=@($msgs[0],$msgs[2],$msgs[3],$msgs[4],$msgs[5],$msgs[6],$msgs[7],$msgs[8])| & $cli @leading mcp
    $guard=@($denied | ForEach-Object {ConvertFrom-Json -InputObject $_}|Sort-Object id)
    if($LASTEXITCODE -or $guard.Count -ne 8 -or ($denied -join ' ') -match 'secret-2581'){throw 'blocked output'}
    if(($guard|Where-Object {$_.result.isError}).id -join ',' -ne '3,4,5,7,9'){throw 'expected five local rejections'}
    if($guard[4].result.structuredContent.result.hits[0].startMs -ne 1123 -or !$guard[6].result.structuredContent.result.localDisabled){throw 'plain lyrics or policy'}
    'PASS MCP five blocked calls, ordinary timestamp lookup available'|Add-Content $log
    $silica=@($msgs[0],
      '{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"silica_status","arguments":{}}}',
      '{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"silica_summary","arguments":{"text":"test-4819"}}}')
    $r=$silica|& $cli @leading mcp
    $blocked=@($r|ForEach-Object {$_|ConvertFrom-Json}|Where-Object {$_.result.isError})
    if($blocked.Count -ne 2 -or ($r -join ' ') -match 'test-4819'){throw 'Windows model MCP privacy'}
    $r='fixture-4819'|& $cli @leading silica-summary -
    if($LASTEXITCODE -ne 1 -or ($r|ConvertFrom-Json).ok -or ($r -join ' ') -match '4819'){throw 'Windows model CLI privacy'}
    'PASS silica_status, silica_summary and CLI denied with local AI disabled'|Add-Content $log
    $auto='test-4819' | & $cli @leading local-auto-summary -
    if($LASTEXITCODE -ne 1 -or ($auto|ConvertFrom-Json).ok -or ($auto -join ' ') -match '4819'){throw 'Automatic local model consent'}
    $inputList="#EXTM3U"+[char]10+"#EXTINF:-1,Radio"+[char]10+"https://test.example/abc?key=private-918"
    $preview=$inputList|& $cli @leading playlist-preview -
    if($LASTEXITCODE -or ($preview|ConvertFrom-Json).result.channels[0].name -ne 'Radio' -or ($preview -join '') -match 'private-918'){throw 'playlist CLI'}
    $batch=@($msgs[0],
      '{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"playlist_preview","arguments":{"text":"#EXTM3U\n#EXTINF:-1,Radio\nhttps://test.example/file?key=private-918"}}}',
      '{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"local_auto_summary","arguments":{"text":"test-4819"}}}')
    $responses=$batch|& $cli @leading mcp
    $reports=@($responses|ForEach-Object {$_|ConvertFrom-Json}|Sort-Object id)
    if($LASTEXITCODE -or !$reports[2].result.isError -or $reports[1].result.structuredContent.result.channels[0].name -ne 'Radio' -or ($responses -join '') -match '4819|private-918'){throw 'playlist MCP and automatic local model consent'}
    'PASS playlist CLI/MCP privacy, automatic model consent'|Add-Content $log
    # The task guides are static and must remain available with both AI switches off.
    $guides=@((Invoke-MtdlFixture @('actions')).actions)
    if($guides.Count -ne 26 -or @($guides.id|Sort-Object -Unique).Count -ne 26){throw 'action identifiers'}
    foreach($guide in $guides){
        if($guide.steps.Count -lt 2 -or @($guide.steps|Where-Object {[string]::IsNullOrWhiteSpace($_)}).Count){throw 'empty guide'}
    }
    $requests=@($msgs[0])
    $expected=@{}
    foreach($filter in 'Monitorwechsel','Boss Key','Boss Mode','Inactivity','Hidden hooks','File conflict','Note:','Wiederherstellungscode'){
        $matchesForGuide=@((Invoke-MtdlFixture @('actions',$filter)).actions)
        if($matchesForGuide.Count -ne 1 -or $matchesForGuide[0].id -notin $guides.id){throw "ambiguous guide: $filter ($($matchesForGuide.Count))"}
        $number=1+$requests.Count
        $expected[$number]=$matchesForGuide[0]
        $requests+=(@{jsonrpc='2.0';id=$number;method='tools/call';params=@{name='action_search';arguments=@{filter=$filter}}}|ConvertTo-Json -Depth 5 -Compress)
    }
    $responses=$requests| & $cli @leading mcp
    if($LASTEXITCODE -or @($responses).Count -ne 9){throw 'MCP guide count'}
    foreach($response in $responses){
        $entry=$response|ConvertFrom-Json
        if($entry.error -or $entry.result.isError){throw 'MCP action_search failed'}
        if($entry.id -eq 1){continue}
        $n=[int]$entry.id
        $hit=@($entry.result.structuredContent.result.actions)
        if(!$expected.ContainsKey($n) -or $hit.Count -ne 1 -or $hit[0].id -ne $expected[$n].id -or ($hit[0].steps -join "|") -cne ($expected[$n].steps -join "|")){throw 'MCP guide mismatch'}
        $expected.Remove($n)
    }
    if($expected.Count){throw 'missing MCP guide'}
    'PASS 26 guides and eight matching CLI/MCP lookups, both AI options disabled'|Add-Content $log
    "cards=0 sha=$((Get-FileHash .\multitunneldl-cli.dll).Hash)"|Add-Content $log
    return
}
$source=if($Case -in 'models','modelui'){'Models'}elseif($Case -in 'devices','monitors'){'Devices'}elseif($Case -eq 'ocr'){'Ocr'}elseif($Case -in 'reader','nvda','sapi','jaws'){'Narrator'}elseif($Case -eq 'speech'){'ReadAloud'}elseif($Case -eq 'tree'){'WindowsTree'}elseif($Case -in 'profile','startup'){'LocalProfile'}else{'DesktopAccess'}
if($env:MTDL_NATIVE_TEST_DPI -eq '1' -and $Case -in 'narrow','access'){$prefix+='-system'}
if($Case -in 'sapi','reader','nvda','jaws'){
    $env:MTDL_SECOND_READER=$null
    if($Case -eq 'sapi'){
        Copy-Item -LiteralPath 'C:\Tests\GuestReader.fixture.exe' -Destination $d -Force
        $env:MTDL_SECOND_READER='offline-voice'
    }elseif($Case -in 'nvda','jaws'){
        if($Case -eq 'jaws' -and $env:MTDL_GUEST_JAWS -ne 'local-clipboard'){throw 'Confirm an isolated guest clipboard before the JAWS check.'}
        $env:MTDL_SECOND_READER=$Case
    }
}
$env:MTDL_DISPLAY_CHECK=$Case
$env:NARROW='no'
$log="C:\LabOut\$prefix-$Case.txt"
if($log -match 'narrow'){$env:NARROW='yes'}
$env:MTDL_UIA_ISOLATED='1'
$ErrorActionPreference='Stop'
$ref=@('C:\Runtime\shared\Microsoft.NETCore.App\10.0.16','C:\Runtime\shared\Microsoft.WindowsDesktop.App\10.0.16')
$argsRef=@(foreach($base in $ref) {
 foreach($item in (Get-ChildItem -Path "$base\*.dll" -File)){
  if($item.Name -match '^(System\.|WindowsBase|Accessibility|Microsoft\.(CSharp|Win32|VisualBasic)|UIAutomation|Presentation(Core|Framework)\.dll|mscorlib|netstandard)' -and $item.Name -notmatch '(Native|\.ni\.)'){ '/r:'+$item.FullName }
 }
})
$argsRef += '/r:'+(Join-Path $d 'Core.dll')
[IO.File]::WriteAllLines("$d\refs.rsp",[string[]]$argsRef)
"cards=$($cards.Count) session=$([Diagnostics.Process]::GetCurrentProcess().SessionId)"|Out-File -Encoding utf8 $log
& $dot 'C:\Runtime\sdk\10.0.405\Roslyn\bincore\csc.dll' /nologo /debug:portable /nostdlib /target:exe /out:MultiTunnelDL.FixtureCli.dll '@refs.rsp' "C:\Tests\$source.fixture.cs" |Out-File -Encoding utf8 -Append $log
if($LASTEXITCODE){throw 'compile failed'}
$ErrorActionPreference='Continue'
if($Case -eq 'startup'){
    foreach($stage in 'pause','startup','other','link','retry','manual','allowed'){
        & $dot exec --runtimeconfig MultiTunnelDL.runtimeconfig.json @deps MultiTunnelDL.FixtureCli.dll $stage 2>&1|Out-File -Encoding utf8 -Append $log
        $rc=$LASTEXITCODE
        if($rc){break}
    }
}else{
    & $dot exec --runtimeconfig MultiTunnelDL.runtimeconfig.json @deps MultiTunnelDL.FixtureCli.dll 2>&1|Out-File -Encoding utf8 -Append $log
    $rc=$LASTEXITCODE
}
"exit=$rc desktop=$((Get-FileHash 'MultiTunnelDL.dll').Hash)" | Out-File -Encoding utf8 -Append $log
exit $rc
