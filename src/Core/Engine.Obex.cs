namespace MultiTunnelDL.Core;

public sealed record ObexSendRequest(string Receiver,string[]? Items=null,string[]? Paths=null,bool Authenticated=true,
    string? Revision=null,bool Confirm=false);
public sealed record ObexSendReview(string Revision,string Receiver,LocalSendFile[] Files,long Bytes,bool Authenticated);
public sealed record ObexSendStatus(string? Id=null,string State="idle",string? Receiver=null,string? File=null,long Bytes=0,
    long TotalBytes=0,int Completed=0,int Total=0,bool Authenticated=true,string? Issue=null);

public sealed partial class Engine
{
    private sealed record ObexDraft(ObexSendReview View,ulong Receiver,WindowsShareSelection[] Files,string Profile);
    private sealed record ObexReceiveDraft(ObexReceiveReview View,ulong Sender,string Directory,string Profile);
    private sealed class ObexOperation(string id,CancellationTokenSource stop)
    {
        internal readonly string Id=id;
        internal readonly CancellationTokenSource Stop=stop;
        internal Task? Work;
    }
    private ObexOperation? obexOperation;
    private ObexSendStatus obexStatus=new();
    private ObexReceiver? obexReceiver;
    private ObexReceiveStatus obexReceiveLast=new();
    private readonly SemaphoreSlim obexReceiveActions=new(1,1);
    private static ObexDraft ReviewObex(State state,ObexSendRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","offer"))throw new IOException(I18n.Diagnostic("File sharing is locked in the network functions.", "fce49f6a3544"));
        ulong receiver=WindowsRfcomm.Address(request.Receiver);string peer=WindowsRfcomm.Format(receiver),profile=Storage.Root;
        var selection=ReviewWindowsShare(state,new(request.Items,request.Paths)).Files;
        if(selection.Length==0 || selection.Any(file=>file.Bytes<0 || file.Bytes>uint.MaxValue))
            throw new FormatException(I18n.Diagnostic("OBEX supports up to 4 GiB minus one byte per file.", "1d8fbd516ba2"));
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files=selection.Select(file=>
        {
            string name=LocalSendProtocol.FileName(Path.GetFileName(file.Path));
            if(!seen.Add(name))throw new FormatException(I18n.Diagnostic("Duplicate OBEX file names.", "c8b1bcbd33cb"));
            return new LocalSendFile(file.Id,name,file.Bytes);
        }).ToArray();
        string revision=BroadcastRevision(new{Profile=profile,Receiver=peer,request.Authenticated,Files=selection});
        return new(new(revision,peer,files,files.Sum(file=>file.Bytes),request.Authenticated),receiver,selection,profile);
    }
    public static ObexSendReview SavedObexReview(ObexSendRequest request)=>ReviewObex(Storage.Read(),request).View;
    public ObexSendReview PreviewObex(ObexSendRequest request){lock(gate)return ReviewObex(state,request).View;}
    public ObexSendStatus ObexCurrent(){TvLibrary.Require();lock(gate)return obexStatus;}
    public ObexReceipt[] ObexHistory(){TvLibrary.Require();lock(gate)return state.ObexHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public static ObexReceipt[] SavedObexHistory(){TvLibrary.Require();return Storage.Read().ObexHistory.OrderByDescending(item=>item.Finished).ToArray();}
    public ObexSendStatus StartObex(ObexSendRequest request)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("Bluetooth OBEX is turned off in offline mode.", "def9eafe428f"));
        lock(gate)
        {
            var draft=ReviewObex(state,request);
            if(!request.Confirm || request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Confirm the selected Bluetooth file sharing.", "8ef939313e55"));
            if(obexOperation!=null)throw new IOException(I18n.Diagnostic("A Bluetooth OBEX transmission is already running.", "f200bac9a471"));
            var stop=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);stop.CancelAfter(TimeSpan.FromHours(4));
            var operation=new ObexOperation(Guid.NewGuid().ToString("N"),stop);obexOperation=operation;
            obexStatus=new(operation.Id,"connecting",draft.View.Receiver,TotalBytes:draft.View.Bytes,Total:draft.Files.Length,
                Authenticated:draft.View.Authenticated);
            operation.Work=Task.Run(()=>RunObex(operation,draft));return obexStatus;
        }
    }
    public bool StopObex(ObexStop request)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Bluetooth OBEX cancellation.", "99212b51a5ac"));
        ObexOperation? operation;lock(gate)operation=obexOperation?.Id==request.Id?obexOperation:null;
        if(operation==null)return false;
        try{operation.Stop.Cancel();return true;}catch(ObjectDisposedException){return false;}
    }
    private async Task RunObex(ObexOperation operation,ObexDraft draft)
    {
        var token=operation.Stop.Token;var started=DateTimeOffset.UtcNow;var opened=new List<(WindowsShareSelection File,FileStream Input)>();
        var results=draft.View.Files.ToDictionary(file=>file.Id,file=>new LocalSendFileResult(file.Id,file.Name,file.Bytes,0,"pending"));
        string stage="failed";string? issue=null;
        bool Allowed()=>!token.IsCancellationRequested && !LocalUsers.Locked && Storage.Root==draft.Profile &&
            !lifetime.IsCancellationRequested && AllowsNetworkAction("https","offer");
        using var guardStop=CancellationTokenSource.CreateLinkedTokenSource(token);
        async Task Guard()
        {
            try
            {
                while(!guardStop.IsCancellationRequested && Allowed())await Task.Delay(1000,guardStop.Token).ConfigureAwait(false);
                if(!guardStop.IsCancellationRequested)await operation.Stop.CancelAsync().ConfigureAwait(false);
            }
            catch(OperationCanceledException){}
        }
        var guard=Guard();
        void Progress(string stateName,string? file=null)
        {
            lock(gate)if(obexOperation==operation)
                obexStatus=new(operation.Id,stateName,draft.View.Receiver,file,results.Values.Sum(item=>item.SentBytes),draft.View.Bytes,
                    results.Values.Count(item=>item.State=="sent"),results.Count,draft.View.Authenticated);
        }
        try
        {
            foreach(var selected in draft.Files)
            {
                token.ThrowIfCancellationRequested();var input=LocalShareFiles.Open(selected.Path);
                bool retained=false;
                try
                {
                    if(input.Length!=selected.Bytes || File.GetLastWriteTimeUtc(input.Name).Ticks!=selected.Modified ||
                        LocalShareFiles.SampleSha256(input)!=selected.Sample)throw new IOException(I18n.Diagnostic("The verified file has been changed.", "70a064c7a541"));
                    opened.Add((selected,input));retained=true;
                }
                finally{if(!retained)input.Dispose();}
            }
            if(!Allowed())throw new OperationCanceledException(token);
            using var connecting=CancellationTokenSource.CreateLinkedTokenSource(token);connecting.CancelAfter(TimeSpan.FromSeconds(60));
            var stream=await WindowsRfcomm.Connect(draft.Receiver,RfcommProtocol.Obex,draft.View.Authenticated,connecting.Token).ConfigureAwait(false);
            await using var session=new ObexSender(stream,Allowed);
            await session.Connect(token).ConfigureAwait(false);
            foreach(var item in opened)
            {
                var file=results[item.File.Id];Progress("awaiting-receiver",file.Name);
                bool sent=await session.Put(file.Name,file.Bytes,item.Input,count=>
                {
                    results[file.Id]=file with{SentBytes=count,State="sending"};Progress("sending",file.Name);
                },token).ConfigureAwait(false);
                if(!sent){stage="rejected";break;}
                results[file.Id]=file with{SentBytes=file.Bytes,State="sent"};stage="sent";Progress("sending",file.Name);
            }
            if(results.Values.Any(file=>file.State!="sent") && stage=="sent")stage="partial";
        }
        catch(OperationCanceledException){stage="cancelled";issue="Bluetooth OBEX transmission has been terminated.";}
        catch(Exception error)when(error is not OutOfMemoryException)
        {stage="failed";issue=error is IOException or FormatException?TvLibrary.Title(error.Message,220):"Bluetooth OBEX connection failed.";}
        finally
        {
            await guardStop.CancelAsync().ConfigureAwait(false);await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            foreach(var item in opened)item.Input.Dispose();
            foreach(string key in results.Keys.ToArray())
                if(results[key].State!="sent")results[key]=results[key] with{State=results[key].SentBytes==0?"not-sent":"sent-unconfirmed"};
            if(stage!="sent" && results.Values.Any(file=>file.State=="sent"))stage="partial";
            var receipt=new ObexReceipt(operation.Id,"send",draft.View.Receiver,started,DateTimeOffset.UtcNow,stage,results.Values.ToArray(),draft.View.Authenticated,issue);
            try
            {
                lock(gate)if(obexOperation==operation)
                {
                    obexOperation=null;obexStatus=new(operation.Id,stage,draft.View.Receiver,Bytes:results.Values.Sum(file=>file.SentBytes),
                        TotalBytes:draft.View.Bytes,Completed:results.Values.Count(file=>file.State=="sent"),Total:results.Count,
                        Authenticated:draft.View.Authenticated,Issue:issue);
                    if(!LocalUsers.Locked && Storage.Root==draft.Profile)
                        _=TrySaveBoundedHistory(state.ObexHistory,receipt,128,value=>state.ObexHistory=value);
                }
            }
            finally{operation.Stop.Dispose();}
        }
    }
    private static ObexReceiveDraft ReviewObexReceive(State state,ObexReceiveRequest request)
    {
        TvLibrary.Require();
        if(!NetworkPermits(state.Settings,"https","fetch"))throw new IOException(I18n.Diagnostic("File reception is locked in the network functions.", "9687d87a44e2"));
        if(request.Minutes is <1 or >120 || request.MaximumBytes is <1 or >uint.MaxValue)
            throw new FormatException(I18n.Diagnostic("Check the reception time and OBEX file size limit.", "65d1d2403233"));
        ulong sender=WindowsRfcomm.Address(request.Sender);string peer=WindowsRfcomm.Format(sender),profile=Storage.Root;
        string directory=LocalShareFiles.ValidateLocalOutputDirectory(request.Directory);
        if(!Directory.Exists(directory) || new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<request.MaximumBytes)
            throw new IOException(I18n.Diagnostic("The local receiving folder or free memory is not available.", "25d6f256dfce"));
        string revision=BroadcastRevision(new{Profile=profile,Sender=peer,Directory=directory,request.Minutes,request.MaximumBytes,request.Authenticated});
        return new(new(revision,peer,request.Minutes,request.MaximumBytes,request.Authenticated),sender,directory,profile);
    }
    public static ObexReceiveReview SavedObexReceiveReview(ObexReceiveRequest request)=>ReviewObexReceive(Storage.Read(),request).View;
    public ObexReceiveReview PreviewObexReceive(ObexReceiveRequest request){lock(gate)return ReviewObexReceive(state,request).View;}
    public ObexReceiveStatus ObexReceiveCurrent()
    {TvLibrary.Require();ObexReceiver? receiver;ObexReceiveStatus last;lock(gate){receiver=obexReceiver;last=obexReceiveLast;}return receiver?.View()??last;}
    public async Task<ObexReceiveStatus> StartObexReceive(ObexReceiveRequest request,CancellationToken token)
    {
        if(offlineFixture)throw new IOException(I18n.Diagnostic("Bluetooth OBEX is turned off in offline mode.", "def9eafe428f"));
        await obexReceiveActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObexReceiveDraft draft;ObexReceiver? old;
            lock(gate)
            {
                draft=ReviewObexReceive(state,request);
                if(!request.Confirm || request.Revision!=draft.View.Revision)throw new FormatException(I18n.Diagnostic("Confirm Bluetooth file reception.", "a8e997d822ee"));
                if(obexReceiver?.Active==true)throw new IOException(I18n.Diagnostic("A Bluetooth OBEX receiving session is already open.", "05d6a6d8c48b"));
                old=obexReceiver;obexReceiver=null;
            }
            if(old!=null)await old.DisposeAsync().ConfigureAwait(false);token.ThrowIfCancellationRequested();
            bool Allowed()=>!LocalUsers.Locked && Storage.Root==draft.Profile && !lifetime.IsCancellationRequested &&
                AllowsNetworkAction("https","fetch");
            using var opening=CancellationTokenSource.CreateLinkedTokenSource(token,lifetime.Token);
            var listener=await WindowsRfcomm.Listen(draft.Sender,RfcommProtocol.Obex,draft.View.Authenticated,opening.Token).ConfigureAwait(false);
            ObexReceiver receiver;
            try{receiver=new ObexReceiver(draft.View,listener,draft.Directory,Allowed,
                (staging,file,hash,ct)=>PublishPrivateReceivedFile(draft.Profile,draft.Directory,staging,file,hash,null,"obex","Bluetooth OBEX",ct),
                receipt=>
                {
                    lock(gate)if(!LocalUsers.Locked && Storage.Root==draft.Profile)
                        _=TrySaveBoundedHistory(state.ObexHistory,receipt,128,value=>state.ObexHistory=value);
                },lifetime.Token);}
            catch{await listener.DisposeAsync().ConfigureAwait(false);throw;}
            try
            {
                lock(gate)
                {
                    TvLibrary.Require(draft.Profile);
                    if(!Allowed() || token.IsCancellationRequested)throw new IOException(I18n.Diagnostic("Bluetooth file reception has been revoked.", "7bb1567a7526"));
                    obexReceiver=receiver;
                }
                return receiver.View();
            }
            catch{await receiver.DisposeAsync().ConfigureAwait(false);throw;}
        }
        finally{obexReceiveActions.Release();}
    }
    public bool ApproveObexReceive(ObexApproval request)
    {TvLibrary.Require();ObexReceiver? receiver;lock(gate)receiver=obexReceiver;return receiver?.Approve(request)??false;}
    public async Task<bool> StopObexReceive(ObexStop request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm Bluetooth reception stop.", "dca8fef3ee42"));
        await obexReceiveActions.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObexReceiver? receiver;lock(gate){receiver=obexReceiver;if(receiver?.Id!=request.Id)return false;obexReceiver=null;}
            await receiver!.DisposeAsync().ConfigureAwait(false);lock(gate)obexReceiveLast=receiver.View();return true;
        }
        finally{obexReceiveActions.Release();}
    }
    private async Task FinishObex()
    {
        Task? send;lock(gate)send=obexOperation?.Work;
        if(send!=null)await send.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await obexReceiveActions.WaitAsync().ConfigureAwait(false);
        try
        {
            ObexReceiver? receiver;lock(gate){receiver=obexReceiver;obexReceiver=null;}
            if(receiver!=null)await receiver.DisposeAsync().ConfigureAwait(false);
        }
        finally{obexReceiveActions.Release();}
    }
}
