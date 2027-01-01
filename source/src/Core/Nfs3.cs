using System.Net;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal sealed class NfsStatusException(uint status):IOException(status switch
{
    2=>"NFS file or folder was not found.",13=>"NFS access was denied.",17=>"NFS target file already exists.",
    28=>"The NFS server does not have free memory.",30=>"The NFS release is read-only protected.",70=>"The NFS file reference is outdated.",
    _=>"NFS Reports Status "+status+"."
})
{internal uint Status{get;}=status;}
internal sealed record NfsAttributes(uint Type,long Size,DateTimeOffset Modified,ulong FileId,ulong Change=0)
{internal bool Directory=>Type==2;internal bool Regular=>Type==1;}
internal sealed record NfsObject(byte[] Handle,NfsAttributes Attributes);

internal interface INfsFileSession:IAsyncDisposable
{
    Task<NfsEntry[]> Directory(string path,CancellationToken token,bool strict=false);
    Task<string> Download(NfsFileReview review,Stream output,Action<long> progress,CancellationToken token);
    Task<string> Upload(NfsFileReview review,Stream input,Action<long> progress,Action<string?> temporary,CancellationToken token);
    Task<NfsAttributes> InspectTreePath(string path,CancellationToken token);
    Task EnsureNewTreeTarget(string path,CancellationToken token);
    Task CreateTreeDirectory(string path,CancellationToken token);
    Task PublishTree(string staging,string target,CancellationToken token);
}

internal sealed partial class Nfs3:INfsFileSession
{
    private const uint Program=100003,Version=3,MountProgram=100005;
    private readonly LocalLink link;
    private readonly IPAddress peer;
    private readonly int mountPort;
    private readonly string export;
    private readonly RpcIdentity identity;
    private readonly Func<bool> allowed;
    private readonly OncRpc rpc;
    private readonly byte[] root;
    private bool disposed;
    private uint readMaximum=65536,writeMaximum=65536;
    private Nfs3(LocalLink link,IPAddress peer,int mountPort,string export,RpcIdentity identity,Func<bool> allowed,OncRpc rpc,byte[] root)
    {this.link=link;this.peer=peer;this.mountPort=mountPort;this.export=export;this.identity=identity;this.allowed=allowed;this.rpc=rpc;this.root=root;}
    internal static async Task<Nfs3> Mount(LocalLink link,IPAddress peer,int mapper,int mountPort,int nfsPort,string export,RpcIdentity identity,
        Func<bool> allowed,CancellationToken token,RpcGssOptions? kerberos=null)
    {
        if(mountPort==0)mountPort=await OncRpc.Port(link,peer,mapper,MountProgram,Version,allowed,token).ConfigureAwait(false);
        if(nfsPort==0)nfsPort=await OncRpc.Port(link,peer,mapper,Program,Version,allowed,token).ConfigureAwait(false);
        byte[] handle;
        await using(var mount=await OncRpc.Connect(link,peer,mountPort,allowed,identity,token).ConfigureAwait(false))
        {
            var response=await mount.Call(MountProgram,Version,1,new XdrWriter().String(export),token).ConfigureAwait(false);
            Check(response);
            try
            {
                handle=Handle(response);uint count=response.UInt();
                if(count is <1 or >32)throw new IOException(I18n.Diagnostic("NFS-Mount did not provide any permitted authentication procedures.", "a2821defb1e8"));
                bool auth=false;
                for(int i=0;i<count;i++)
                {
                    uint flavor=response.UInt();
                    auth|=kerberos==null?flavor==1:flavor==kerberos.PseudoFlavor||flavor==6;
                }
                if(!auth)throw new IOException(I18n.Diagnostic("The NFS share does not support the selected authentication type.", "5a1425d72d89"));
            }
            catch
            {
                if(allowed()&&!token.IsCancellationRequested)
                    try{_=await mount.Call(MountProgram,Version,3,new XdrWriter().String(export),token).ConfigureAwait(false);}
                    catch(Exception error)when(error is IOException or OperationCanceledException){}
                throw;
            }
        }
        OncRpc? session=null;
        try
        {
            session=await OncRpc.Connect(link,peer,nfsPort,allowed,identity,token).ConfigureAwait(false);
            if(kerberos!=null)await session.EstablishGss(kerberos,Program,Version,token).ConfigureAwait(false);
            var mounted=new Nfs3(link,peer,mountPort,export,identity,allowed,session,handle);
            var attributes=await mounted.Attributes(handle,token).ConfigureAwait(false);
            if(!attributes.Directory)throw new IOException(I18n.Diagnostic("NFS export is not a directory.", "d2a0884760a6"));
            await mounted.Limits(token).ConfigureAwait(false);return mounted;
        }
        catch
        {
            if(session!=null)await session.DisposeAsync().ConfigureAwait(false);
            if(allowed())
            {
                using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try{await Unmount(link,peer,mountPort,export,identity,allowed,cleanup.Token).ConfigureAwait(false);}
                catch(Exception error)when(error is IOException or OperationCanceledException or System.Net.Sockets.SocketException){}
            }
            throw;
        }
    }
    private static async Task Unmount(LocalLink link,IPAddress peer,int port,string export,RpcIdentity identity,Func<bool> allowed,CancellationToken token)
    {
        await using var mount=await OncRpc.Connect(link,peer,port,allowed,identity,token).ConfigureAwait(false);
        _=await mount.Call(MountProgram,Version,3,new XdrWriter().String(export),token).ConfigureAwait(false);
    }
    private static byte[] Handle(XdrReader reader)
    {var value=reader.Opaque(64);if(value.Length==0)throw new IOException(I18n.Diagnostic("Invalid NFS file reference.", "fa74cfb92357"));return value;}
    private static XdrWriter File(byte[] handle)=>new XdrWriter().Opaque(handle);
    private static void Check(XdrReader reader){uint status=reader.UInt();if(status!=0)throw new NfsStatusException(status);}
    private static DateTimeOffset Time(XdrReader reader)
    {
        uint seconds=reader.UInt(),nanos=reader.UInt();if(nanos>=1000000000)throw new IOException(I18n.Diagnostic("Invalid NFS timestamp.", "808591b56b6e"));
        return DateTimeOffset.FromUnixTimeSeconds(seconds).AddTicks(nanos/100);
    }
    private static NfsAttributes AttributeData(XdrReader reader)
    {
        uint type=reader.UInt();_=reader.UInt();_=reader.UInt();_=reader.UInt();_=reader.UInt();
        ulong size=reader.ULong();_=reader.ULong();_=reader.UInt();_=reader.UInt();_=reader.ULong();ulong id=reader.ULong();
        _=Time(reader);var modified=Time(reader);_=Time(reader);
        if(type is <1 or >7 || size>long.MaxValue)throw new IOException(I18n.Diagnostic("Invalid NFS file attributes.", "2f52f7725a38"));
        return new(type,(long)size,modified,id);
    }
    private static NfsAttributes? Post(XdrReader reader)=>reader.Bool()?AttributeData(reader):null;
    private static void Wcc(XdrReader reader)
    {
        if(reader.Bool()){_=reader.ULong();_=Time(reader);_=Time(reader);}
        _=Post(reader);
    }
    private Task<XdrReader> Call(uint procedure,XdrWriter args,CancellationToken token)=>rpc.Call(Program,Version,procedure,args,token);
    internal static async Task<(byte[] Data,bool Eof)> ReadLayout(OncRpc rpc,byte[] handle,ulong offset,int count,CancellationToken token)
    {
        var reply=await rpc.Call(Program,Version,6,File(handle).ULong(offset).UInt((uint)count),token).ConfigureAwait(false);
        Check(reply);_=Post(reply);uint length=reply.UInt();bool eof=reply.Bool();byte[] data=reply.Opaque(count);
        if(length!=data.Length||reply.Remaining!=0)throw new IOException(I18n.Diagnostic("Invalid NFSv3 data block.", "520cafbfd169"));
        return (data,eof);
    }
    internal static async Task<(uint Accepted,uint Stable,byte[] Verifier)> WriteLayout(OncRpc rpc,byte[] handle,ulong offset,
        byte[] data,int position,int count,CancellationToken token)
    {
        var reply=await rpc.Call(Program,Version,7,File(handle).ULong(offset).UInt((uint)count).UInt(2)
            .Opaque(data.AsSpan(position,count)),token).ConfigureAwait(false);
        Check(reply);Wcc(reply);uint accepted=reply.UInt(),stable=reply.UInt();byte[] verifier=reply.Fixed(8);
        if(reply.Remaining!=0)throw new IOException(I18n.Diagnostic("Invalid NFSv3 letter response.", "e5f1777c252c"));
        return (accepted,stable,verifier);
    }
    internal static async Task<byte[]> CommitLayout(OncRpc rpc,byte[] handle,ulong offset,int count,CancellationToken token)
    {
        var reply=await rpc.Call(Program,Version,21,File(handle).ULong(offset).UInt((uint)count),token).ConfigureAwait(false);
        Check(reply);Wcc(reply);byte[] verifier=reply.Fixed(8);
        if(reply.Remaining!=0)throw new IOException(I18n.Diagnostic("Invalid NFSv3 commit response.", "ca37b72330bf"));
        return verifier;
    }
    private async Task Limits(CancellationToken token)
    {
        var reply=await Call(19,File(root),token).ConfigureAwait(false);Check(reply);_=Post(reply);
        uint read=reply.UInt();_=reply.UInt();_=reply.UInt();uint write=reply.UInt();
        if(read==0||write==0)throw new IOException(I18n.Diagnostic("NFS release provided invalid transfer limits.", "e3df53b7ec96"));
        readMaximum=Math.Min(read,65536U);writeMaximum=Math.Min(write,65536U);
    }
    internal async Task<NfsAttributes> Attributes(byte[] handle,CancellationToken token)
    {var reply=await Call(1,File(handle),token).ConfigureAwait(false);Check(reply);return AttributeData(reply);}
    private async Task<NfsObject> Lookup(byte[] directory,string name,CancellationToken token)
    {
        var reply=await Call(3,File(directory).String(name),token).ConfigureAwait(false);Check(reply);
        byte[] handle=Handle(reply);var attributes=Post(reply);_=Post(reply);
        return new(handle,attributes??await Attributes(handle,token).ConfigureAwait(false));
    }
    internal async Task<NfsObject> Resolve(string path,CancellationToken token)
    {
        NfsObject current=new(root,await Attributes(root,token).ConfigureAwait(false));
        if(path.Length==0)return current;
        foreach(string name in path.Split('/'))
        {
            if(!current.Attributes.Directory)throw new IOException(I18n.Diagnostic("The NFS path does not contain a directory.", "ee5976e531c0"));
            current=await Lookup(current.Handle,LocalSendProtocol.FileName(name),token).ConfigureAwait(false);
            if(!current.Attributes.Directory&&!current.Attributes.Regular)throw new IOException(I18n.Diagnostic("NFS path contains a symbolic link or special file.", "87446782371b"));
        }
        return current;
    }
    public async Task<NfsEntry[]> Directory(string path,CancellationToken token,bool strict=false)
    {
        var directory=await Resolve(path,token).ConfigureAwait(false);
        if(!directory.Attributes.Directory)throw new IOException(I18n.Diagnostic("NFS resource is not a folder.", "bbbb4cdb287c"));
        try{return await Enumerate(directory.Handle,path,true,token,strict).ConfigureAwait(false);}
        catch(NfsStatusException error)when(error.Status==10004){return await Enumerate(directory.Handle,path,false,token,strict).ConfigureAwait(false);}
        catch(OncRpcStatusException error)when(error.Status==3){return await Enumerate(directory.Handle,path,false,token,strict).ConfigureAwait(false);}
    }
    private async Task<NfsEntry[]> Enumerate(byte[] handle,string path,bool plus,CancellationToken token,bool strict)
    {
        var result=new List<NfsEntry>();ulong cookie=0;byte[] verifier=new byte[8];int examined=0;
        for(int page=0;page<256;page++)
        {
            var args=File(handle).ULong(cookie).Fixed(verifier).UInt(plus?32768U:65536U);
            if(plus)args.UInt(65536);
            var reply=await Call(plus?17U:16U,args,token).ConfigureAwait(false);Check(reply);_=Post(reply);verifier=reply.Fixed(8);
            ulong before=cookie;
            while(reply.Bool())
            {
                if(++examined>4096)throw new IOException(I18n.Diagnostic("NFS folder contains more than 4096 entries.", "e4e522768de5"));
                _=reply.ULong();string raw=reply.String(1024);cookie=reply.ULong();
                NfsAttributes? attributes=plus?Post(reply):null;
                if(plus&&reply.Bool())_=Handle(reply);
                if(raw is "." or "..")continue;
                string name;
                try{name=LocalSendProtocol.FileName(raw);}catch(FormatException)when(!strict){continue;}
                if(attributes==null)
                {
                    try{attributes=(await Lookup(handle,name,token).ConfigureAwait(false)).Attributes;}
                    catch(NfsStatusException)when(!strict){continue;}
                }
                if(attributes.Regular||attributes.Directory)
                    result.Add(new(path.Length==0?name:path+"/"+name,name,attributes.Directory,attributes.Directory?0:attributes.Size,
                        attributes.Modified,attributes.FileId,attributes.Change));
                else if(strict)throw new IOException(I18n.Diagnostic("NFS folder contains a symbolic link or special file.", "1f92b0cf6303"));
            }
            if(reply.Bool())
            {
                if(strict&&result.Select(item=>item.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=result.Count)
                    throw new IOException(I18n.Diagnostic("The NFS folder contains ambiguous resources.", "e335497167d3"));
                return result.DistinctBy(item=>item.Path).OrderByDescending(item=>item.Directory).ThenBy(item=>item.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
            }
            if(cookie==before)throw new IOException(I18n.Diagnostic("The NFS folder list is not making any progress.", "acc7f52008da"));
        }
        throw new IOException(I18n.Diagnostic("NFS folder list exceeds the query limit.", "d7a6ff14fe3a"));
    }
    public async Task<string> Download(NfsFileReview review,Stream output,Action<long> progress,CancellationToken token)
    {
        var file=await Resolve(review.Path,token).ConfigureAwait(false);var attributes=file.Attributes;
        if(!attributes.Regular||attributes.Size>review.MaximumBytes||review.Bytes.HasValue&&attributes.Size!=review.Bytes.Value||
            review.Modified.HasValue&&attributes.Modified!=review.Modified)
            throw new IOException(I18n.Diagnostic("The NFS file is not available or has been changed since the preview.", "705aaa0e1357"));
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);long received=0;
        var sparse=new SparseDownloadWriter(output);
        while(received<attributes.Size)
        {
            uint count=(uint)Math.Min(readMaximum,attributes.Size-received);
            var reply=await Call(6,File(file.Handle).ULong((ulong)received).UInt(count),token).ConfigureAwait(false);Check(reply);
            var current=Post(reply);uint length=reply.UInt();bool eof=reply.Bool();byte[] data=reply.Opaque((int)count);
            if(length!=data.Length||length==0||current!=null&&(current.Size!=attributes.Size||current.Modified!=attributes.Modified))
                throw new IOException(I18n.Diagnostic("NFS file was changed during the transfer.", "d0487ce21d9e"));
            await sparse.Write(data,token).ConfigureAwait(false);digest.AppendData(data);received+=data.Length;progress(received);
            if(eof&&received!=attributes.Size)throw new EndOfStreamException(I18n.Diagnostic("The NFS file is incomplete.", "2f941b2b7f15"));
        }
        var final=await Attributes(file.Handle,token).ConfigureAwait(false);
        if(final.Size!=attributes.Size||final.Modified!=attributes.Modified||final.FileId!=attributes.FileId)
            throw new IOException(I18n.Diagnostic("NFS file was changed during the transfer.", "d0487ce21d9e"));
        return Convert.ToHexStringLower(digest.GetHashAndReset());
    }
    private async Task<byte[]> Create(byte[] directory,string name,CancellationToken token)
    {
        var args=File(directory).String(name).UInt(1).Bool(true).UInt(0x180).Bool(false).Bool(false).Bool(false).UInt(0).UInt(0);
        var reply=await Call(8,args,token).ConfigureAwait(false);Check(reply);
        byte[]? handle=reply.Bool()?Handle(reply):null;_=Post(reply);Wcc(reply);
        return handle??(await Lookup(directory,name,token).ConfigureAwait(false)).Handle;
    }
    private async Task Remove(byte[] directory,string name,CancellationToken token)
    {var reply=await Call(12,File(directory).String(name),token).ConfigureAwait(false);Check(reply);Wcc(reply);}
    public async Task<string> Upload(NfsFileReview review,Stream input,Action<long> progress,Action<string?> temporary,CancellationToken token)
    {
        string parent=WebDavProtocol.Parent(review.Path),part=".mtdl-"+Guid.NewGuid().ToString("N")+".part";
        var directory=await Resolve(parent,token).ConfigureAwait(false);
        if(!directory.Attributes.Directory)throw new IOException(I18n.Diagnostic("NFS target is not a folder.", "23e8146bd083"));
        temporary(parent.Length==0?part:parent+"/"+part);
        byte[] handle;
        try{handle=await Create(directory.Handle,part,token).ConfigureAwait(false);}
        catch(NfsStatusException){temporary(null);throw;}
        bool removed=false,needsCommit=false;byte[]? verifier=null;
        try
        {
            using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long size=review.Bytes!.Value,sent=0;byte[] buffer=new byte[writeMaximum];
            while(sent<size)
            {
                int count=await input.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,size-sent)),token).ConfigureAwait(false);
                if(count==0)throw new EndOfStreamException(I18n.Diagnostic("NFS source file has been changed.", "a527b0d5562c"));
                int position=0;
                while(position<count)
                {
                    var reply=await Call(7,File(handle).ULong((ulong)sent).UInt((uint)(count-position)).UInt(2)
                        .Opaque(buffer.AsSpan(position,count-position)),token).ConfigureAwait(false);
                    Check(reply);Wcc(reply);uint written=reply.UInt(),committed=reply.UInt();byte[] observed=reply.Fixed(8);
                    if(written==0||written>count-position||committed>2||verifier!=null&&!verifier.AsSpan().SequenceEqual(observed))
                        throw new IOException(I18n.Diagnostic("NFS server did not fully confirm the write process.", "41ad329ea36a"));
                    verifier=observed;needsCommit|=committed!=2;
                    digest.AppendData(buffer,position,(int)written);position+=(int)written;sent+=written;progress(sent);
                }
            }
            if(needsCommit)
            {
                var reply=await Call(21,File(handle).ULong(0).UInt(0),token).ConfigureAwait(false);Check(reply);Wcc(reply);
                if(verifier==null||!verifier.AsSpan().SequenceEqual(reply.Fixed(8)))throw new IOException(I18n.Diagnostic("NFS letter confirmation has been changed.", "877c038c8ca1"));
            }
            var attributes=await Attributes(handle,token).ConfigureAwait(false);
            if(!attributes.Regular||attributes.Size!=size)throw new IOException(I18n.Diagnostic("NFS temporary file is incomplete.", "434e2703b77c"));
            // LINK refuses an existing name, unlike NFSv3 RENAME.
            var linkResult=await Call(15,File(handle).Opaque(directory.Handle).String(review.Name),token).ConfigureAwait(false);
            Check(linkResult);_=Post(linkResult);Wcc(linkResult);
            try{await Remove(directory.Handle,part,token).ConfigureAwait(false);removed=true;temporary(null);}
            catch(Exception error)when(error is IOException or OperationCanceledException){}
            return Convert.ToHexStringLower(digest.GetHashAndReset());
        }
        finally
        {
            if(!removed&&!token.IsCancellationRequested&&allowed())
            {
                using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(4));
                try
                {
                    var existing=await Lookup(directory.Handle,part,cleanup.Token).ConfigureAwait(false);
                    if(existing.Handle.AsSpan().SequenceEqual(handle))
                    {await Remove(directory.Handle,part,cleanup.Token).ConfigureAwait(false);temporary(null);}
                }
                catch(NfsStatusException error)when(error.Status==2){temporary(null);}
                catch(Exception error)when(error is IOException or OperationCanceledException){}
            }
        }
    }
    public async ValueTask DisposeAsync()
    {
        if(disposed)return;disposed=true;await rpc.DisposeAsync().ConfigureAwait(false);
        if(allowed())
        {
            using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try{await Unmount(link,peer,mountPort,export,identity,allowed,cleanup.Token).ConfigureAwait(false);}
            catch(Exception error)when(error is IOException or OperationCanceledException or System.Net.Sockets.SocketException){}
        }
    }
}
