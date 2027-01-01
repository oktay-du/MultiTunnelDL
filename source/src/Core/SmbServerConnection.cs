using System.Buffers.Binary;
using System.IO.Enumeration;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed partial class SmbServerConnection:IDisposable
{
    internal sealed class Handle:IDisposable
    {
        internal readonly byte[] Id=RandomNumberGenerator.GetBytes(16);
        internal byte[]? ResumeKey;
        internal WebDavLocalEntry Entry;
        internal readonly FileStream? Reading;
        internal readonly PrivateShareStore.Upload? Upload;
        internal readonly uint Access;
        internal readonly DateTimeOffset Opened=DateTimeOffset.UtcNow;
        internal readonly PrivateShareStore.Coverage ReadCoverage=new();
        internal bool DeleteOnClose;
        internal int Cursor;
        internal string Pattern="*";
        internal WebDavLocalEntry[]? Listing;
        internal long Position;
        internal Handle(WebDavLocalEntry entry,uint access,FileStream? reading=null,PrivateShareStore.Upload? upload=null)
        {Entry=entry;Access=access;Reading=reading;Upload=upload;}
        internal WebDavLocalEntry Metadata=>Upload is {Published:false}?Upload.Entry:Entry;
        public void Dispose(){Reading?.Dispose();Upload?.Dispose();}
    }
    internal sealed class SharedSession(ulong id,SmbServerWire.Negotiated negotiated,SmbCrypto crypto,PrivateShareStore files)
    {
        internal readonly ulong Id=id;
        internal readonly SmbServerWire.Negotiated Negotiated=negotiated;
        internal readonly SmbCrypto Crypto=crypto;
        internal readonly SemaphoreSlim Operations=new(1,1);
        internal readonly Dictionary<string,Handle> Handles=new(StringComparer.Ordinal);
        internal uint Tree;
        internal int Channels=1;
        internal volatile bool Closed;
        internal void CloseHandles()
        {
            foreach(var handle in Handles.Values)
            {
                try{files.Sent(handle.Entry,handle.ReadCoverage.Bytes,handle.Opened);}
                finally{handle.Dispose();}
            }
            Handles.Clear();
        }
        internal void Dispose()
        {try{CloseHandles();}finally{Crypto.Dispose();Operations.Dispose();}}
    }
    // Owned by a single explicitly approved private share. Independent
    // connections cannot access a session without its signed binding proof.
    internal sealed class SessionRegistry
    {
        private readonly object gate=new();
        private readonly Dictionary<ulong,SharedSession> sessions=[];
        internal SharedSession Create(ulong id,SmbServerWire.Negotiated negotiated,SmbCrypto crypto,PrivateShareStore files)
        {
            var session=new SharedSession(id,negotiated,crypto,files);
            lock(gate)sessions.Add(id,session);
            return session;
        }
        internal SharedSession Attach(SmbServerWire.Header request,SmbServerWire.Negotiated negotiated)
        {
            lock(gate)
            {
                if(!sessions.TryGetValue(request.Session,out var session)||session.Closed||session.Channels>=4||
                    !session.Negotiated.Multichannel||!negotiated.Multichannel||
                    session.Negotiated.Client!=negotiated.Client||session.Negotiated.Dialect!=negotiated.Dialect||
                    session.Negotiated.Cipher!=negotiated.Cipher)
                    throw new IOException(I18n.Diagnostic("SMB channel does not fit the registered session.", "269652826517"));
                session.Crypto.Validate(request.Packet);
                session.Channels++;
                return session;
            }
        }
        internal void Release(SharedSession session)
        {
            lock(gate)
            {
                if(--session.Channels!=0)return;
                sessions.Remove(session.Id);
            }
            session.Dispose();
        }
    }
    private readonly Stream stream;
    private readonly PrivateShareStore files;
    private readonly string share,serverName;
    private readonly Guid serverId;
    private readonly bool requireEncryption,allowLegacy,multichannel;
    private readonly SessionRegistry registry;
    private readonly SmbNtlmServer? authentication;
    private readonly SmbKerberosAccess? kerberos;
    private SmbAuthentication? kerberosAuthentication;
    private readonly Func<bool> allowed;
    private readonly Func<LocalLinkAdapter[]> interfaces;
    private readonly Action<long> sent;
    private readonly Action<string,string> connected;
    private readonly byte[] preauth=new byte[64];
    private SharedSession? shared;
    private Dictionary<string,Handle> handles=>shared!.Handles;
    private readonly HashSet<ulong> messageIds=[];
    private SmbServerWire.Negotiated? negotiated;
    private SmbCrypto? crypto;
    private byte[]? negotiateRequest;
    private ulong sessionId;
    private uint tree{get=>shared?.Tree??0;set=>shared!.Tree=value;}
    private bool authenticated,challengeSent,mechanismSelected,rawNtlm,encrypted,closed,binding;
    private ulong highMessage;
    internal bool Authenticated=>authenticated;
    internal SmbServerConnection(Stream stream,PrivateShareStore files,string share,string serverName,Guid serverId,string user,byte[] passwordHash,
        bool requireEncryption,bool allowLegacy,Func<bool> allowed,Action<long> sent,Action<string,string> connected,
        SessionRegistry? registry=null,bool multichannel=false,Func<LocalLinkAdapter[]>? interfaces=null,SmbKerberosAccess? kerberos=null)
    {
        this.stream=stream;this.files=files;this.share=share;this.serverName=serverName;this.serverId=serverId;
        this.requireEncryption=requireEncryption;this.allowLegacy=allowLegacy;this.allowed=allowed;this.sent=sent;this.connected=connected;
        this.registry=registry??new();this.multichannel=multichannel&&registry!=null;
        this.interfaces=interfaces??(()=>[]);
        this.kerberos=kerberos;
        if(kerberos==null)authentication=new(user,passwordHash);
    }
    private void Require(CancellationToken token){token.ThrowIfCancellationRequested();if(!allowed())throw new IOException(I18n.Diagnostic("SMB release has been terminated.", "0f896167b8f0"));}
    private void Preauth(byte[] packet){SHA512.HashData([..preauth,..packet]).CopyTo(preauth,0);}
    private async Task<byte[]> Receive(CancellationToken token)
    {
        byte[] header=new byte[4];await stream.ReadExactlyAsync(header,token).ConfigureAwait(false);
        uint count=BinaryPrimitives.ReadUInt32BigEndian(header);
        if(count is <64 or >SmbWire.Limit)throw SmbWire.Invalid();
        byte[] packet=new byte[(int)count];await stream.ReadExactlyAsync(packet,token).ConfigureAwait(false);return packet;
    }
    private async Task Transmit(byte[] data,CancellationToken token)
    {
        byte[] header=new byte[4];BinaryPrimitives.WriteUInt32BigEndian(header,(uint)data.Length);
        await stream.WriteAsync(header,token).ConfigureAwait(false);await stream.WriteAsync(data,token).ConfigureAwait(false);
    }
    private void Message(SmbServerWire.Header request)
    {
        if((negotiated==null||negotiated.Dialect<0x0300)&&SmbWire.U16(request.Packet,8)!=0)
            throw SmbWire.Invalid();
        if(request.CreditCharge>16||request.Message==ulong.MaxValue||request.Message<highMessage&&highMessage-request.Message>256||
            !messageIds.Add(request.Message))throw new IOException(I18n.Diagnostic("SMB request number or credit has been reused.", "c4e9d93a480c"));
        highMessage=Math.Max(highMessage,request.Message);
        if(messageIds.Count>512)messageIds.RemoveWhere(value=>value<highMessage&&highMessage-value>256);
        if(messageIds.Count>512)throw new IOException(I18n.Diagnostic("Too many simultaneous SMB requests.", "ce9930cfe068"));
    }
    internal async Task Run(CancellationToken owner)
    {
        while(!closed&&shared?.Closed!=true)
        {
            Require(owner);
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(owner);
            deadline.CancelAfter(TimeSpan.FromSeconds(authenticated?120:30));var token=deadline.Token;
            byte[] packet=await Receive(token).ConfigureAwait(false);
            bool protectedFrame=packet[0]==0xfd;
            if(protectedFrame)
            {
                if(!authenticated||crypto==null)throw SmbWire.Invalid();
                packet=shared!.Crypto.Decrypt(packet,sessionId);
                encrypted=true;
            }
            var requests=SmbServerWire.Parse(packet);
            if(!authenticated)
            {
                if(protectedFrame||requests.Length!=1)throw SmbWire.Invalid();
                Message(requests[0]);await Handshake(requests[0],token).ConfigureAwait(false);continue;
            }
            if(encrypted&&!protectedFrame)throw new IOException(I18n.Diagnostic("SMB session requires encrypted messages.", "f827018658b9"));
            byte[] output;
            await shared!.Operations.WaitAsync(token).ConfigureAwait(false);
            try
            {
            if(shared.Closed)throw new IOException(I18n.Diagnostic("SMB session was logged off.", "6223154dfdce"));
            var responses=new List<byte[]>();byte[]? relatedFile=null;bool previousSucceeded=true;
            foreach(var request in requests)
            {
                Require(token);Message(request);
                if(!protectedFrame)crypto!.Validate(request.Packet);
                bool related=(request.Flags&4)!=0;
                ulong requestedSession=related&&request.Session==ulong.MaxValue?sessionId:request.Session;
                uint requestedTree=related&&request.Tree==uint.MaxValue?tree:request.Tree;
                if(requestedSession!=sessionId)throw SmbWire.Invalid();
                SmbServerWire.Result result;
                if(related&&!previousSucceeded)result=SmbServerWire.Error(SmbServerWire.RelatedFailure);
                else if(closed)result=SmbServerWire.Error(SmbServerWire.FileClosed);
                else
                {
                    try{result=await Dispatch(request,requestedTree,related?relatedFile:null,token).ConfigureAwait(false);}
                    catch(NotSupportedException){result=SmbServerWire.Error(SmbServerWire.NotSupported);}
                    catch(UnauthorizedAccessException){result=SmbServerWire.Error(SmbServerWire.AccessDenied);}
                    catch(FormatException){result=SmbServerWire.Error(SmbServerWire.InvalidParameter);}
                    catch(IOException){result=SmbServerWire.Error(SmbServerWire.AccessDenied);}
                }
                previousSucceeded=result.Status==0;
                if(result.FileId!=null)relatedFile=result.FileId;
                if(!related&&result.FileId==null)relatedFile=null;
                responses.Add(SmbServerWire.Response(request,result,sessionId,requestedTree));
                if(result.Close)closed=true;
            }
            for(int index=0;index<responses.Count;index++)
            {
                byte[] response=responses[index];
                if(index<responses.Count-1)
                {
                    Array.Resize(ref response,SmbWire.Align(response.Length));
                    SmbWire.U32(response,20,(uint)response.Length);responses[index]=response;
                }
                if(!protectedFrame)crypto!.Sign(response);
            }
            output=SmbServerWire.Join(responses);
            }
            finally{shared.Operations.Release();}
            await Transmit(protectedFrame?shared.Crypto.Encrypt(output,sessionId):output,token).ConfigureAwait(false);
        }
    }
    private async Task Handshake(SmbServerWire.Header request,CancellationToken token)
    {
        if(request.Tree!=0)throw SmbWire.Invalid();
        if(request.Command==SmbWire.Negotiate&&negotiated==null&&request.Session==0)
        {
            try{negotiated=SmbServerWire.Negotiate(request,serverId,requireEncryption,allowLegacy,multichannel,kerberos==null?SmbSpnego.Ntlm:SmbSpnego.Kerberos);}
            catch(IOException)
            {
                await Transmit(SmbServerWire.Response(request,SmbServerWire.Error(SmbServerWire.NotSupported),0,0),token).ConfigureAwait(false);
                closed=true;return;
            }
            negotiateRequest=request.Packet.ToArray();
            byte[] reply=SmbServerWire.Response(request,new(0,negotiated.Body),0,0);
            Preauth(request.Packet);Preauth(reply);await Transmit(reply,token).ConfigureAwait(false);return;
        }
        if(negotiated==null||request.Command!=SmbWire.SessionSetup)throw SmbWire.Invalid();
        try
        {
            var setup=SmbServerWire.Setup(request);
            if(sessionId==0)
            {
                if(setup.Binding)
                {
                    shared=registry.Attach(request,negotiated);
                    sessionId=shared.Id;binding=true;
                }
                else
                {
                    if(request.Session!=0)throw SmbWire.Invalid();
                    do{sessionId=BinaryPrimitives.ReadUInt64LittleEndian(RandomNumberGenerator.GetBytes(8));}
                    while(sessionId is 0 or ulong.MaxValue);
                }
            }
            else
            {
                if(request.Session!=sessionId||setup.Binding!=binding||shared?.Closed==true)throw SmbWire.Invalid();
                if(binding)shared!.Crypto.Validate(request.Packet);
            }
            byte[] security=setup.Security;
            string mechanism=kerberos==null?SmbSpnego.Ntlm:SmbSpnego.Kerberos;
            byte[]? incoming=SmbSpnego.ClientToken(security,!challengeSent,out bool raw,mechanism);
            if(raw)rawNtlm=true;
            byte[] response;
            byte[]? key=null;
            Preauth(request.Packet);
            if(kerberos!=null)
            {
                if(incoming==null)
                {
                    if(mechanismSelected||challengeSent)throw SmbWire.Invalid();
                    response=SmbSpnego.ServerResponse(null,false,true,mechanism);
                    mechanismSelected=true;
                }
                else
                {
                    kerberosAuthentication??=new();
                    byte[] outgoing=kerberosAuthentication.Step(incoming);
                    try
                    {
                        challengeSent=true;
                        bool complete=kerberosAuthentication.Complete;
                        response=SmbSpnego.ServerResponse(outgoing.Length==0?null:outgoing,complete,!mechanismSelected,mechanism);
                        mechanismSelected=true;
                        if(complete)
                        {
                            kerberosAuthentication.RequireIdentity(kerberos.Principal,kerberos.Service);
                            key=kerberosAuthentication.Key();
                        }
                    }
                    finally{CryptographicOperations.ZeroMemory(outgoing);}
                }
            }
            else if(!challengeSent)
            {
                if(incoming==null)
                {
                    if(mechanismSelected)throw SmbWire.Invalid();
                    mechanismSelected=true;response=SmbSpnego.ServerResponse(null,false,true);
                }
                else
                {
                    byte[] challenge=authentication!.Challenge(incoming);challengeSent=true;
                    response=rawNtlm?challenge:SmbSpnego.ServerResponse(challenge,false,true);
                }
            }
            else
            {
                if(incoming==null)throw SmbWire.Invalid();
                key=authentication!.Verify(incoming);
                response=rawNtlm?[]:SmbSpnego.ServerResponse(null,true,false);
            }
            if(key==null)
            {
                byte[] intermediate=SmbServerWire.Response(request,new(SmbWire.MoreProcessing,SmbServerWire.SetupResponse(response,false)),sessionId,0);
                if(binding)shared!.Crypto.Sign(intermediate);
                Preauth(intermediate);await Transmit(intermediate,token).ConfigureAwait(false);return;
            }
            try{crypto=new(negotiated.Dialect,negotiated.Cipher,key,preauth,true);}
            finally{CryptographicOperations.ZeroMemory(key);}
            encrypted=requireEncryption;
            if(encrypted&&!crypto.CanEncrypt)throw SmbWire.Invalid();
            byte[] final=SmbServerWire.Response(request,new(0,SmbServerWire.SetupResponse(response,encrypted)),sessionId,0);
            crypto.Sign(final);
            if(!binding)shared=registry.Create(sessionId,negotiated,crypto,files);
            else if(shared!.Closed)throw new IOException(I18n.Diagnostic("SMB session was logged off.", "6223154dfdce"));
            await Transmit(final,token).ConfigureAwait(false);authenticated=true;
            string dialect=negotiated.Dialect switch{0x0311=>"3.1.1",0x0302=>"3.0.2",0x0300=>"3.0",0x0210=>"2.1",_=>"2.0.2"};
            connected(dialect,(encrypted?"Encrypted":"Signed")+(kerberos!=null?" · Kerberos":"")+(binding?" · Multi-channel":""));
        }
        catch(Exception error)when(error is IOException or FormatException or CryptographicException or DecoderFallbackException)
        {
            byte[] failure=SmbServerWire.Response(request,SmbServerWire.Error(SmbServerWire.LogonFailure),sessionId,0);
            if(binding)shared?.Crypto.Sign(failure);
            await Transmit(failure,token).ConfigureAwait(false);
            closed=true;
        }
    }
    private async Task<SmbServerWire.Result> Dispatch(SmbServerWire.Header request,uint requestedTree,byte[]? related,CancellationToken token)
    {
        if(request.Command==SmbWire.TreeConnect)return ConnectTree(request);
        if(request.Command==SmbWire.Logoff)
        {
            _=SmbServerWire.Body(request,4,4);CloseHandles();tree=0;shared!.Closed=true;return SmbServerWire.Success(4,4) with{Close=true,Tree=0};
        }
        if(request.Command==SmbServerWire.Echo)
        {_=SmbServerWire.Body(request,4,4);return SmbServerWire.Success(4,4);}
        if(tree==0||requestedTree!=tree)return SmbServerWire.Error(SmbServerWire.BadNetworkName);
        return request.Command switch
        {
            SmbWire.TreeDisconnect=>DisconnectTree(request),
            SmbWire.Create=>Open(request),
            SmbWire.Close=>await Close(request,related,token).ConfigureAwait(false),
            SmbWire.Flush=>await Flush(request,related,token).ConfigureAwait(false),
            SmbWire.Read=>await Read(request,related,token).ConfigureAwait(false),
            SmbWire.Write=>await Write(request,related,token).ConfigureAwait(false),
            SmbWire.QueryDirectory=>Directory(request,related),
            SmbServerWire.QueryInfo=>QueryInfo(request,related),
            SmbWire.SetInfo=>await SetInfo(request,related,token).ConfigureAwait(false),
            11=>await Ioctl(request,related,token).ConfigureAwait(false),
            _=>SmbServerWire.Error(SmbServerWire.NotSupported)
        };
    }
    private SmbServerWire.Result ConnectTree(SmbServerWire.Header request)
    {
        byte[] body=SmbServerWire.Body(request,8,9);
        if(tree!=0||request.Tree!=0||SmbWire.U16(body,2)!=0)return SmbServerWire.Error(SmbServerWire.NotSupported);
        string path=SmbServerWire.Name(request.Packet,SmbWire.U16(body,4),SmbWire.U16(body,6));
        string[] parts=path.Split('\\',StringSplitOptions.RemoveEmptyEntries);
        if(!path.StartsWith("\\\\",StringComparison.Ordinal)||parts.Length!=2||
            !parts[1].Equals(share,StringComparison.OrdinalIgnoreCase)||
            !parts[0].Equals(serverName,StringComparison.OrdinalIgnoreCase)&&!parts[0].Equals("MULTITUNNELDL",StringComparison.OrdinalIgnoreCase))
            return SmbServerWire.Error(SmbServerWire.BadNetworkName);
        tree=1;byte[] result=new byte[16];SmbWire.U16(result,0,16);result[2]=1;
        if(encrypted)SmbWire.U32(result,4,0x8000);
        // Read attributes/list/data, synchronize, plus write/create only in the incoming folder.
        SmbWire.U32(result,12,files.Writable?0x001301bfU:0x001200a9U);
        return new(0,result,Tree:tree);
    }
    private SmbServerWire.Result DisconnectTree(SmbServerWire.Header request)
    {
        _=SmbServerWire.Body(request,4,4);CloseHandles();tree=0;return SmbServerWire.Success(4,4);
    }
    private static string Resource(string name)=>PrivateShareStore.PathName(name.TrimStart('\\'));
    private SmbServerWire.Result Open(SmbServerWire.Header request)
    {
        byte[] body=SmbServerWire.Body(request,56,57);
        if(handles.Count>=64)return SmbServerWire.Error(SmbServerWire.SharingViolation);
        uint access=SmbWire.U32(body,24),disposition=SmbWire.U32(body,36),options=SmbWire.U32(body,40);
        bool writable=(access&0x50010116U)!=0,folder=(options&1)!=0,regular=(options&0x40)!=0;
        if(disposition>5||(options&0x2000)!=0||folder&&regular)return SmbServerWire.Error(SmbServerWire.InvalidParameter);
        uint contextOffset=SmbWire.U32(body,48),contextLength=SmbWire.U32(body,52);
        if(contextLength!=0)_=SmbWire.Buffer(request.Packet,contextOffset,contextLength,65536);
        string path=Resource(SmbServerWire.Name(request.Packet,SmbWire.U16(body,44),SmbWire.U16(body,46)));
        var entry=files.Entry(path);Handle handle;bool created=false;
        if(entry!=null)
        {
            if(disposition==2)return SmbServerWire.Error(SmbServerWire.NameCollision);
            bool mutableDirectory=entry.Directory&&files.PackageUploads&&files.VirtualFolder(path);
            if(disposition is 0 or 4 or 5||(writable||(options&0x1000)!=0)&&!mutableDirectory)
                return SmbServerWire.Error(SmbServerWire.AccessDenied);
            if(folder&&!entry.Directory)return SmbServerWire.Error(SmbServerWire.NotDirectory);
            if(regular&&entry.Directory)return SmbServerWire.Error(SmbServerWire.IsDirectory);
            handle=new(entry,access,entry.Directory?null:files.Read(entry)){DeleteOnClose=mutableDirectory&&(options&0x1000)!=0};
        }
        else
        {
            if(!writable||disposition is not (2 or 3 or 5))return SmbServerWire.Error(SmbServerWire.NameNotFound);
            if(folder)
            {
                if(!files.PackageUploads)return SmbServerWire.Error(SmbServerWire.AccessDenied);
                files.CreateFolder(path);entry=files.Entry(path)??throw new IOException(I18n.Diagnostic("The SMB folder was not created.", "2c9ae374f6b1"));
                handle=new(entry,access){DeleteOnClose=(options&0x1000)!=0};
            }
            else
            {
                var upload=files.Create(path);handle=new(upload.Entry,access,upload:upload){DeleteOnClose=(options&0x1000)!=0};
            }
            created=true;
        }
        handles.Add(Convert.ToHexString(handle.Id),handle);
        return new(0,SmbServerWire.Opened(handle.Metadata,handle.Id,created),handle.Id);
    }
    private Handle? Get(byte[] body,int offset,byte[]? related)
    {
        byte[] id=body.AsSpan(offset,16).ToArray();
        if(id.AsSpan().IndexOfAnyExcept((byte)255)<0&&related!=null)id=related;
        return handles.GetValueOrDefault(Convert.ToHexString(id));
    }
    private async Task<SmbServerWire.Result> Close(SmbServerWire.Header request,byte[]? related,CancellationToken token)
    {
        byte[] body=SmbServerWire.Body(request,24,24);var handle=Get(body,8,related);
        if(handle==null)return SmbServerWire.Error(SmbServerWire.FileClosed);
        handles.Remove(Convert.ToHexString(handle.Id));
        try
        {
            if(handle.Entry.Directory&&handle.DeleteOnClose&&files.VirtualFolder(handle.Entry.Name))
                files.RemoveFolder(handle.Entry.Name);
            if(handle.Upload is {Published:false} upload&&!handle.DeleteOnClose&&!PrivateShareStore.Temporary(upload.Name))
            {
                await files.Complete(upload,upload.Name,token).ConfigureAwait(false);
                handle.Entry=files.Entry(upload.Name)??upload.Entry;
            }
            files.Sent(handle.Entry,handle.ReadCoverage.Bytes,handle.Opened);
            return new(0,SmbServerWire.Closed(handle.Metadata));
        }
        finally{handle.Dispose();}
    }
    private async Task<SmbServerWire.Result> Flush(SmbServerWire.Header request,byte[]? related,CancellationToken token)
    {
        byte[] body=SmbServerWire.Body(request,24,24);var handle=Get(body,8,related);
        if(handle==null)return SmbServerWire.Error(SmbServerWire.FileClosed);
        if(handle.Upload is {Published:false} upload)await upload.Flush(token).ConfigureAwait(false);
        return SmbServerWire.Success(4,4);
    }
    private async Task<SmbServerWire.Result> Read(SmbServerWire.Header request,byte[]? related,CancellationToken token)
    {
        byte[] body=SmbServerWire.Body(request,48,49);var handle=Get(body,16,related);
        if(handle==null)return SmbServerWire.Error(SmbServerWire.FileClosed);
        if(handle.Reading==null)return SmbServerWire.Error(SmbServerWire.AccessDenied);
        uint length=SmbWire.U32(body,4);ulong offset=SmbWire.U64(body,8);
        if(length>SmbWire.Chunk||offset>long.MaxValue||SmbWire.U32(body,36)!=0)return SmbServerWire.Error(SmbServerWire.InvalidParameter);
        var file=handle.Reading;files.Require();
        if(file.Length!=handle.Entry.Bytes||File.GetLastWriteTimeUtc(file.Name).Ticks!=handle.Entry.Modified)
            return SmbServerWire.Error(SmbServerWire.AccessDenied);
        if(offset>=(ulong)file.Length&&length!=0)return SmbServerWire.Error(SmbWire.EndOfFile);
        int count=(int)Math.Min(length,(ulong)file.Length-Math.Min(offset,(ulong)file.Length));
        byte[] result=new byte[16+count];SmbWire.U16(result,0,17);result[2]=80;SmbWire.U32(result,4,(uint)count);
        if(count>0)
        {
            file.Position=(long)offset;await file.ReadExactlyAsync(result.AsMemory(16,count),token).ConfigureAwait(false);
            handle.ReadCoverage.Add((long)offset,(long)offset+count);handle.Position=(long)offset+count;sent(count);
        }
        return new(0,result);
    }
    private async Task<SmbServerWire.Result> Write(SmbServerWire.Header request,byte[]? related,CancellationToken token)
    {
        byte[] body=SmbServerWire.Body(request,48,49);var handle=Get(body,16,related);
        if(handle==null)return SmbServerWire.Error(SmbServerWire.FileClosed);
        if(handle.Upload is not {Published:false} upload)return SmbServerWire.Error(SmbServerWire.AccessDenied);
        uint length=SmbWire.U32(body,4);ulong offset=SmbWire.U64(body,8);
        if(length>SmbWire.Chunk||offset>long.MaxValue||SmbWire.U32(body,32)!=0)return SmbServerWire.Error(SmbServerWire.InvalidParameter);
        byte[] data=SmbWire.Buffer(request.Packet,SmbWire.U16(body,2),length,SmbWire.Chunk);
        await upload.Write((long)offset,data,token).ConfigureAwait(false);handle.Position=(long)offset+data.Length;
        if((SmbWire.U32(body,44)&1)!=0)await upload.Flush(token).ConfigureAwait(false);
        byte[] response=new byte[16];SmbWire.U16(response,0,17);SmbWire.U32(response,4,length);return new(0,response);
    }
    private static ulong StableId(string name)=>BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(name.ToUpperInvariant())));
    private SmbServerWire.Result Directory(SmbServerWire.Header request,byte[]? related)
    {
        byte[] body=SmbServerWire.Body(request,32,33);var handle=Get(body,8,related);
        if(handle==null)return SmbServerWire.Error(SmbServerWire.FileClosed);
        if(!handle.Entry.Directory)return SmbServerWire.Error(SmbServerWire.NotDirectory);
        byte type=body[2],flags=body[3];int limit=(int)Math.Min(SmbWire.U32(body,28),SmbWire.Chunk);
        if(type is not (1 or 2 or 3 or 12 or 37 or 38 or 60))return SmbServerWire.Error(SmbServerWire.NotSupported);
        if(limit==0)return SmbServerWire.Error(SmbServerWire.BufferTooSmall);
        string pattern=SmbServerWire.Name(request.Packet,SmbWire.U16(body,24),SmbWire.U16(body,26));
        if(pattern.Length>240||pattern.Contains('/')||pattern.Contains('\\')||pattern.Any(char.IsControl))
            return SmbServerWire.Error(SmbServerWire.InvalidParameter);
        if(handle.Listing==null||(flags&0x11)!=0)
        {
            if(pattern.Length>0)handle.Pattern=pattern;
            handle.Listing=files.Children(handle.Entry.Name).Where(entry=>FileSystemName.MatchesWin32Expression(handle.Pattern,
                entry.Name.Split('/')[^1],true)).ToArray();handle.Cursor=0;
        }
        if((flags&4)!=0)handle.Cursor=(int)Math.Min(SmbWire.U32(body,4),(uint)handle.Listing.Length);
        if(handle.Cursor>=handle.Listing.Length)return SmbServerWire.Error(handle.Cursor==0&&(flags&1)!=0?SmbWire.NoSuchFile:SmbWire.NoMoreFiles);
        var records=new List<byte[]>();int count=0;
        while(handle.Cursor<handle.Listing.Length)
        {
            var entry=handle.Listing[handle.Cursor];string name=entry.Name.Split('/')[^1];
            byte[] record=SmbServerWire.DirectoryEntry(entry,name,type,(uint)handle.Cursor,StableId(entry.Name));
            if(count+record.Length>limit)break;
            records.Add(record);count+=record.Length;handle.Cursor++;
            if((flags&2)!=0)break;
        }
        if(records.Count==0)return SmbServerWire.Error(SmbServerWire.BufferTooSmall);
        for(int index=0;index<records.Count-1;index++)SmbWire.U32(records[index],0,(uint)records[index].Length);
        byte[] bytes=new byte[count];int position=0;
        foreach(byte[] record in records){record.CopyTo(bytes,position);position+=record.Length;}
        return new(0,SmbServerWire.BufferResponse(bytes));
    }
    private SmbServerWire.Result QueryInfo(SmbServerWire.Header request,byte[]? related)
    {
        byte[] body=SmbServerWire.Body(request,40,41);var handle=Get(body,24,related);
        if(handle==null)return SmbServerWire.Error(SmbServerWire.FileClosed);
        uint maximum=SmbWire.U32(body,4);
        ulong volume=BinaryPrimitives.ReadUInt64LittleEndian(serverId.ToByteArray());
        byte[]? data=body[2] switch
        {
            1=>SmbServerInformation.File(body[3],handle.Metadata,StableId(handle.Metadata.Name),volume,handle.Access,handle.Position,handle.DeleteOnClose),
            2=>SmbServerInformation.Volume(body[3],share,volume,files.Writable,files.Maximum,files.Available,files.CloneBlockSize),
            _=>null
        };
        if(data==null)return SmbServerWire.Error(SmbServerWire.NotSupported);
        if(data.Length>maximum)return SmbServerWire.Error(SmbServerWire.BufferTooSmall);
        return new(0,SmbServerWire.BufferResponse(data));
    }
    private async Task<SmbServerWire.Result> SetInfo(SmbServerWire.Header request,byte[]? related,CancellationToken token)
    {
        byte[] body=SmbServerWire.Body(request,32,33);var handle=Get(body,16,related);
        if(handle==null)return SmbServerWire.Error(SmbServerWire.FileClosed);
        if(body[2]!=1)return SmbServerWire.Error(SmbServerWire.NotSupported);
        byte[] data=SmbWire.Buffer(request.Packet,SmbWire.U16(body,8),SmbWire.U32(body,4),65536);
        if(body[3]==14&&data.Length==8&&SmbWire.U64(data,0)<=long.MaxValue)
        {handle.Position=(long)SmbWire.U64(data,0);return SmbServerWire.Success(2,2);}
        if(handle.Entry.Directory)
        {
            if(!files.PackageUploads||!files.VirtualFolder(handle.Entry.Name)||(handle.Access&0x10000U)==0)
                return SmbServerWire.Error(SmbServerWire.AccessDenied);
            if(body[3]==13&&data.Length==1)
            {handle.DeleteOnClose=data[0]!=0;return SmbServerWire.Success(2,2);}
            if(body[3]!=10||data.Length<20||data[0]!=0||SmbWire.U64(data,8)!=0||!files.PackageDirectory(handle.Entry.Name))
                return SmbServerWire.Error(SmbServerWire.AccessDenied);
            uint nameLength=SmbWire.U32(data,16);
            if(nameLength!=data.Length-20||nameLength%2!=0)return SmbServerWire.Error(SmbServerWire.InvalidParameter);
            string target=Resource(new UnicodeEncoding(false,false,true).GetString(data,20,(int)nameLength));
            if(handles.Values.Any(other=>!ReferenceEquals(other,handle)&&WebDavLocks.AtOrBelow(handle.Entry.Name,other.Entry.Name)))
                return SmbServerWire.Error(SmbServerWire.SharingViolation);
            var publication=await files.PublishPackage(handle.Entry.Name,target,token).ConfigureAwait(false);
            if(publication.Result.State is not ("received" or "saved-unindexed"))
                return SmbServerWire.Error(SmbServerWire.AccessDenied);
            handle.Entry=publication.Renamed[handle.Entry.Name];handle.Listing=null;handle.DeleteOnClose=false;
            return SmbServerWire.Success(2,2);
        }
        if(handle.Upload is not {Published:false} upload)return SmbServerWire.Error(SmbServerWire.AccessDenied);
        switch(body[3])
        {
            case 4 when data.Length>=40:upload.Modified=SmbWire.FileTime(SmbWire.U64(data,16));break;
            case 10 when data.Length>=20:
                if(data[0]!=0||SmbWire.U64(data,8)!=0)return SmbServerWire.Error(SmbServerWire.AccessDenied);
                uint length=SmbWire.U32(data,16);
                if(length!=data.Length-20||length%2!=0)return SmbServerWire.Error(SmbServerWire.InvalidParameter);
                string target=Resource(new UnicodeEncoding(false,false,true).GetString(data,20,(int)length));
                await files.Complete(upload,target,token).ConfigureAwait(false);
                handle.Entry=files.Entry(upload.Name)??upload.Entry;handle.DeleteOnClose=false;break;
            case 13 when data.Length==1:handle.DeleteOnClose=data[0]!=0;break;
            case 19 when data.Length==8:
                if(SmbWire.U64(data,0)>(ulong)files.Maximum)return SmbServerWire.Error(SmbServerWire.DiskFull);break;
            case 20 when data.Length==8&&SmbWire.U64(data,0)<=long.MaxValue:
                upload.SetLength((long)SmbWire.U64(data,0));break;
            default:return SmbServerWire.Error(SmbServerWire.NotSupported);
        }
        return SmbServerWire.Success(2,2);
    }
    private async Task<SmbServerWire.Result> Ioctl(SmbServerWire.Header request,byte[]? related,CancellationToken token)
    {
        byte[] body=SmbServerWire.Body(request,56,57);
        uint code=SmbWire.U32(body,4);
        if(code is ResumeKeyIoctl or CopyChunkIoctl or CopyChunkWriteIoctl or CloneExtentsIoctl)
            return await CopyIoctl(request,body,code,related,token).ConfigureAwait(false);
        if(code==0x001401fc&&negotiated?.Multichannel==true)return SmbServerWire.InterfaceInformation(request,interfaces());
        if(code!=0x00140204||negotiated==null||negotiateRequest==null)return SmbServerWire.Error(SmbServerWire.NotSupported);
        byte[] input=SmbWire.Buffer(request.Packet,SmbWire.U32(body,24),SmbWire.U32(body,28),1024);
        if(input.Length<24||SmbWire.U32(input,0)!=SmbWire.U32(negotiateRequest,72)||
            !input.AsSpan(4,16).SequenceEqual(negotiateRequest.AsSpan(76,16))||
            SmbWire.U16(input,20)!=SmbWire.U16(negotiateRequest,68))return SmbServerWire.Error(SmbServerWire.AccessDenied);
        int count=SmbWire.U16(input,22);
        if(count<1||24+count*2!=input.Length||!Enumerable.Range(0,count).Any(index=>SmbWire.U16(input,24+index*2)==negotiated.Dialect))
            return SmbServerWire.Error(SmbServerWire.AccessDenied);
        byte[] result=new byte[72];SmbWire.U16(result,0,49);SmbWire.U32(result,4,code);body.AsSpan(8,16).CopyTo(result.AsSpan(8));
        SmbWire.U32(result,32,112);SmbWire.U32(result,36,24);SmbWire.U32(result,48,(negotiated.Cipher!=0?0x40U:0U)|(negotiated.Multichannel?8U:0));
        serverId.ToByteArray().CopyTo(result,52);SmbWire.U16(result,68,3);SmbWire.U16(result,70,negotiated.Dialect);
        return new(0,result);
    }
    private void CloseHandles()=>shared!.CloseHandles();
    public void Dispose()
    {
        try
        {
            if(shared!=null)
            {
                if(!ReferenceEquals(crypto,shared.Crypto))crypto?.Dispose();
                registry.Release(shared);
            }
            else crypto?.Dispose();
        }
        finally{authentication?.Dispose();kerberosAuthentication?.Dispose();CryptographicOperations.ZeroMemory(preauth);}
    }
}
