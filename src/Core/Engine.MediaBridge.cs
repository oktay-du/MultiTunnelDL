using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record MediaBridgeRow(string Id,string Status,string Category,string Target,long Bytes,long? Total,
    string? MappedFile,string ImportStatus,bool DeleteAllowed=false);
public sealed record MediaBridgeQuery(string Target,string? LocalRoot=null,string? RemoteRoot=null);
public sealed record MediaBridgePage(MediaBridgeRow[] Queue,MediaBridgeRow[] History);
public sealed record MediaImportProof(string Target,string Source,string Destination,string Digest,long Size,long Modified,long DestinationModified);
public sealed record MediaImportRequest(string Target,string Destination,bool Confirm);
public sealed record MediaImportResult(string Id,string Target,string Status,long Bytes,string Sha256);
public sealed record MediaServiceStatus(string Kind,string? Version,bool HasKey,string[] Searches,int[] Categories,
    int? MaxResults,int? DefaultResults);

internal static partial class Services
{
    internal static async Task<MediaServiceStatus> CheckMediaService(Service service,HttpClient http,CancellationToken token)
    {
        var uri=Url(service.Url);
        if(!Local(uri) && uri.Scheme!="https")throw new FormatException(I18n.Diagnostic("External media services require HTTPS.", "4088e6224486"));
        if(service.Kind is "sonarr" or "radarr")
        {
            using var json=await JsonGet(http,Child(uri,"api/v3/system/status"),service.Secret,token);
            var product=String(json.RootElement,"appName");
            if(!string.Equals(product,service.Kind,StringComparison.OrdinalIgnoreCase) ||
                !System.Version.TryParse(String(json.RootElement,"version"),out var version))
                throw new IOException(I18n.Diagnostic("Product or version not recognized in the service response.", "9326712501f4"));
            return new(service.Kind,version.ToString(),service.Secret.Length>0,[],[],null,null);
        }
        if(service.Kind is not ("newznab" or "torznab"))throw new FormatException(I18n.Diagnostic("Sonarr, Radarr, Newznab or Torznab.", "cdc9e7324d11"));
        using var request=new HttpRequestMessage(HttpMethod.Get,Query(uri,("t","caps"),("apikey",service.Secret)));
        request.Options.Set(Transport.NoRedirect,true);
        using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
        var data=await NewznabBody(response,token);
        using var xml=XmlReader.Create(new MemoryStream(data),new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,
            XmlResolver=null,MaxCharactersInDocument=2_000_000});
        XElement root;
        try{root=XElement.Load(xml);}
        catch(XmlException){throw new IOException(I18n.Diagnostic("Invalid response of the indexer.", "4d0834c58ef1"));}
        if(root.Name.LocalName!="caps") throw new IOException(I18n.Diagnostic("The indexer does not report skills.", "c7085d6497db"));
        var limits=root.Elements().FirstOrDefault(e=>e.Name.LocalName=="limits");
        static int? Value(XElement? e,string key)=>int.TryParse(e?.Attribute(key)?.Value,out int n)&&n>0?n:null;
        var searches=root.Elements().Where(e=>e.Name.LocalName=="searching").SelectMany(e=>e.Elements())
            .Where(e=>e.Attribute("available")?.Value.ToLowerInvariant() is "yes" or "true" or "1")
            .Select(e=>e.Name.LocalName).Where(n=>n is "search" or "tv-search" or "movie-search" or "music-search" or "audio-search" or "book-search")
            .Distinct().ToArray();
        var categories=root.Elements().Where(e=>e.Name.LocalName=="categories").SelectMany(e=>e.Descendants())
            .Select(e=>Value(e,"id")).OfType<int>().Distinct().Order().Take(2048).ToArray();
        return new(service.Kind,null,service.Secret.Length>0,searches,categories,Value(limits,"max"),Value(limits,"default"));
    }
}

public sealed partial class Engine
{
    public Task<MediaServiceStatus> MediaServiceCheck(string name,CancellationToken token)
    {
        Service service=GetService(name);
        if(service.Kind is not ("sonarr" or "radarr" or "newznab" or "torznab"))throw new FormatException(I18n.Diagnostic("Unsupported media service.", "f9bd54738cc8"));
        var endpoint=Services.Url(service.Url);
        Task<MediaServiceStatus> Check()=>ThroughService(endpoint,(http,_,ct)=>Services.CheckMediaService(service,http,ct),token);
        return service.Kind is "newznab" or "torznab" ? WithIndexerLimit(service,endpoint,Check,token) : Check();
    }

    private static string? LibraryTarget(DownloadItem job)=>MediaType(job) switch{
        "episode"=>"sonarr","movie"=>"radarr","music"=>"lidarr",
        null when job.Status!="Finished"=>job.ContentCategory switch {
            ContentCategories.Television or ContentCategories.Anime=>"sonarr",ContentCategories.Movies=>"radarr",
            ContentCategories.Music=>"lidarr",_=>null
        },_=>null
    };

    public MediaBridgePage MediaBridge(MediaBridgeQuery query)
    {
        if(query.Target is not ("sonarr" or "radarr" or "lidarr"))throw new FormatException(I18n.Diagnostic("Choose Sonarr, Radarr or Lidarr.", "44aafbdedba4"));
        if((query.LocalRoot==null)!=(query.RemoteRoot==null))throw new FormatException(I18n.Diagnostic("Specify both paths of the assignment.", "860f343d285c"));
        string? local=null,remote=null;
        if(query.LocalRoot!=null)
        {
            local=LocalShareFiles.ValidatePath(query.LocalRoot);
            if(!Directory.Exists(local))throw new FormatException(I18n.Diagnostic("Select an existing local directory.", "6b568ad2b1e1"));
            remote=query.RemoteRoot!.Replace('\\','/');
            if(!(remote.StartsWith('/') || remote.Length>2 && char.IsAsciiLetter(remote[0]) && remote[1..3]==":/") ||
                remote.StartsWith("//") || remote.Any(char.IsControl) || remote.Split('/').Any(s=>s is ".." or ".") ||
                remote.Contains('?') || remote.Contains('#') || remote.Contains("://"))
                throw new FormatException(I18n.Diagnostic("Specify an absolute destination path without redirection.", "a48bff1b16ea"));
        }
        DownloadItem[] jobs;
        lock(gate)jobs=state.Jobs.Where(j=>LibraryTarget(j)==query.Target).Select(j=>j with{}).ToArray();
        List<MediaBridgeRow> queue=[],history=[];
        foreach(var item in jobs)
        {
            string? mapped=null;
            string status=TaskStatus(item);
            string receipt="pending";
            if(status=="finished" && (item.MediaReceipt!=null || local!=null))
            {
                try
                {
                    string file=LocalShareFiles.ValidatePath(item.File);
                    if(local!=null)
                    {
                        string relative=Path.GetRelativePath(local,file).Replace('\\','/');
                        if(!Path.IsPathRooted(relative) && !relative.Split('/').Any(part=>part is ".." or "."))
                            mapped=remote!.TrimEnd('/')+"/"+relative;
                    }
                    if(item.MediaReceipt is {} r)
                        receipt=r.Target==query.Target && file==r.Source && Unchanged(file,r.Modified,r.Size) &&
                            Unchanged(r.Destination,r.DestinationModified,r.Size)?"verified":"recheck";
                }
                catch(Exception e) when(e is IOException or FormatException or UnauthorizedAccessException or ArgumentException){receipt="recheck";}
            }
            string category=TaskCategory(item);
            if(category==ContentCategories.Unknown)
                category=query.Target switch{"radarr"=>ContentCategories.Movies,"sonarr"=>ContentCategories.Television,_=>ContentCategories.Music};
            var row=new MediaBridgeRow(item.Id,status,category,query.Target,item.Bytes,item.Total,mapped,receipt);
            (status is "waiting" or "running" or "paused"?queue:history).Add(row);
        }
        return new(queue.ToArray(),history.ToArray());
        static bool Unchanged(string file,long ticks,long bytes)
        {
            var info=new FileInfo(LocalShareFiles.ValidatePath(file));
            return info.Exists && info.Length==bytes && info.LastWriteTimeUtc.Ticks==ticks;
        }
    }

    public async Task<MediaImportResult> ConfirmMediaImport(string id,MediaImportRequest request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm explicitly for this order import verification.", "f2e13f13be87"));
        string source;
        long bytes;
        lock(gate)
        {
            var job=CompletedMediaJob(id);
            if(LibraryTarget(job)!=request.Target || request.Target is not ("sonarr" or "radarr" or "lidarr"))
                throw new FormatException(I18n.Diagnostic("The media type does not fit the goal.", "abd528f62b95"));
            source=job.File;
            bytes=job.Bytes;
        }
        await using var a=LocalShareFiles.Open(source);
        await using var b=LocalShareFiles.Open(request.Destination);
        if(a.Name.Equals(b.Name,StringComparison.OrdinalIgnoreCase) || a.Length==0 || a.Length!=b.Length || bytes>0 && bytes!=a.Length)
            throw new IOException(I18n.Diagnostic("Select your own, equally large target file.", "33b3fb0fe501"));
        var digest=await SHA256.HashDataAsync(a,token);
        var check=await SHA256.HashDataAsync(b,token);
        if(!digest.SequenceEqual(check))throw new IOException(I18n.Diagnostic("The destination file is not byte-like.", "76c7a33405c0"));
        var receipt=new MediaImportProof(request.Target,a.Name,b.Name,Convert.ToHexStringLower(digest),a.Length,
            File.GetLastWriteTimeUtc(a.Name).Ticks,File.GetLastWriteTimeUtc(b.Name).Ticks);
        lock(gate)
        {
            token.ThrowIfCancellationRequested();
            var job=CompletedMediaJob(id);
            if(job.File!=source || bytes!=job.Bytes || LibraryTarget(job)!=request.Target)
                throw new IOException(I18n.Diagnostic("The mandate has since been changed.", "7a26f97cacb7"));
            var previous=job.MediaReceipt;
            if(previous!=null && previous!=receipt && previous.Source==receipt.Source && previous.Destination!=receipt.Destination)
                throw new IOException(I18n.Diagnostic("Another import destination is already linked.", "56acf87d8ac2"));
            if(previous!=receipt)
            {
                job.MediaReceipt=receipt;
                try{SaveWithNotice(job,"imported");}
                catch{job.MediaReceipt=previous;throw;}
            }
            return new(id,request.Target,"verified",a.Length,receipt.Digest);
        }
    }
}
