using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record NfsSharePublish(string Id,string Upload,string Revision,string? Name=null,bool Confirm=false);

internal sealed partial class NfsShareProtocol:IAsyncDisposable
{
    internal const uint Nfs=100003,Mount=100005,PortMapper=100000,Version=3;
    private const uint Permission=13,Missing=2,Exists=17,NotDirectory=20,IsDirectory=21,Invalid=22,NoSpace=28,
        ReadOnly=30,Stale=70,BadCookie=10003,NotSupported=10004,TooSmall=10005;
    private sealed class Node(WebDavLocalEntry entry,PrivateShareStore.Upload? upload=null)
    {
        internal readonly byte[] Handle=RandomNumberGenerator.GetBytes(32);
        internal readonly ulong FileId=BinaryPrimitives.ReadUInt64BigEndian(RandomNumberGenerator.GetBytes(8));
        internal WebDavLocalEntry Entry=entry;
        internal PrivateShareStore.Upload? Upload=upload;
        internal byte[]? CreateVerifier;
        internal string? V4Prefix;
        internal ulong V4Change=(ulong)DateTimeOffset.UtcNow.UtcTicks;
        internal readonly PrivateShareStore.Coverage ReadCoverage=new();
        internal readonly DateTimeOffset Opened=DateTimeOffset.UtcNow;
        internal WebDavLocalEntry Metadata=>Upload is {Published:false}?Upload.Entry:Entry;
    }
    private readonly PrivateShareStore files;
    private readonly string export,peer;
    private readonly uint uid,gid;
    private readonly byte[] writeVerifier=RandomNumberGenerator.GetBytes(8);
    private readonly ulong fsid=BinaryPrimitives.ReadUInt64BigEndian(RandomNumberGenerator.GetBytes(8));
    private readonly Dictionary<string,Node> paths=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,Node> handles=new(StringComparer.Ordinal);
    private readonly SemaphoreSlim serial=new(1,1);
    private readonly Func<bool> allowed;
    private readonly Action<long> sent;
    private readonly Action<bool> mountChanged;
    private readonly Dictionary<string,(DateTimeOffset Time,byte[] Reply)> replies=new(StringComparer.Ordinal);
    private bool mounted,disposed;
    private readonly uint minorVersion4;
    private readonly NfsKerberosAccess? kerberos;
    internal NfsShareProtocol(PrivateShareStore files,string export,string peer,uint uid,uint gid,Func<bool> allowed,
        Action<long> sent,Action<bool> mountChanged,uint minorVersion4=0,NfsKerberosAccess? kerberos=null)
    {
        this.files=files;this.export=export;this.peer=peer;this.uid=uid;this.gid=gid;this.allowed=allowed;this.sent=sent;this.mountChanged=mountChanged;
        this.minorVersion4=minorVersion4;this.kerberos=kerberos;
        _=Find("");
    }
    private Node Add(WebDavLocalEntry entry,PrivateShareStore.Upload? upload=null)
    {
        if(handles.Count>=8192)throw new NfsStatusException(NoSpace);
        var node=new Node(entry,upload);paths.Add(entry.Name,node);handles.Add(Convert.ToHexString(node.Handle),node);return node;
    }
    private Node? Find(string path)
    {
        if(paths.TryGetValue(path,out var node))return node;
        var entry=files.Entry(path);return entry==null?null:Add(entry);
    }
    private Node Get(XdrReader reader)
    {
        byte[] handle=reader.Opaque(64);
        if(handle.Length!=32||!handles.TryGetValue(Convert.ToHexString(handle),out var node)||node.V4Prefix!=null)throw new NfsStatusException(Stale);
        return node;
    }
    private static void RequireDirectory(Node node){if(!node.Metadata.Directory)throw new NfsStatusException(NotDirectory);}
    private Node Parent(Node node)=>Find(WebDavProtocol.Parent(node.Metadata.Name))??throw new NfsStatusException(Stale);
    private static string ChildName(Node node,string name)
    {
        RequireDirectory(node);
        name=LocalSendProtocol.FileName(name);
        string parent=node.Metadata.Name;
        return parent.Length==0?name:parent+"/"+name;
    }
    private Node? Lookup(Node directory,string name)
    {
        RequireDirectory(directory);
        return name switch{"."=>directory,".."=>Parent(directory),_=>Find(ChildName(directory,name))};
    }
    private bool Identity(RpcIdentity? identity)=>identity!=null&&identity.Uid==uid&&
        (identity.Gid==gid||identity.Groups.Contains(gid));
    private XdrWriter SecurityInfo4()
    {
        if(kerberos==null)return new XdrWriter().UInt(1).UInt(1);
        return new XdrWriter().UInt(1).UInt(6).Opaque(Convert.FromHexString("2A864886F712010202")).UInt(0).UInt(kerberos.Service);
    }
    private void Require(CancellationToken token){token.ThrowIfCancellationRequested();if(disposed||!allowed())throw new IOException(I18n.Diagnostic("The NFS release has been terminated.", "6a03bead284d"));}
    private static XdrWriter Time(XdrWriter writer,long ticks)
    {
        DateTimeOffset time=ticks<=0?DateTimeOffset.UnixEpoch:new DateTimeOffset(ticks,TimeSpan.Zero);
        uint seconds=(uint)Math.Clamp(time.ToUnixTimeSeconds(),0,uint.MaxValue);
        return writer.UInt(seconds).UInt((uint)(time.Ticks%TimeSpan.TicksPerSecond)*100);
    }
    private XdrWriter Attr(XdrWriter writer,Node node)
    {
        var entry=node.Metadata;
        bool write=WritableDirectory3(node)||node.Upload is {Published:false};
        uint mode=entry.Directory?(write?0x1f8U:0x16dU):(write?0x1b0U:0x124U);
        writer.UInt(entry.Directory?2U:1U).UInt(mode).UInt(entry.Directory?2U:1U).UInt(uid).UInt(gid)
            .ULong((ulong)entry.Bytes).ULong((ulong)entry.Bytes).UInt(0).UInt(0).ULong(fsid).ULong(node.FileId);
        Time(writer,entry.Modified);Time(writer,entry.Modified);return Time(writer,entry.Modified);
    }
    private XdrWriter Post(XdrWriter writer,Node? node)=>node==null?writer.Bool(false):Attr(writer.Bool(true),node);
    private XdrWriter Wcc(XdrWriter writer,Node? node)=>Post(writer.Bool(false),node);
    private static XdrWriter Result(uint status=0)=>new XdrWriter().UInt(status);
    private XdrWriter Failure(uint procedure,uint status)
    {
        var reply=Result(status);
        switch(procedure)
        {
            case 2 or 7 or 8 or 9 or 10 or 11 or 12 or 13 or 21:Wcc(reply,null);break;
            case 14:Wcc(reply,null);Wcc(reply,null);break;
            case 15:Post(reply,null);Wcc(reply,null);break;
            case 3 or 4 or 5 or 6 or 16 or 17 or 18 or 19 or 20:Post(reply,null);break;
        }
        return reply;
    }
    private XdrWriter MountCall(OncRpcServer.Call call)
    {
        var reader=call.Arguments;
        switch(call.Procedure)
        {
            case 0:OncRpcServer.End(reader);return new();
            case 1:
            {
                string name=NfsClient.Export(reader.String(1024));OncRpcServer.End(reader);
                if(!Identity(call.Identity))return Result(Permission);
                if(!name.Equals(export,StringComparison.Ordinal))return Result(Missing);
                mounted=true;mountChanged(true);
                return Result().Opaque(Find("")!.Handle).UInt(1).UInt(kerberos?.PseudoFlavor??1U);
            }
            case 2:
            {
                OncRpcServer.End(reader);var reply=new XdrWriter();
                if(mounted)reply.Bool(true).String(peer).String(export);
                return reply.Bool(false);
            }
            case 3:
                string selected=NfsClient.Export(reader.String(1024));OncRpcServer.End(reader);
                if(Identity(call.Identity)&&selected==export){mounted=false;mountChanged(false);}
                return new();
            case 4:
                OncRpcServer.End(reader);if(Identity(call.Identity)){mounted=false;mountChanged(false);}return new();
            case 5:
                OncRpcServer.End(reader);return new XdrWriter().Bool(true).String(export).Bool(false).Bool(false);
            default:throw new NotSupportedException();
        }
    }
    internal async Task<byte[]> Dispatch(byte[] packet,OncRpcServer.Call call,CancellationToken token)
    {
        await serial.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Require(token);
            if(call.Program==Nfs&&call.Procedure!=0&&(!Identity(call.Identity)||!mounted))
                return OncRpcServer.Denied(call.Xid,1);
            bool cache=call.Program==Nfs&&call.Procedure is 2 or 7 or 8 or 9 or 12 or 13 or 14 or 15 or 21;
            string key=cache?Convert.ToHexStringLower(SHA256.HashData(packet)):"";
            if(cache&&replies.TryGetValue(key,out var previous)&&DateTimeOffset.UtcNow-previous.Time<TimeSpan.FromMinutes(2))
                return previous.Reply;
            XdrWriter answer;
            try
            {
                answer=call.Program==Mount?MountCall(call):
                    await NfsCall(call.Procedure,call.Arguments,token).ConfigureAwait(false);
            }
            catch(NfsStatusException error){answer=call.Program==Mount?Result(error.Status):Failure(call.Procedure,error.Status);}
            catch(FormatException){answer=call.Program==Mount?Result(Invalid):Failure(call.Procedure,Invalid);}
            catch(NotSupportedException){return OncRpcServer.Error(call.Xid,3);}
            catch(UnauthorizedAccessException){answer=call.Program==Mount?Result(Permission):Failure(call.Procedure,Permission);}
            catch(IOException){answer=call.Program==Mount?Result(Permission):Failure(call.Procedure,Permission);}
            byte[] response=OncRpcServer.Accepted(call.Xid,answer);
            if(cache)
            {
                replies[key]=(DateTimeOffset.UtcNow,response);
                if(replies.Count>256)
                    foreach(string old in replies.OrderBy(pair=>pair.Value.Time).Take(replies.Count-256).Select(pair=>pair.Key).ToArray())replies.Remove(old);
            }
            return response;
        }
        finally{serial.Release();}
    }
    private async Task<XdrWriter> NfsCall(uint procedure,XdrReader reader,CancellationToken token)
    {
        if(procedure==0){OncRpcServer.End(reader);return new();}
        if(!mounted)throw new NfsStatusException(Permission);
        return procedure switch
        {
            1=>GetAttr(reader),2=>SetAttr(reader),3=>LookupCall(reader),4=>Access(reader),5=>Failure(5,Invalid),
            6=>await Read(reader,token).ConfigureAwait(false),7=>await Write(reader,token).ConfigureAwait(false),8=>Create(reader),
            9=>Mkdir3(reader),10 or 11=>Failure(procedure,ReadOnly),12=>Remove(reader),13=>Rmdir3(reader),
            14=>await Rename(reader,token).ConfigureAwait(false),15=>await Link(reader,token).ConfigureAwait(false),
            16=>ReadDir(reader,false),17=>ReadDir(reader,true),18=>FsStat(reader),19=>FsInfo(reader),
            20=>PathConf(reader),21=>await Commit(reader,token).ConfigureAwait(false),_=>throw new NotSupportedException()
        };
    }
    private XdrWriter GetAttr(XdrReader reader)
    {var node=Get(reader);OncRpcServer.End(reader);return Attr(Result(),node);}
    private sealed record Changes(uint? Mode,uint? User,uint? Group,long? Size,DateTimeOffset? Modification);
    private static DateTimeOffset? TimeSetting(XdrReader reader)
    {
        uint type=reader.UInt();
        if(type==0)return null;
        if(type==1)return DateTimeOffset.UtcNow;
        if(type!=2)throw new NfsStatusException(Invalid);
        uint seconds=reader.UInt(),nanos=reader.UInt();
        if(nanos>=1000000000)throw new NfsStatusException(Invalid);
        return DateTimeOffset.FromUnixTimeSeconds(seconds).AddTicks(nanos/100);
    }
    private static Changes Attributes(XdrReader reader)
    {
        uint? mode=reader.Bool()?reader.UInt():null,user=reader.Bool()?reader.UInt():null,group=reader.Bool()?reader.UInt():null;
        ulong? size=reader.Bool()?reader.ULong():null;
        if(size>long.MaxValue)throw new NfsStatusException(Invalid);
        _=TimeSetting(reader);return new(mode,user,group,size.HasValue?(long)size.Value:null,TimeSetting(reader));
    }
    private void Apply(PrivateShareStore.Upload upload,Changes changes)
    {
        if(changes.User.HasValue&&changes.User!=uid||changes.Group.HasValue&&changes.Group!=gid)
            throw new NfsStatusException(Permission);
        if(changes.Size.HasValue)upload.SetLength(changes.Size.Value);
        if(changes.Modification.HasValue)upload.Modified=changes.Modification;
    }
    private XdrWriter SetAttr(XdrReader reader)
    {
        Node node=Get(reader);var changes=Attributes(reader);bool guard=reader.Bool();
        if(guard)
        {
            uint seconds=reader.UInt(),nanos=reader.UInt();
            var value=new DateTimeOffset(node.Metadata.Modified<=0?DateTimeOffset.UnixEpoch.Ticks:node.Metadata.Modified,TimeSpan.Zero);
            if(nanos>=1000000000||value.ToUnixTimeSeconds()!=seconds||value.Ticks%TimeSpan.TicksPerSecond*100!=nanos)
                return Wcc(Result(10002),node);
        }
        OncRpcServer.End(reader);
        if(node.Upload is not {Published:false} upload)return Wcc(Result(ReadOnly),node);
        Apply(upload,changes);return Wcc(Result(),node);
    }
    private XdrWriter LookupCall(XdrReader reader)
    {
        Node directory=Get(reader);string name=reader.String(1024);OncRpcServer.End(reader);
        var node=Lookup(directory,name);
        if(node==null)return Post(Result(Missing),directory);
        return Post(Post(Result().Opaque(node.Handle),node),directory);
    }
    private XdrWriter Access(XdrReader reader)
    {
        Node node=Get(reader);uint requested=reader.UInt();OncRpcServer.End(reader);
        uint mask=node.Metadata.Directory?0x23U:0x01U;
        if(WritableDirectory3(node)||node.Upload is {Published:false})mask|=0x1cU;
        return Post(Result(),node).UInt(requested&mask);
    }
    private async Task<XdrWriter> Read(XdrReader reader,CancellationToken token)
    {
        Node node=Get(reader);ulong offset=reader.ULong();uint count=reader.UInt();OncRpcServer.End(reader);
        if(node.Metadata.Directory)return Post(Result(IsDirectory),node);
        if(node.Upload is {Published:false})return Post(Result(Permission),node);
        if(offset>long.MaxValue||count>65536)return Post(Result(Invalid),node);
        using var input=files.Read(node.Entry);
        int length=(int)Math.Min(count,(ulong)input.Length-Math.Min(offset,(ulong)input.Length));
        byte[] data=new byte[length];
        if(length>0)
        {
            input.Position=(long)offset;await input.ReadExactlyAsync(data,token).ConfigureAwait(false);
            node.ReadCoverage.Add((long)offset,(long)offset+length);sent(length);
        }
        return Post(Result(),node).UInt((uint)length).Bool(offset+(uint)length>=(ulong)input.Length).Opaque(data);
    }
    private async Task<XdrWriter> Write(XdrReader reader,CancellationToken token)
    {
        Node node=Get(reader);ulong offset=reader.ULong();uint count=reader.UInt(),stability=reader.UInt();byte[] data=reader.Opaque(65536);
        OncRpcServer.End(reader);
        if(node.Upload is not {Published:false} upload)return Wcc(Result(ReadOnly),node);
        if(offset>long.MaxValue||count!=data.Length||stability>2)return Wcc(Result(Invalid),node);
        await upload.Write((long)offset,data,token).ConfigureAwait(false);
        // All accepted writes are durable in the staging file. Publication is
        // a separate confirmed LINK, RENAME or explicit finalization.
        await upload.Flush(token).ConfigureAwait(false);
        return Wcc(Result(),node).UInt(count).UInt(2).Fixed(writeVerifier);
    }
    private XdrWriter Create(XdrReader reader)
    {
        Node directory=Get(reader);string name=reader.String(1024);uint mode=reader.UInt();
        Changes? changes=null;byte[]? verifier=null;
        if(mode is 0 or 1)changes=Attributes(reader);
        else if(mode==2)verifier=reader.Fixed(8);else return Wcc(Result(Invalid),directory);
        OncRpcServer.End(reader);
        string path=ChildName(directory,name);
        if(!WritableDirectory3(directory))return Wcc(Result(ReadOnly),directory);
        Node? node=Find(path);
        if(node!=null)
        {
            if(node.Upload is not {Published:false} old||mode==1||mode==2&&(node.CreateVerifier==null||!node.CreateVerifier.AsSpan().SequenceEqual(verifier)))
                return Wcc(Result(Exists),directory);
            if(changes!=null)Apply(old,changes);
        }
        else
        {
            var upload=files.Create(path);
            try
            {
                if(changes!=null)Apply(upload,changes);
                node=Add(upload.Entry,upload);node.CreateVerifier=verifier;
            }
            catch{upload.Dispose();throw;}
        }
        return Wcc(Post(Result().Bool(true).Opaque(node.Handle),node),directory);
    }
    private XdrWriter Remove(XdrReader reader)
    {
        Node directory=Get(reader);string path=ChildName(directory,reader.String(1024));OncRpcServer.End(reader);
        var node=Find(path);
        if(node==null)return Wcc(Result(Missing),directory);
        if(files.PackageFileExists(path))
        {
            RemovePackageNode(path,node);
            return Wcc(Result(),directory);
        }
        if(node.Upload==null||node.Upload.Published&&node.Entry.Name.Equals(path,StringComparison.OrdinalIgnoreCase))
            return Wcc(Result(ReadOnly),directory);
        paths.Remove(path);node.Upload.Dispose();node.Upload=null;
        if(!paths.Values.Contains(node))handles.Remove(Convert.ToHexString(node.Handle));
        return Wcc(Result(),directory);
    }
    private async Task<XdrWriter> Rename(XdrReader reader,CancellationToken token)
    {
        Node from=Get(reader);string old=ChildName(from,reader.String(1024));Node to=Get(reader);
        string target=ChildName(to,reader.String(1024));OncRpcServer.End(reader);
        Node? node=Find(old);
        if(node==null)return Wcc(Wcc(Result(Missing),from),to);
        if(node.Metadata.Directory&&files.PackageDirectory(old)&&WritableDirectory3(from)&&WritableDirectory3(to))
        {
            if(Find(target)!=null)return Wcc(Wcc(Result(Exists),from),to);
            await RenamePackageNodes(old,target,token).ConfigureAwait(false);
            return Wcc(Wcc(Result(),from),to);
        }
        if(node.Upload is not {Published:false} upload||!WritableDirectory3(to))return Wcc(Wcc(Result(ReadOnly),from),to);
        if(Find(target)!=null)return Wcc(Wcc(Result(Exists),from),to);
        await Publish(node,upload,target,token,false).ConfigureAwait(false);
        paths.Remove(old);upload.Dispose();node.Upload=null;
        return Wcc(Wcc(Result(),from),to);
    }
    private async Task<XdrWriter> Link(XdrReader reader,CancellationToken token)
    {
        Node node=Get(reader),directory=Get(reader);string target=ChildName(directory,reader.String(1024));OncRpcServer.End(reader);
        if(node.Upload is not {Published:false} upload||!WritableDirectory3(directory))return Wcc(Post(Result(ReadOnly),node),directory);
        if(Find(target)!=null)return Wcc(Post(Result(Exists),node),directory);
        await Publish(node,upload,target,token,false).ConfigureAwait(false);
        return Wcc(Post(Result(),node),directory);
    }
    private async Task Publish(Node node,PrivateShareStore.Upload upload,string target,CancellationToken token,bool approved)
    {
        await files.Complete(upload,target,token,approved).ConfigureAwait(false);
        node.Entry=files.Entry(upload.Name)??throw new IOException(I18n.Diagnostic("NFS file was saved, but the release entry is missing.", "12231282ebb6"));
        paths[node.Entry.Name]=node;
    }
    internal async Task<LocalSendFileResult> PublishStaged(NfsSharePublish request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm NFS file offer.", "8a9126ed25c0"));
        await serial.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Require(token);
            Node? node=paths.Values.FirstOrDefault(item=>item.Upload?.Id==request.Upload);
            if(node?.Upload is not {Published:false} upload)throw new IOException(I18n.Diagnostic("NFS file offering is no longer available.", "74f35c017c39"));
            Prune4();
            if(states4.Values.Any(value=>value.Node==node&&(value.Access&2)!=0))
                throw new IOException(I18n.Diagnostic("The NFS client still has the file open for writing.", "d4b00f2ff3ef"));
            var view=upload.View();
            if(!view.Complete||view.Revision!=request.Revision)throw new IOException(I18n.Diagnostic("The NFS file has been changed since the preview.", "39814146efe0"));
            string old=upload.Name,target=WebDavProtocol.Parent(old)+"/"+LocalSendProtocol.FileName(request.Name??Path.GetFileName(old));
            if(!old.Equals(target,StringComparison.OrdinalIgnoreCase)&&Find(target)!=null)throw new NfsStatusException(Exists);
            var result=await files.Complete(upload,target,token,true).ConfigureAwait(false);
            paths.Remove(old);node.Entry=files.Entry(upload.Name)??throw new IOException(I18n.Diagnostic("NFS release file has been saved.", "0f4980cdfcc0"));
            paths[node.Entry.Name]=node;upload.Dispose();node.Upload=null;Change4(node);Change4(Parent(node));return result;
        }
        finally{serial.Release();}
    }
    private async Task<XdrWriter> Commit(XdrReader reader,CancellationToken token)
    {
        Node node=Get(reader);_=reader.ULong();_=reader.UInt();OncRpcServer.End(reader);
        if(node.Upload is {Published:false} upload)await upload.Flush(token).ConfigureAwait(false);
        else if(node.Upload==null)return Wcc(Result(ReadOnly),node);
        return Wcc(Result(),node).Fixed(writeVerifier);
    }
    private XdrWriter ReadDir(XdrReader reader,bool plus)
    {
        Node directory=Get(reader);ulong cookie=reader.ULong();byte[] verifier=reader.Fixed(8);
        uint dirCount=reader.UInt(),maximum=plus?reader.UInt():dirCount;OncRpcServer.End(reader);RequireDirectory(directory);
        var entries=new List<(string Name,Node Node)>{(".",directory),("..",Parent(directory))};
        var names=files.Children(directory.Metadata.Name).Select(entry=>entry.Name)
            .Concat(paths.Keys.Where(path=>path.Length>0&&WebDavProtocol.Parent(path).Equals(directory.Metadata.Name,StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name=>name,StringComparer.Ordinal).ToArray();
        foreach(string name in names)if(Find(name) is {} node)entries.Add((name.Split('/')[^1],node));
        byte[] expected=SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\0",entries.Select(item=>item.Name+"|"+item.Node.FileId))))[..8];
        if(cookie>(ulong)entries.Count||cookie!=0&&!verifier.AsSpan().SequenceEqual(expected))
            return Post(Result(BadCookie),directory);
        var response=Post(Result(),directory).Fixed(expected);int baseLength=response.Bytes().Length+8;
        int limit=(int)Math.Min(maximum,65536U),used=baseLength,directoryBytes=0;int index=(int)cookie;
        if(limit<baseLength)return Post(Result(TooSmall),directory);
        for(;index<entries.Count;index++)
        {
            var entry=entries[index];var item=new XdrWriter().Bool(true).ULong(entry.Node.FileId).String(entry.Name).ULong((ulong)index+1);
            int directoryLength=item.Bytes().Length;
            if(plus)Post(item,entry.Node).Bool(true).Opaque(entry.Node.Handle);
            byte[] encoded=item.Bytes();
            if(used+encoded.Length>limit||plus&&directoryBytes+directoryLength>dirCount)break;
            response.Raw(encoded);used+=encoded.Length;directoryBytes+=directoryLength;
        }
        if(index==(int)cookie&&index<entries.Count)return Post(Result(TooSmall),directory);
        return response.Bool(false).Bool(index==entries.Count);
    }
    private XdrWriter FsStat(XdrReader reader)
    {
        Node node=Get(reader);OncRpcServer.End(reader);ulong capacity=(ulong)files.Maximum,free=files.Writable?capacity:0;
        return Post(Result(),node).ULong(capacity).ULong(free).ULong(free).ULong(8192).ULong(files.Writable?8192U:0).ULong(files.Writable?8192U:0).UInt(0);
    }
    private XdrWriter FsInfo(XdrReader reader)
    {
        Node node=Get(reader);OncRpcServer.End(reader);
        return Post(Result(),node).UInt(65536).UInt(65536).UInt(4096).UInt(65536).UInt(65536).UInt(4096).UInt(65536)
            .ULong((ulong)files.Maximum).UInt(0).UInt(100).UInt(files.Writable?0x19U:8U);
    }
    private XdrWriter PathConf(XdrReader reader)
    {
        Node node=Get(reader);OncRpcServer.End(reader);
        return Post(Result(),node).UInt(files.Writable?2U:1U).UInt(240).Bool(true).Bool(true).Bool(true).Bool(true);
    }
    public async ValueTask DisposeAsync()
    {
        await serial.WaitAsync().ConfigureAwait(false);
        try
        {
            if(disposed)return;disposed=true;
            foreach(var node in handles.Values.Where(node=>node.V4Prefix==null))files.Sent(node.Metadata,node.ReadCoverage.Bytes,node.Opened);
        }
        finally{serial.Release();}
    }
}
