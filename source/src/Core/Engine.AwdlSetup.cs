namespace MultiTunnelDL.Core;

public sealed record AwdlSetupView(string Version,string Name,string Url,string Sha256,string Documentation,string Releases,
    string? Job=null,string? JobStatus=null,bool InstallerReady=false);
public sealed record AwdlSetupRequest(bool Confirm=false);
public sealed record AwdlWaitRequest(int Seconds=60,bool Confirm=false);
public sealed record AwdlWaitResult(string State,LocalLinkAdapter[] Interfaces,AwdlProviderStatus Provider);
public sealed record AwdlInstallerFile(string Path,string Sha256);

public sealed partial class Engine
{
    private const string AwdlVersion="3.6.0",
        AwdlInstallerName="nekodrop-3.6.0-setup.exe",
        AwdlInstallerUrl="https://github.com/zheznanohana/nekodrop/releases/download/v3.6.0/nekodrop-3.6.0-setup.exe",
        AwdlInstallerSha256="c39508fd94f5729cd441404588de46e0bf08ba5798bc847396500d843a97a717";
    private DownloadItem? AwdlInstallerJob()=>state.Jobs.FirstOrDefault(item=>item.Url.Equals(AwdlInstallerUrl,StringComparison.Ordinal));
    public AwdlSetupView AwdlSetup()
    {
        TvLibrary.Require();
        lock(gate)
        {
            var job=AwdlInstallerJob();
            return new(AwdlVersion,AwdlInstallerName,AwdlInstallerUrl,AwdlInstallerSha256,
                "https://github.com/zheznanohana/nekodrop/blob/main/docs/COMPATIBILITY.md",
                "https://github.com/zheznanohana/nekodrop/releases/tag/v3.6.0",job?.Id,job?.Status,
                job is {Status:"Finished"}&&job.Checksum?.Matches==true&&job.Checksum.Digest.Equals(AwdlInstallerSha256,StringComparison.OrdinalIgnoreCase));
        }
    }
    public object QueueAwdlInstaller(AwdlSetupRequest request)
    {
        TvLibrary.Require();
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the official AWDL installer for download.", "22a3a403fa8e"));
        lock(gate)
        {
            if(AwdlInstallerJob() is {} existing)
            {
                if(!string.Equals(existing.ExpectedChecksum,"SHA256:"+AwdlInstallerSha256,StringComparison.OrdinalIgnoreCase))
                    SetTaskChecksum(existing.Id,"SHA256:"+AwdlInstallerSha256);
                return new{added=Array.Empty<string>(),duplicates=1,job=existing.Id};
            }
            return Enqueue([AwdlInstallerUrl],null,searchSource:"NekoDrop AWDL",expectedChecksum:"SHA256:"+AwdlInstallerSha256);
        }
    }
    public async Task<AwdlInstallerFile> VerifyAwdlInstaller(AwdlSetupRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the local installation file.", "041bb820e13c"));
        string id,path;
        lock(gate)
        {
            var job=AwdlInstallerJob()??throw new IOException(I18n.Diagnostic("The AWDL installer has not been loaded yet.", "961e540c1f7c"));
            if(job.Status!="Finished"||!Path.IsPathFullyQualified(job.File)||!File.Exists(job.File))
                throw new IOException(I18n.Diagnostic("The AWDL installer is not yet fully downloaded.", "8d8602c919a6"));
            id=job.Id;path=LocalShareFiles.ValidatePath(job.File);
            if(!string.Equals(job.ExpectedChecksum,"SHA256:"+AwdlInstallerSha256,StringComparison.OrdinalIgnoreCase))
                SetTaskChecksum(id,"SHA256:"+AwdlInstallerSha256);
        }
        var checksum=await CheckTaskChecksum(id,token).ConfigureAwait(false);
        if(checksum.Matches!=true||!checksum.Digest.Equals(AwdlInstallerSha256,StringComparison.OrdinalIgnoreCase))
            throw new IOException(I18n.Diagnostic("The installation file does not match the published SHA-256 checksum.", "de511a1a8071"));
        lock(gate)
            if(AwdlInstallerJob() is not {} current||current.Id!=id||current.File!=path||current.Status!="Finished")
                throw new IOException(I18n.Diagnostic("The installation file was changed during the check.", "69efa9fa7364"));
        return new(path,checksum.Digest);
    }
    public async Task<AwdlWaitResult> WaitAwdl(AwdlWaitRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm||request.Seconds is <3 or >120)
            throw new FormatException(I18n.Diagnostic("Confirm the waiting for an existing AWDL radio adapter.", "fb14dd3003c4"));
        string profile=Storage.Root;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(request.Seconds));
        AwdlProviderStatus provider=new("NekoDrop","unknown");
        try
        {
            while(!timeout.IsCancellationRequested)
            {
                TvLibrary.Require(profile);
                var interfaces=LocalLink.Adapters().Where(NativeAwdlProvider.IsLink).ToArray();
                provider=await NativeAwdlProvider.ReadStatus(timeout.Token).ConfigureAwait(false);
                if(interfaces.Length>0)return new("ready",interfaces,provider);
                await Task.Delay(750,timeout.Token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException)when(!token.IsCancellationRequested&&!lifetime.IsCancellationRequested){}
        token.ThrowIfCancellationRequested();TvLibrary.Require(profile);
        return new("waiting",[],provider);
    }
}
