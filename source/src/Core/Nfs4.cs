using System.Net;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal sealed partial class Nfs4:INfsFileSession
{
    private const uint PutRoot=24,PutFile=22,LookupOp=15,GetFile=10,GetAttr=9,ReadDir=26,OpenOp=18,
        CloseOp=4,ConfirmOp=20,ReadOp=25,WriteOp=38,CommitOp=5,SetClient=35,ConfirmClient=36,
        ReturnDelegation=8,SaveFile=32,LinkOp=11,RemoveOp=28;
    private const int MaximumBlock=65536;
    private static readonly uint[] FileAttributes=[(1U<<1)|(1U<<3)|(1U<<4)|(1U<<20),1U<<(53-32)];
    private readonly OncRpc rpc;
    private readonly Func<bool> allowed;
    private readonly uint minor;
    private readonly byte[] clientVerifier=RandomNumberGenerator.GetBytes(8),clientOwner=RandomNumberGenerator.GetBytes(32);
    private NfsLayoutOptions? layoutOptions;
    private bool dataServer;
    private int transferBlock=MaximumBlock;
    private byte[] root=[];
    private ulong? clientId;

    private sealed record Operation(uint Code,XdrWriter? Args=null);
    private sealed record OpenFile(byte[] Handle,byte[] State,uint Sequence);

    private Nfs4(OncRpc rpc,Func<bool> allowed,uint minor){this.rpc=rpc;this.allowed=allowed;this.minor=minor;}

    internal static async Task<Nfs4> Mount(LocalLink link,IPAddress peer,int port,string export,RpcIdentity identity,
        Func<bool> allowed,CancellationToken token,string? fingerprint=null,NfsTlsIdentity? tlsIdentity=null,uint minor=0,RpcGssOptions? kerberos=null,
        NfsLayoutOptions? layouts=null)
    {
        var connection=fingerprint==null?
            await OncRpc.Connect(link,peer,port,allowed,identity,token).ConfigureAwait(false):
            await OncRpc.ConnectTls(link,peer,port,allowed,identity,fingerprint,tlsIdentity,token).ConfigureAwait(false);
        var session=new Nfs4(connection,allowed,minor){layoutOptions=layouts};
        try
        {
            if(kerberos!=null)await connection.EstablishGss(kerberos,100003,4,token).ConfigureAwait(false);
            if(layouts!=null&&(minor==0||fingerprint==null))throw new IOException(I18n.Diagnostic("Parallel NFS requires a confirmed NFSv4.1-/4.2-TLS connection.", "27859e85490c"));
            if(minor>=1)await session.Initialize41(token).ConfigureAwait(false);
            var reply=await session.Compound(token,new(PutRoot),new(GetFile),new(GetAttr,Bitmap(FileAttributes))).ConfigureAwait(false);
            Expect(reply,PutRoot);Expect(reply,GetFile);var current=Handle(reply);Expect(reply,GetAttr);
            var attributes=Attributes(reply);
            foreach(string component in export.Split('/',StringSplitOptions.RemoveEmptyEntries))
            {
                if(!attributes.Directory)throw new IOException(I18n.Diagnostic("NFSv4 path does not contain a directory.", "2ac652d7503d"));
                var next=await session.Lookup(current,LocalSendProtocol.FileName(component),token).ConfigureAwait(false);
                current=next.Handle;attributes=next.Attributes;
            }
            if(!attributes.Directory)throw new IOException(I18n.Diagnostic("The NFSv4 export is not a directory.", "64a050bea383"));
            session.root=current;return session;
        }
        catch{await session.DisposeAsync().ConfigureAwait(false);throw;}
    }

    private static Operation File(byte[] handle)=>new(PutFile,new XdrWriter().Opaque(handle));
    private static XdrWriter Bitmap(uint[] words)
    {
        var writer=new XdrWriter().UInt((uint)words.Length);
        foreach(uint word in words)writer.UInt(word);
        return writer;
    }
    private static uint[] ReadBitmap(XdrReader reader)
    {
        uint count=reader.UInt();
        if(count>8)throw new IOException(I18n.Diagnostic("NFSv4 attribute mask is too large.", "ee8556d56c5a"));
        var result=new uint[(int)count];
        for(int index=0;index<result.Length;index++)result[index]=reader.UInt();
        return result;
    }
    private static byte[] Handle(XdrReader reader)
    {
        byte[] handle=reader.Opaque(128);
        if(handle.Length==0)throw new IOException(I18n.Diagnostic("Invalid NFSv4 file reference.", "8071f25f34f8"));
        return handle;
    }
    private static void Expect(XdrReader reader,uint operation)
    {
        if(reader.UInt()!=operation)throw new IOException(I18n.Diagnostic("NFSv4 response contains an unexpected operation.", "bee74987a45c"));
        uint status=reader.UInt();
        if(status!=0)throw new NfsStatusException(status);
    }
    private async Task<XdrReader> Compound(CancellationToken token,params Operation[] operations)
    {
        return await CompoundRaw(token,minor>=1,operations).ConfigureAwait(false);
    }
    private Task<XdrReader> CompoundRaw(CancellationToken token,bool sequence,params Operation[] operations)=>
        CompoundRawCore(token,sequence,null,operations);
    private async Task<XdrReader> CompoundRawCore(CancellationToken token,bool sequence,TimeSpan? responseTimeout,params Operation[] operations)
    {
        uint countExpected=(uint)operations.Length+(sequence?1U:0U);
        var writer=new XdrWriter().String("").UInt(minor).UInt(countExpected);
        if(sequence)
        {
            if(session41==null||broken41)throw new IOException(I18n.Diagnostic("NFSv4.1 session is not available.", "80e5cb143eeb"));
            writer.UInt(Sequence41).Fixed(session41).UInt(sequence41).UInt(0).UInt(0).Bool(true);
        }
        foreach(var operation in operations)
        {
            writer.UInt(operation.Code);
            if(operation.Args!=null)writer.Raw(operation.Args.Bytes());
        }
        XdrReader reply;
        try{reply=await rpc.Call(100003,4,1,writer,token,responseTimeout).ConfigureAwait(false);}
        catch{if(sequence)broken41=true;throw;}
        uint status=reply.UInt();_=reply.String(256);uint count=reply.UInt();
        if(sequence)
        {
            if(count==0){broken41=true;throw new NfsStatusException(status==0?10052U:status);}
            try{ReadSequence41(reply);}
            catch{broken41=true;throw;}
        }
        if(status!=0)throw new NfsStatusException(status);
        if(count!=countExpected)throw new IOException(I18n.Diagnostic("Incomplete NFSv4 response.", "819ecddddda7"));
        return reply;
    }
    private static NfsAttributes Attributes(XdrReader reply)
    {
        uint[] words=ReadBitmap(reply);
        var values=new XdrReader(reply.Opaque(65536));
        uint type=0;ulong size=0,change=0,id=0;DateTimeOffset modified=default;
        if(words.Length<2||(words[0]&FileAttributes[0])!=FileAttributes[0]||(words[1]&FileAttributes[1])!=FileAttributes[1])
            throw new IOException(I18n.Diagnostic("NFSv4 file attributes are missing.", "8df8402f252b"));
        for(int index=0;index<words.Length;index++)
        for(int bit=0;bit<32;bit++)
        {
            if((words[index]&(1U<<bit))==0)continue;
            switch(index*32+bit)
            {
                case 1:type=values.UInt();break;
                case 3:change=values.ULong();break;
                case 4:size=values.ULong();break;
                case 20:id=values.ULong();break;
                case 53:
                    long seconds=unchecked((long)values.ULong());uint nanos=values.UInt();
                    if(nanos>=1000000000||seconds<DateTimeOffset.MinValue.ToUnixTimeSeconds()||seconds>DateTimeOffset.MaxValue.ToUnixTimeSeconds())
                        throw new IOException(I18n.Diagnostic("Invalid NFSv4 timestamp.", "8242202ea84b"));
                    modified=DateTimeOffset.FromUnixTimeSeconds(seconds).AddTicks(nanos/100);break;
                default:throw new IOException(I18n.Diagnostic("Unexpected NFSv4 file attribute.", "ac15045209cc"));
            }
        }
        if(values.Remaining!=0||type<1||type>9||size>long.MaxValue)throw new IOException(I18n.Diagnostic("Invalid NFSv4 file attributes.", "551b438e232b"));
        return new(type,(long)size,modified,id,change);
    }
    private async Task<NfsAttributes> GetAttributes(byte[] handle,CancellationToken token)
    {
        var reply=await Compound(token,File(handle),new(GetAttr,Bitmap(FileAttributes))).ConfigureAwait(false);
        Expect(reply,PutFile);Expect(reply,GetAttr);return Attributes(reply);
    }
    private async Task<NfsObject> Lookup(byte[] directory,string name,CancellationToken token)
    {
        var reply=await Compound(token,File(directory),new(LookupOp,new XdrWriter().String(name)),
            new(GetFile),new(GetAttr,Bitmap(FileAttributes))).ConfigureAwait(false);
        Expect(reply,PutFile);Expect(reply,LookupOp);Expect(reply,GetFile);byte[] handle=Handle(reply);
        Expect(reply,GetAttr);return new(handle,Attributes(reply));
    }
    private async Task<NfsObject> Resolve(string path,CancellationToken token)
    {
        NfsObject current=new(root,await GetAttributes(root,token).ConfigureAwait(false));
        foreach(string component in path.Split('/',StringSplitOptions.RemoveEmptyEntries))
        {
            if(!current.Attributes.Directory)throw new IOException(I18n.Diagnostic("NFSv4 path does not contain a directory.", "2ac652d7503d"));
            current=await Lookup(current.Handle,LocalSendProtocol.FileName(component),token).ConfigureAwait(false);
            if(!current.Attributes.Directory&&!current.Attributes.Regular)
                throw new IOException(I18n.Diagnostic("NFSv4 path contains a symbolic link or special file.", "ccdbd5c8d42a"));
        }
        return current;
    }

    public async Task<NfsEntry[]> Directory(string path,CancellationToken token,bool strict=false)
    {
        var directory=await Resolve(path,token).ConfigureAwait(false);
        if(!directory.Attributes.Directory)throw new IOException(I18n.Diagnostic("NFSv4 resource is not a folder.", "561f9ab9c51d"));
        var entries=new List<NfsEntry>();ulong cookie=0;byte[] verifier=new byte[8];int examined=0;
        for(int page=0;page<256;page++)
        {
            ulong previous=cookie;
            var args=new XdrWriter().ULong(cookie).Fixed(verifier).UInt((uint)Math.Min(32768,transferBlock/2)).UInt((uint)transferBlock)
                .Raw(Bitmap(FileAttributes).Bytes());
            var reply=await Compound(token,File(directory.Handle),new(ReadDir,args)).ConfigureAwait(false);
            Expect(reply,PutFile);Expect(reply,ReadDir);verifier=reply.Fixed(8);
            while(reply.Bool())
            {
                if(++examined>4096)throw new IOException(I18n.Diagnostic("NFSv4 folder contains more than 4096 entries.", "2338ff70076c"));
                cookie=reply.ULong();string raw=reply.String(1024);
                var attributes=Attributes(reply);
                if(raw is "." or "..")continue;
                if(!attributes.Regular&&!attributes.Directory)
                {if(strict)throw new IOException(I18n.Diagnostic("NFSv4 folder contains a symbolic link or special file.", "98d0d4dc745c"));continue;}
                string name;
                try{name=LocalSendProtocol.FileName(raw);}catch(FormatException)when(!strict){continue;}
                entries.Add(new(path.Length==0?name:path+"/"+name,name,attributes.Directory,
                    attributes.Directory?0:attributes.Size,attributes.Modified,attributes.FileId,attributes.Change));
            }
            if(reply.Bool())
            {
                if(strict&&entries.Select(item=>item.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=entries.Count)
                    throw new IOException(I18n.Diagnostic("NFSv4 folder contains ambiguous resources.", "221aa45acb37"));
                return entries.DistinctBy(item=>item.Path).OrderByDescending(item=>item.Directory).ThenBy(item=>item.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
            }
            if(cookie==previous)throw new IOException(I18n.Diagnostic("NFSv4 folder list is not making any progress.", "8316e0757945"));
        }
        throw new IOException(I18n.Diagnostic("NFSv4 folder list exceeds the query limit.", "4574baddc1ae"));
    }
    private async Task<ulong> Client(CancellationToken token)
    {
        if(clientId.HasValue)return clientId.Value;
        var args=new XdrWriter().Fixed(RandomNumberGenerator.GetBytes(8)).Opaque(RandomNumberGenerator.GetBytes(32))
            .UInt(0).String("").String("").UInt(0);
        var reply=await Compound(token,new Operation(SetClient,args)).ConfigureAwait(false);
        Expect(reply,SetClient);ulong id=reply.ULong();byte[] verifier=reply.Fixed(8);
        reply=await Compound(token,new Operation(ConfirmClient,new XdrWriter().ULong(id).Fixed(verifier))).ConfigureAwait(false);
        Expect(reply,ConfirmClient);clientId=id;return id;
    }
    private static void ChangeInfo(XdrReader reader){_=reader.Bool();_=reader.ULong();_=reader.ULong();}
    private static byte[]? Delegation(XdrReader reader)
    {
        uint kind=reader.UInt();
        if(kind==0)return null;
        if(kind==3)
        {
            uint reason=reader.UInt();
            if(reason is 1 or 2)_=reader.Bool();
            if(reason>8)throw new IOException(I18n.Diagnostic("Unknown NFSv4.1 delegation response.", "6039486c903a"));
            return null;
        }
        if(kind is not (1 or 2))throw new IOException(I18n.Diagnostic("Unknown NFSv4 delegation.", "3f455df3256a"));
        byte[] state=reader.Fixed(16);_=reader.Bool();
        if(kind==2)
        {
            uint limit=reader.UInt();
            if(limit==1)_=reader.ULong();
            else if(limit==2){_=reader.UInt();_=reader.UInt();}
            else throw new IOException(I18n.Diagnostic("Invalid NFSv4 delegation limit.", "77d0fa64994c"));
        }
        _=reader.UInt();_=reader.UInt();_=reader.UInt();_=reader.String(4096);
        return state;
    }
    private async Task<OpenFile> Open(byte[] directory,string name,bool create,CancellationToken token)
    {
        ulong id=await Client(token).ConfigureAwait(false);
        var args=new XdrWriter().UInt(0).UInt((create?2U:1U)|(minor>=1?0x400U:0U)).UInt(0)
            .ULong(id).Opaque(RandomNumberGenerator.GetBytes(24)).UInt(create?1U:0U);
        if(create)
        {
            if(minor>=1)args.UInt(1).UInt(0).Opaque([]);
            else args.UInt(2).Fixed(RandomNumberGenerator.GetBytes(8));
        }
        args.UInt(0).String(name);
        var reply=await Compound(token,File(directory),new(OpenOp,args),new(GetFile)).ConfigureAwait(false);
        Expect(reply,PutFile);Expect(reply,OpenOp);byte[] state=reply.Fixed(16);ChangeInfo(reply);
        uint flags=reply.UInt();_=ReadBitmap(reply);byte[]? delegation=Delegation(reply);
        Expect(reply,GetFile);byte[] handle=Handle(reply);uint next=1;
        if((flags&2)!=0)
        {
            if(minor>=1)throw new IOException(I18n.Diagnostic("NFSv4 session requires an invalid OPEN_CONFIRM operation.", "804d511acaf5"));
            var confirmation=await Compound(token,File(handle),new(ConfirmOp,new XdrWriter().Fixed(state).UInt(next))).ConfigureAwait(false);
            Expect(confirmation,PutFile);Expect(confirmation,ConfirmOp);state=confirmation.Fixed(16);next++;
        }
        var open=new OpenFile(handle,state,next);
        try
        {
            if(delegation!=null)
            {
                reply=await Compound(token,File(handle),new(ReturnDelegation,new XdrWriter().Fixed(delegation))).ConfigureAwait(false);
                Expect(reply,PutFile);Expect(reply,ReturnDelegation);
            }
            return open;
        }
        catch{await TryClose(open).ConfigureAwait(false);throw;}
    }
    private async Task Close(OpenFile file,CancellationToken token)
    {
        var reply=await Compound(token,File(file.Handle),new(CloseOp,new XdrWriter().UInt(minor>=1?0U:file.Sequence).Fixed(file.State))).ConfigureAwait(false);
        Expect(reply,PutFile);Expect(reply,CloseOp);_=reply.Fixed(16);
    }
    private async Task TryClose(OpenFile file)
    {
        if(!allowed())return;
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(4));
        try{await Close(file,deadline.Token).ConfigureAwait(false);}
        catch(Exception error)when(error is IOException or OperationCanceledException or System.Net.Sockets.SocketException){}
    }

    public async Task<string> Download(NfsFileReview review,Stream output,Action<long> progress,CancellationToken token)
    {
        var expected=await Resolve(review.Path,token).ConfigureAwait(false);
        var attributes=expected.Attributes;
        if(!attributes.Regular||attributes.Size>review.MaximumBytes||review.Bytes.HasValue&&attributes.Size!=review.Bytes.Value||
            review.Modified.HasValue&&attributes.Modified!=review.Modified)
            throw new IOException(I18n.Diagnostic("The NFSv4 file is not available or has been changed since the preview.", "6038fffaacb9"));
        var parent=await Resolve(WebDavProtocol.Parent(review.Path),token).ConfigureAwait(false);
        var file=await Open(parent.Handle,review.Name,false,token).ConfigureAwait(false);
        bool closed=false;LayoutGrant? layout=null;
        try
        {
            if(!file.Handle.AsSpan().SequenceEqual(expected.Handle)||await GetAttributes(file.Handle,token).ConfigureAwait(false)!=attributes)
                throw new IOException(I18n.Diagnostic("NFSv4 file was changed when opened.", "258fccaa20ea"));
            using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);long received=0;
            var sparse=new SparseDownloadWriter(output);
            layout=await TryLayout(file,attributes.Size,token).ConfigureAwait(false);
            bool retriedLayout=false;
            while(received<attributes.Size)
            {
                if(layout!=null)
                {
                    var blocks=await layout.ReadBatch(received,attributes.Size,token).ConfigureAwait(false);
                    if(blocks!=null)
                    {
                        foreach(var result in blocks)
                        {
                            await sparse.Write(result.Data,token).ConfigureAwait(false);digest.AppendData(result.Data);
                            received+=result.Data.Length;progress(received);layout.Delivered(result);
                        }
                        continue;
                    }
                    var used=layout.Sources();
                    string? issue=layout.Issue;
                    var previousLayout=layout;
                    await layout.DisposeAsync().ConfigureAwait(false);layout=null;
                    if(!retriedLayout&&previousLayout.Type==FlexLayout&&previousLayout.PreferFreshLayout&&layoutEnabled)
                    {
                        retriedLayout=true;
                        layout=await TryLayoutType(file,attributes.Size,token,false,FlexLayout).ConfigureAwait(false);
                        if(layout!=null){layout.CarrySources(previousLayout);continue;}
                    }
                    layoutOptions?.Report?.Invoke(new("metadata-server",used,issue??"Remaining file areas are loaded from the metadata server."));
                }
                int count=(int)Math.Min(transferBlock,attributes.Size-received);
                var block=await ReadBlock(file,received,count,attributes.Size,token).ConfigureAwait(false);
                bool eof=block.Eof;byte[] data=block.Data;
                if(data.Length==0)throw new EndOfStreamException(I18n.Diagnostic("NFSv4 file is incomplete.", "022a3512fef3"));
                await sparse.Write(data,token).ConfigureAwait(false);digest.AppendData(data);received+=data.Length;progress(received);
                if(eof&&received!=attributes.Size)throw new EndOfStreamException(I18n.Diagnostic("NFSv4 file is incomplete.", "022a3512fef3"));
            }
            if(layout!=null){await layout.DisposeAsync().ConfigureAwait(false);layout=null;}
            if(await GetAttributes(file.Handle,token).ConfigureAwait(false)!=attributes)
                throw new IOException(I18n.Diagnostic("NFSv4 file was changed during the transfer.", "541803d81596"));
            await Close(file,token).ConfigureAwait(false);closed=true;
            return Convert.ToHexStringLower(digest.GetHashAndReset());
        }
        finally
        {
            if(layout!=null)await layout.DisposeAsync().ConfigureAwait(false);
            if(!closed)await TryClose(file).ConfigureAwait(false);
        }
    }
    private async Task Remove(byte[] directory,string name,CancellationToken token)
    {
        var reply=await Compound(token,File(directory),new(RemoveOp,new XdrWriter().String(name))).ConfigureAwait(false);
        Expect(reply,PutFile);Expect(reply,RemoveOp);ChangeInfo(reply);
    }
    private sealed class PnfsUploadFallbackException(string message,Exception reason,NfsLayoutSource[] sources):IOException(message,reason)
    {
        internal bool Cleaned{get;set;}
        internal NfsLayoutSource[] Sources{get;}=sources;
    }
    public async Task<string> Upload(NfsFileReview review,Stream input,Action<long> progress,Action<string?> temporary,CancellationToken token)
    {
        long? original=input.CanSeek?input.Position:null;
        try{return await UploadOnce(review,input,progress,temporary,token,true).ConfigureAwait(false);}
        catch(PnfsUploadFallbackException error)when(error.Cleaned&&original.HasValue&&!token.IsCancellationRequested&&allowed())
        {
            // The failed attempt used its own temporary file. The fallback starts
            // a new file only after removal of the first file was confirmed.
            input.Position=original.Value;
            layoutOptions?.Report?.Invoke(new("metadata-server",error.Sources,
                "pNFS write attempt discarded; new upload to metadata server: "+TvLibrary.Title(error.InnerException?.Message,120)));
            progress(0);
            return await UploadOnce(review,input,progress,temporary,token,false).ConfigureAwait(false);
        }
    }
    private async Task<string> UploadOnce(NfsFileReview review,Stream input,Action<long> progress,Action<string?> temporary,CancellationToken token,bool useLayout)
    {
        string parent=WebDavProtocol.Parent(review.Path),part=".mtdl-"+Guid.NewGuid().ToString("N")+".part";
        var directory=await Resolve(parent,token).ConfigureAwait(false);
        if(!directory.Attributes.Directory)throw new IOException(I18n.Diagnostic("NFSv4 target is not a folder.", "733e6e9483ca"));
        temporary(parent.Length==0?part:parent+"/"+part);
        var file=await Open(directory.Handle,part,true,token).ConfigureAwait(false);
        bool closed=false,removed=false,needsCommit=false;byte[]? verifier=null;
        PnfsUploadFallbackException? fallback=null;
        try
        {
            using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long size=review.Bytes!.Value,sent=0;byte[] buffer=new byte[transferBlock];
            if(useLayout&&review.LayoutWrites&&layoutEnabled&&layoutOptions?.Write==true&&size>0)
            {
                LayoutGrant? layout=null;
                try
                {
                    layout=await TryLayout(file,size,token,true).ConfigureAwait(false);
                    if(layout!=null)
                    {
                        while(sent<size)
                        {
                            var batch=await layout.WriteBatch(input,sent,size,token).ConfigureAwait(false);
                            foreach(var receipt in batch)
                            {
                                digest.AppendData(receipt.Block.Data);sent+=receipt.Block.Data.Length;progress(sent);layout.Written(receipt);
                            }
                        }
                        await layout.DisposeAsync().ConfigureAwait(false);
                        if(!layoutEnabled)throw new IOException(I18n.Diagnostic("The return of the pNFS write layout was not confirmed.", "8c72b6ca6eb5"));
                        layout=null;
                    }
                }
                catch(Exception error)when(!token.IsCancellationRequested&&
                    (error is IOException or System.Net.Sockets.SocketException or System.Security.Authentication.AuthenticationException or
                        OperationCanceledException or TimeoutException or FormatException or UnauthorizedAccessException))
                {
                    fallback=new("The pNFS letter confirmation failed.",error,layout?.Sources()??[]);
                    throw fallback;
                }
                finally
                {
                    if(layout!=null)await layout.DisposeAsync().ConfigureAwait(false);
                }
            }
            while(sent<size)
            {
                int count=await input.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,size-sent)),token).ConfigureAwait(false);
                if(count==0)throw new EndOfStreamException(I18n.Diagnostic("NFSv4 source file has been changed.", "030da07a8991"));
                int position=0;
                while(position<count)
                {
                    var args=new XdrWriter().Fixed(file.State).ULong((ulong)sent).UInt(2)
                        .Opaque(buffer.AsSpan(position,count-position));
                    var reply=await Compound(token,File(file.Handle),new(WriteOp,args)).ConfigureAwait(false);
                    Expect(reply,PutFile);Expect(reply,WriteOp);uint written=reply.UInt(),stable=reply.UInt();byte[] observed=reply.Fixed(8);
                    if(written==0||written>count-position||stable>2||verifier!=null&&!verifier.AsSpan().SequenceEqual(observed))
                        throw new IOException(I18n.Diagnostic("NFSv4 server did not fully confirm the write process.", "77f0ebf944ce"));
                    verifier=observed;needsCommit|=stable!=2;
                    digest.AppendData(buffer,position,(int)written);position+=(int)written;sent+=written;progress(sent);
                }
            }
            if(needsCommit)
            {
                var reply=await Compound(token,File(file.Handle),new(CommitOp,new XdrWriter().ULong(0).UInt(0))).ConfigureAwait(false);
                Expect(reply,PutFile);Expect(reply,CommitOp);
                if(verifier==null||!verifier.AsSpan().SequenceEqual(reply.Fixed(8)))throw new IOException(I18n.Diagnostic("NFSv4 letter confirmation has been changed.", "423809dee217"));
            }
            var attributes=await GetAttributes(file.Handle,token).ConfigureAwait(false);
            if(!attributes.Regular||attributes.Size!=size)throw new IOException(I18n.Diagnostic("NFSv4 temporary file is incomplete.", "9dcf08c6b2d5"));
            await Close(file,token).ConfigureAwait(false);closed=true;
            // LINK refuses a destination name that already exists.
            var link=await Compound(token,File(file.Handle),new(SaveFile),File(directory.Handle),
                new(LinkOp,new XdrWriter().String(review.Name))).ConfigureAwait(false);
            Expect(link,PutFile);Expect(link,SaveFile);Expect(link,PutFile);Expect(link,LinkOp);ChangeInfo(link);
            try{await Remove(directory.Handle,part,token).ConfigureAwait(false);removed=true;temporary(null);}
            catch(Exception error)when(error is IOException or OperationCanceledException){}
            return Convert.ToHexStringLower(digest.GetHashAndReset());
        }
        finally
        {
            if(!closed)await TryClose(file).ConfigureAwait(false);
            if(!removed&&!token.IsCancellationRequested&&allowed())
            {
                using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(4));
                try
                {
                    var existing=await Lookup(directory.Handle,part,cleanup.Token).ConfigureAwait(false);
                    if(existing.Handle.AsSpan().SequenceEqual(file.Handle))
                    {await Remove(directory.Handle,part,cleanup.Token).ConfigureAwait(false);removed=true;temporary(null);}
                }
                catch(NfsStatusException error)when(error.Status==2){removed=true;temporary(null);}
                catch(Exception error)when(error is IOException or OperationCanceledException){}
            }
            if(fallback!=null)fallback.Cleaned=removed;
        }
    }
    public async ValueTask DisposeAsync()
    {
        try{if(minor>=1)await Shutdown41().ConfigureAwait(false);}
        finally{await rpc.DisposeAsync().ConfigureAwait(false);}
    }
}
