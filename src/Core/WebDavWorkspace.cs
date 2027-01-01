using System.Net;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

public sealed record WebDavStagedFile(string Id,string Name,long Bytes,string Sha256,string Revision,bool Locked=false);
public sealed record WebDavPublish(string Id,string Upload,string Revision,bool Confirm=false);
public sealed record WebDavStagedTree(string Name,string Revision,long Bytes,StagedFolderFile[] Files,string LocalTarget,bool Locked=false);
public sealed record WebDavPublishTree(string Id,string Name,string Revision,bool Confirm=false);

// Extended WebDAV writes operate in an isolated catalog under /incoming.
// The original shared files and completed downloads are immutable; a complete
// staged file becomes a download only through explicit local publication.
internal sealed partial class WebDavWorkspace:IDisposable
{
    internal sealed record Response(int Code,byte[]? Body=null,string? Mime=null,Dictionary<string,string>? Headers=null);
    private sealed record Stage(string Id,string Name,string File,long Bytes,string Hash,long Modified,string Sample,bool RetainOnDispose=false)
    {
        internal WebDavLocalEntry Entry=>new(Name,File,false,Bytes,Modified,Sample,"\""+Hash+"\"");
        internal WebDavStagedFile View=>new(Id,Name,Bytes,Hash,Id+"-"+Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Name+"|"+Hash))));
    }
    private readonly object gate;
    private readonly Dictionary<string,WebDavLocalEntry> entries;
    private readonly Dictionary<string,Stage> stages=new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> folders=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,long> owned=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,Dictionary<XName,XElement>> properties=new(StringComparer.OrdinalIgnoreCase);
    private readonly string directory;
    private readonly IPAddress address;
    private readonly int port;
    private readonly long maximum;
    private readonly Func<bool> allowed;
    private readonly Action<long> received;
    private readonly WebDavLocks locks;
    private long charged;
    private static readonly XNamespace D=WebDavProtocol.Dav;
    internal WebDavWorkspace(object gate,Dictionary<string,WebDavLocalEntry> entries,string directory,long maximum,IPAddress address,int port,
        DateTimeOffset until,Func<bool> allowed,Action<long> received)
    {
        this.gate=gate;this.entries=entries;this.directory=directory;this.maximum=maximum;this.address=address;this.port=port;
        this.allowed=allowed;this.received=received;
        locks=new(gate,Entry,Resource,until);
    }
    internal WebDavStagedFile[] Staged()
    {lock(gate)return stages.Values.OrderBy(stage=>stage.Name).Select(stage=>stage.View with{
        Locked=StagedFolderPublisher.PackageRoot(stage.Name)!=null||!locks.Allows(stage.Name,false,new HashSet<string>())}).ToArray();}
    internal int LockCount=>locks.Count;
    internal bool Conditions(string path,AirDropHttp.Head head)=>locks.Evaluate(path,head.Header("If")).Valid;
    private WebDavLocalEntry? Entry(string name){lock(gate)return entries.GetValueOrDefault(name);}
    internal static bool Inside(string name)=>name.Equals("incoming",StringComparison.OrdinalIgnoreCase)||name.StartsWith("incoming/",StringComparison.OrdinalIgnoreCase);
    private bool Mutable(string name)=>stages.ContainsKey(name)||folders.Contains(name);
    private bool ParentAvailable(string name)=>Entry(WebDavProtocol.Parent(name)) is {Directory:true}&&Inside(WebDavProtocol.Parent(name));
    private bool Target(string name)
    {
        if(!Inside(name)||name.Equals("incoming",StringComparison.OrdinalIgnoreCase)||!ParentAvailable(name))return false;
        var reserved=name.Split('/').Where(part=>part.StartsWith(".mtdl-",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(reserved.Length==0)return true;
        if(reserved.Length!=1||!StagedFolderPublisher.TemporarySegment(reserved[0]))return false;
        string? package=StagedFolderPublisher.PackageRoot(name);
        return package==name||package!=null&&folders.Contains(package);
    }
    private string Resource(string raw)
    {
        if(raw.StartsWith('/')&&!raw.StartsWith("//",StringComparison.Ordinal))return WebDavProtocol.PathName(raw);
        if(!Uri.TryCreate(raw,UriKind.Absolute,out var uri)||uri.Scheme!="https"||uri.Port!=port||uri.UserInfo!=""||uri.Query!=""||uri.Fragment!=""||
            !IPAddress.TryParse(uri.IdnHost.Trim('[',']').Replace("%25","%",StringComparison.Ordinal),out var ip)||
            !ip.GetAddressBytes().AsSpan().SequenceEqual(address.GetAddressBytes()))
            throw new FormatException(I18n.Diagnostic("WebDAV destination address changes the confirmed release.", "e37611de1c1f"));
        return WebDavProtocol.PathName(uri.AbsolutePath);
    }
    private void Require(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!allowed()||LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory||!Directory.Exists(directory))
            throw new IOException(I18n.Diagnostic("WebDAV Writing Area has been terminated or changed.", "6882890285ac"));
    }
    private void Reserve(long bytes)
    {
        foreach(string file in owned.Keys.Where(file=>!stages.Values.Any(stage=>stage.File==file)).ToArray())
            if(!File.Exists(file))owned.Remove(file);
        long used=owned.Values.Sum();
        if(bytes<0||bytes>maximum-used||new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<bytes)
            throw new IOException(I18n.Diagnostic("WebDAV write area does not have enough free memory.", "6e05f804524c"));
    }
    private string Allocate(long bytes)
    {
        Reserve(bytes);string path=Path.Combine(directory,".mtdl-webdav-"+Guid.NewGuid().ToString("N")+".part");
        owned.Add(path,bytes);return path;
    }
    private void RemoveOwned(string path)
    {
        if(!owned.ContainsKey(path))return;
        try{File.Delete(path);owned.Remove(path);}
        catch(IOException){}catch(UnauthorizedAccessException){}
    }
    private async Task<Stage> CreateStage(string name,long bytes,Stream source,CancellationToken token,bool network)
    {
        Require(token);
        if(network&&bytes>maximum-charged)throw new IOException(I18n.Diagnostic("WebDAV reception limit is reached.", "277cb5cf5f42"));
        string path=Allocate(bytes);bool success=false;
        try
        {
            string hash;
            await using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous))
            using(var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                byte[] buffer=new byte[65536];long done=0;
                while(done<bytes)
                {
                    Require(token);
                    int count=await source.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,bytes-done)),token).ConfigureAwait(false);
                    if(count==0)throw new EndOfStreamException(I18n.Diagnostic("WebDAV file is incomplete.", "6f2d8398b7d0"));
                    await output.WriteAsync(buffer.AsMemory(0,count),token).ConfigureAwait(false);digest.AppendData(buffer,0,count);done+=count;
                    if(network){charged+=count;received(count);}
                }
                await output.FlushAsync(token).ConfigureAwait(false);output.Flush(true);
                hash=Convert.ToHexStringLower(digest.GetHashAndReset());
            }
            using var input=LocalShareFiles.Open(path);
            var stage=new Stage(Guid.NewGuid().ToString("N"),name,path,bytes,hash,File.GetLastWriteTimeUtc(path).Ticks,LocalShareFiles.SampleSha256(input));
            success=true;return stage;
        }
        finally{if(!success)RemoveOwned(path);}
    }
    private static WebDavLocalEntry Folder(string name)=>new(name,null,true,0,DateTimeOffset.UtcNow.UtcTicks,null,
        "\""+Guid.NewGuid().ToString("N")+"\"");
    private void Insert(Stage stage)
    {
        string? retired=null;
        lock(gate)
        {
            if(stages.TryGetValue(stage.Name,out var old))retired=old.File;
            stages[stage.Name]=stage;entries[stage.Name]=stage.Entry;
        }
        if(retired!=null)RemoveOwned(retired);
    }
    private string[] Tree(string name)
    {lock(gate)return entries.Keys.Where(value=>WebDavLocks.AtOrBelow(name,value)).ToArray();}
    private void RemoveTree(string root,bool removeLocks)
    {
        var removed=new List<string>();
        lock(gate)
        {
            foreach(string name in Tree(root))
            {
                if(stages.Remove(name,out var stage))removed.Add(stage.File);
                folders.Remove(name);properties.Remove(name);entries.Remove(name);
            }
            if(removeLocks)locks.RemoveTree(root);
        }
        foreach(string file in removed)RemoveOwned(file);
    }
    private bool CanReplaceTree(string path)
    {lock(gate)return Tree(path).All(Mutable);}
    private bool CanCreateEntry(){lock(gate)return entries.Count<1025;}
    internal IEnumerable<XElement> Properties(WebDavLocalEntry entry)
    {
        lock(gate)
        {
            bool writable=Inside(entry.Name)&&(entry.Name.Equals("incoming",StringComparison.OrdinalIgnoreCase)||Mutable(entry.Name));
            var result=new List<XElement>{writable?WebDavLocks.Supported():new(D+"supportedlock"),locks.Discovery(entry.Name)};
            if(properties.TryGetValue(entry.Name,out var saved))result.AddRange(saved.Values.Select(value=>new XElement(value)));
            return result.ToArray();
        }
    }
    private bool AllowedMutation(string path,bool subtree,WebDavLocks.Conditions conditions,bool parent=false)
        =>locks.Allows(path,subtree,conditions.Tokens)&&(!parent||locks.Allows(WebDavProtocol.Parent(path),false,conditions.Tokens));
    private static Response Xml(int code,byte[] body,Dictionary<string,string>? headers=null)=>new(code,body,"application/xml; charset=utf-8",headers);
    internal async Task<Response> Handle(string method,string name,AirDropHttp.Head head,AirDropHttp http,CancellationToken token)
    {
        Require(token);var current=Entry(name);var conditions=locks.Evaluate(name,head.Header("If"));
        if(!conditions.Valid||!WebDavLocks.HttpConditions(head,current))return new(412);
        if(method=="UNLOCK")return new(locks.Unlock(name,head.Header("Lock-Token"))?204:409);
        if(method=="LOCK")return await Lock(name,current,head,http,conditions,token).ConfigureAwait(false);
        if(method is "COPY" or "MOVE")return await CopyOrMove(method,name,current,head,conditions,token).ConfigureAwait(false);
        if(!Target(name))return new(403);
        if(!AllowedMutation(name,method=="DELETE",conditions,current==null||method is "DELETE" or "MKCOL"))return new(423);
        switch(method)
        {
            case "PUT":
                if(StagedFolderPublisher.TemporarySegment(name.Split('/')[^1]))return new(403);
                if(current!=null&&(!Mutable(name)||current.Directory))return new(403);
                if(current==null&&!CanCreateEntry())return new(507);
                if(head.Chunked||!head.Length.HasValue)return new(411);
                if(head.Header("Content-Range")!=null)return new(412);
                if(head.Length.Value>maximum-charged)return new(413);
                if(head.Header("Expect")?.Equals("100-continue",StringComparison.OrdinalIgnoreCase)==true)
                    await http.WriteHead("HTTP/1.1 100 Continue",[],token).ConfigureAwait(false);
                using(var body=http.ReadBody(head,head.Length.Value))
                {
                    var stage=await CreateStage(name,head.Length.Value,body,token,true).ConfigureAwait(false);
                    try{Require(token);Insert(stage);}
                    catch{RemoveOwned(stage.File);throw;}
                    return new(current==null?201:204,Headers:new(){["ETag"]=stage.Entry.ETag});
                }
            case "MKCOL":
                if(current!=null)return new(405);
                if(head.Chunked||head.Length>0)return new(415);
                if(!CanCreateEntry())return new(507);
                lock(gate){folders.Add(name);entries.Add(name,Folder(name));}
                return new(201);
            case "DELETE":
                if(current==null)return new(404);
                if(!CanReplaceTree(name))return new(403);
                RemoveTree(name,true);return new(204);
            case "PROPPATCH":
                if(current==null)return new(404);
                if(!Mutable(name))return new(403);
                return await PatchProperties(name,head,http,token).ConfigureAwait(false);
            default:return new(405);
        }
    }
    private async Task<byte[]> ReadXml(AirDropHttp.Head head,AirDropHttp http,CancellationToken token)
    {
        if(head.Length>65536)throw new FormatException(I18n.Diagnostic("WebDAV-XML request is too large.", "948cd6b8bfb3"));
        if(head.Header("Expect")?.Equals("100-continue",StringComparison.OrdinalIgnoreCase)==true)
            await http.WriteHead("HTTP/1.1 100 Continue",[],token).ConfigureAwait(false);
        return await http.ReadSmall(head,65536,token).ConfigureAwait(false);
    }
    private async Task<Response> Lock(string name,WebDavLocalEntry? current,AirDropHttp.Head head,AirDropHttp http,
        WebDavLocks.Conditions conditions,CancellationToken token)
    {
        bool root=name.Equals("incoming",StringComparison.OrdinalIgnoreCase);
        if(!root&&(!Target(name)||current!=null&&!Mutable(name)||current==null&&StagedFolderPublisher.TemporarySegment(name.Split('/')[^1])))return new(403);
        byte[] body=await ReadXml(head,http,token).ConfigureAwait(false);
        if(body.Length==0)
        {
            var refreshed=locks.Refresh(name,conditions.Tokens,head.Header("Timeout"));
            return refreshed==null?new(412):Xml(200,WebDavLocks.Reply(refreshed));
        }
        var xml=WebDavProtocol.Xml(body).Root;
        if(xml?.Name!=D+"lockinfo"||xml.Element(D+"lockscope")?.Elements().Select(value=>value.Name).SequenceEqual([D+"exclusive"])!=true||
            xml.Element(D+"locktype")?.Elements().Select(value=>value.Name).SequenceEqual([D+"write"])!=true)return new(400);
        string depth=head.Header("Depth")??"infinity";
        if(depth is not ("0" or "infinity"))return new(400);
        XElement? owner=xml.Element(D+"owner");
        if(owner?.ToString(SaveOptions.DisableFormatting).Length>4096)return new(400);
        if(current==null&&(!CanCreateEntry()||!AllowedMutation(name,false,conditions,true)))return new(423);
        var lease=locks.Create(name,depth=="infinity"&&current is {Directory:true},owner,head.Header("Timeout"));
        if(lease==null)return new(423);
        if(current==null)
        {
            try{Insert(await CreateStage(name,0,Stream.Null,token,false).ConfigureAwait(false));}
            catch{locks.Unlock(name,"<"+lease.Token+">");throw;}
        }
        return Xml(current==null?201:200,WebDavLocks.Reply(lease),new(){["Lock-Token"]="<"+lease.Token+">"});
    }
    private async Task<Response> CopyOrMove(string method,string name,WebDavLocalEntry? current,AirDropHttp.Head head,
        WebDavLocks.Conditions conditions,CancellationToken token)
    {
        if(current==null)return new(404);
        bool move=method=="MOVE";
        if(name.Length==0||name.Equals("incoming",StringComparison.OrdinalIgnoreCase)||move&&(!Inside(name)||!CanReplaceTree(name)))return new(403);
        string? raw=head.Header("Destination");if(string.IsNullOrEmpty(raw))return new(400);
        string destination=Resource(raw);
        if(!Target(destination)||WebDavLocks.AtOrBelow(name,destination)||WebDavLocks.AtOrBelow(destination,name))return new(403);
        if(!current.Directory&&StagedFolderPublisher.TemporarySegment(destination.Split('/')[^1]))return new(403);
        string overwrite=head.Header("Overwrite")??"T";
        if(overwrite is not ("T" or "F"))return new(400);
        var existing=Entry(destination);if(existing!=null&&(overwrite=="F"||!CanReplaceTree(destination)))return new(overwrite=="F"?412:403);
        if(!AllowedMutation(destination,existing!=null,conditions,true)||move&&!AllowedMutation(name,true,conditions,true))return new(423);
        string depth=head.Header("Depth")??"infinity";
        if(depth is not ("0" or "infinity")||move&&depth!="infinity")return new(400);
        var source=(current.Directory&&depth=="infinity"?Tree(name):[name]).Select(path=>Entry(path)??throw new IOException(I18n.Diagnostic("WebDAV resource has been changed.", "4253e3a843c7"))).ToArray();
        if(move&&source.Any(item=>!Mutable(item.Name)))return new(403);
        int countAfter=entries.Count-(existing==null?0:Tree(destination).Length)+source.Length-(move?source.Length:0);
        if(countAfter>1025)return new(507);
        var created=new List<Stage>();bool committed=false;
        try
        {
            if(!move)
            {
                foreach(var item in source.Where(entry=>!entry.Directory))
                {
                    Require(token);
                    using var input=LocalShareFiles.Open(item.File??throw new IOException(I18n.Diagnostic("WebDAV source file is missing.", "0ce2d554e00e")));
                    if(input.Length!=item.Bytes||File.GetLastWriteTimeUtc(input.Name).Ticks!=item.Modified||
                        LocalShareFiles.SampleSha256(input)!=item.Sample)throw new IOException(I18n.Diagnostic("WebDAV source file has been changed.", "b1632f60a09d"));
                    created.Add(await CreateStage(destination+item.Name[name.Length..],item.Bytes,input,token,false).ConfigureAwait(false));
                }
            }
            Require(token);
            var dead=new Dictionary<string,Dictionary<XName,XElement>>(StringComparer.OrdinalIgnoreCase);
            lock(gate)foreach(var item in source)if(properties.TryGetValue(item.Name,out var value))dead[item.Name]=value.ToDictionary(pair=>pair.Key,pair=>new XElement(pair.Value));
            if(existing!=null)RemoveTree(destination,false);
            lock(gate)
            {
                foreach(var item in source)
                {
                    string path=destination+item.Name[name.Length..];
                    if(item.Directory){folders.Add(path);entries.Add(path,Folder(path));}
                    else if(move)
                    {
                        var stage=stages[item.Name] with{Name=path};stages.Add(path,stage);entries.Add(path,stage.Entry);
                    }
                    if(dead.TryGetValue(item.Name,out var copied))properties[path]=copied;
                }
                if(move)
                {
                    foreach(var item in source){stages.Remove(item.Name);folders.Remove(item.Name);entries.Remove(item.Name);properties.Remove(item.Name);}
                    locks.RemoveTree(name);
                }
                else foreach(var stage in created){stages.Add(stage.Name,stage);entries.Add(stage.Name,stage.Entry);}
            }
            committed=true;return new(existing==null?201:204);
        }
        finally{if(!committed)foreach(var stage in created)RemoveOwned(stage.File);}
    }
    private async Task<Response> PatchProperties(string name,AirDropHttp.Head head,AirDropHttp http,CancellationToken token)
    {
        var xml=WebDavProtocol.Xml(await ReadXml(head,http,token).ConfigureAwait(false)).Root;
        if(xml?.Name!=D+"propertyupdate")return new(400);
        var requested=new List<(bool Set,XElement Value)>();
        foreach(var operation in xml.Elements())
        {
            if(operation.Name!=D+"set"&&operation.Name!=D+"remove"||operation.Element(D+"prop") is not {} prop)return new(400);
            foreach(var property in prop.Elements())
            {
                if(requested.Count>=64||property.ToString(SaveOptions.DisableFormatting).Length>8192)return new(413);
                requested.Add((operation.Name==D+"set",property));
            }
        }
        if(requested.Count==0)return new(400);
        bool forbidden=requested.Any(item=>item.Value.Name.Namespace==D);
        lock(gate)
        {
            var next=properties.GetValueOrDefault(name)?.ToDictionary(item=>item.Key,item=>new XElement(item.Value))??new Dictionary<XName,XElement>();
            if(!forbidden)
            {
                foreach(var item in requested)if(item.Set)next[item.Value.Name]=new(item.Value);else next.Remove(item.Value.Name);
                if(next.Count>64||next.Values.Sum(value=>value.ToString(SaveOptions.DisableFormatting).Length)>65536)return new(413);
                properties[name]=next;
            }
        }
        var response=new XElement(D+"response",new XElement(D+"href",WebDavProtocol.Href(name,Entry(name)?.Directory==true)));
        foreach(var group in requested.GroupBy(item=>forbidden?(item.Value.Name.Namespace==D?403:424):200))
            response.Add(new XElement(D+"propstat",new XElement(D+"prop",group.Select(item=>new XElement(item.Value.Name))),
                new XElement(D+"status","HTTP/1.1 "+group.Key+" "+WebDavProtocol.Reason(group.Key))));
        return Xml(207,WebDavProtocol.Encode(new XElement(D+"multistatus",response)));
    }
    internal async Task<LocalSendFileResult> Publish(WebDavPublish request,
        Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish,CancellationToken token)
    {
        Require(token);
        Stage? stage;lock(gate)stage=stages.Values.SingleOrDefault(value=>value.Id==request.Upload);
        if(!request.Confirm||stage==null||stage.View.Revision!=request.Revision||StagedFolderPublisher.PackageRoot(stage.Name)!=null)
            throw new FormatException(I18n.Diagnostic("Confirm the exact ready-made WebDAV file for takeover.", "a752997662d4"));
        if(!locks.Allows(stage.Name,false,new HashSet<string>()))throw new IOException(I18n.Diagnostic("The counterpart still keeps this WebDAV file locked.", "0ca1e3e56de5"));
        using(var input=LocalShareFiles.Open(stage.File))
        {
            if(input.Length!=stage.Bytes||Convert.ToHexStringLower(await SHA256.HashDataAsync(input,token).ConfigureAwait(false))!=stage.Hash)
                throw new IOException(I18n.Diagnostic("The prepared WebDAV file has been changed.", "f20d980e2b5e"));
        }
        Require(token);
        string relative=stage.Name["incoming/".Length..];
        var result=publish(stage.File,new(stage.Id,relative,stage.Bytes,LocalSendProtocol.FileType(relative),null),stage.Hash,token);
        owned.Remove(stage.File);
        lock(gate){stages.Remove(stage.Name);entries.Remove(stage.Name);}
        string saved=LocalShareFiles.ValidatePath(Path.Combine(directory,result.Name.Replace('/',Path.DirectorySeparatorChar)));
        using var completed=LocalShareFiles.Open(saved);
        lock(gate)
        {
            entries[stage.Name]=new(stage.Name,saved,false,completed.Length,File.GetLastWriteTimeUtc(saved).Ticks,
                LocalShareFiles.SampleSha256(completed),stage.Entry.ETag);
        }
        return result;
    }
    public void Dispose()
    {
        var retained=stages.Values.Where(stage=>stage.RetainOnDispose).Select(stage=>stage.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(string file in owned.Keys.Where(file=>!retained.Contains(file)).ToArray())RemoveOwned(file);
        lock(gate){foreach(string name in stages.Keys)entries.Remove(name);stages.Clear();}
    }
}
