using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace MultiTunnelDL.Core;

public sealed record XiaomiQrReceiveRequest(string Adapter,string Sender,string Directory,string Name="MultiTunnelDL",int Port=0,
    int Minutes=10,long MaximumBytes=1073741824,bool Legacy=false,string? AdapterId=null,string? Revision=null,bool Confirm=false);
public sealed record XiaomiQrReceiveReview(string Revision,string Adapter,string Sender,int Port,int Minutes,long MaximumBytes,bool Legacy);
public sealed record XiaomiQrIncoming(string Revision,string Name,LocalSendIncomingFile[] Files,long Bytes);
public sealed record XiaomiQrStatus(string? Id=null,string State="idle",string? Adapter=null,string? Sender=null,int Port=0,
    DateTimeOffset? Until=null,XiaomiQrIncoming? Offer=null,long Bytes=0,int Completed=0,string? Issue=null);
public sealed record XiaomiQrApproval(string Id,string Revision,bool Accept,bool Confirm);
public sealed record XiaomiQrReceipt(string Id,string Sender,DateTimeOffset Started,DateTimeOffset Finished,string State,
    LocalSendFileResult[] Files,string? Issue=null,string Direction="receive");

public sealed partial class Engine
{
    private sealed record XiaomiQrDraft(LocalLink Link,IPAddress Peer,string Directory,string Name,string Profile,XiaomiQrReceiveReview View);
    private sealed class XiaomiQrOperation(string id,CancellationTokenSource stop,Socket listener,XiaomiQrDraft draft)
    {
        internal readonly string Id=id;
        internal readonly CancellationTokenSource Stop=stop;
        internal readonly Socket Listener=listener;
        internal readonly XiaomiQrDraft Draft=draft;
        internal readonly TaskCompletionSource<bool> Approval=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task? Work;
    }
    private XiaomiQrOperation? xiaomiQr;
    private XiaomiQrStatus xiaomiQrStatus=new();

    private static XiaomiQrDraft ReviewXiaomiQr(State state,XiaomiQrReceiveRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","fetch"))throw new IOException(I18n.Diagnostic("ShareMe file reception is locked.", "ff0b329d93e5"));
        if(!request.Legacy)throw new FormatException(I18n.Diagnostic("Select the older ShareMe QR compatibility mode.", "e063bdb075fc"));
        var link=LocalLink.Select(request.Adapter,request.AdapterId);
        var peer=link.Peer(request.Sender);
        if(link.IsIpv6||request.Port!=0&&request.Port is (<38181 or >38200)||request.Minutes is <1 or >120||
            request.MaximumBytes is <1 or >137438953472L)
            throw new FormatException(I18n.Diagnostic("Check local IPv4 adapter, ShareMe port 38181–38200 and reception limit.", "dba9fe534d0c"));
        string directory=LocalShareFiles.ValidateLocalOutputDirectory(request.Directory);
        if(!Directory.Exists(directory))throw new FormatException(I18n.Diagnostic("Select the existing receiving folder.", "ed843a61fcd9"));
        string name=TvLibrary.Title(request.Name,60);
        if(name.Length==0)throw new FormatException(I18n.Diagnostic("Provide a device name.", "47a41e46c449"));
        string revision=BroadcastRevision(new{Profile=Storage.Root,Link=link.View,Peer=peer.ToString(),Directory=directory,Name=name,
            request.Port,request.Minutes,request.MaximumBytes,request.Legacy});
        return new(link,peer,directory,name,Storage.Root,new(revision,link.View.Address,peer.ToString(),request.Port,
            request.Minutes,request.MaximumBytes,true));
    }
    public XiaomiQrReceiveReview PreviewXiaomiQrReceive(XiaomiQrReceiveRequest request)
    {lock(gate)return ReviewXiaomiQr(state,request).View;}
    public XiaomiQrStatus XiaomiQrCurrent()
    {TvLibrary.Require();lock(gate)return xiaomiQrStatus;}
    public XiaomiQrReceipt[] XiaomiQrHistory()
    {TvLibrary.Require();lock(gate)return state.XiaomiQrHistory.OrderByDescending(item=>item.Finished).ToArray();}

    public XiaomiQrStatus StartXiaomiQrReceive(XiaomiQrReceiveRequest request)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("ShareMe is off in offline mode.", "72f0331d6006"));
        OfflineTestGuard.RequireLive("ShareMe QR reception");
        lock(gate)
        {
            var draft=ReviewXiaomiQr(state,request);
            if(!request.Confirm||request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Re-confirm ShareMe reception release.", "0d04eb8b6dca"));
            if(xiaomiQr!=null)throw new IOException(I18n.Diagnostic("There is already a ShareMe reception.", "697be08ec8a9"));
            Socket? listener=null;
            int[] ports=request.Port>0?[request.Port]:Enumerable.Range(38181,20).ToArray();
            foreach(int port in ports)
            {
                try{listener=draft.Link.ListenTcp(port);break;}
                catch(SocketException error)when(error.SocketErrorCode==SocketError.AddressAlreadyInUse){}
            }
            if(listener==null)throw new IOException(I18n.Diagnostic("No ShareMe reception sport available.", "bf9aa71f70fd"));
            var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            stop.CancelAfter(TimeSpan.FromMinutes(draft.View.Minutes));
            var operation=new XiaomiQrOperation(Guid.NewGuid().ToString("N"),stop,listener,draft);
            xiaomiQr=operation;
            xiaomiQrStatus=new(operation.Id,"listening",draft.View.Adapter,draft.View.Sender,
                ((IPEndPoint)listener.LocalEndPoint!).Port,DateTimeOffset.UtcNow.AddMinutes(draft.View.Minutes));
            operation.Work=Task.Run(()=>RunXiaomiQrReceive(operation));
            return xiaomiQrStatus;
        }
    }

    // The WLAN password is entered locally in the desktop dialog, rendered in
    // memory, and never passed to MCP, a command line, the state file or logs.
    internal string XiaomiQrCode(string id,string ssid,string password)
    {
        TvLibrary.Require();
        lock(gate)
        {
            if(xiaomiQr is not {} operation||operation.Id!=id||xiaomiQrStatus.State!="listening")
                throw new FormatException(I18n.Diagnostic("Select an active ShareMe Receive Share.", "4efe609b8c43"));
            var draft=operation.Draft;
            draft.Link.RequireAvailable();
            OfflineTestGuard.RequireLive();
            var adapter=NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(item=>item.Id==draft.Link.View.Id);
            byte[] mac=adapter?.GetPhysicalAddress().GetAddressBytes()??[];
            if(mac.Length!=6)throw new IOException(I18n.Diagnostic("The MAC address of the selected adapter is not available.", "18de372eff77"));
            string text=string.Join(":",mac.Select(value=>value.ToString("x2")));
            return XiaomiShareMe.QrPayload(draft.View.Adapter,xiaomiQrStatus.Port,draft.Name,text,ssid,password);
        }
    }
    public string XiaomiQrPublicCode(string id)=>XiaomiQrCode(id,"","");

    public bool ApproveXiaomiQrReceive(XiaomiQrApproval request)
    {
        TvLibrary.Require();
        lock(gate)
        {
            if(!request.Confirm||xiaomiQr==null||xiaomiQr.Id!=request.Id||xiaomiQrStatus.State!="approval"||
                xiaomiQrStatus.Offer?.Revision!=request.Revision)throw new FormatException(I18n.Diagnostic("Confirm the exact ShareMe file offer.", "34f79f2c59d5"));
            return xiaomiQr.Approval.TrySetResult(request.Accept);
        }
    }
    public bool StopXiaomiQrReceive(LocalSendStop request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm ShareMe reception.", "c5b67cf9c5df"));
        XiaomiQrOperation? operation;
        lock(gate)operation=xiaomiQr?.Id==request.Id?xiaomiQr:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    private async Task RunXiaomiQrReceive(XiaomiQrOperation operation)
    {
        var draft=operation.Draft;
        var token=operation.Stop.Token;
        var started=DateTimeOffset.UtcNow;
        var results=new List<LocalSendFileResult>();
        string final="failed";
        string? issue=null;
        bool Allowed()=>!token.IsCancellationRequested&&!LocalUsers.Locked&&Storage.Root==draft.Profile&&
            AllowsNetworkAction("https","fetch")&&draft.Link.Available();
        void Change(Func<XiaomiQrStatus,XiaomiQrStatus> change)
        {lock(gate)if(xiaomiQr==operation)xiaomiQrStatus=change(xiaomiQrStatus);}
        using var guard=CancellationTokenSource.CreateLinkedTokenSource(token);
        var watcher=Task.Run(async()=>
        {
            try
            {
                while(!guard.IsCancellationRequested&&Allowed())await Task.Delay(750,guard.Token).ConfigureAwait(false);
                if(!guard.IsCancellationRequested)await operation.Stop.CancelAsync().ConfigureAwait(false);
            }
            catch(OperationCanceledException){}
        },CancellationToken.None);
        try
        {
            if(!Allowed())throw new IOException(I18n.Diagnostic("ShareMe reception has been revoked.", "af48a7109bd4"));
            using var stream=await draft.Link.AcceptTcp(operation.Listener,draft.Peer,token).ConfigureAwait(false);
            operation.Listener.Dispose();Change(current=>current with{State="connecting"});
            async Task<bool> Approve(XiaomiShareMe.Offer offered,CancellationToken ct)
            {
                var files=offered.Files.Select(file=>new LocalSendIncomingFile(file.Id,file.Name,file.Bytes,file.Type,null)).ToArray();
                var offer=new XiaomiQrIncoming(BroadcastRevision(new{draft.View.Revision,operation.Id,offered.Sender,offered.Files}),
                    offered.Sender,files,offered.Bytes);
                Change(current=>current with{State="approval",Offer=offer});
                bool response=await operation.Approval.Task.WaitAsync(TimeSpan.FromMinutes(2),ct).ConfigureAwait(false);
                if(response&&Allowed())Change(current=>current with{State="receiving"});
                return response&&Allowed();
            }
            await XiaomiShareMe.Receive(stream,draft.Link,draft.Peer,draft.Directory,draft.View.MaximumBytes,Approve,
                (path,file,hash,ct)=>PublishPrivateReceivedFile(draft.Profile,draft.Directory,path,file,hash,null,"xiaomi-share","ShareMe",ct),
                bytes=>Change(current=>current with{Bytes=bytes}),result=>
                {
                    results.Add(result);Change(current=>current with{Completed=results.Count});
                },token).ConfigureAwait(false);
            final="received";
        }
        catch(OperationCanceledException){final=token.IsCancellationRequested?"cancelled":"failed";issue="ShareMe reception ended or time limit reached.";}
        catch(Exception error)when(error is not OutOfMemoryException){issue=TvLibrary.Title(error.Message,240);}
        finally
        {
            operation.Listener.Dispose();
            await guard.CancelAsync().ConfigureAwait(false);
            await watcher.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(final!="received"&&results.Count>0)final="partial";
            lock(gate)
            {
                if(xiaomiQr==operation)
                {
                    xiaomiQr=null;
                    xiaomiQrStatus=xiaomiQrStatus with{State=final,Issue=issue,Offer=null};
                    if(!LocalUsers.Locked&&Storage.Root==draft.Profile)
                        _=TrySaveBoundedHistory(state.XiaomiQrHistory,new XiaomiQrReceipt(operation.Id,draft.View.Sender,started,
                            DateTimeOffset.UtcNow,final,results.ToArray(),issue),128,value=>state.XiaomiQrHistory=value);
                }
            }
            operation.Stop.Dispose();
        }
    }
    private async Task FinishXiaomiQr()
    {
        Task? pending;
        lock(gate)pending=xiaomiQr?.Work;
        if(pending!=null)await pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
