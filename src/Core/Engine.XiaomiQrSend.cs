using System.Net;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record XiaomiQrRemoteOffer(string Id,string Name,string Peer,int Port,string? Group,DateTimeOffset Expires);
public sealed record XiaomiQrSendRequest(string Adapter,string Receiver,int Port,string[]? Items=null,string[]? Paths=null,
    string Name="MultiTunnelDL",bool Legacy=false,string? AdapterId=null,string? QrOffer=null,string? GroupAdapter=null,
    string? Revision=null,bool Confirm=false);
public sealed record XiaomiQrSendReview(string Revision,string Receiver,int Port,string Name,LocalSendFile[] Files,long Bytes,
    string? QrOffer=null,PrivateWifiCard? GroupAdapter=null,string? Group=null);
public sealed record XiaomiQrSendStatus(string? Id=null,string State="idle",string? Peer=null,int Port=0,long Bytes=0,long TotalBytes=0,
    int Completed=0,int Total=0,string? Issue=null,string? LocalAddress=null,string? Adapter=null);

public sealed partial class Engine
{
    private sealed record XiaomiSendDraft(XiaomiQrSendReview View,LocalLink? Link,string Profile,WindowsShareSelection[] Sources,
        XiaomiShareMe.RemoteQr? Qr);
    private sealed class XiaomiSendOperation(string id,CancellationTokenSource stop)
    {
        internal readonly string Id=id;internal readonly CancellationTokenSource Stop=stop;internal Task? Work;
    }
    private XiaomiSendOperation? xiaomiQrSend;
    private XiaomiQrSendStatus xiaomiQrSendStatus=new();
    private (XiaomiQrRemoteOffer View,XiaomiShareMe.RemoteQr Data,string Profile)? xiaomiRemoteQr;

    // QR contents may include a temporary group password. Only the desktop
    // can import them; the public view never contains this password.
    internal XiaomiQrRemoteOffer ImportXiaomiQrRemote(string text)
    {
        TvLibrary.Require();var data=XiaomiShareMe.ReadQr(text);
        lock(gate)
        {
            var view=new XiaomiQrRemoteOffer(Guid.NewGuid().ToString("N"),data.Name,data.Address,data.Port,
                string.IsNullOrWhiteSpace(data.Ssid)?null:data.Ssid,DateTimeOffset.UtcNow.AddMinutes(5));
            xiaomiRemoteQr=(view,data,Storage.Root);return view;
        }
    }
    internal void ClearXiaomiQrRemote(string? id)
    {
        lock(gate)if(xiaomiRemoteQr?.View.Id==id)xiaomiRemoteQr=null;
    }
    private XiaomiSendDraft ReviewXiaomiQrSend(XiaomiQrSendRequest request)
    {
        TvLibrary.Require();
        if(!request.Legacy||!NetworkPermits(state.Settings,"https","offer"))throw new IOException(I18n.Diagnostic("ShareMe QR broadcasts are not released.", "c03acc96fda8"));
        if(request.Port is <1 or >65535||!IPAddress.TryParse(request.Receiver,out var receiver)||!LocalLink.Private(receiver)||
            receiver.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork)throw new FormatException(I18n.Diagnostic("Select local ShareMe location and port.", "1d49d7d42ac8"));
        string name=TvLibrary.Title(request.Name,60);
        if(name.Length==0)throw new FormatException(I18n.Diagnostic("Enter your own device name.", "537ff21d418b"));
        XiaomiShareMe.RemoteQr? qr=null;
        if(request.QrOffer!=null)
        {
            if(xiaomiRemoteQr is not {} offer||offer.View.Id!=request.QrOffer||offer.View.Expires<=DateTimeOffset.UtcNow||offer.Profile!=Storage.Root)
                throw new IOException(I18n.Diagnostic("The selected ShareMe QR offer has expired.", "25c77641fb7f"));
            qr=offer.Data;
            if(qr.Address!=receiver.ToString()||qr.Port!=request.Port)throw new IOException(I18n.Diagnostic("The address does not match the selected QR offer.", "064608c1e065"));
        }
        LocalLink? link=null;PrivateWifiCard? card=null;
        if(request.GroupAdapter!=null)
        {
            if(qr==null||string.IsNullOrEmpty(qr.Ssid)||string.IsNullOrEmpty(qr.Password))
                throw new FormatException(I18n.Diagnostic("The local QR offer must contain a WLAN group.", "449e0bb6d9cf"));
            card=PrivateWifiGroup.Require(request.GroupAdapter);
        }
        else
        {
            link=LocalLink.Select(request.Adapter,request.AdapterId);
            _=link.Peer(receiver.ToString());
        }
        var selection=ReviewWindowsShare(state,new(request.Items,request.Paths)).Files;
        var files=selection.Select(file=>new LocalSendFile(file.Id,LocalSendProtocol.FileName(Path.GetFileName(file.Path)),file.Bytes)).ToArray();
        if(files.Length is <1 or >32||files.Select(file=>file.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=files.Length)
            throw new FormatException(I18n.Diagnostic("Select up to 32 unique ShareMe files.", "407f293f8c75"));
        string revision=BroadcastRevision(new{Profile=Storage.Root,Link=link?.View,Group=card,request.QrOffer,Peer=receiver.ToString(),
            request.Port,Name=name,Files=selection});
        return new(new(revision,receiver.ToString(),request.Port,name,files,files.Sum(file=>file.Bytes),
            request.QrOffer,card,qr?.Ssid),link,Storage.Root,selection,qr);
    }
    public XiaomiQrSendReview PreviewXiaomiQrSend(XiaomiQrSendRequest request){lock(gate)return ReviewXiaomiQrSend(request).View;}
    public XiaomiQrSendStatus XiaomiQrSendCurrent(){TvLibrary.Require();lock(gate)return xiaomiQrSendStatus;}
    public XiaomiQrSendStatus StartXiaomiQrSend(XiaomiQrSendRequest request)
    {
        OfflineTestGuard.RequireLive("Xiaomi ShareMe QR Send");
        if(offlineFixture)throw new IOException(I18n.Diagnostic("ShareMe is off in offline mode.", "72f0331d6006"));
        lock(gate)
        {
            var draft=ReviewXiaomiQrSend(request);
            if(!request.Confirm||request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Confirm ShareMe file selection.", "7a502db663c6"));
            if(xiaomiQrSend!=null)throw new IOException(I18n.Diagnostic("A ShareMe send operation is already running.", "18ed47d6265b"));
            if(draft.View.QrOffer!=null)xiaomiRemoteQr=null;
            var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);stop.CancelAfter(TimeSpan.FromHours(4));
            var operation=new XiaomiSendOperation(Guid.NewGuid().ToString("N"),stop);
            xiaomiQrSend=operation;xiaomiQrSendStatus=new(operation.Id,"preparing",draft.View.Receiver,draft.View.Port,
                TotalBytes:draft.View.Bytes,Total:draft.View.Files.Length);
            operation.Work=Task.Run(()=>RunXiaomiQrSend(operation,draft));
            return xiaomiQrSendStatus;
        }
    }
    public bool StopXiaomiQrSend(LocalSendStop request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm ShareMe sends.", "66a02a0526de"));
        XiaomiSendOperation? operation;lock(gate)operation=xiaomiQrSend?.Id==request.Id?xiaomiQrSend:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    private async Task RunXiaomiQrSend(XiaomiSendOperation operation,XiaomiSendDraft draft)
    {
        var started=DateTimeOffset.UtcNow;var token=operation.Stop.Token;
        var files=new List<XiaomiShareMe.SendSource>();var results=draft.View.Files.Select(file=>new LocalSendFileResult(file.Id,file.Name,file.Bytes,0,"pending")).ToArray();
        PrivateWifiGroup? group=null;LocalLink? link=draft.Link;string final="failed";string? issue=null;
        bool ProfileAllowed()=>!token.IsCancellationRequested&&!LocalUsers.Locked&&Storage.Root==draft.Profile&&AllowsNetworkAction("https","offer");
        bool Allowed()=>ProfileAllowed()&&(link?.Available()??true)&&(group==null||group.Available(link!.View.Address));
        void Change(Func<XiaomiQrSendStatus,XiaomiQrSendStatus> change){lock(gate)if(xiaomiQrSend==operation)xiaomiQrSendStatus=change(xiaomiQrSendStatus);}
        using var guard=CancellationTokenSource.CreateLinkedTokenSource(token);
        var watcher=Task.Run(async()=>{
            try
            {
                while(!guard.IsCancellationRequested&&Allowed())await Task.Delay(750,guard.Token).ConfigureAwait(false);
                if(!guard.IsCancellationRequested)await operation.Stop.CancelAsync().ConfigureAwait(false);
            }
            catch(OperationCanceledException){}
        });
        try
        {
            for(int index=0;index<draft.Sources.Length;index++)
            {
                var source=draft.Sources[index];var input=LocalShareFiles.Open(source.Path,true);
                try
                {
                    if(input.Length!=source.Bytes||File.GetLastWriteTimeUtc(input.Name).Ticks!=source.Modified||LocalShareFiles.SampleSha256(input)!=source.Sample)
                        throw new IOException(I18n.Diagnostic("A selected ShareMe file has been modified.", "3fea92d8ec24"));
                    using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);using var md5=IncrementalHash.CreateHash(HashAlgorithmName.MD5);
                    byte[] buffer=new byte[65536];int count;
                    while((count=await input.ReadAsync(buffer,token).ConfigureAwait(false))>0){sha.AppendData(buffer,0,count);md5.AppendData(buffer,0,count);}
                    input.Position=0;
                    string hash=Convert.ToHexStringLower(sha.GetHashAndReset()),legacy=Convert.ToHexStringLower(md5.GetHashAndReset());
                    files.Add(new(source.Id,draft.View.Files[index].Name,source.Bytes,legacy,hash,input));results[index]=results[index] with{Sha256=hash};
                }
                catch{input.Dispose();throw;}
            }
            if(draft.View.GroupAdapter!=null&&draft.Qr!=null)
            {
                Change(old=>old with{State="joining-group",Adapter=draft.View.GroupAdapter.Id});
                var connection=await PrivateWifiGroup.Connect(draft.View.GroupAdapter,draft.Qr.Ssid,draft.Qr.Password,ProfileAllowed,token).ConfigureAwait(false);
                link=connection.Link;group=connection.Group;
            }
            if(link==null||!Allowed())throw new IOException(I18n.Diagnostic("The confirmed ShareMe connection path is not available.", "fd92a8df6aba"));
            var peer=link.Peer(draft.View.Receiver);
            Change(old=>old with{State="connecting",LocalAddress=link.View.Address,Adapter=link.View.Id});
            await XiaomiShareMe.Send(link,peer,draft.View.Port,draft.View.Name,files.ToArray(),
                phase=>Change(old=>old with{State=phase}),(id,bytes,served)=>
                {
                    int index=Array.FindIndex(results,item=>item.Id==id);if(index<0)return;
                    results[index]=results[index] with{SentBytes=bytes,State=served?"served":"sending"};
                    Change(old=>old with{Bytes=results.Sum(item=>item.SentBytes),Completed=results.Count(item=>item.State=="served")});
                },token).ConfigureAwait(false);
            final="served";
        }
        catch(OperationCanceledException){final=token.IsCancellationRequested?"cancelled":"failed";issue="ShareMe broadcasts have been terminated.";}
        catch(Exception error)when(error is not OutOfMemoryException){issue=TvLibrary.Title(error.Message,220);}
        finally
        {
            await guard.CancelAsync().ConfigureAwait(false);await watcher.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            foreach(var file in files)file.Input.Dispose();
            if(group!=null)await group.DisposeAsync().ConfigureAwait(false);
            if(final!="served"&&results.Any(file=>file.SentBytes>0||file.State=="served"))final="partial";
            lock(gate)
            {
                if(xiaomiQrSend==operation)
                {
                    xiaomiQrSend=null;xiaomiQrSendStatus=xiaomiQrSendStatus with{State=final,Issue=issue};
                    if(!LocalUsers.Locked&&Storage.Root==draft.Profile)
                        _=TrySaveBoundedHistory(state.XiaomiQrHistory,new XiaomiQrReceipt(operation.Id,draft.View.Receiver,started,DateTimeOffset.UtcNow,
                            final,results,issue,"send"),128,value=>state.XiaomiQrHistory=value);
                }
            }
            operation.Stop.Dispose();
        }
    }
    private async Task FinishXiaomiQrSend()
    {
        Task? pending;lock(gate){pending=xiaomiQrSend?.Work;xiaomiRemoteQr=null;}
        if(pending!=null)await pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
