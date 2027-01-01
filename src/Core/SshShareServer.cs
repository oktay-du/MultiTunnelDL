using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record SshShareRequest(string Adapter,string Peer,string[]? Items=null,string[]? Paths=null,string[]? Folders=null,
    string? ReceiveDirectory=null,int Port=0,int Minutes=15,long MaximumBytes=1073741824,bool AllowScp=true,bool ManualPublish=true,
    string? ClientKeyFingerprint=null,bool RequireKey=false,bool Discovery=false,string? AdapterId=null,string? Revision=null,bool Confirm=false,bool PackageUploads=false);
public sealed record SshShareReview(string Revision,string Adapter,string AdapterId,string Peer,WebDavEntry[] Entries,int Port,int Minutes,
    bool Receive,long MaximumBytes,bool AllowScp,bool ManualPublish,string? ClientKeyFingerprint,bool RequireKey,bool Discovery,bool PackageUploads=false);
public sealed record SshShareStatus(string? Id=null,string State="idle",string? Address=null,string? Peer=null,int Port=0,
    string? Fingerprint=null,DateTimeOffset? Until=null,int Files=0,int Connections=0,long SentBytes=0,long ReceivedBytes=0,
    string? Protocol=null,PrivateShareOffer? Offer=null,PrivateShareStaged[]? Staged=null,string? Issue=null,string? Discovery=null,
    PrivateSharePackage[]? Packages=null,bool PackageUploads=false);
public sealed record SshShareCredentials(string Address,int Port,string User,string? Password,string Fingerprint,bool AllowScp,bool RequireKey)
{public override string ToString()=>"SSH-Freigabezugang";}
public sealed record SshShareAccess(string Id,bool Confirm=false);
public sealed record SshSharePublish(string Id,string Upload,string Revision,string? Name=null,bool Confirm=false);
public sealed record SshShareStop(string Id,bool Confirm=false);

internal sealed class SshShareServer:IAsyncDisposable
{
    private readonly object gate=new();
    private readonly LocalLink link;
    private readonly Func<bool> allowed;
    private readonly PrivateTcpPeerListener listener;
    private readonly PrivateShareStore files;
    private readonly SshShareNative native;
    private readonly SshShareNative.Key key;
    private readonly SshShareCredentials credentials;
    private readonly string password;
    private readonly byte[] peerKey;
    private readonly bool manual;
    private readonly CancellationTokenSource stop;
    private readonly SemaphoreSlim workers=new(4,4),operations=new(1,1);
    private readonly ConcurrentDictionary<string,byte> openUploads=new(StringComparer.Ordinal);
    private readonly HashSet<Task> sessions=[];
    private readonly Queue<DateTimeOffset> failures=[];
    private readonly Task serve,guard,discovery;
    private SshShareStatus status;
    private int disposed;
    internal string Id{get;}=Guid.NewGuid().ToString("N");
    internal bool Active=>Volatile.Read(ref disposed)==0&&!stop.IsCancellationRequested&&!serve.IsCompleted;
    internal SshShareServer(SshShareReview review,LocalLink link,IPAddress peer,string? directory,WebDavLocalEntry[] entries,
        Func<bool> allowed,Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish,
        Action<PrivateShareReceipt> history,CancellationToken owner,Func<string,List<LocalSendFileResult>,CancellationToken,bool>? registerFolder=null,Func<SshShareNative,SshShareNative.Key>? hostKey=null)
    {
        OfflineTestGuard.RequireLive("Private SFTP/SCP release");
        this.link=link;this.allowed=allowed;manual=review.ManualPublish;
        peerKey=review.ClientKeyFingerprint==null?[]:Convert.FromHexString(review.ClientKeyFingerprint);
        native=SshShareNative.Get();key=hostKey?.Invoke(native)??SshShareNative.Key.Create(native);
        stop=CancellationTokenSource.CreateLinkedTokenSource(owner);stop.CancelAfter(TimeSpan.FromMinutes(review.Minutes));
        try{listener=new(link,peer,review.Port);}
        catch{key.Dispose();stop.Dispose();throw;}
        password=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        credentials=new(link.Address.ToString(),listener.Port,"mtdl",review.RequireKey?null:password,key.Fingerprint,review.AllowScp,review.RequireKey);
        status=new(Id,"active",credentials.Address,peer.ToString(),listener.Port,key.Fingerprint,DateTimeOffset.UtcNow.AddMinutes(review.Minutes),
            entries.Count(item=>!item.Directory),PackageUploads:review.PackageUploads);
        files=new(entries,directory,review.MaximumBytes,peer.ToString(),Allowed,publish,history,
            count=>Update(old=>old with{ReceivedBytes=old.ReceivedBytes+count}),nested:true,registerFolder:review.PackageUploads?registerFolder:null);
        serve=Task.Run(Serve);guard=Task.Run(Guard);
        discovery=review.Discovery?PrivateFileAdvertisement.Start(link,peer,"_sftp-ssh",Id,listener.Port,
            ["path=/"],Allowed,value=>Update(old=>old with{Discovery=value}),stop.Token):Task.CompletedTask;
    }
    internal void Revoke()=>stop.Cancel();
    private bool Allowed()=>!stop.IsCancellationRequested&&allowed()&&link.Available();
    private void Update(Func<SshShareStatus,SshShareStatus> change){lock(gate)status=change(status);}
    internal SshShareStatus View()
    {
        var staged=files.Outstanding().Select(upload=>{var view=upload.View();return view with{Complete=view.Complete&&!openUploads.ContainsKey(upload.Id)};}).ToArray();
        var packages=files.Packages();lock(gate)return status with{Offer=files.Offer,Staged=staged,Files=files.Files,Packages=packages};
    }
    internal SshShareCredentials Access(SshShareAccess request)
    {
        if(request.Id!=Id||!request.Confirm||!Active||!Allowed())throw new FormatException(I18n.Diagnostic("Confirm access to the active SSH release.", "57dd99bed24f"));
        return credentials;
    }
    internal bool Approve(PrivateShareApproval request)=>request.Id==Id&&files.Approve(request);
    internal async Task<LocalSendFileResult> Publish(SshSharePublish request,CancellationToken token)
    {
        if(request.Id!=Id||!request.Confirm||!Active||!Allowed())throw new FormatException(I18n.Diagnostic("Confirm the prepared SSH file.", "530aa3d3a630"));
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(stop.Token,token);
        if(!await operations.WaitAsync(0,linked.Token).ConfigureAwait(false))throw new IOException(I18n.Diagnostic("An SSH file operation is already running.", "4bb72d5dcb8d"));
        try
        {
            var upload=files.Outstanding().SingleOrDefault(item=>item.Id==request.Upload)??throw new IOException(I18n.Diagnostic("The prepared SSH file is missing.", "2526a7365818"));
            var view=upload.View();
            if(view.Revision!=request.Revision||!view.Complete||openUploads.ContainsKey(upload.Id))
                throw new FormatException(I18n.Diagnostic("Re-select the exact complete and closed SSH file.", "b5f9bc44e71e"));
            string target=request.Name==null?upload.Name:"incoming/"+SftpShareWire.PathName(request.Name);
            try{return await files.Complete(upload,target,linked.Token,true).ConfigureAwait(false);}
            finally{if(upload.Closed||upload.Published)upload.Dispose();}
        }
        finally{operations.Release();}
    }
    private async Task Guard()
    {
        try{while(Allowed())await Task.Delay(750,stop.Token).ConfigureAwait(false);}
        catch(OperationCanceledException){}
        finally{await stop.CancelAsync().ConfigureAwait(false);}
    }
    private bool CanAuthenticate()
    {
        lock(gate)
        {
            while(failures.TryPeek(out var first)&&DateTimeOffset.UtcNow-first>TimeSpan.FromMinutes(1))failures.Dequeue();
            return failures.Count<8;
        }
    }
    private async Task Handle(Socket socket)
    {
        using(socket)
        {
            SshShareNative.Channel? channel=null;bool connected=false;
            try
            {
                if(!CanAuthenticate()||!Allowed())return;
                channel=new(native,socket,key,password,peerKey,credentials.AllowScp,!credentials.RequireKey);
                await channel.Prepare(stop.Token).ConfigureAwait(false);
                connected=true;
                Update(old=>old with{Connections=old.Connections+1,Protocol=channel.Mode==1?"SFTP v3":"SCP",Issue=null});
                void Sent(long count)=>Update(old=>old with{SentBytes=old.SentBytes+count});
                bool success;
                if(channel.Mode==1)
                {
                    var adapter=new SftpShareProtocol(files,operations,openUploads,manual,Sent);
                    await adapter.Run(channel,stop.Token).ConfigureAwait(false);success=true;
                }
                else success=await new ScpShareProtocol(files,operations,openUploads,manual,Sent,channel).Run(channel.Command,stop.Token).ConfigureAwait(false);
                channel.Finish(success);
            }
            catch(OperationCanceledException)when(stop.IsCancellationRequested){}
            catch(Exception error)when(error is IOException or OperationCanceledException or SocketException or FormatException or DecoderFallbackException)
            {
                if(Allowed())Update(old=>old with{Issue=channel?.Authenticated==true?"SSH file connection has been terminated.":"SSH login or connection setup failed."});
                channel?.Finish(false);
            }
            finally
            {
                if(channel!=null&&!channel.Authenticated)lock(gate)if(failures.Count<8)failures.Enqueue(DateTimeOffset.UtcNow);
                channel?.Dispose();
                if(connected)Update(old=>old with{Connections=Math.Max(0,old.Connections-1)});
                workers.Release();
            }
        }
    }
    private async Task Serve()
    {
        try
        {
            while(Allowed())
            {
                await workers.WaitAsync(stop.Token).ConfigureAwait(false);Socket socket;
                try{socket=await listener.AcceptSocket(stop.Token).ConfigureAwait(false);}
                catch{workers.Release();throw;}
                var task=Task.Run(()=>Handle(socket));
                lock(gate){sessions.RemoveWhere(value=>value.IsCompleted);sessions.Add(task);}
            }
        }
        catch(OperationCanceledException){}
        catch(Exception error)when(error is IOException or SocketException or ObjectDisposedException)
        {if(Allowed())Update(old=>old with{Issue="SSH release was interrupted."});}
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);await listener.DisposeAsync().ConfigureAwait(false);
            Task[] active;lock(gate)active=sessions.ToArray();
            await Task.WhenAll(active).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await operations.WaitAsync().ConfigureAwait(false);
            try{files.Dispose();}finally{operations.Release();}
            Update(old=>old with{State="closed",Connections=0});
        }
    }
    public async ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        await stop.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(serve,guard,discovery).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        key.Dispose();operations.Dispose();workers.Dispose();stop.Dispose();
    }
}
