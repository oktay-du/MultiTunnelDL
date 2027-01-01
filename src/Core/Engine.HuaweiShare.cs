using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record HuaweiShareRequest(string Adapter,string Receiver,int Port,string[]? Items=null,string[]? Paths=null,
    string Name="MultiTunnelDL",string? Fingerprint=null,string? AdapterId=null,string? Revision=null,bool Confirm=false);
public sealed record HuaweiShareReview(string Revision,string Receiver,int Port,string? Fingerprint,LocalSendFile[] Files,long Bytes);
public sealed record HuaweiShareKeyApproval(string Id,string Fingerprint,bool Confirm);
public sealed record HuaweiShareStatus(string? Id=null,string State="idle",string? Peer=null,string? Fingerprint=null,
    long Bytes=0,long TotalBytes=0,int Completed=0,int Total=0,string? Issue=null);
public sealed record HuaweiShareReceipt(string Id,string Peer,string? Fingerprint,DateTimeOffset Started,DateTimeOffset Finished,
    string State,LocalSendFileResult[] Files,string? Issue=null,string Direction="send");

public sealed partial class Engine
{
    private sealed record HuaweiDraft(LocalLink Link,IPAddress Peer,string Name,string Profile,HuaweiShareReview View,
        WindowsShareSelection[] Sources);
    private sealed class HuaweiOperation(string id,CancellationTokenSource stop)
    {
        internal readonly string Id=id;
        internal readonly CancellationTokenSource Stop=stop;
        internal readonly TaskCompletionSource<bool> Approval=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Task? Work;
    }
    private HuaweiOperation? huaweiShare;
    private HuaweiShareStatus huaweiStatus=new();

    private static string? HuaweiFingerprint(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return null;
        string fingerprint=value.Replace(":","").Replace(" ","").Trim().ToUpperInvariant();
        if(fingerprint.Length!=64||fingerprint.Any(character=>!Uri.IsHexDigit(character)))
            throw new FormatException(I18n.Diagnostic("Enter the SHA-256 fingerprint of the Huawei device.", "000402319558"));
        return fingerprint;
    }

    private static HuaweiDraft ReviewHuaweiShare(State state,HuaweiShareRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","offer"))throw new IOException(I18n.Diagnostic("File sharing is off.", "56756b977c2e"));
        var link=LocalLink.Select(request.Adapter,request.AdapterId);
        if(link.IsIpv6||request.Port is <1 or >65535)throw new FormatException(I18n.Diagnostic("Huawei Share requires a local IPv4 adapter and device port.", "841863d36ea1"));
        var peer=link.Peer(request.Receiver);
        string name=TvLibrary.Title(request.Name,60);
        if(string.IsNullOrWhiteSpace(name))throw new FormatException(I18n.Diagnostic("Enter a device name.", "a9972feb1c7f"));
        string? fingerprint=HuaweiFingerprint(request.Fingerprint);
        var selection=ReviewWindowsShare(state,new(request.Items,request.Paths)).Files;
        var files=selection.Select(file=>new LocalSendFile(file.Id,LocalSendProtocol.FileName(Path.GetFileName(file.Path)),file.Bytes)).ToArray();
        if(files.Length==0||files.Any(item=>item.Bytes>HuaweiDFile.MaximumFile||item.Name.Contains('|')||
            Encoding.UTF8.GetByteCount(item.Name)>1024)||files.Select(item=>item.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=files.Length)
            throw new FormatException(I18n.Diagnostic("Select unique Huawei file names and supported file sizes.", "3db46101f60d"));
        string revision=BroadcastRevision(new{Profile=Storage.Root,Link=link.View,Peer=peer.ToString(),request.Port,Name=name,
            Fingerprint=fingerprint,Files=selection});
        return new(link,peer,name,Storage.Root,new(revision,peer.ToString(),request.Port,fingerprint,files,files.Sum(item=>item.Bytes)),selection);
    }

    public HuaweiShareReview PreviewHuaweiShare(HuaweiShareRequest request)
    {lock(gate)return ReviewHuaweiShare(state,request).View;}

    public HuaweiShareStatus HuaweiShareCurrent()
    {TvLibrary.Require();lock(gate)return huaweiStatus;}

    public HuaweiShareReceipt[] HuaweiShareHistory()
    {TvLibrary.Require();lock(gate)return state.HuaweiShareHistory.OrderByDescending(item=>item.Finished).ToArray();}

    public HuaweiShareStatus StartHuaweiShare(HuaweiShareRequest request)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("Huawei Share is off in offline mode.", "d9438060fb83"));
        lock(gate)
        {
            var draft=ReviewHuaweiShare(state,request);
            if(!request.Confirm||request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Re-check and confirm Huawei Share file selection.", "f3efd0a9dcef"));
            if(huaweiShare!=null)throw new IOException(I18n.Diagnostic("There is already a Huawei share transfer.", "61b2d76308fd"));
            var cancellation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            cancellation.CancelAfter(TimeSpan.FromHours(4));
            var operation=new HuaweiOperation(Guid.NewGuid().ToString("N"),cancellation);
            huaweiShare=operation;
            huaweiStatus=new(operation.Id,"connecting",draft.View.Receiver,TotalBytes:draft.View.Bytes,Total:draft.Sources.Length);
            operation.Work=Task.Run(()=>RunHuaweiShare(operation,draft));
            return huaweiStatus;
        }
    }

    public bool ConfirmHuaweiShareKey(HuaweiShareKeyApproval request)
    {
        TvLibrary.Require();
        lock(gate)
        {
            if(!request.Confirm||huaweiShare==null||request.Id!=huaweiShare.Id||huaweiStatus.State!="awaiting-key"||
                HuaweiFingerprint(request.Fingerprint)!=huaweiStatus.Fingerprint)
                throw new FormatException(I18n.Diagnostic("The selected Huawei device key is explicitly confirmed.", "23ff7044974b"));
            return huaweiShare.Approval.TrySetResult(true);
        }
    }

    public bool StopHuaweiShare(LocalSendStop request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Huawei confirm to cancel the transmission.", "35d4c33b964f"));
        HuaweiOperation? operation;
        lock(gate)operation=huaweiShare?.Id==request.Id?huaweiShare:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}
        catch(ObjectDisposedException){return false;}
    }

    private async Task RunHuaweiShare(HuaweiOperation operation,HuaweiDraft draft)
    {
        var token=operation.Stop.Token;
        DateTimeOffset start=DateTimeOffset.UtcNow;
        var opened=new List<HuaweiDFile.Source>();
        var results=draft.View.Files.Select(item=>new LocalSendFileResult(item.Id,item.Name,item.Bytes,0,"pending")).ToArray();
        string? fingerprint=null,issue=null;
        string stateName="failed";
        bool Allowed()=>!token.IsCancellationRequested&&!LocalUsers.Locked&&Storage.Root==draft.Profile&&
            AllowsNetworkAction("https","offer")&&draft.Link.Available();
        void Update(string next)
        {
            lock(gate)
                if(huaweiShare==operation)
                    huaweiStatus=new(operation.Id,next,draft.View.Receiver,fingerprint,results.Sum(item=>item.SentBytes),
                        draft.View.Bytes,results.Count(item=>item.State=="acknowledged"),results.Length);
        }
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
            if(!Allowed())throw new IOException(I18n.Diagnostic("The selected Huawei release path is not available.", "aa949d7e506c"));
            Update("preparing");
            for(int index=0;index<draft.Sources.Length;index++)
            {
                var source=draft.Sources[index];
                var stream=LocalShareFiles.Open(source.Path,true);
                opened.Add(new(draft.View.Files[index].Name,stream,source.Bytes));
                if(stream.Length!=source.Bytes||File.GetLastWriteTimeUtc(stream.Name).Ticks!=source.Modified||
                    LocalShareFiles.SampleSha256(stream)!=source.Sample)
                    throw new IOException(I18n.Diagnostic("A selected file has been modified.", "df1b15b09bd3"));
                byte[] hash=await SHA256.HashDataAsync(stream,token).ConfigureAwait(false);
                stream.Position=0;
                results[index]=results[index] with{Sha256=Convert.ToHexStringLower(hash)};
                if(!Allowed())throw new IOException(I18n.Diagnostic("Huawei Share has been revoked.", "98e9e91d79e3"));
            }
            using var identity=HuaweiShareIdentity.Load();
            Update("connecting");
            async Task Approve(string value,CancellationToken cancellation)
            {
                fingerprint=value;
                if(draft.View.Fingerprint!=null)
                {
                    if(!StringComparer.Ordinal.Equals(draft.View.Fingerprint,value))
                        throw new CryptographicException(I18n.Diagnostic("The Huawei device key does not match the selection.", "3a4f8ea2be0c"));
                }
                else
                {
                    Update("awaiting-key");
                    await operation.Approval.Task.WaitAsync(TimeSpan.FromSeconds(30),cancellation).ConfigureAwait(false);
                }
                if(!Allowed())throw new IOException(I18n.Diagnostic("Huawei release has been revoked.", "85d13c2b9749"));
                Update("connecting");
            }
            await HuaweiShareSender.Send(draft.Link,draft.Peer,draft.View.Port,draft.Name,identity,opened,Approve,Update,
                (index,bytes,acknowledged)=>
                {
                    if(!Allowed())throw new IOException(I18n.Diagnostic("Huawei release has been revoked.", "85d13c2b9749"));
                    results[index]=results[index] with{SentBytes=bytes,State=acknowledged?"acknowledged":"sending"};
                    Update("sending");
                },token).ConfigureAwait(false);
            stateName="acknowledged";
        }
        catch(OperationCanceledException){stateName=token.IsCancellationRequested?"cancelled":"failed";issue="Huawei transmission has been cancelled or reached its time limit.";}
        catch(Exception error)when(error is not OutOfMemoryException){issue=TvLibrary.Title(error.Message,240);}
        finally
        {
            await guard.CancelAsync().ConfigureAwait(false);
            await watcher.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            foreach(var source in opened)source.Stream.Dispose();
            for(int index=0;index<results.Length;index++)
                if(results[index].State!="acknowledged")results[index]=results[index] with{State="not-confirmed"};
            if(stateName!="acknowledged"&&results.Any(item=>item.SentBytes>0||item.State=="acknowledged"))stateName="partial";
            var receipt=new HuaweiShareReceipt(operation.Id,draft.View.Receiver,fingerprint,start,DateTimeOffset.UtcNow,stateName,results,issue);
            lock(gate)
            {
                if(huaweiShare==operation)
                {
                    huaweiShare=null;
                    huaweiStatus=new(operation.Id,stateName,draft.View.Receiver,fingerprint,results.Sum(item=>item.SentBytes),
                        draft.View.Bytes,results.Count(item=>item.State=="acknowledged"),results.Length,issue);
                    if(!LocalUsers.Locked&&Storage.Root==draft.Profile)
                        _=TrySaveBoundedHistory(state.HuaweiShareHistory,receipt,128,value=>state.HuaweiShareHistory=value);
                }
            }
            operation.Stop.Dispose();
        }
    }

    private async Task FinishHuaweiShare()
    {
        Task? pending;
        lock(gate)pending=huaweiShare?.Work;
        if(pending!=null)await pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
