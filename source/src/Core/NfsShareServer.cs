using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace MultiTunnelDL.Core;

public sealed record NfsShareRequest(string Adapter,string Peer,string[]? Items=null,string[]? Paths=null,string[]? Folders=null,
    string? ReceiveDirectory=null,int Port=0,int Minutes=15,long MaximumBytes=1073741824,string Export="/MultiTunnelDL",
    int MapperPort=0,int MountPort=0,uint Uid=1000,uint Gid=1000,string? AdapterId=null,string? Revision=null,bool Confirm=false,bool Discovery=false,
    string Version="3",bool Tls=false,string? ClientFingerprint=null,NfsKerberosAccess? Kerberos=null,bool PackageUploads=false);
public sealed record NfsShareReview(string Revision,string Adapter,string AdapterId,string Peer,WebDavEntry[] Entries,int Port,int Minutes,
    bool Receive,long MaximumBytes,string Export,int MapperPort,int MountPort,uint Uid,uint Gid,bool Discovery=false,string Version="3",
    bool Tls=false,string? ClientFingerprint=null,string? ServerFingerprint=null,NfsKerberosAccess? Kerberos=null,bool PackageUploads=false);
public sealed record NfsShareStatus(string? Id=null,string State="idle",string? Address=null,string? Peer=null,string? Export=null,
    int MapperPort=0,int MountPort=0,int Port=0,uint Uid=0,uint Gid=0,DateTimeOffset? Until=null,int Files=0,int Sessions=0,
    bool Mounted=false,long SentBytes=0,long ReceivedBytes=0,PrivateShareOffer? Offer=null,PrivateShareStaged[]? Staged=null,string? Issue=null,string? Discovery=null,
    string Version="3",bool Tls=false,string? ServerFingerprint=null,bool MutualTls=false,string? KerberosSecurity=null,
    PrivateSharePackage[]? Packages=null,bool PackageUploads=false);
public sealed record NfsShareStop(string Id,bool Confirm=false);

internal sealed class NfsShareServer:IAsyncDisposable
{
    private readonly object gate=new();
    private readonly LocalLink link;
    private readonly Func<bool> allowed;
    private readonly PrivateTcpPeerListener? mapper,mount;
    private readonly PrivateTcpPeerListener nfs;
    private readonly bool v4;
    private readonly NfsKerberosAccess? kerberos;
    private readonly RpcIdentity identity;
    private readonly X509Certificate2? tlsCertificate;
    private readonly string? clientFingerprint;
    private readonly PrivateShareStore files;
    private readonly NfsShareProtocol protocol;
    private readonly CancellationTokenSource stop;
    private readonly SemaphoreSlim workers=new(12,12);
    private readonly HashSet<Task> sessions=[];
    private readonly Task work,guard,discovery;
    private NfsShareStatus status;
    private int disposed;
    internal string Id{get;}=Guid.NewGuid().ToString("N");
    internal bool Active=>Volatile.Read(ref disposed)==0&&!stop.IsCancellationRequested&&!work.IsCompleted;
    internal NfsShareServer(NfsShareReview review,LocalLink link,IPAddress peer,string? directory,WebDavLocalEntry[] entries,
        Func<bool> allowed,Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish,
        Action<PrivateShareReceipt> history,CancellationToken owner,NfsTlsIdentity? tlsIdentity=null,
        Func<string,List<LocalSendFileResult>,CancellationToken,bool>? registerFolder=null)
    {
        OfflineTestGuard.RequireLive("Private NFS-Dateifreigabe");
        this.link=link;this.allowed=allowed;v4=review.Version is "4.0" or "4.1" or "4.2";
        kerberos=review.Kerberos;identity=new(review.Uid,review.Gid,[]);
        tlsCertificate=review.Tls?(tlsIdentity??throw new FormatException(I18n.Diagnostic("NFS-TLS identity is missing.", "a032bd5062f0"))).Open():null;
        clientFingerprint=review.ClientFingerprint;
        stop=CancellationTokenSource.CreateLinkedTokenSource(owner);stop.CancelAfter(TimeSpan.FromMinutes(review.Minutes));
        PrivateTcpPeerListener? a=null,b=null,c=null;
        try
        {
            if(!v4){a=new(link,peer,review.MapperPort);b=new(link,peer,review.MountPort);}
            c=new(link,peer,review.Port);
            mapper=a;mount=b;nfs=c;
        }
        catch
        {
            if(c!=null)c.DisposeAsync().GetAwaiter().GetResult();
            if(b!=null)b.DisposeAsync().GetAwaiter().GetResult();
            if(a!=null)a.DisposeAsync().GetAwaiter().GetResult();
            tlsCertificate?.Dispose();stop.Dispose();throw;
        }
        status=new(Id,"active",link.Address.ToString(),peer.ToString(),review.Export,mapper?.Port??0,mount?.Port??0,nfs.Port,review.Uid,review.Gid,
            DateTimeOffset.UtcNow.AddMinutes(review.Minutes),entries.Count(entry=>!entry.Directory),Version:review.Version,
            Tls:review.Tls,ServerFingerprint:tlsCertificate==null?null:LocalSendProtocol.Fingerprint(tlsCertificate),MutualTls:clientFingerprint!=null,
            KerberosSecurity:kerberos?.Security,PackageUploads:review.PackageUploads);
        files=new(entries,directory,review.MaximumBytes,peer.ToString(),Allowed,publish,history,
            count=>Update(old=>old with{ReceivedBytes=old.ReceivedBytes+count}),nested:v4||review.PackageUploads,
            registerFolder:review.PackageUploads?registerFolder:null);
        protocol=new(files,review.Export,peer.ToString(),review.Uid,review.Gid,Allowed,bytes=>Update(old=>old with{SentBytes=old.SentBytes+bytes}),
            mounted=>Update(old=>old with{Mounted=mounted}),minorVersion4:review.Version switch{"4.2"=>2U,"4.1"=>1U,_=>0U},kerberos:kerberos);
        work=Task.Run(Serve);guard=Task.Run(Guard);
        string[] properties=v4?["path="+review.Export,"version="+review.Version,"tls="+(review.Tls?"required":"plain")]:
            ["path="+review.Export,"version=3","rpcbind="+mapper!.Port,"mountd="+mount!.Port];
        if(kerberos!=null)properties=[..properties,"auth="+kerberos.Security];
        discovery=review.Discovery?PrivateFileAdvertisement.Start(link,peer,"_nfs",Id,nfs.Port,
            properties,Allowed,value=>Update(old=>old with{Discovery=value}),stop.Token):Task.CompletedTask;
    }
    private bool Allowed()=>!stop.IsCancellationRequested&&allowed()&&link.Available();
    private void Update(Func<NfsShareStatus,NfsShareStatus> change){lock(gate)status=change(status);}
    internal NfsShareStatus View()
    {
        var staged=files.Outstanding().Select(upload=>upload.View()).ToArray();var packages=files.Packages();
        lock(gate)return status with{Offer=files.Offer,Files=files.Files,Staged=staged,Packages=packages};
    }
    internal bool Approve(PrivateShareApproval request)=>request.Id==Id&&files.Approve(request);
    internal async Task<LocalSendFileResult> Publish(NfsSharePublish request,CancellationToken token)
    {
        if(request.Id!=Id||!Active||!Allowed())throw new IOException(I18n.Diagnostic("NFS release is not active.", "a4b73d585395"));
        using var owner=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);
        return await protocol.PublishStaged(request,owner.Token).ConfigureAwait(false);
    }
    private async Task Guard()
    {
        try{while(Allowed())await Task.Delay(750,stop.Token).ConfigureAwait(false);}
        catch(OperationCanceledException){}
        finally{await stop.CancelAsync().ConfigureAwait(false);}
    }
    private int Port(uint program,uint version)=>version==3?program switch
    {
        NfsShareProtocol.Mount=>mount!.Port,NfsShareProtocol.Nfs=>nfs.Port,NfsShareProtocol.PortMapper=>mapper!.Port,_=>0
    }:program==NfsShareProtocol.PortMapper&&version is 2 or 4?mapper!.Port:0;
    private XdrWriter Mapper(OncRpcServer.Call call)
    {
        if(mapper==null||mount==null)throw new NotSupportedException(I18n.Diagnostic("RPC portmapper requires the NFSv3 services.", "2c4f0bf94fe4"));
        var reader=call.Arguments;
        if(call.Procedure==0){OncRpcServer.End(reader);return new();}
        if(call.Version==2)
        {
            if(call.Procedure==3)
            {
                uint program=reader.UInt(),version=reader.UInt(),transport=reader.UInt();_=reader.UInt();
                OncRpcServer.End(reader);return new XdrWriter().UInt(transport==6&&!link.IsIpv6?(uint)Port(program,version):0);
            }
            if(call.Procedure==4)
            {
                OncRpcServer.End(reader);var reply=new XdrWriter();
                if(!link.IsIpv6)
                {
                    foreach(uint version in new uint[]{2,3,4})reply.Bool(true).UInt(NfsShareProtocol.PortMapper).UInt(version).UInt(6).UInt((uint)mapper.Port);
                    reply.Bool(true).UInt(NfsShareProtocol.Mount).UInt(3).UInt(6).UInt((uint)mount.Port);
                    reply.Bool(true).UInt(NfsShareProtocol.Nfs).UInt(3).UInt(6).UInt((uint)nfs.Port);
                }
                return reply.Bool(false);
            }
        }
        else if(call.Version is 3 or 4)
        {
            if(call.Procedure is 3 or 9)
            {
                uint program=reader.UInt(),version=reader.UInt();string network=reader.String(32);_=reader.String(512);_=reader.String(256);
                OncRpcServer.End(reader);int port=network==(link.IsIpv6?"tcp6":"tcp")?Port(program,version):0;
                return new XdrWriter().String(port==0?"":Universal(port));
            }
            if(call.Procedure==4)
            {
                OncRpcServer.End(reader);var reply=new XdrWriter();string network=link.IsIpv6?"tcp6":"tcp";
                foreach(uint version in new uint[]{2,3,4})
                    reply.Bool(true).UInt(NfsShareProtocol.PortMapper).UInt(version).String(network).String(Universal(mapper.Port)).String("MultiTunnelDL");
                reply.Bool(true).UInt(NfsShareProtocol.Mount).UInt(3).String(network).String(Universal(mount.Port)).String("MultiTunnelDL");
                reply.Bool(true).UInt(NfsShareProtocol.Nfs).UInt(3).String(network).String(Universal(nfs.Port)).String("MultiTunnelDL");
                return reply.Bool(false);
            }
        }
        throw new NotSupportedException();
    }
    private string Universal(int port)=>link.Address.ToString()+"."+(port>>8).ToString(CultureInfo.InvariantCulture)+"."+(port&255).ToString(CultureInfo.InvariantCulture);
    private async Task Handle(Stream stream,uint program)
    {
        await using var connection=stream;
        using var gss=kerberos!=null&&program==NfsShareProtocol.Nfs?new RpcGssServer(kerberos,v4?4U:3U,identity):null;
        SslStream? encrypted=null;
        Update(old=>old with{Sessions=old.Sessions+1});
        try
        {
            if(tlsCertificate!=null)
            {
                using var handshake=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                handshake.CancelAfter(TimeSpan.FromSeconds(15));
                byte[] probe=await OncRpcServer.Receive(stream,handshake.Token).ConfigureAwait(false);
                if(!RpcTls.IsProbe(probe,program,4,out uint probeId))
                {
                    await OncRpcServer.Send(stream,OncRpcServer.Denied(probeId),handshake.Token).ConfigureAwait(false);return;
                }
                encrypted=await RpcTls.Server(stream,probeId,tlsCertificate,clientFingerprint,handshake.Token).ConfigureAwait(false);
                if(!Allowed())return;
                stream=encrypted;
            }
            while(Allowed())
            {
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);deadline.CancelAfter(TimeSpan.FromMinutes(2));
                var token=deadline.Token;
                byte[] packet=await OncRpcServer.Receive(stream,token).ConfigureAwait(false);
                uint xid=BinaryPrimitives.ReadUInt32BigEndian(packet);
                byte[]? answer;
                try
                {
                    async Task<byte[]> Dispatch(OncRpcServer.Call call)
                    {
                        if(call.Program!=program)return OncRpcServer.Error(xid,1);
                        if(program==NfsShareProtocol.PortMapper)
                            return call.Version is <2 or >4?OncRpcServer.Error(xid,2,2,4):OncRpcServer.Accepted(xid,Mapper(call));
                        if(v4)
                            return call.Version!=4?OncRpcServer.Error(xid,2,4,4):await protocol.Dispatch4(packet,call,token).ConfigureAwait(false);
                        return call.Version!=3?OncRpcServer.Error(xid,2,3,3):await protocol.Dispatch(packet,call,token).ConfigureAwait(false);
                    }
                    if(gss!=null&&RpcGssServer.IsGss(packet))answer=await gss.Handle(packet,Dispatch,token).ConfigureAwait(false);
                    else
                    {
                        var call=OncRpcServer.Parse(packet);
                        answer=gss!=null&&call.Procedure!=0?OncRpcServer.Denied(xid,5):
                            await Dispatch(call).ConfigureAwait(false);
                    }
                }
                catch(OncRpcServer.AuthException){answer=OncRpcServer.Denied(xid);}
                catch(NotSupportedException){answer=OncRpcServer.Error(xid,3);}
                catch(Exception error)when(error is IOException or FormatException or System.Text.DecoderFallbackException)
                {answer=OncRpcServer.Error(xid,4);}
                if(!Allowed())return;
                if(answer!=null)await OncRpcServer.Send(stream,answer,token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException)when(stop.IsCancellationRequested){}
        catch(Exception error)when(error is IOException or OperationCanceledException or AuthenticationException)
        {
            if(Allowed()&&error is not EndOfStreamException)Update(old=>old with{Issue=error is AuthenticationException?
                "NFS application failed.":"NFS connection was interrupted."});
        }
        finally
        {
            try{if(encrypted!=null)await encrypted.DisposeAsync().ConfigureAwait(false);}
            finally{Update(old=>old with{Sessions=Math.Max(0,old.Sessions-1)});workers.Release();}
        }
    }
    private async Task Listen(PrivateTcpPeerListener listener,uint program)
    {
        try
        {
            while(Allowed())
            {
                await workers.WaitAsync(stop.Token).ConfigureAwait(false);
                Stream stream;
                try{stream=await listener.Accept(stop.Token).ConfigureAwait(false);}
                catch{workers.Release();throw;}
                var task=Task.Run(()=>Handle(stream,program));
                lock(gate){sessions.RemoveWhere(item=>item.IsCompleted);sessions.Add(task);}
            }
        }
        catch(OperationCanceledException){}
        catch(Exception error)when(error is IOException or System.Net.Sockets.SocketException)
        {Update(old=>old with{Issue="NFS reception has been terminated."});}
        finally{await stop.CancelAsync().ConfigureAwait(false);await listener.DisposeAsync().ConfigureAwait(false);}
    }
    private async Task Serve()
    {
        try
        {
            if(v4)await Listen(nfs,NfsShareProtocol.Nfs).ConfigureAwait(false);
            else await Task.WhenAll(Listen(mapper!,NfsShareProtocol.PortMapper),Listen(mount!,NfsShareProtocol.Mount),Listen(nfs,NfsShareProtocol.Nfs)).ConfigureAwait(false);
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            Task[] active;lock(gate)active=sessions.ToArray();
            await Task.WhenAll(active).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            Update(old=>old with{State="closed",Mounted=false});
        }
    }
    public async ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        await stop.CancelAsync().ConfigureAwait(false);
        await work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await discovery.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await protocol.DisposeAsync().ConfigureAwait(false);files.Dispose();tlsCertificate?.Dispose();workers.Dispose();stop.Dispose();
    }
}
