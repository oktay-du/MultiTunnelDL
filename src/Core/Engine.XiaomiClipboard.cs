using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record XiaomiClipboardRequest(string Adapter,string Peer,int Port,string Direction,
    string? Directory=null,string[]? Items=null,string[]? Paths=null,string? Text=null,string? Html=null,
    string Name="MultiTunnelDL",string? DeviceId=null,int Minutes=5,long MaximumBytes=1073741824,
    string? AdapterId=null,string? Revision=null,bool Confirm=false);
public sealed record XiaomiClipboardReview(string Revision,string Peer,int Port,string Direction,XiaomiClipboardFile[] Files,
    int TextBytes,int HtmlBytes,long MaximumBytes,string? Directory);
public sealed record XiaomiClipboardOffer(string Revision,byte Sequence,string[] Types,XiaomiClipboardFile[] Files,long Bytes);
public sealed record XiaomiClipboardStatus(string? Id=null,string State="idle",string? Direction=null,string? Peer=null,
    string? DeviceId=null,XiaomiClipboardOffer? Offer=null,long Bytes=0,long TotalBytes=0,int Completed=0,int Total=0,
    bool TextAvailable=false,bool HtmlAvailable=false,string[]? ReceivedPaths=null,string? Issue=null);
public sealed record XiaomiClipboardDecision(string Id,string Revision,bool Accept,bool Confirm);
public sealed record XiaomiClipboardReadRequest(string Id,bool Confirm);
public sealed record XiaomiClipboardContent(string? Text,string? Html,string[] Files);
public sealed record XiaomiClipboardReceipt(string Id,string Direction,string Peer,DateTimeOffset Finished,string State,
    int TextBytes,int HtmlBytes,LocalSendFileResult[] Files,string? Issue=null);

public sealed partial class Engine
{
    private sealed record ClipboardDraft(LyraPeer Peer,XiaomiClipboardReview View,XiaomiClipboardRequest Request,WindowsShareSelection[] Sources);
    private sealed class XiaomiClipboardOperation(string id,CancellationTokenSource stop)
    {
        internal readonly string Id=id;
        internal readonly CancellationTokenSource Stop=stop;
        internal readonly TaskCompletionSource<bool> Decision=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task? Work;
    }
    private XiaomiClipboardOperation? xiaomiClipboard;
    private XiaomiClipboardStatus xiaomiClipboardStatus=new();
    private XiaomiClipboardContent? xiaomiClipboardContent;
    private string? xiaomiClipboardProfile;
    private DateTimeOffset xiaomiClipboardExpiry;

    private static ClipboardDraft ReviewXiaomiClipboard(State state,XiaomiClipboardRequest request)
    {
        TvLibrary.Require();
        if(request.Direction is not ("send" or "receive")||request.Minutes is <1 or >30||
            request.MaximumBytes is <1 or >137438953472L)
            throw new FormatException(I18n.Diagnostic("Check the Xiaomi intermediate storage direction, duration and reception limit.", "b6b4110176fc"));
        if(!NetworkPermits(state.Settings,"https",request.Direction=="send"?"offer":"fetch")||
            request.Direction=="receive"&&!NetworkPermits(state.Settings,"https","offer"))
            throw new IOException(I18n.Diagnostic("Xiaomi clipboard is locked in the network functions.", "302dda9b4c59"));
        var peer=ReviewLyraPeer(request.Adapter,request.AdapterId,request.Peer,request.Port,request.Name,false);
        string? device=string.IsNullOrWhiteSpace(request.DeviceId)?null:request.DeviceId.Trim().ToUpperInvariant();
        if(device!=null&&(device.Length!=8||!device.All(Uri.IsHexDigit)))throw new FormatException(I18n.Diagnostic("Check the Xiaomi device identifier.", "5229ff29408f"));
        string? directory=null;
        WindowsShareSelection[] sources=[];
        XiaomiClipboardFile[] files=[];
        int textBytes=request.Text==null?0:Encoding.UTF8.GetByteCount(XiaomiClipboardWire.Clean(request.Text));
        int htmlBytes=request.Html==null?0:Encoding.UTF8.GetByteCount(XiaomiClipboardWire.Clean(request.Html));
        if(request.Direction=="send")
        {
            int count=(request.Text!=null||request.Html!=null?1:0);
            if((request.Items?.Length??0)+(request.Paths?.Length??0)>0)sources=ReviewWindowsShare(state,new(request.Items,request.Paths)).Files;
            if(count+sources.Length is <1 or >7||request.Directory!=null||sources.Sum(file=>file.Bytes)>request.MaximumBytes)
                throw new FormatException(I18n.Diagnostic("Select a maximum of seven Xiaomi clipboards and the confirmed size limit.", "a08485f51427"));
            files=sources.Select((file,index)=>
            {
                string name=LocalSendProtocol.FileName(Path.GetFileName(file.Path));
                return new XiaomiClipboardFile(index+count,name,file.Bytes,XiaomiClipboardWire.Mime(XiaomiClipboardWire.Mime(LocalSendProtocol.FileType(name))));
            }).ToArray();
            if(files.Select(file=>file.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=files.Length)
                throw new FormatException(I18n.Diagnostic("Select unique Xiaomi clipboard files.", "89ad9bc4047b"));
        }
        else
        {
            if(request.Text!=null||request.Html!=null||(request.Items?.Length??0)+(request.Paths?.Length??0)>0)
                throw new FormatException(I18n.Diagnostic("For the Xiaomi clipboard reception, select only one destination folder.", "c3911830e937"));
            directory=LocalShareFiles.ValidateLocalOutputDirectory(request.Directory??"");
            if(!Directory.Exists(directory))throw new FormatException(I18n.Diagnostic("Select an existing Xiaomi reception folder.", "3ddf6ddd58d7"));
        }
        request=request with{DeviceId=device,Directory=directory};
        string revision=BroadcastRevision(new{peer.Profile,Link=peer.Link.View,Peer=peer.Address.ToString(),peer.Port,peer.Identity,peer.Name,
            request.Direction,request.Minutes,request.MaximumBytes,Device=device,Directory=directory,Files=sources,
            TextHash=request.Text==null?null:Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request.Text))),
            HtmlHash=request.Html==null?null:Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request.Html)))});
        return new(peer,new(revision,peer.Address.ToString(),peer.Port,request.Direction,files,textBytes,htmlBytes,request.MaximumBytes,directory),request,sources);
    }
    public XiaomiClipboardReview PreviewXiaomiClipboard(XiaomiClipboardRequest request)
    {lock(gate)return ReviewXiaomiClipboard(state,request).View;}
    private void ClearExpiredClipboard()
    {
        if(xiaomiClipboardContent!=null&&(LocalUsers.Locked||Storage.Root!=xiaomiClipboardProfile||DateTimeOffset.UtcNow>=xiaomiClipboardExpiry))
        {
            xiaomiClipboardContent=null;xiaomiClipboardProfile=null;
            xiaomiClipboardStatus=xiaomiClipboardStatus with{TextAvailable=false,HtmlAvailable=false,ReceivedPaths=null};
        }
    }
    public XiaomiClipboardStatus XiaomiClipboardCurrent()
    {TvLibrary.Require();lock(gate){ClearExpiredClipboard();return xiaomiClipboardStatus;}}
    public XiaomiClipboardReceipt[] XiaomiClipboardHistory()
    {TvLibrary.Require();lock(gate)return state.XiaomiClipboardHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public XiaomiClipboardContent ReadXiaomiClipboard(XiaomiClipboardReadRequest request)
    {
        TvLibrary.Require();lock(gate)
        {
            ClearExpiredClipboard();
            if(!request.Confirm||xiaomiClipboardStatus.Id!=request.Id||xiaomiClipboardContent==null)
                throw new FormatException(I18n.Diagnostic("Select the currently confirmed Xiaomi clipboard reception.", "ed3df672cb1b"));
            return xiaomiClipboardContent with{Files=xiaomiClipboardContent.Files.ToArray()};
        }
    }
    public XiaomiClipboardStatus StartXiaomiClipboard(XiaomiClipboardRequest request)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("Xiaomi clipboard is off in offline mode.", "8d97599785ed"));
        lock(gate)
        {
            var draft=ReviewXiaomiClipboard(state,request);
            if(!request.Confirm||request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Reconfirm Xiaomi clipboard release.", "388b4ada2965"));
            if(XiaomiSessionBusy)throw new IOException(I18n.Diagnostic("A Xiaomi session is already active.", "0f39e8d7891b"));
            var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);stop.CancelAfter(TimeSpan.FromMinutes(request.Minutes));
            var operation=new XiaomiClipboardOperation(Guid.NewGuid().ToString("N"),stop);
            xiaomiClipboard=operation;xiaomiClipboardContent=null;xiaomiClipboardProfile=null;
            xiaomiClipboardStatus=new(operation.Id,"preparing",request.Direction,draft.View.Peer,
                TotalBytes:draft.View.Files.Sum(file=>file.Bytes),Total:draft.View.Files.Length);
            operation.Work=Task.Run(()=>RunXiaomiClipboard(operation,draft));return xiaomiClipboardStatus;
        }
    }
    public bool ApproveXiaomiClipboard(XiaomiClipboardDecision request)
    {
        TvLibrary.Require();lock(gate)
        {
            if(!request.Confirm||xiaomiClipboard?.Id!=request.Id||xiaomiClipboardStatus.State!="approval"||
                xiaomiClipboardStatus.Offer?.Revision!=request.Revision)throw new FormatException(I18n.Diagnostic("Confirm the current Xiaomi clipboard offer.", "25115a6e003b"));
            return xiaomiClipboard.Decision.TrySetResult(request.Accept);
        }
    }
    public bool StopXiaomiClipboard(LocalSendStop request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Xiaomi clipboard confirm finish.", "cc3efe8b8c95"));
        XiaomiClipboardOperation? operation;
        lock(gate)
        {
            operation=xiaomiClipboard?.Id==request.Id?xiaomiClipboard:null;
            if(operation==null&&xiaomiClipboardStatus.Id==request.Id&&xiaomiClipboardContent!=null)
            {
                xiaomiClipboardContent=null;xiaomiClipboardProfile=null;xiaomiClipboardStatus=xiaomiClipboardStatus with{TextAvailable=false,HtmlAvailable=false,ReceivedPaths=null};
                return true;
            }
        }
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    private async Task RunXiaomiClipboard(XiaomiClipboardOperation operation,ClipboardDraft draft)
    {
        var token=operation.Stop.Token;
        var sources=new List<XiaomiClipboardFiles.Source>();
        var results=draft.View.Files.Select(file=>new LocalSendFileResult(file.Index.ToString(),file.Name,file.Bytes,0,"pending")).ToList();
        string final="failed";string? issue=null;
        int textBytes=draft.View.TextBytes,htmlBytes=draft.View.HtmlBytes;
        XiaomiClipboardContent? received=null;
        bool announced=false;
        bool Allowed()=>!LocalUsers.Locked&&Storage.Root==draft.Peer.Profile&&draft.Peer.Link.Available()&&
            AllowsNetworkAction("https",draft.Request.Direction=="send"?"offer":"fetch")&&
            (draft.Request.Direction=="send"||AllowsNetworkAction("https","offer"));
        void Change(Func<XiaomiClipboardStatus,XiaomiClipboardStatus> change)
        {lock(gate)if(xiaomiClipboard==operation)xiaomiClipboardStatus=change(xiaomiClipboardStatus);}
        using var guard=CancellationTokenSource.CreateLinkedTokenSource(token);
        var watcher=Task.Run(async()=>
        {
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
                var file=draft.Sources[index];var input=LocalShareFiles.Open(file.Path,true);
                try
                {
                    if(input.Length!=file.Bytes||File.GetLastWriteTimeUtc(input.Name).Ticks!=file.Modified||LocalShareFiles.SampleSha256(input)!=file.Sample)
                        throw new IOException(I18n.Diagnostic("A selected Xiaomi clipboard file has been changed.", "22fd830b377d"));
                    string hash=Convert.ToHexStringLower(await SHA256.HashDataAsync(input,token).ConfigureAwait(false));input.Position=0;
                    sources.Add(new(draft.View.Files[index],input,hash));results[index]=results[index] with{Sha256=hash};
                }
                catch{input.Dispose();throw;}
            }
            if(!Allowed())throw new IOException(I18n.Diagnostic("Xiaomi clipboard release has been revoked.", "88c513679b56"));
            using var identity=XiaomiLyraIdentity.Load(false);
            if(Convert.ToHexString(SHA256.HashData(identity.Certificate))!=draft.Peer.Identity.CertificateFingerprint)
                throw new IOException(I18n.Diagnostic("The selected Xiaomi identity has been changed.", "19731f81f812"));
            Change(current=>current with{State="connecting"});
            await using var session=await XiaomiLyraSession.Connect(draft.Peer.Link,draft.Peer.Address,draft.Peer.Port,identity,draft.Peer.Name,
                false,token,clipboard:true).ConfigureAwait(false);
            if(draft.Request.DeviceId!=null&&draft.Request.DeviceId!=session.PeerId)throw new IOException(I18n.Diagnostic("Xiaomi device identifier does not match.", "2f4743672f9f"));
            Change(current=>current with{DeviceId=session.PeerId});
            if(draft.Request.Direction=="send")
            {
                var result=await XiaomiClipboardSession.Send(session,new(draft.Request.Text,draft.Request.Html),sources.ToArray(),
                    phase=>{if(phase=="announced")announced=true;Change(current=>current with{State=phase=="announced"?"offered":phase});},
                    (index,bytes,complete)=>
                    {
                        results[index]=results[index] with{SentBytes=bytes,State=complete?"acknowledged":"sending"};
                        Change(current=>current with{Bytes=results.Sum(file=>file.SentBytes),Completed=results.Count(file=>file.State=="acknowledged")});
                    },token).ConfigureAwait(false);
                results=result.Files.ToList();
                final=result.Files.All(file=>file.State=="acknowledged")&&(draft.Request.Text==null&&draft.Request.Html==null||result.TextRequested)?
                    "acknowledged":
                    result.Files.Any(file=>file.SentBytes>0)?"partial":"announced";
            }
            else
            {
                Change(current=>current with{State="waiting"});
                async Task<bool> Decide(XiaomiClipboardSession.Offer offer,CancellationToken ct)
                {
                    var view=new XiaomiClipboardOffer(BroadcastRevision(new{draft.View.Revision,operation.Id,Device=session.PeerId,offer.Sequence,offer.Codes,offer.Files}),
                        offer.Sequence,offer.Codes.Select(XiaomiClipboardWire.Mime).ToArray(),offer.Files,offer.Files.Sum(item=>item.Bytes));
                    Change(current=>current with{State="approval",Offer=view,TotalBytes=view.Bytes,Total=view.Files.Length});
                    bool accepted=await operation.Decision.Task.WaitAsync(TimeSpan.FromMinutes(2),ct).ConfigureAwait(false);
                    if(accepted)Change(current=>current with{State="receiving"});
                    return accepted;
                }
                var result=await XiaomiClipboardSession.Receive(session,draft.View.Directory!,draft.View.MaximumBytes,Decide,
                    (path,file,hash,ct)=>
                    {
                        var saved=PublishPrivateReceivedFile(draft.Peer.Profile,draft.View.Directory!,path,
                            new(file.Index.ToString(),file.Name,file.Bytes,file.Mime,null),hash,null,"xiaomi-clipboard","Xiaomi clipboard",ct);
                        results.Add(saved);Change(current=>current with{Completed=results.Count});return saved;
                    },bytes=>Change(current=>current with{Bytes=bytes}),token).ConfigureAwait(false);
                textBytes=result.Content.Text==null?0:Encoding.UTF8.GetByteCount(result.Content.Text);
                htmlBytes=result.Content.Html==null?0:Encoding.UTF8.GetByteCount(result.Content.Html);
                received=new(result.Content.Text,result.Content.Html,result.Results
                    .Select(file=>Path.Combine(draft.View.Directory!,file.Name.Replace('/',Path.DirectorySeparatorChar))).ToArray());
                final="received";
            }
        }
        catch(OperationCanceledException)
        {
            final=announced?"announced":"cancelled";
            if(!announced)issue="Xiaomi clipboard has been terminated or the offer rejected.";
        }
        catch(Exception error)when(error is not OutOfMemoryException){issue=TvLibrary.Title(error.Message,240);}
        finally
        {
            await guard.CancelAsync().ConfigureAwait(false);await watcher.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            foreach(var source in sources)source.Input.Dispose();
            if(final is not ("received" or "acknowledged")&&results.Any(file=>file.SentBytes>0||file.State is "acknowledged" or "received"))final="partial";
            lock(gate)
            {
                if(xiaomiClipboard==operation)
                {
                    xiaomiClipboard=null;
                    bool same=!LocalUsers.Locked&&Storage.Root==draft.Peer.Profile;
                    if(same&&received!=null)
                    {
                        xiaomiClipboardContent=received;xiaomiClipboardProfile=draft.Peer.Profile;xiaomiClipboardExpiry=DateTimeOffset.UtcNow.AddMinutes(15);
                    }
                    xiaomiClipboardStatus=xiaomiClipboardStatus with{State=final,Offer=null,Issue=issue,
                        TextAvailable=same&&received?.Text!=null,HtmlAvailable=same&&received?.Html!=null,ReceivedPaths=same?received?.Files:null};
                    if(same)_=TrySaveBoundedHistory(state.XiaomiClipboardHistory,
                        new XiaomiClipboardReceipt(operation.Id,draft.Request.Direction,draft.View.Peer,DateTimeOffset.UtcNow,final,textBytes,htmlBytes,results.ToArray(),issue),
                        128,history=>state.XiaomiClipboardHistory=history);
                }
            }
            operation.Stop.Dispose();
        }
    }
    private async Task FinishXiaomiClipboard()
    {
        Task? pending;lock(gate){pending=xiaomiClipboard?.Work;xiaomiClipboardContent=null;xiaomiClipboardProfile=null;}
        if(pending!=null)await pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
