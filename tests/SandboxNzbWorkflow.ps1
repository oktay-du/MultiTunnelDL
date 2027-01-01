$ErrorActionPreference='Stop'
# Guest-only. Read-only mounts: C:\Code = src\Core, C:\Runtime = dotnet SDK, C:\Prod = dist\Windows.
# C:\LabOut holds test results. C:\LabIn contains the workflow-only.txt marker and no credentials.
if($env:COMPUTERNAME -ne '57E5E855-8630-4' -or $env:USERNAME -ne ($env:COMPUTERNAME+'$')){throw 'context'}
if(!(Test-Path C:\LabIn\workflow-only.txt) -or (Test-Path C:\LabIn\sealed.bin) -or !(Test-Path C:\LabOut\guest.txt)){throw 'Missing test-only sandbox'}
if([Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces() | Where-Object { $_.NetworkInterfaceType -ne 'Loopback' -and $_.OperationalStatus -eq 'Up' }){throw 'Networking must be disabled'}
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1'
$env:DOTNET_NOLOGO='1'
$env:DOTNET_ROOT='C:\Runtime'
[void][IO.Directory]::CreateDirectory('C:\mt')
Set-Location C:\mt
if(!(Test-Path C:\mt\dist\Windows\Core.dll)){[void][IO.Directory]::CreateDirectory('C:\mt\dist\Windows');foreach($f in 'Core.dll','multitunneldl-api.dll','Jint.dll','Acornima.dll','SharpCompress.dll','sing-box.exe'){Copy-Item -LiteralPath "C:\Prod\$f" -Destination C:\mt\dist\Windows}}
Set-Location C:\mt\dist\Windows
'{"runtimeOptions":{"tfm":"net10.0","framework":{"name":"Microsoft.NETCore.App","version":"10.0.0"}}}'|Set-Content -Encoding ascii .\MultiTunnelDL.FixtureCli.runtimeconfig.json
# The private test core uses a single in-memory leaf for news.fixture.invalid. No certificate store access.
$refs=Get-ChildItem C:\Runtime\packs\Microsoft.NETCore.App.Ref\10.0.15\ref\net10.0\*.dll,C:\Runtime\packs\Microsoft.AspNetCore.App.Ref\10.0.15\ref\net10.0\*.dll,C:\mt\dist\Windows\Jint.dll,C:\mt\dist\Windows\SharpCompress.dll,C:\mt\dist\Windows\Acornima.dll | ForEach-Object { '/r:'+$_.FullName }
$harness=@((Join-Path $PSScriptRoot 'SandboxNzbWorkflow.Lab.cs'))
$src=@()
$transport=[IO.File]::ReadAllText('C:\Code\Transport.cs')
$anchor='if (host is not null) options.TargetHost = host;'
if(!$transport.Contains($anchor)){throw 'source'}
$code=$transport.Replace($anchor,$anchor+'
        if (host == "news.fixture.invalid" && GuestTest.Leaf is { } leaf)
        {
            options.CertificateChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            options.CertificateChainPolicy.CustomTrustStore.Add(leaf);
        }')
[IO.File]::WriteAllText('C:\mt\dist\Windows\Transport.fixture.cs',$code)
$src += @(Get-ChildItem 'C:\Code\*.cs' |Where-Object Name -ne 'Transport.cs'|ForEach-Object FullName)
$src += @('C:\mt\dist\Windows\Transport.fixture.cs','C:\Code\obj\Release\net10.0-windows\Core.GlobalUsings.g.cs')
$src += @(Get-ChildItem C:\Runtime\packs\Microsoft.NETCore.App.Ref\10.0.15\analyzers\dotnet\cs\*.dll |ForEach-Object {'/analyzer:'+$_.FullName})
[xml]$project=Get-Content C:\Code\Core.csproj
$src += @($project.Project.ItemGroup.EmbeddedResource|ForEach-Object {'/resource:C:\Code\'+$_.Include+','+$_.LogicalName})
$src+='C:\Code\obj\Release\net10.0-windows\Core.AssemblyInfo.cs'
'internal static class GuestTest { internal static System.Security.Cryptography.X509Certificates.X509Certificate2? Leaf; }' | Set-Content -Encoding ascii .\Guest.cs
$src+='C:\mt\dist\Windows\Guest.cs'
($refs + $src) | Set-Content -Encoding ascii .\csc.rsp
& 'C:\Runtime\dotnet.exe' C:\Runtime\sdk\10.0.404\Roslyn\bincore\csc.dll /nologo /nostdlib /langversion:preview /nullable:enable /debug:portable /target:library /optimize+ /out:WorkflowCore.dll '@csc.rsp' 2>&1 | Out-File 'C:\LabOut\compile.log' -Encoding utf8
if($LASTEXITCODE){exit $LASTEXITCODE}
($refs + $harness + '/r:C:\mt\dist\Windows\WorkflowCore.dll')|Set-Content -Encoding ascii .\harness.rsp
& 'C:\Runtime\dotnet.exe' C:\Runtime\sdk\10.0.404\Roslyn\bincore\csc.dll /nologo /nostdlib /langversion:preview /nullable:enable /debug:portable /target:exe /out:MultiTunnelDL.FixtureCli.dll '@harness.rsp' 2>&1 | Out-File 'C:\LabOut\compile.log' -Append -Encoding utf8
if($LASTEXITCODE){exit $LASTEXITCODE}
& 'C:\Runtime\dotnet.exe' .\MultiTunnelDL.FixtureCli.dll
exit $LASTEXITCODE
