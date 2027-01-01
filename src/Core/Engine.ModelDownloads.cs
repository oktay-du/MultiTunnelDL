using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record ModelProgress(long Bytes,long Total,string Phase);

public sealed class ModelAccessRequired(string repo):Exception(I18n.Diagnostic("Hugging Face requires a clearance or valid reading access.", "80fbe7a65eee"))
{
    public string Repository=>repo;
}

public sealed partial class Engine
{
    private static readonly SemaphoreSlim ModelInstallLock=new(1,1);

    internal RouteServiceChoice[] ModelRoutes()
    {
        lock(gate)
        {
            var list=DownloadCandidates().OfType<Profile>().Where(EligibleExternalProfile)
                .Select(p=>new RouteServiceChoice(p.Id,p.Name)).ToList();
            if(LauncherEnabled && state.Profiles.Find(p=>p.Id==state.Settings.LauncherVpnProfile) is {} launcher &&
                EligibleExternalProfile(launcher))list.Add(new(launcher.Id,launcher.Name));
            return list.DistinctBy(r=>r.Id).ToArray();
        }
    }

    public Task InstallTextModel(string id,string profileId,IProgress<ModelProgress>? progress,CancellationToken token,string? readToken=null)=>
        InstallTextModelCore(id,profileId,progress,token,readToken,false);

    // A specific, interactive package confirmation grants no permission to send AI requests.
    internal Task InstallConfirmedModel(string id,string profileId,IProgress<ModelProgress>? progress,CancellationToken token,string? readToken=null)=>
        InstallTextModelCore(id,profileId,progress,token,readToken,true);

    private async Task InstallTextModelCore(string id,string profileId,IProgress<ModelProgress>? progress,CancellationToken token,string? readToken,bool confirmed)
    {
        var model=GgufModels.SearchEditions().SingleOrDefault(x=>x.Id==id)??GgufModels.Edition(id);
        if(readToken!=null && (readToken.Length is <12 or >240 || !readToken.StartsWith("hf_",StringComparison.Ordinal) ||
           readToken.Any(ch=>!char.IsAsciiLetterOrDigit(ch) && ch!='_')))throw new FormatException(I18n.Diagnostic("Invalid format of Hugging Face Lesetoken.", "2dff800f3187"));
        if(OfflineTestGuard.IsSealed || LocalUsers.Locked)
            throw new NotSupportedException(I18n.Diagnostic("Model installation is locked in this session.", "49857a3abd2f"));
        AiPreferences.RequireLocal();
        if(!confirmed)AiPreferences.RequireOnline();
        if(!ModelRoutes().Any(p=>p.Id==profileId))throw new FormatException(I18n.Diagnostic("Select an available protected tunnel for the model.", "69b7edf84407"));
        if(!await ModelInstallLock.WaitAsync(0,token).ConfigureAwait(false))
            throw new IOException(I18n.Diagnostic("A model is already being set up.", "633c0766853f"));
        try
        {
            string root=Storage.Root;
            void Check()
            {
                token.ThrowIfCancellationRequested();
                if(LocalUsers.Locked || root!=Storage.Root || OfflineTestGuard.IsSealed)
                    throw new OperationCanceledException();
                if(!confirmed)AiPreferences.RequireOnline();
                AiPreferences.RequireLocal();
            }
            Check();
            progress?.Report(new(0,1,"Check Windows runtime"));
            bool studio=confirmed && AiPreferences.Load().UseUnsloth && !model.Embedding && model.Parts.Length==1;
            if(studio)await GgufModels.ProbeStudio(token).ConfigureAwait(false);
            bool runtimeMissing=(!studio || model.LocalConversion) && !await GgufModels.RuntimeReady(token).ConfigureAwait(false);
            bool convert=model.LocalConversion && !GgufModels.Present(model);
            var inputs=convert?GgufModels.OguzSources():model.Parts;
            string Target(ModelPart part)=>part==GgufModels.WindowsRuntime?Path.Combine(root,"model-"+part.File):
                convert?GgufModels.SourcePath(root,part):GgufModels.PathFor(model,part);
            ModelPart[] downloads=runtimeMissing?[GgufModels.WindowsRuntime,..inputs]:inputs;
            long total=downloads.Sum(x=>x.Bytes);
            long needed=(convert?model.Bytes:0)+(runtimeMissing?140_000_000:0);
            var drive=new DriveInfo(Path.GetPathRoot(root)!);
            foreach(var part in downloads)
            {
                string dest=Target(part);
                if(File.Exists(dest))continue;
                var partial=new FileInfo(dest+".part");
                needed+=part.Bytes-(partial.Exists && partial.Length<=part.Bytes?partial.Length:0);
            }
            if(drive.AvailableFreeSpace < needed+2L*1024*1024*1024)
                throw new FormatException($"{I18n.Diagnostic("Too little memory. At least", "e350ce2f4336")} {(needed+2147483648L)/1073741824d:N1} {I18n.Diagnostic("GiB free memory is required.", "e55e56886e6a")}");
            long offset=0;
            foreach(var part in downloads)
            {
                Check();
                bool runtime=part==GgufModels.WindowsRuntime;
                string path=Target(part);
                if(File.Exists(path))
                {
                    progress?.Report(new(offset,total,"Check existing file"));
                    await GgufModels.Validate(part,path,token).ConfigureAwait(false);
                }
                else
                {
                    if(model.LocalConversion && !convert && !runtime)throw new IOException(I18n.Diagnostic("Local file no longer exists.", "0fded1fc0020"));
                    await Download(part,path,runtime).ConfigureAwait(false);
                }
                if(runtime)
                {
                    Check();
                    progress?.Report(new(offset,total,"llama.cpp set up"));
                    await GgufModels.SetupRuntime(path,token).ConfigureAwait(false);
                    try{File.Delete(path);}catch(IOException){}
                }
                offset+=part.Bytes;
            }
            Check();
            if(convert)
            {
                await GgufModels.ConvertOguz(root,progress,token).ConfigureAwait(false);
                // Only the verified, pinned staging files for this conversion are eligible.
                foreach(var part in inputs)
                {
                    string input=Target(part);
                    try
                    {
                        var info=new FileInfo(input);
                        if(info.Exists && (info.Attributes&FileAttributes.ReparsePoint)==0 && info.Length==part.Bytes)
                            File.Delete(input);
                    }
                    catch(Exception e) when(e is IOException or UnauthorizedAccessException)
                    {
                        progress?.Report(new(1,1,"Original part could not be removed"));
                    }
                }
            }
            if(studio && AiPreferences.Load().UseUnsloth)
            {
                Check();
                progress?.Report(new(0,1,"Setting up in Unsloth Desktop"));
                await GgufModels.RegisterStudio(model,token).ConfigureAwait(false);
            }
            progress?.Report(new(1,1,"Package complete"));
            async Task Download(ModelPart part,string path,bool runtime)
            {
                string partial=path+".part";
                var source=new Uri(runtime?GgufModels.RuntimeSource+part.File:
                    $"https://huggingface.co/{model.Repository}/resolve/{model.Revision}/{part.File}");
                if(File.Exists(partial) && (File.GetAttributes(partial)&FileAttributes.ReparsePoint)!=0)
                    throw new IOException(I18n.Diagnostic("Linked partial file not allowed.", "1c729bab3905"));
                async Task<bool> Fetch(HttpClient client,CancellationToken ct)
                {
                    await using var output=new FileStream(partial,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.Read,
                        128*1024,FileOptions.Asynchronous|FileOptions.SequentialScan);
                    if(output.Length==part.Bytes)return true;
                    if(output.Length>part.Bytes)throw new InvalidDataException(I18n.Diagnostic("Invalid size of the subfile.", "611b542dc6d5"));
                    output.Position=output.Length;
                    var url=source;
                    for(int redirects=0;redirects<=5;redirects++)
                    {
                        Check();
                        if(!ModelHost(url,runtime))throw new IOException(I18n.Diagnostic("Forwarding is not part of the model provider.", "cf46d4fda3c6"));
                        using var request=new HttpRequestMessage(HttpMethod.Get,url);
                        // A token is transient. Only the exact initial Hugging Face request can carry it.
                        if(!runtime && readToken!=null && redirects==0 && url==source && url.IdnHost=="huggingface.co")
                            request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",readToken);
                        request.Options.Set(Transport.NoRedirect,true);
                        request.Options.Set(Transport.BuiltinDownload,true);
                        if(output.Position>0)request.Headers.Range=new RangeHeaderValue(output.Position,null);
                        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
                        if((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is Uri next)
                        {
                            url=new Uri(url,next);
                            continue;
                        }
                        if(!runtime && url.IdnHost=="huggingface.co" &&
                           response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                            throw new ModelAccessRequired(model.Repository);
                        if(response.StatusCode==HttpStatusCode.PartialContent)
                        {
                            var range=response.Content.Headers.ContentRange;
                            if(range?.From!=output.Position || range.Length!=part.Bytes || range.To!=part.Bytes-1)
                                throw new IOException(I18n.Diagnostic("The server sent an inappropriate file area.", "c3ce85045fa7"));
                        }
                        else if(response.StatusCode==HttpStatusCode.OK){output.SetLength(0);output.Position=0;}
                        else throw new IOException($"{I18n.Diagnostic("Model Server Responds with HTTP", "3d2dc51b986e")} {(int)response.StatusCode}.");
                        if(response.Content.Headers.ContentLength is long length && length!=part.Bytes-output.Position)
                            throw new IOException(I18n.Diagnostic("The file size differs from the catalogue.", "25dc9f9623af"));
                        await using var input=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                        byte[] buffer=new byte[256*1024];
                        long previous=0;
                        while(true)
                        {
                            int count=await input.ReadAsync(buffer,ct).ConfigureAwait(false);
                            if(count==0)break;
                            if(output.Position+count>part.Bytes)throw new IOException(I18n.Diagnostic("The package is bigger than announced.", "2dc4aa4016a5"));
                            await output.WriteAsync(buffer.AsMemory(0,count),ct).ConfigureAwait(false);
                            if(Environment.TickCount64-previous>=350)
                            {
                                Check();
                                previous=Environment.TickCount64;
                                progress?.Report(new(offset+output.Position,total,runtime?"llama.cpp laden":"Downloading · "+part.File));
                            }
                        }
                        await output.FlushAsync(ct).ConfigureAwait(false);
                        if(output.Length!=part.Bytes)throw new IOException(I18n.Diagnostic("Download interrupted. Start again to resume.", "7c33edc7bf5d"));
                        return true;
                    }
                    throw new IOException(I18n.Diagnostic("Too many redirects.", "2b336a3b4c74"));
                }

                bool useDownloadRoute;
                lock(gate)useDownloadRoute=profileId!=state.Settings.LauncherVpnProfile;
                await ThroughService(source,(http,_,ct)=>Fetch(http,ct),token,profileId,TimeSpan.FromHours(12),jobRoute:useDownloadRoute,
                    captureConfiguration:(p,_)=>{
                        if(p==null || p.Id!=profileId || !EligibleExternalProfile(p))throw new IOException(I18n.Diagnostic("The model tunnel is no longer available.", "56fce015682c"));
                    },
                    protectedOperation:(t,ct)=>Fetch(t.Client,ct)).ConfigureAwait(false);
                Check();
                progress?.Report(new(offset+part.Bytes,total,"Testing SHA-256"));
                try {await GgufModels.Validate(part,partial,token).ConfigureAwait(false);}
                catch(InvalidDataException){File.Delete(partial);throw;}
                Check();
                File.Move(partial,path,false);
            }
        }
        finally{ModelInstallLock.Release();}
    }

    private static bool ModelHost(Uri uri,bool runtime)
    {
        string host=uri.IdnHost;
        return uri.Scheme=="https" && uri.IsDefaultPort && uri.UserInfo.Length==0 && uri.Fragment.Length==0 &&
            (runtime?host is "github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com":
            host=="huggingface.co" || host.EndsWith(".huggingface.co",StringComparison.OrdinalIgnoreCase) ||
             host.EndsWith(".hf.co",StringComparison.OrdinalIgnoreCase) || host.EndsWith(".xethub.hf.co",StringComparison.OrdinalIgnoreCase));
    }
}
