using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record SubsonicDownloadRequest(string Name,string Revision,string Row,string Directory,string? Route=null,
    long MaximumBytes=2147483648,bool Confirm=false);
public sealed record SubsonicDownloadStop(string Id,bool Confirm=false);

public sealed partial class Engine
{
    private sealed class SubsonicDownloadOperation(string id,CancellationTokenSource stop)
    {
        internal readonly string Id=id;
        internal readonly CancellationTokenSource Stop=stop;
        internal Task? Work;
    }
    private SubsonicDownloadOperation? subsonicDownload;
    private PrivateMediaDownloadStatus subsonicDownloadStatus=new();
    public PrivateMediaDownloadStatus SubsonicDownloadCurrent(){TvLibrary.Require();lock(gate)return subsonicDownloadStatus;}
    private static string SubsonicFileName(SubsonicRow row)
    {
        string format=(row.Format??"").Trim().ToLowerInvariant();
        if(format is not ("mp3" or "flac" or "wav" or "ogg" or "opus" or "m4a" or "m4b" or "aac" or "alac" or "aif" or "aiff" or "wma" or "ape" or "dsf"))
            throw new FormatException(I18n.Diagnostic("The music server does not report a supported original file extension.", "32833a886af0"));
        string name=row.Title;
        foreach(char character in Path.GetInvalidFileNameChars())name=name.Replace(character,'_');
        name=name.Trim().TrimEnd('.');
        if(name.Length==0)name="Music titles";
        return LocalSendProtocol.FileName(name[..Math.Min(name.Length,150)]+"."+format);
    }
    public PrivateMediaDownloadStatus StartSubsonicDownload(SubsonicDownloadRequest request)
    {
        TvLibrary.Require();
        if(offlineFixture||!request.Confirm||request.MaximumBytes is <1 or >1099511627776L)
            throw new FormatException(I18n.Diagnostic("Confirm the music file retrieval and the maximum size.", "10d44fc06add"));
        RequireNetworkAction("https","fetch");
        lock(gate)
        {
            var entry=ReviewedSubsonic(request.Name,request.Revision,request.Route);
            var row=SubsonicTarget(entry.Page,request.Row);
            if(row.Kind!="audio"&&!(row.Kind=="episode"&&row.StreamId!=null))throw new FormatException(I18n.Diagnostic("Select a music track or an available podcast episode.", "5c7792c24fca"));
            string directory=LocalShareFiles.ValidateLocalOutputDirectory(request.Directory),name=SubsonicFileName(row);
            long space=row.Bytes is >0?row.Bytes.Value:Math.Min(request.MaximumBytes,32*1024*1024L);
            if(row.Bytes>request.MaximumBytes||!Directory.Exists(directory)||new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<space)
                throw new IOException(I18n.Diagnostic("The music file exceeds the limit or the destination folder is not available.", "791dbae465db"));
            if(subsonicDownload!=null)throw new IOException(I18n.Diagnostic("A music server download is already running.", "e34b907959b1"));
            var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);stop.CancelAfter(TimeSpan.FromHours(4));
            var operation=new SubsonicDownloadOperation(Guid.NewGuid().ToString("N"),stop);subsonicDownload=operation;
            subsonicDownloadStatus=new(operation.Id,"connecting",entry.Service.Name,name);
            operation.Work=Task.Run(()=>RunSubsonicDownload(operation,entry,row,directory,name,request.MaximumBytes));
            return subsonicDownloadStatus;
        }
    }
    private async Task RunSubsonicDownload(SubsonicDownloadOperation operation,SubsonicEntry entry,SubsonicRow row,string directory,string name,long maximum)
    {
        string staging=Path.Combine(directory,".mtdl-subsonic-"+operation.Id+".part");
        var token=operation.Stop.Token;string state="failed";string? issue=null;
        bool Allowed()
        {
            if(token.IsCancellationRequested||LocalUsers.Locked||Storage.Root!=entry.Profile||!AllowsNetworkAction("https","fetch"))return false;
            try
            {
                if(GetService(entry.Service.Name)!=entry.Service||!LocalTheaterTransport.BindingAvailable(entry.Service))return false;
                if(TheaterConnection(entry.Service)=="Protected tunnel")
                {
                    lock(gate)return DownloadCandidates().Any(profile=>profile!=null&&profile.Id==entry.Request.Route&&profile.Enabled&&!profile.TorrentOnly&&profile.Type!="tor");
                }
                return true;
            }
            catch(Exception error)when(error is FormatException or IOException){return false;}
        }
        try
        {
            if(!Allowed()||LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory)throw new IOException(I18n.Diagnostic("Music file retrieval has been revoked.", "015c6a48b89e"));
            var result=await WithCinema(entry.Service,entry.Request.Route,token,(client,ct)=>client.SubsonicDownload(row,entry.Request.Parent,staging,maximum,Allowed,
                (bytes,total)=>
                {
                    lock(gate)if(subsonicDownload==operation)subsonicDownloadStatus=subsonicDownloadStatus with{State="downloading",Bytes=bytes,Total=total};
                },ct),TimeSpan.FromHours(4)).ConfigureAwait(false);
            if(!Allowed())throw new IOException(I18n.Diagnostic("Music file retrieval has been revoked.", "015c6a48b89e"));
            _=PublishPrivateReceivedFile(entry.Profile,directory,staging,new(operation.Id,name,result.Bytes,LocalSendProtocol.FileType(name),null),
                result.Hash,null,"subsonic",entry.Service.Name,token);
            state="completed";
        }
        catch(OperationCanceledException){state="cancelled";issue="Music Server download has been terminated.";}
        catch(Exception error)when(error is not OutOfMemoryException)
        {issue=error is IOException or FormatException&&!error.Message.Contains("://",StringComparison.Ordinal)?TvLibrary.Title(error.Message,180):"Music Server download failed.";}
        finally
        {
            try{if(File.Exists(staging))File.Delete(staging);}catch(IOException){}catch(UnauthorizedAccessException){}
            lock(gate)if(subsonicDownload==operation)
            {
                subsonicDownloadStatus=subsonicDownloadStatus with{State=state,Issue=issue};subsonicDownload=null;
            }
            operation.Stop.Dispose();
        }
    }
    public bool StopSubsonicDownload(SubsonicDownloadStop request)
    {
        TvLibrary.Require();if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Cancel Music Server Download.", "bdca6c83c548"));
        SubsonicDownloadOperation? operation;lock(gate)operation=subsonicDownload?.Id==request.Id?subsonicDownload:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    private async Task FinishSubsonic()
    {
        Task? download;lock(gate)download=subsonicDownload?.Work;
        if(download!=null)await download.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await subsonicMutations.WaitAsync().ConfigureAwait(false);
        try{lock(gate)subsonicPages.Clear();}finally{subsonicMutations.Release();}
    }
    private sealed partial class CinemaClient
    {
        internal async Task<(long Bytes,string Hash)> SubsonicDownload(SubsonicRow reviewed,string? parent,string staging,long maximum,
            Func<bool> allowed,Action<long,long?> progress,CancellationToken token)
        {
            if(!allowed())throw new IOException(I18n.Diagnostic("Music Server release has been revoked.", "0e5cf0dee225"));
            SubsonicRow? actual;
            if(reviewed.Kind=="episode")
            {
                var podcasts=await SubsonicCall("getPodcasts",token,("id",SubsonicId(parent)),("includeEpisodes","true")).ConfigureAwait(false);
                var episode=Rows(Field(Field(podcasts,"podcasts"),"channel")).SelectMany(channel=>Rows(Field(channel,"episode")))
                    .FirstOrDefault(item=>SubsonicRaw(item,"id")==reviewed.Id);
                actual=SubsonicRowOf(episode,"episode",reviewed.Ordinal);
            }
            else
            {
                var song=await SubsonicCall("getSong",token,("id",reviewed.Id)).ConfigureAwait(false);
                actual=SubsonicRowOf(Field(song,"song"),"audio",reviewed.Ordinal);
            }
            if(actual==null||actual.Id!=reviewed.Id||actual.StreamId!=reviewed.StreamId||
                actual.Title!=reviewed.Title||actual.Format!=reviewed.Format||actual.Bytes!=reviewed.Bytes||actual.DurationSeconds!=reviewed.DurationSeconds)
                throw new IOException(I18n.Diagnostic("The confirmed original music file has been changed.", "09dc89acae26"));
            using var request=new HttpRequestMessage(HttpMethod.Get,SubsonicAddress("download",[("id",actual.StreamId??actual.Id)]));
            request.Options.Set(Transport.NoRedirect,true);request.Options.Set(Transport.BuiltinDownload,true);
            request.Headers.TryAddWithoutValidation("Accept-Encoding","identity");
            using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            if(!response.IsSuccessStatusCode)throw new IOException($"{I18n.Diagnostic("Music Server File Retrieval Replies with HTTP", "ced8914a0716")} {(int)response.StatusCode}.");
            string mime=response.Content.Headers.ContentType?.MediaType??"";
            long? total=response.Content.Headers.ContentLength??actual.Bytes;
            if(!mime.StartsWith("audio/",StringComparison.OrdinalIgnoreCase)&&mime is not ("application/octet-stream" or "application/ogg" or "application/x-flac")||
                response.Content.Headers.ContentEncoding.Any(value=>!value.Equals("identity",StringComparison.OrdinalIgnoreCase))||
                total>maximum||total is <=0||actual.Bytes is >0&&total!=actual.Bytes)
                throw new IOException(I18n.Diagnostic("The music server does not provide a suitable original music file.", "65fbcf8253ae"));
            var drive=new DriveInfo(Path.GetPathRoot(staging)!);
            if(total.HasValue&&drive.AvailableFreeSpace<total.Value)throw new IOException(I18n.Diagnostic("Too little free memory for the music file.", "9c25a739fda2"));
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var input=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using var output=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous);
            byte[] buffer=new byte[65536];long bytes=0,nextSpace=0;
            while(true)
            {
                if(!allowed())throw new IOException(I18n.Diagnostic("Music file retrieval has been revoked.", "015c6a48b89e"));
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(30));
                int read=await input.ReadAsync(buffer.AsMemory(),timeout.Token).ConfigureAwait(false);
                if(read==0)break;
                bytes+=read;
                if(bytes>maximum||total.HasValue&&bytes>total.Value)throw new IOException(I18n.Diagnostic("Music file exceeds the confirmed limit.", "b60f0f87911a"));
                if(bytes>=nextSpace)
                {
                    if(drive.AvailableFreeSpace<Math.Max(read,Math.Min(1048576,maximum-bytes+read)))
                        throw new IOException(I18n.Diagnostic("Too little free memory for the music file.", "9c25a739fda2"));
                    nextSpace=bytes+1048576;
                }
                await output.WriteAsync(buffer.AsMemory(0,read),token).ConfigureAwait(false);hash.AppendData(buffer.AsSpan(0,read));progress(bytes,total);
            }
            if(bytes==0||total.HasValue&&bytes!=total.Value)throw new IOException(I18n.Diagnostic("The music file is incomplete.", "7c9858cc2b10"));
            await output.FlushAsync(token).ConfigureAwait(false);output.Flush(true);
            return(bytes,Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
        }
    }
}
