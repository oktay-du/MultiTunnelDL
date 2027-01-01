using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed class XdrWriter
{
    private readonly MemoryStream data=new();
    internal XdrWriter UInt(uint value){Span<byte> bytes=stackalloc byte[4];BinaryPrimitives.WriteUInt32BigEndian(bytes,value);data.Write(bytes);return this;}
    internal XdrWriter ULong(ulong value){Span<byte> bytes=stackalloc byte[8];BinaryPrimitives.WriteUInt64BigEndian(bytes,value);data.Write(bytes);return this;}
    internal XdrWriter Bool(bool value)=>UInt(value?1U:0U);
    internal XdrWriter Fixed(ReadOnlySpan<byte> value)
    {
        data.Write(value);int padding=(4-value.Length%4)%4;if(padding>0)data.Write(new byte[padding]);return this;
    }
    internal XdrWriter Opaque(ReadOnlySpan<byte> value)=>UInt((uint)value.Length).Fixed(value);
    internal XdrWriter String(string value)=>Opaque(Encoding.UTF8.GetBytes(value));
    internal XdrWriter Raw(ReadOnlySpan<byte> value){data.Write(value);return this;}
    internal byte[] Bytes()=>data.ToArray();
}
internal sealed class XdrReader(byte[] data)
{
    private int offset;
    private static readonly UTF8Encoding Utf8=new(false,true);
    internal int Remaining=>data.Length-offset;
    internal int Position=>offset;
    internal ReadOnlySpan<byte> Consumed(int start)=>data.AsSpan(start,offset-start);
    internal ReadOnlySpan<byte> Snapshot=>data;
    private ReadOnlySpan<byte> Take(int count)
    {
        if(count<0||count>Remaining)throw new IOException(I18n.Diagnostic("Incomplete XDR data.", "43372b625ebe"));
        var value=data.AsSpan(offset,count);offset+=count;return value;
    }
    internal uint UInt()=>BinaryPrimitives.ReadUInt32BigEndian(Take(4));
    internal ulong ULong()=>BinaryPrimitives.ReadUInt64BigEndian(Take(8));
    internal bool Bool()=>UInt() switch{0=>false,1=>true,_=>throw new IOException(I18n.Diagnostic("Invalid XDR truth value.", "e5350638a4c7"))};
    internal byte[] Fixed(int count)
    {
        byte[] value=Take(count).ToArray();int padding=(4-count%4)%4;if(padding>0)_=Take(padding);return value;
    }
    internal byte[] Opaque(int maximum)
    {
        uint count=UInt();if(count>maximum)throw new IOException(I18n.Diagnostic("XDR data field is too large.", "5d292d93fe10"));
        return Fixed((int)count);
    }
    internal string String(int maximum)=>Utf8.GetString(Opaque(maximum));
}
internal sealed record RpcIdentity(uint Uid,uint Gid,uint[] Groups)
{
    internal byte[] Credentials()
    {
        var writer=new XdrWriter().UInt((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds()).String("MultiTunnelDL").UInt(Uid).UInt(Gid).UInt((uint)Groups.Length);
        foreach(uint group in Groups)writer.UInt(group);return writer.Bytes();
    }
}
internal sealed class OncRpcStatusException(uint status):IOException((I18n.Diagnostic("ONC-RPC response reports status", "1367f6d3c92c") + " ")+status+".")
{internal uint Status{get;}=status;}
internal sealed class OncRpc: IAsyncDisposable
{
    internal const int Maximum=1024*1024;
    private readonly Stream stream;
    private readonly Func<bool> allowed;
    private readonly RpcIdentity? identity;
    private readonly SemaphoreSlim calls=new(1,1);
    private RpcGssClient? gss;
    private OncRpcDuplex? duplex;
    private uint xid=(uint)RandomNumberGenerator.GetInt32(1,int.MaxValue);
    private bool broken;
    private OncRpc(Stream stream,Func<bool> allowed,RpcIdentity? identity){this.stream=stream;this.allowed=allowed;this.identity=identity;}
    internal static async Task<OncRpc> Connect(LocalLink link,IPAddress peer,int port,Func<bool> allowed,RpcIdentity? identity,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Private ONC-RPC connection");
        if(!allowed())throw new OperationCanceledException(token);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(12));
        return new(await link.Connect(peer,port,deadline.Token).ConfigureAwait(false),allowed,identity);
    }
    internal static async Task<OncRpc> ConnectTls(LocalLink link,IPAddress peer,int port,Func<bool> allowed,RpcIdentity identity,
        string pin,NfsTlsIdentity? tlsIdentity,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("Private ONC-RPC-TLS connection");
        if(!allowed())throw new OperationCanceledException(token);
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(15));
        Stream stream=await link.Connect(peer,port,deadline.Token).ConfigureAwait(false);
        try
        {
            SslStream tls=await RpcTls.Client(stream,peer,pin,tlsIdentity,false,deadline.Token).ConfigureAwait(false);
            if(!allowed()){await tls.DisposeAsync().ConfigureAwait(false);throw new OperationCanceledException(token);}
            return new(tls,allowed,identity);
        }
        catch{await stream.DisposeAsync().ConfigureAwait(false);throw;}
    }
    internal async Task<XdrReader> Call(uint program,uint version,uint procedure,XdrWriter args,CancellationToken token,TimeSpan? responseTimeout=null)
    {
        await calls.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if(broken||!allowed())throw new IOException(I18n.Diagnostic("Private ONC-RPC connection has been revoked.", "13542a68d7ba"));
            uint id=++xid;
            if(gss!=null)return await gss.Call(id,program,version,procedure,args,
                (requestId,packet,ct)=>Exchange(requestId,packet,ct,responseTimeout),token).ConfigureAwait(false);
            var message=Header(id,program,version,procedure);
            if(identity==null)message.UInt(0).Opaque([]);
            else message.UInt(1).Opaque(identity.Credentials());
            message.UInt(0).Opaque([]).Raw(args.Bytes());
            var reply=await Exchange(id,message.Bytes(),token,responseTimeout).ConfigureAwait(false);
            if(reply.Status!=0)throw new OncRpcStatusException(reply.Status);
            return reply.Body;
        }
        catch(OncRpcStatusException){throw;}
        catch{broken=true;throw;}
        finally{calls.Release();}
    }
    internal static XdrWriter Header(uint id,uint program,uint version,uint procedure)=>
        new XdrWriter().UInt(id).UInt(0).UInt(2).UInt(program).UInt(version).UInt(procedure);
    internal sealed record Reply(uint Flavor,byte[] Verifier,uint Status,XdrReader Body);
    private Task<Reply> Exchange(uint id,byte[] packet,CancellationToken token)=>Exchange(id,packet,token,null);
    private async Task<Reply> Exchange(uint id,byte[] packet,CancellationToken token,TimeSpan? responseTimeout)
    {
        if(broken||!allowed())throw new IOException(I18n.Diagnostic("Private ONC-RPC connection has been revoked.", "13542a68d7ba"));
        if(packet.Length>Maximum)throw new IOException(I18n.Diagnostic("ONC-RPC request is too large.", "2c18f379af1e"));
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(responseTimeout??TimeSpan.FromSeconds(30));var ct=deadline.Token;
        try
        {
            byte[] response;
            if(duplex!=null)response=await duplex.Exchange(id,packet,ct).ConfigureAwait(false);
            else
            {
                await OncRpcServer.Send(stream,packet,ct).ConfigureAwait(false);
                response=await OncRpcServer.Receive(stream,ct,8).ConfigureAwait(false);
            }
            var reader=new XdrReader(response);
            if(reader.UInt()!=id||reader.UInt()!=1)throw new IOException(I18n.Diagnostic("ONC-RPC response is part of another request.", "ccc3268a62d4"));
            if(reader.UInt()!=0)
            {
                uint reject=reader.UInt();
                if(reject==1)throw new IOException($"{I18n.Diagnostic("ONC-RPC application was rejected (AUTH)", "7ca8afe8c544")} {reader.UInt()}).");
                throw new IOException(I18n.Diagnostic("ONC-RPC request was rejected.", "8635fd2624c6"));
            }
            uint flavor=reader.UInt();byte[] verifier=reader.Opaque(400);uint status=reader.UInt();
            return new(flavor,verifier,status,reader);
        }
        catch{broken=true;throw;}
    }
    internal bool BackchannelAvailable=>duplex?.Available==true&&!broken&&allowed();
    internal void EnableBackchannel(Func<byte[],byte[]> callback)
    {
        if(duplex!=null||broken||!allowed()||stream is not SslStream {IsEncrypted:true})
            throw new IOException(I18n.Diagnostic("The NFS return channel requires a confirmed TLS connection.", "728b26767fae"));
        duplex=new(stream,allowed,callback);
    }
    internal async Task EstablishGss(RpcGssOptions options,uint program,uint version,CancellationToken token)
    {
        await calls.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if(gss!=null||broken||!allowed())throw new IOException(I18n.Diagnostic("RPCSEC_GSS connection cannot be established.", "291f5ee51164"));
            gss=await RpcGssClient.Establish(options,program,version,()=>++xid,Exchange,allowed,token).ConfigureAwait(false);
        }
        catch{broken=true;throw;}
        finally{calls.Release();}
    }
    internal static async Task<int> Port(LocalLink link,IPAddress peer,int mapper,uint program,uint version,Func<bool> allowed,CancellationToken token)
    {
        await using var rpc=await Connect(link,peer,mapper,allowed,null,token).ConfigureAwait(false);
        if(!link.IsIpv6)
        {
            var reply=await rpc.Call(100000,2,3,new XdrWriter().UInt(program).UInt(version).UInt(6).UInt(0),token).ConfigureAwait(false);
            uint port=reply.UInt();if(port is <1 or >65535)throw new IOException(I18n.Diagnostic("The RPC service has not registered a TCP port.", "c4d9512aaefb"));return (int)port;
        }
        var result=await rpc.Call(100000,3,3,new XdrWriter().UInt(program).UInt(version).String("tcp6").String("").String(""),token).ConfigureAwait(false);
        string location=result.String(512);var parts=location.Split('.');
        if(parts.Length<3||!byte.TryParse(parts[^2],out byte high)||!byte.TryParse(parts[^1],out byte low)||high==0&&low==0)
            throw new IOException(I18n.Diagnostic("The RPC service has not registered an IPv6 TCP port.", "aaf9faee90ec"));
        return high*256+low; // never use a host returned by rpcbind
    }
    public async ValueTask DisposeAsync()
    {
        if(gss!=null)
        {
            try
            {
                if(!broken&&allowed())
                {
                    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await calls.WaitAsync(timeout.Token).ConfigureAwait(false);
                    try{await gss.Destroy(++xid,Exchange,timeout.Token).ConfigureAwait(false);}
                    finally{calls.Release();}
                }
            }
            catch(Exception error)when(error is IOException or OperationCanceledException or System.Net.Sockets.SocketException or
                System.Security.Authentication.AuthenticationException or InvalidOperationException or System.ComponentModel.Win32Exception){}
            finally{gss.Dispose();gss=null;}
        }
        if(duplex!=null){await duplex.DisposeAsync().ConfigureAwait(false);duplex=null;}
        else await stream.DisposeAsync().ConfigureAwait(false);
    }
}
