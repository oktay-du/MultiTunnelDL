namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    public async Task<IpaPackageInfo> InspectIpa(IpaInspectRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(!request.Confirm||string.IsNullOrWhiteSpace(request.Path)==string.IsNullOrWhiteSpace(request.Job))
            throw new FormatException(I18n.Diagnostic("Confirm a single local IPA file or a finished download.", "e3a8d064ced3"));
        string root=Storage.Root,path;
        if(request.Job is {Length:>0})
        {
            lock(gate)
            {
                var job=state.Jobs.FirstOrDefault(item=>item.Id==request.Job&&item.Status=="Finished")??
                    throw new FormatException(I18n.Diagnostic("Select a ready-made IPA download.", "4e82ce54fe49"));
                path=job.File;
            }
        }
        else path=request.Path!;
        path=LocalShareFiles.ValidatePath(path);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        var result=await IpaPackage.Inspect(path,stop.Token).ConfigureAwait(false);
        TvLibrary.Require(root);
        return result;
    }
    public object QueueIpa(IpaDownloadRequest request)
    {
        TvLibrary.Require();
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the selected IPA download address.", "b7d6ead6aee9"));
        var url=WebUrl(request.Url);
        if(url.Scheme!="https"||url.UserInfo!=""||url.Fragment!="")
            throw new FormatException(I18n.Diagnostic("Specify an HTTPS download address of the app package without embedded access data.", "ba639e4872e9"));
        string? checksum=null;
        if(!string.IsNullOrWhiteSpace(request.Sha256))
        {
            if(request.Sha256.Length!=64||!request.Sha256.All(char.IsAsciiHexDigit))throw new FormatException("Enter 64 hexadecimal SHA-256 characters.");
            checksum="SHA256:"+request.Sha256;
        }
        return Enqueue([url.AbsoluteUri],null,searchSource:"Apple App Package",expectedChecksum:checksum);
    }
    public async Task<IpaExportResult> ExportIpa(IpaExportRequest request,CancellationToken token)
    {
        TvLibrary.Require();
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the verified IPA file and its local destination folder.", "594518f74885"));
        string root=Storage.Root;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
        return await IpaPackage.Export(request,()=>!LocalUsers.Locked&&Storage.Root==root&&!lifetime.IsCancellationRequested,stop.Token).ConfigureAwait(false);
    }
}
