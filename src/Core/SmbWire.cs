using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal static class SmbWire
{
    internal const ushort Negotiate=0,SessionSetup=1,Logoff=2,TreeConnect=3,TreeDisconnect=4,Create=5,Close=6,Flush=7,Read=8,Write=9,
        QueryDirectory=14,SetInfo=17;
    internal const uint Success=0,Pending=0x00000103,MoreProcessing=0xc0000016,NoMoreFiles=0x80000006,
        NoSuchFile=0xc000000f,EndOfFile=0xc0000011,PathNotCovered=0xc0000257;
    internal const int HeaderSize=64,Limit=1024*1024,Chunk=65536;
    internal static ushort U16(ReadOnlySpan<byte> data,int offset)=>BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
    internal static uint U32(ReadOnlySpan<byte> data,int offset)=>BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    internal static ulong U64(ReadOnlySpan<byte> data,int offset)=>BinaryPrimitives.ReadUInt64LittleEndian(data[offset..]);
    internal static void U16(Span<byte> data,int offset,ushort value)=>BinaryPrimitives.WriteUInt16LittleEndian(data[offset..],value);
    internal static void U32(Span<byte> data,int offset,uint value)=>BinaryPrimitives.WriteUInt32LittleEndian(data[offset..],value);
    internal static void U64(Span<byte> data,int offset,ulong value)=>BinaryPrimitives.WriteUInt64LittleEndian(data[offset..],value);
    internal static int Align(int size)=>(size+7)&~7;
    internal static IOException Invalid()=>new("Invalid SMB protocol response.");
    internal static byte[] Buffer(byte[] packet,uint offset,uint length,int maximum=Limit)
    {
        if(length>maximum || offset>packet.Length || length>packet.Length-offset || offset<HeaderSize && length!=0)throw Invalid();
        return packet.AsSpan((int)offset,(int)length).ToArray();
    }
    internal static byte[] Header(ushort command,ulong id,ulong session,uint tree,int bodyLength,ushort charge=1)
    {
        byte[] packet=new byte[HeaderSize+bodyLength];
        packet[0]=0xfe;packet[1]=(byte)'S';packet[2]=(byte)'M';packet[3]=(byte)'B';
        U16(packet,4,64);U16(packet,6,charge);U16(packet,12,command);U16(packet,14,4);
        U64(packet,24,id);U32(packet,32,(uint)Environment.ProcessId);U32(packet,36,tree);U64(packet,40,session);
        return packet;
    }
    private static byte[] Context(ushort type,byte[] data)
    {byte[] result=new byte[Align(8+data.Length)];U16(result,0,type);U16(result,2,(ushort)data.Length);data.CopyTo(result,8);return result;}
    internal static byte[] NegotiateBody(bool legacy,Guid? clientGuid=null,bool multichannel=false,ushort? exactDialect=null)
    {
        ushort[] versions=exactDialect.HasValue?[exactDialect.Value]:legacy?[0x0202,0x0210,0x0300,0x0302,0x0311]:[0x0300,0x0302,0x0311];
        byte[] contexts=[];
        int bodyOffset=36+versions.Length*2;
        if(versions.Contains((ushort)0x0311))
        {
            byte[] preauth=new byte[38];U16(preauth,0,1);U16(preauth,2,32);U16(preauth,4,1);RandomNumberGenerator.Fill(preauth.AsSpan(6));
            byte[] encryption=new byte[6];U16(encryption,0,2);U16(encryption,2,2);U16(encryption,4,1);
            byte[] signing=new byte[4];U16(signing,0,1);U16(signing,2,1);
            contexts=[..Context(1,preauth),..Context(2,encryption),..Context(8,signing)];
            bodyOffset=Align(HeaderSize+bodyOffset)-HeaderSize;
        }
        byte[] body=new byte[bodyOffset+contexts.Length];
        U16(body,0,36);U16(body,2,(ushort)versions.Length);U16(body,4,3);U32(body,8,0x41U|(multichannel?8U:0U));
        (clientGuid??Guid.NewGuid()).ToByteArray().CopyTo(body,12);
        if(contexts.Length>0){U32(body,28,(uint)(HeaderSize+bodyOffset));U16(body,32,3);}
        for(int i=0;i<versions.Length;i++)U16(body,36+i*2,versions[i]);
        contexts.CopyTo(body,bodyOffset);return body;
    }
    internal sealed record Negotiation(ushort Dialect,ushort Cipher,Guid Server,uint ReadSize,uint WriteSize,uint TransactionSize,bool Multichannel=false)
    {internal bool Encryption=>Cipher!=0;internal string Version=>Dialect switch{0x0202=>"2.0.2",0x0210=>"2.1",0x0300=>"3.0",0x0302=>"3.0.2",_=>"3.1.1"};}
    internal static Negotiation ParseNegotiate(byte[] packet,bool legacy)
    {
        var body=packet.AsSpan(HeaderSize);
        if(body.Length<64 || U16(body,0)!=65 || (U16(body,2)&1)==0)throw Invalid();
        ushort dialect=U16(body,4),count=U16(body,6);
        if(dialect is not (0x0202 or 0x0210 or 0x0300 or 0x0302 or 0x0311) || !legacy && dialect<0x0300)
            throw new IOException(I18n.Diagnostic("SMB server does not offer a suitable protocol version.", "42019d3bc37c"));
        var guid=new Guid(body.Slice(8,16));
        uint capabilities=U32(body,24),transaction=U32(body,28),read=U32(body,32),write=U32(body,36);
        if(transaction<1024 || read==0 || write==0 || guid==Guid.Empty)throw Invalid();
        ushort cipher=dialect>=0x0300 && (capabilities&0x40)!=0?(ushort)1:(ushort)0;
        if(dialect==0x0311)
        {
            uint offset=U32(body,60);bool sha=false,enc=false,sign=false;cipher=0;
            if(count is <1 or >16 || offset<128 || (offset&7)!=0 || offset>packet.Length)throw Invalid();
            for(int i=0;i<count;i++)
            {
                if(offset>packet.Length-8)throw Invalid();
                ushort type=U16(packet,(int)offset),length=U16(packet,(int)offset+2);
                var data=Buffer(packet,offset+8,length,65535);
                if(type==1)
                {
                    if(sha || data.Length<6 || U16(data,0)!=1 || U16(data,4)!=1 || data.Length!=6+U16(data,2))throw Invalid();
                    sha=true;
                }
                else if(type==2)
                {
                    if(enc || data.Length!=4 || U16(data,0)!=1 || U16(data,2) is not (1 or 2))throw Invalid();
                    cipher=U16(data,2);enc=true;
                }
                else if(type==8)
                {
                    if(sign || data.Length!=4 || U16(data,0)!=1 || U16(data,2)!=1)throw Invalid();
                    sign=true;
                }
                offset+=(uint)Align(8+length);
            }
            if(!sha)throw Invalid();
        }
        return new(dialect,cipher,guid,Math.Min(read,Chunk),Math.Min(write,Chunk),Math.Min(transaction,Chunk),dialect>=0x0300&&(capabilities&8)!=0);
    }
    internal static byte[] Setup(byte[] security,bool binding=false)
    {
        if(security.Length>ushort.MaxValue)throw new IOException(I18n.Diagnostic("SMB credentials are too large.", "191c772b2f4c"));
        byte[] body=new byte[24+security.Length];
        U16(body,0,25);body[2]=binding?(byte)1:(byte)0;body[3]=3;U32(body,4,1);
        U16(body,12,88);U16(body,14,(ushort)security.Length);security.CopyTo(body,24);return body;
    }
    internal static byte[] SetupToken(byte[] packet,out ushort flags)
    {
        var body=packet.AsSpan(HeaderSize);
        if(body.Length<8 || U16(body,0)!=9)throw Invalid();
        flags=U16(body,2);return Buffer(packet,U16(body,4),U16(body,6),65535);
    }
    internal static byte[] Tree(string path)
    {
        byte[] value=Encoding.Unicode.GetBytes(path);
        if(value.Length>ushort.MaxValue)throw new FormatException(I18n.Diagnostic("SMB release path is too long.", "652c2ba9915c"));
        byte[] body=new byte[8+value.Length];U16(body,0,9);U16(body,4,72);U16(body,6,(ushort)value.Length);value.CopyTo(body,8);return body;
    }
    internal static byte[] Open(string path,bool folder,bool upload,bool attributesOnly=false,bool renameDirectory=false)
    {
        byte[] name=Encoding.Unicode.GetBytes(path.Replace('/','\\'));
        if(name.Length>ushort.MaxValue)throw new FormatException(I18n.Diagnostic("SMB file path is too long.", "665c11f9c7e6"));
        byte[] body=new byte[56+Math.Max(1,name.Length)];
        U16(body,0,57);U32(body,4,2); // Impersonation
        uint access=attributesOnly?0x00100080U:folder?(upload?0x00110187U:renameDirectory?0x00110081U:0x00100081U):
            upload?0x00110182U:0x00100081U;
        U32(body,24,access);U32(body,28,folder?0U:0x80U);U32(body,32,attributesOnly?7U:upload||renameDirectory?0U:1U);
        U32(body,36,upload?2U:1U);U32(body,40,0x00200000U|(folder?0x00000021U:0x00000060U));
        if(name.Length>0){U16(body,44,120);U16(body,46,(ushort)name.Length);name.CopyTo(body,56);}
        return body;
    }
    internal sealed record Opened(byte[] FileId,long Size,DateTimeOffset? Modified,bool Directory,uint Attributes);
    internal static Opened ParseOpen(byte[] packet)
    {
        var body=packet.AsSpan(HeaderSize);
        if(body.Length<88 || U16(body,0)!=89 || U64(body,48)>long.MaxValue)throw Invalid();
        uint attributes=U32(body,56);
        return new(body.Slice(64,16).ToArray(),(long)U64(body,48),FileTime(U64(body,24)),(attributes&0x10)!=0,attributes);
    }
    internal static DateTimeOffset? FileTime(ulong value)
    {try{return value==0||value>long.MaxValue?null:DateTimeOffset.FromFileTime((long)value).ToUniversalTime();}catch(ArgumentOutOfRangeException){return null;}}
    internal static byte[] CloseBody(byte[] id)
    {byte[] body=new byte[24];U16(body,0,24);id.CopyTo(body,8);return body;}
    internal static byte[] Query(byte[] id,bool restart,uint size)
    {
        byte[] body=new byte[restart?34:33];U16(body,0,33);body[2]=1;body[3]=restart?(byte)1:(byte)0;id.CopyTo(body,8);
        if(restart){U16(body,24,96);U16(body,26,2);body[32]=(byte)'*';}U32(body,28,size);return body;
    }
    internal static byte[] ReadBody(byte[] id,int count,long offset)
    {
        byte[] body=new byte[49];U16(body,0,49);U32(body,4,(uint)count);U64(body,8,(ulong)offset);id.CopyTo(body,16);return body;
    }
    internal static byte[] WriteBody(byte[] id,ReadOnlySpan<byte> value,long offset)
    {
        byte[] body=new byte[48+value.Length];U16(body,0,49);U16(body,2,112);U32(body,4,(uint)value.Length);
        U64(body,8,(ulong)offset);id.CopyTo(body,16);value.CopyTo(body.AsSpan(48));return body;
    }
    internal static byte[] Set(byte[] id,byte info,byte[] value)
    {
        byte[] body=new byte[32+value.Length];U16(body,0,33);body[2]=1;body[3]=info;U32(body,4,(uint)value.Length);
        U16(body,8,96);id.CopyTo(body,16);value.CopyTo(body,32);return body;
    }
    internal static byte[] Rename(string path)
    {
        byte[] name=Encoding.Unicode.GetBytes(path.Replace('/','\\'));byte[] body=new byte[20+name.Length];
        U32(body,16,(uint)name.Length);name.CopyTo(body,20);return body;
    }
}

internal sealed partial class SmbSession:IAsyncDisposable
{
    internal sealed class SmbStatusException(uint status):IOException(I18n.Diagnostic("SMB server reports 0x", "98055813ab3b")+status.ToString("X8")+".")
    {internal uint Status{get;}=status;}
    private readonly Stream stream;
    private readonly Func<bool> allowed;
    private readonly LocalLink link;
    private readonly SmbSession? parent;
    private readonly Guid clientGuid;
    private readonly SmbChannelRoute channelRoute;
    private long nextLinkCheck;
    private int cachedLink;
    private readonly byte[] preauth=new byte[64];
    private ulong messageId,sessionId;
    private uint tree;
    private ushort credits=1;
    private SmbCrypto? crypto;
    private bool encrypted,treeEncrypted,authenticated,disposed,broken;
    private string dfsPrefix="";
    internal bool IsDfsShare{get;private set;}
    internal SmbWire.Negotiation Negotiated{get;private set;}=null!;
    internal string Security=>encrypted||treeEncrypted?"Encrypted":"Signed";
    internal string Authentication{get;private set;}="NTLMv2";
    private SmbSession(Stream stream,Func<bool> allowed,LocalLink link,IPAddress peer,int port,SmbSession? parent=null)
    {
        this.stream=stream;this.allowed=allowed;this.link=link;this.parent=parent;
        clientGuid=parent?.clientGuid??Guid.NewGuid();channelRoute=new(link.View.Address,peer.ToString(),port,link.View.Id);
    }
    private bool LinkAvailable()
    {
        long now=Environment.TickCount64;
        if(now>=Volatile.Read(ref nextLinkCheck))
        {
            Volatile.Write(ref cachedLink,link.Available()?1:0);
            Volatile.Write(ref nextLinkCheck,now+250);
        }
        return Volatile.Read(ref cachedLink)!=0;
    }
    private void Require(){if(disposed || broken || !allowed()||!LinkAvailable())throw new IOException(I18n.Diagnostic("The selected SMB connection was terminated or revoked.", "c54bf741de92"));}
    private void Preauth(byte[] packet)
    {
        byte[] data=[..preauth,..packet];SHA512.HashData(data).CopyTo(preauth,0);
    }
    internal static async Task<SmbSession> Connect(LocalLink link,IPAddress peer,int port,string share,string serverName,string user,string domain,
        string password,bool legacy,bool requireEncryption,Guid? expected,Func<bool> allowed,CancellationToken token,bool ipc=false,
        string authentication="ntlm",bool allowWindowsAuthentication=false,bool multichannel=false)
    {
        OfflineTestGuard.RequireLive("Direct SMB file access");
        if(authentication is not ("ntlm" or "kerberos-account" or "kerberos-current")||
            authentication!="ntlm"&&!allowWindowsAuthentication)
            throw new FormatException(I18n.Diagnostic("SMB authentication is not released.", "81f42704bb9b"));
        using var connect=CancellationTokenSource.CreateLinkedTokenSource(token);connect.CancelAfter(TimeSpan.FromSeconds(15));
        var stream=await link.Connect(peer,port,connect.Token).ConfigureAwait(false);var session=new SmbSession(stream,allowed,link,peer,port);
        try
        {
            await session.Negotiate(legacy,expected,connect.Token,multichannel).ConfigureAwait(false);
            if(requireEncryption && !session.Negotiated.Encryption)throw new IOException(I18n.Diagnostic("The selected SMB server does not support SMB3 encryption.", "4872c733b709"));
            await session.Authenticate(serverName,user,domain,password,requireEncryption,authentication,allowWindowsAuthentication,connect.Token).ConfigureAwait(false);
            if(ipc&&!share.Equals("IPC$",StringComparison.OrdinalIgnoreCase))throw new FormatException("DFS needs IPC$.");
            await session.TreeConnect(serverName,share,connect.Token,ipc).ConfigureAwait(false);return session;
        }
        catch{await session.DisposeAsync().ConfigureAwait(false);throw;}
    }
    internal static async Task<SmbWire.Negotiation> Probe(LocalLink link,IPAddress peer,int port,bool legacy,Func<bool> allowed,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("SMB-Protokollabfrage");
        using var connect=CancellationTokenSource.CreateLinkedTokenSource(token);connect.CancelAfter(TimeSpan.FromSeconds(15));
        await using var session=new SmbSession(await link.Connect(peer,port,connect.Token).ConfigureAwait(false),allowed,link,peer,port);
        await session.Negotiate(legacy,null,connect.Token,multichannel:true).ConfigureAwait(false);return session.Negotiated;
    }
    private async Task Negotiate(bool legacy,Guid? expected,CancellationToken token,bool multichannel=false,ushort? exactDialect=null)
    {
        var reply=await Exchange(SmbWire.Negotiate,SmbWire.NegotiateBody(legacy,clientGuid,multichannel,exactDialect),token,handshake:true).ConfigureAwait(false);
        Negotiated=SmbWire.ParseNegotiate(reply,legacy);
        if(expected.HasValue && Negotiated.Server!=expected.Value)throw new IOException(I18n.Diagnostic("The SMB server ID does not match the saved profile.", "f25e66079b7b"));
        if(exactDialect.HasValue&&Negotiated.Dialect!=exactDialect.Value)throw new IOException(I18n.Diagnostic("The additional SMB channel uses a different protocol version.", "bcb4dbdd4179"));
    }
    private async Task Authenticate(string serverName,string user,string domain,string password,bool requireEncryption,string mode,
        bool allowWindowsAuthentication,CancellationToken token)
    {
        if(mode is not ("ntlm" or "kerberos-account" or "kerberos-current"))throw new FormatException(I18n.Diagnostic("Check SMB authentication.", "0e70fb385364"));
        bool kerberos=mode!="ntlm";
        if(kerberos&&!allowWindowsAuthentication)throw new IOException(I18n.Diagnostic("The Windows Kerberos login was not released.", "209493cc9cc9"));
        if(kerberos&&IPAddress.TryParse(serverName,out _))throw new FormatException(I18n.Diagnostic("Provide an SMB service name for Kerberos.", "aa82dc0aaa8d"));
        Authentication=kerberos?"Kerberos":"NTLMv2";
        string mechanism=kerberos?SmbSpnego.Kerberos:SmbSpnego.Ntlm;
        using var authentication=new SmbAuthentication(user,domain,password,"cifs/"+serverName,
            kerberos?"Kerberos":"NTLM",mode=="kerberos-current");
        byte[] outgoing=authentication.Step();
        for(int round=0;round<6;round++)
        {
            byte[] response;
            try
            {
                token.ThrowIfCancellationRequested();Require();
                if(outgoing.Length==0)throw new IOException(I18n.Diagnostic("The SMB login does not contain any further authentication message.", "ca3d35249320"));
                byte[] security=round==0?SmbSpnego.Initial(outgoing,mechanism):SmbSpnego.Response(outgoing);
                byte[] body;
                try{body=SmbWire.Setup(security,binding:parent!=null);}finally{CryptographicOperations.ZeroMemory(security);}
                try{response=await Exchange(SmbWire.SessionSetup,body,token,handshake:true,accepted:[SmbWire.MoreProcessing]).ConfigureAwait(false);}
                finally{CryptographicOperations.ZeroMemory(body);}
            }
            finally{CryptographicOperations.ZeroMemory(outgoing);outgoing=[];}
            ulong receivedSession=SmbWire.U64(response,40);
            if(receivedSession==0||sessionId!=0&&receivedSession!=sessionId)throw SmbWire.Invalid();
            sessionId=receivedSession;
            byte[] incoming=SmbWire.SetupToken(response,out ushort flags);
            try
            {
                bool more=SmbWire.U32(response,8)==SmbWire.MoreProcessing;
                if(more||!authentication.Complete||kerberos&&incoming.Length>0)
                {
                    byte[]? mechanismToken=SmbSpnego.MechanismResponse(incoming,mechanism,more||!authentication.Complete);
                    try
                    {
                        if(authentication.Complete)
                        {
                            if(more||mechanismToken is {Length:>0})throw new IOException(I18n.Diagnostic("The SMB server requires an unexpected further registration.", "6dfd6ccf352d"));
                        }
                        else outgoing=authentication.Step(mechanismToken);
                    }
                    finally{if(mechanismToken!=null&&!ReferenceEquals(mechanismToken,incoming))CryptographicOperations.ZeroMemory(mechanismToken);}
                }
                if(more)continue;
                if(!authentication.Complete||outgoing.Length!=0)
                    throw new IOException(I18n.Diagnostic("The SMB authentication was not completed by the server.", "68709d92da4e"));
                if((flags&3)!=0)throw new IOException(I18n.Diagnostic("SMB guest or anonymous registration was not allowed.", "002a7f73646f"));
                byte[] key=authentication.Key();
                try
                {
                    crypto=new SmbCrypto(Negotiated.Dialect,Negotiated.Cipher,key,preauth);
                    encrypted=parent?.encrypted??(requireEncryption||(flags&4)!=0);
                    if(parent!=null)
                    {
                        tree=parent.tree;treeEncrypted=parent.treeEncrypted;IsDfsShare=parent.IsDfsShare;dfsPrefix=parent.dfsPrefix;
                    }
                    if(encrypted&&!crypto.CanEncrypt)throw new IOException(I18n.Diagnostic("SMB encryption is not available for this session.", "86601c1c4aa4"));
                    if(parent!=null||(SmbWire.U32(response,16)&8)!=0||(flags&4)==0)crypto.Validate(response);
                    authenticated=true;return;
                }
                finally{CryptographicOperations.ZeroMemory(key);}
            }
            finally
            {
                CryptographicOperations.ZeroMemory(incoming);
                if(SmbWire.U32(response,8)!=SmbWire.MoreProcessing)CryptographicOperations.ZeroMemory(outgoing);
            }
        }
        CryptographicOperations.ZeroMemory(outgoing);
        throw new IOException(I18n.Diagnostic("The SMB application took too many steps.", "a27888347c15"));
    }
    private async Task TreeConnect(string server,string share,CancellationToken token,bool ipc=false)
    {
        var reply=await Exchange(SmbWire.TreeConnect,SmbWire.Tree("\\\\"+server+"\\"+share),token).ConfigureAwait(false);
        var body=reply.AsSpan(SmbWire.HeaderSize);
        if(body.Length<16 || SmbWire.U16(body,0)!=16 || body[2]!=(ipc?2:1))throw new IOException(I18n.Diagnostic("SMB target has an unexpected release type.", "6b390e7cd4dd"));
        tree=SmbWire.U32(reply,36);if(tree==0)throw SmbWire.Invalid();
        treeEncrypted=(SmbWire.U32(body,4)&0x8000)!=0;
        IsDfsShare=!ipc&&(SmbWire.U32(body,8)&8)!=0;
        dfsPrefix=IsDfsShare?"\\"+server+"\\"+share:"";
        if(treeEncrypted && crypto?.CanEncrypt!=true)throw new IOException(I18n.Diagnostic("The SMB release requires encryption.", "e6c9e6f707fa"));
    }
    internal async Task<byte[]> DfsReferral(string path,CancellationToken token)
    {
        const uint code=0x00060194;
        byte[] input=Encoding.Unicode.GetBytes(path+"\0");
        byte[] body=new byte[58+input.Length];SmbWire.U16(body,0,57);SmbWire.U32(body,4,code);
        body.AsSpan(8,16).Fill(255);
        SmbWire.U32(body,24,120);SmbWire.U32(body,28,(uint)input.Length+2);
        uint maximum=Math.Min(56*1024U,Negotiated.TransactionSize);
        SmbWire.U32(body,44,maximum);SmbWire.U32(body,48,1);
        SmbWire.U16(body,56,4);input.CopyTo(body,58);
        byte[] answer=await Exchange(11,body,token).ConfigureAwait(false);
        if(answer.Length<112||SmbWire.U16(answer,64)!=49||SmbWire.U32(answer,68)!=code)throw SmbWire.Invalid();
        return SmbWire.Buffer(answer,SmbWire.U32(answer,96),SmbWire.U32(answer,100),(int)maximum);
    }
    private async Task<byte[]> Exchange(ushort command,byte[] body,CancellationToken token,bool handshake=false,uint[]? accepted=null,
        TimeSpan? responseTimeout=null)
    {
        try{return await ExchangeCore(command,body,token,handshake,accepted,responseTimeout).ConfigureAwait(false);}
        catch(SmbStatusException){throw;}
        catch{broken=true;throw;}
    }
    private async Task<byte[]> ExchangeCore(ushort command,byte[] body,CancellationToken token,bool handshake,uint[]? accepted,TimeSpan? responseTimeout)
    {
        Require();if(credits==0)throw new IOException(I18n.Diagnostic("SMB server does not provide request credits.", "c955186dac3d"));
        using var idle=CancellationTokenSource.CreateLinkedTokenSource(token);idle.CancelAfter(responseTimeout??TimeSpan.FromSeconds(30));var ct=idle.Token;
        var dialect=Negotiated?.Dialect;
        if(dialect==null&&(command!=SmbWire.Negotiate||authenticated))
            throw new IOException(I18n.Diagnostic("The SMB protocol version has not yet been negotiated.", "510aa0dc27a2"));
        ulong id=messageId++;credits--;
        ushort charge=command==SmbWire.Negotiate || dialect==0x0202?(ushort)0:(ushort)1;
        byte[] packet=SmbWire.Header(command,id,sessionId,tree,body.Length,charge);body.CopyTo(packet,SmbWire.HeaderSize);
        if(command==SmbWire.Create&&IsDfsShare)SmbWire.U32(packet,16,0x10000000);
        bool bindingSetup=parent!=null&&!authenticated&&command==SmbWire.SessionSetup;
        if(authenticated&&dialect>=0x0300)SmbWire.U16(packet,8,unchecked((ushort)Volatile.Read(ref RootSession.channelSequence)));
        bool encrypt=authenticated&&(encrypted||treeEncrypted);
        if(bindingSetup)parent!.crypto!.Sign(packet);
        else if(authenticated && !encrypt)crypto!.Sign(packet);
        if(handshake)Preauth(packet);
        byte[] transmitted=encrypt?RootSession.crypto!.Encrypt(packet,sessionId):packet;
        byte[] framing=new byte[4];BinaryPrimitives.WriteUInt32BigEndian(framing,(uint)transmitted.Length);
        await stream.WriteAsync(framing,ct).ConfigureAwait(false);await stream.WriteAsync(transmitted,ct).ConfigureAwait(false);
        for(int replies=0;replies<8;replies++)
        {
            await stream.ReadExactlyAsync(framing,ct).ConfigureAwait(false);uint size=BinaryPrimitives.ReadUInt32BigEndian(framing);
            if(size is <64 or >SmbWire.Limit)throw SmbWire.Invalid();
            byte[] response=new byte[(int)size];await stream.ReadExactlyAsync(response,ct).ConfigureAwait(false);
            bool protectedFrame=response[0]==0xfd;
            if(protectedFrame)
            {
                if(!authenticated || crypto==null)throw SmbWire.Invalid();
                response=RootSession.crypto!.Decrypt(response,sessionId);
            }
            if(response.Length<64 || response[0]!=0xfe || !response.AsSpan(1,3).SequenceEqual("SMB"u8) ||
                SmbWire.U16(response,4)!=64 || (SmbWire.U32(response,16)&1)==0 || SmbWire.U32(response,20)!=0 ||
                SmbWire.U16(response,12)!=command || SmbWire.U64(response,24)!=id ||
                (authenticated||bindingSetup) && SmbWire.U64(response,40)!=sessionId)throw SmbWire.Invalid();
            credits=(ushort)Math.Min(ushort.MaxValue,credits+SmbWire.U16(response,14));
            uint status=SmbWire.U32(response,8);
            if(status==SmbWire.Pending)continue;
            if(authenticated)
            {
                if(encrypt&&!protectedFrame)throw new IOException(I18n.Diagnostic("SMB server sent an unencrypted response.", "834da46e0de4"));
                if(!protectedFrame)crypto!.Validate(response);
            }
            else if(bindingSetup&&status!=SmbWire.Success)parent!.crypto!.Validate(response);
            if(handshake&&(command!=SmbWire.SessionSetup||status!=SmbWire.Success))Preauth(response);
            if(status!=SmbWire.Success && !(accepted?.Contains(status)??false))
                throw new SmbStatusException(status);
            return response;
        }
        throw new IOException(I18n.Diagnostic("SMB request remained pending.", "832fc174d35f"));
    }
    internal async Task<SmbWire.Opened> OpenFile(string path,bool folder,bool upload,CancellationToken token,bool attributesOnly=false,bool renameDirectory=false)
    {
        string name=IsDfsShare?dfsPrefix+(path.Length==0?"":"\\"+path):path;
        var response=await Exchange(SmbWire.Create,SmbWire.Open(name,folder,upload,attributesOnly,renameDirectory),token).ConfigureAwait(false);
        var file=SmbWire.ParseOpen(response);
        if(file.Directory!=folder || (file.Attributes&0x400)!=0)
        {
            await Close(file.FileId,token).ConfigureAwait(false);
            if(IsDfsShare&&(file.Attributes&0x400)!=0)throw new SmbStatusException(SmbWire.PathNotCovered);
            throw new IOException(I18n.Diagnostic("The SMB resource is an unexpected file type or redirect.", "220a1db037a4"));
        }
        return file;
    }
    internal async Task Close(byte[] file,CancellationToken token)=>
        _=await Exchange(SmbWire.Close,SmbWire.CloseBody(file),token).ConfigureAwait(false);
    internal async Task Flush(byte[] file,CancellationToken token)=>
        _=await Exchange(SmbWire.Flush,SmbWire.CloseBody(file),token).ConfigureAwait(false);
    internal Task<byte[]> Query(byte[] file,bool restart,CancellationToken token)=>
        Exchange(SmbWire.QueryDirectory,SmbWire.Query(file,restart,Negotiated.TransactionSize),token,accepted:[SmbWire.NoMoreFiles,SmbWire.NoSuchFile]);
    internal async Task<byte[]> Read(byte[] file,int count,long offset,CancellationToken token)
    {
        var response=await Exchange(SmbWire.Read,SmbWire.ReadBody(file,count,offset),token,accepted:[SmbWire.EndOfFile]).ConfigureAwait(false);
        if(SmbWire.U32(response,8)==SmbWire.EndOfFile)return [];
        var body=response.AsSpan(SmbWire.HeaderSize);
        if(body.Length<16 || SmbWire.U16(body,0)!=17 || SmbWire.U32(body,4)>count)throw SmbWire.Invalid();
        return SmbWire.Buffer(response,body[2],SmbWire.U32(body,4),count);
    }
    internal async Task<int> Write(byte[] file,ReadOnlyMemory<byte> data,long offset,CancellationToken token)
    {
        var response=await Exchange(SmbWire.Write,SmbWire.WriteBody(file,data.Span,offset),token).ConfigureAwait(false);
        var body=response.AsSpan(SmbWire.HeaderSize);
        if(body.Length<16 || SmbWire.U16(body,0)!=17 || SmbWire.U32(body,4)==0 || SmbWire.U32(body,4)>data.Length)throw SmbWire.Invalid();
        int written=(int)SmbWire.U32(body,4);Interlocked.Add(ref confirmedBytes,written);return written;
    }
    internal async Task Rename(byte[] file,string path,CancellationToken token,TimeSpan? responseTimeout=null)=>
        _=await Exchange(SmbWire.SetInfo,SmbWire.Set(file,10,SmbWire.Rename(path)),token,responseTimeout:responseTimeout).ConfigureAwait(false);
    internal async Task Delete(byte[] file,CancellationToken token)=>
        _=await Exchange(SmbWire.SetInfo,SmbWire.Set(file,13,[1]),token).ConfigureAwait(false);
    public async ValueTask DisposeAsync()
    {
        if(disposed)return;
        try
        {
            // A secondary transport does not own the session or tree. Closing
            // it must never log off the still-active primary session.
            if(parent==null&&LiveChannels().FirstOrDefault() is {} cleanup)
            {
                using var close=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                if(cleanup.tree!=0)try{await cleanup.Exchange(SmbWire.TreeDisconnect,[4,0,0,0],close.Token).ConfigureAwait(false);}
                    catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException){}
                cleanup.tree=0;cleanup.treeEncrypted=false;
                try{await cleanup.Exchange(SmbWire.Logoff,[4,0,0,0],close.Token).ConfigureAwait(false);}
                catch(Exception error)when(error is IOException or SocketException or OperationCanceledException or ObjectDisposedException){}
            }
        }
        finally
        {
            if(parent==null)
                foreach(var channel in additionalChannels)
                    try{await channel.DisposeAsync().ConfigureAwait(false);}catch(Exception error)when(error is IOException or ObjectDisposedException){}
            disposed=true;crypto?.Dispose();await stream.DisposeAsync().ConfigureAwait(false);
        }
    }
}
