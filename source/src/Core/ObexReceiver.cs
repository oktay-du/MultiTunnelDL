using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record ObexReceiveRequest(string Sender,string Directory,int Minutes=10,long MaximumBytes=1073741824,
    bool Authenticated=true,string? Revision=null,bool Confirm=false);
public sealed record ObexReceiveReview(string Revision,string Sender,int Minutes,long MaximumBytes,bool Authenticated);
public sealed record ObexOffer(string Id,string Revision,string Sender,string Name,long? Bytes,string Mime,DateTimeOffset Deadline);
public sealed record ObexReceiveStatus(string? Id=null,string State="idle",string? Sender=null,DateTimeOffset? Until=null,bool Authenticated=true,
    ObexOffer? Offer=null,long Received=0,long? Total=null,int Completed=0,string? Issue=null);
public sealed record ObexApproval(string Id,string Offer,string Revision,bool Accept,bool Confirm=false);
public sealed record ObexStop(string Id,bool Confirm=false);
public sealed record ObexReceipt(string Id,string Direction,string Peer,DateTimeOffset Started,DateTimeOffset Finished,string State,
    LocalSendFileResult[] Files,bool Authenticated,string? Issue=null);

internal sealed class ObexReceiver:IAsyncDisposable
{
    private sealed class Incoming
    {
        internal readonly string Id=Guid.NewGuid().ToString("N");
        internal string? Name,Mime,Path;
        internal long? Length;
        internal long Received;
        internal bool Accepted,Started;
        internal FileStream? Output;
        internal IncrementalHash? Digest;
        internal LocalSendFileResult? Result;
        internal readonly DateTimeOffset Since=DateTimeOffset.UtcNow;
    }
    private sealed class Pending(ObexOffer view)
    {
        internal readonly ObexOffer View=view;
        internal readonly TaskCompletionSource<bool> Decision=new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private readonly object gate=new();
    private readonly ObexReceiveReview review;
    private readonly IPrivatePeerListener listener;
    private readonly Func<bool> allowed;
    private readonly string directory;
    private readonly Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish;
    private readonly Action<ObexReceipt> history;
    private readonly CancellationTokenSource stop;
    private readonly Task work,guard;
    private Pending? pending;
    private ObexReceiveStatus status;
    private bool disposed;
    internal string Id{get;}=Guid.NewGuid().ToString("N");
    internal bool Active=>!disposed && !stop.IsCancellationRequested && !work.IsCompleted;
    internal ObexReceiver(ObexReceiveReview review,IPrivatePeerListener listener,string directory,Func<bool> allowed,
        Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish,Action<ObexReceipt> history,CancellationToken owner)
    {
        OfflineTestGuard.RequireLive("Bluetooth OBEX reception");
        this.review=review;this.listener=listener;this.directory=directory;this.allowed=allowed;this.publish=publish;this.history=history;
        stop=CancellationTokenSource.CreateLinkedTokenSource(owner);stop.CancelAfter(TimeSpan.FromMinutes(review.Minutes));
        status=new(Id,"listening",review.Sender,DateTimeOffset.UtcNow.AddMinutes(review.Minutes),review.Authenticated);
        work=Serve();guard=Guard();
    }
    private bool Allowed()=>!stop.IsCancellationRequested && allowed();
    private void Update(Func<ObexReceiveStatus,ObexReceiveStatus> update){lock(gate)status=update(status);}
    internal ObexReceiveStatus View(){lock(gate)return status with{Offer=pending?.View};}
    internal bool Approve(ObexApproval request)
    {
        if(!request.Confirm || request.Id!=Id || !Allowed())throw new FormatException(I18n.Diagnostic("Confirm the exact Bluetooth file offer.", "ef471b317b4f"));
        lock(gate)
        {
            if(pending is not {} offer || request.Offer!=offer.View.Id || request.Revision!=offer.View.Revision ||
                offer.View.Deadline<DateTimeOffset.UtcNow)return false;
            return offer.Decision.TrySetResult(request.Accept);
        }
    }
    private async Task Guard()
    {
        try
        {
            while(Allowed() && listener.Available)await Task.Delay(900,stop.Token).ConfigureAwait(false);
            if(!stop.IsCancellationRequested)await stop.CancelAsync().ConfigureAwait(false);
        }
        catch(OperationCanceledException){}
    }
    private async Task Serve()
    {
        try
        {
            while(Allowed())
            {
                using var stream=await listener.Accept(stop.Token).ConfigureAwait(false);
                await Receive(stream,stop.Token).ConfigureAwait(false);
            }
        }
        catch(Exception error)when(error is IOException or OperationCanceledException or ObjectDisposedException)
        {if(Allowed())Update(old=>old with{Issue="Bluetooth OBEX reception was interrupted."});}
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);await listener.DisposeAsync().ConfigureAwait(false);
            Update(old=>old with{State="closed"});
        }
    }
    private async Task<bool> Consent(Incoming file,CancellationToken token)
    {
        if(file.Name==null)throw ObexProtocol.Invalid();
        if(file.Length>review.MaximumBytes)return false;
        var view=new ObexOffer(file.Id,Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)),review.Sender,file.Name,file.Length,
            file.Mime??LocalSendProtocol.FileType(file.Name),DateTimeOffset.UtcNow.AddSeconds(90));
        var offer=new Pending(view);
        lock(gate){pending=offer;status=status with{State="approval",Received=0,Total=file.Length,Issue=null};}
        bool accepted=false;
        try{accepted=await offer.Decision.Task.WaitAsync(TimeSpan.FromSeconds(90),token).ConfigureAwait(false);}
        catch(TimeoutException){}
        finally{lock(gate)pending=null;}
        if(!accepted || !Allowed())return false;
        if(LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory || !Directory.Exists(directory) ||
            new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<(file.Length??review.MaximumBytes))return false;
        file.Path=Path.Combine(directory,".mtdl-obex-"+Guid.NewGuid().ToString("N")+".part");
        file.Output=new FileStream(file.Path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous);
        file.Started=true;file.Digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);file.Accepted=true;
        Update(old=>old with{State="receiving"});return true;
    }
    private void Metadata(Incoming file,ObexProtocol.Header header)
    {
        if(header.Id==ObexProtocol.Name)
        {
            string name=LocalSendProtocol.FileName(header.Text);
            if(file.Name!=null && file.Name!=name || file.Accepted && file.Name==null)throw ObexProtocol.Invalid();
            file.Name=name;
        }
        else if(header.Id==ObexProtocol.Length)
        {
            long size=header.Number;
            if(size>review.MaximumBytes || size<file.Received || file.Length.HasValue && file.Length!=size || file.Accepted && !file.Length.HasValue)
                throw ObexProtocol.Invalid();
            file.Length=size;
        }
        else if(header.Id==ObexProtocol.Type)
        {
            string mime=header.Mime;
            if(file.Mime!=null && file.Mime!=mime || file.Accepted && file.Mime==null)throw ObexProtocol.Invalid();
            file.Mime=mime;
        }
        else if(header.Id is 0x46 or 0x4d or 0x4e or ObexProtocol.Connection)throw ObexProtocol.Invalid();
    }
    private async Task Save(Incoming file,CancellationToken token)
    {
        if(file.Output==null || file.Digest==null || file.Name==null || file.Length.HasValue && file.Length!=file.Received)
            throw ObexProtocol.Invalid();
        await file.Output.FlushAsync(token).ConfigureAwait(false);file.Output.Flush(true);
        await file.Output.DisposeAsync().ConfigureAwait(false);file.Output=null;
        string hash=Convert.ToHexStringLower(file.Digest.GetHashAndReset());file.Digest.Dispose();file.Digest=null;
        if(!Allowed())throw new OperationCanceledException(token);
        var item=new LocalSendIncomingFile(file.Id,file.Name,file.Received,file.Mime??LocalSendProtocol.FileType(file.Name),null);
        file.Result=publish(file.Path!,item,hash,token);file.Path=null;
    }
    private void Finish(Incoming file,string outcome,string? failure)
    {
        file.Output?.Dispose();file.Digest?.Dispose();
        if(file.Started && file.Path!=null && File.Exists(file.Path))
            try{File.Delete(file.Path);}catch(IOException){}catch(UnauthorizedAccessException){}
        var results=file.Name==null?Array.Empty<LocalSendFileResult>():
            new[]{file.Result??new LocalSendFileResult(file.Id,file.Name,file.Length??file.Received,file.Received,
                file.Received==0?"not-received":"incomplete")};
        history(new(file.Id,"receive",review.Sender,file.Since,DateTimeOffset.UtcNow,outcome,results,review.Authenticated,failure));
        Update(old=>old with{State="listening",Issue=failure});
    }
    private async Task Receive(Stream stream,CancellationToken token)
    {
        Incoming? file=null;int sent=0;string issue="Bluetooth OBEX connection has been terminated.";bool connected=false;
        Update(old=>old with{State="connecting",Issue=null,Received=0,Total=null,Completed=0});
        try
        {
            using var setup=CancellationTokenSource.CreateLinkedTokenSource(token);setup.CancelAfter(TimeSpan.FromSeconds(25));
            var first=await ObexProtocol.Read(stream,ObexProtocol.MaximumPacket,setup.Token).ConfigureAwait(false);
            if(first.Code!=ObexProtocol.Connect)throw ObexProtocol.Invalid();
            int maximum=Math.Min(ObexProtocol.MaximumPacket,ObexProtocol.ConnectMaximum(first));
            if(ObexProtocol.Parse(first.Data,4).Any(header=>header.Id is 0x46 or 0x4d or 0x4e))
            {await ObexProtocol.Write(stream,ObexProtocol.Forbidden,maximum,setup.Token).ConfigureAwait(false);return;}
            await ObexProtocol.Write(stream,ObexProtocol.Success,maximum,setup.Token,ObexProtocol.ConnectFields(ObexProtocol.MaximumPacket)).ConfigureAwait(false);
            connected=true;Update(old=>old with{State="listening"});
            while(Allowed() && sent<32)
            {
                using var idle=CancellationTokenSource.CreateLinkedTokenSource(token);idle.CancelAfter(TimeSpan.FromSeconds(60));
                var packet=await ObexProtocol.Read(stream,ObexProtocol.MaximumPacket,idle.Token).ConfigureAwait(false);
                if(packet.Code==ObexProtocol.Disconnect)
                {
                    await ObexProtocol.Write(stream,ObexProtocol.Success,maximum,idle.Token).ConfigureAwait(false);return;
                }
                if(packet.Code==ObexProtocol.Abort)
                {
                    if(file!=null){Finish(file,"cancelled","The Bluetooth transmitter has cancelled the offer.");file=null;}
                    await ObexProtocol.Write(stream,ObexProtocol.Success,maximum,idle.Token).ConfigureAwait(false);continue;
                }
                if(packet.Code is not (ObexProtocol.Put or ObexProtocol.PutFinal))
                {await ObexProtocol.Write(stream,ObexProtocol.MethodNotAllowed,maximum,idle.Token).ConfigureAwait(false);continue;}
                file??=new Incoming();bool final=packet.Code==ObexProtocol.PutFinal;
                var headers=ObexProtocol.Parse(packet.Data);
                foreach(var header in headers.Where(header=>header.Id is not (ObexProtocol.Body or ObexProtocol.EndBody)))Metadata(file,header);
                var bodies=headers.Where(header=>header.Id is ObexProtocol.Body or ObexProtocol.EndBody).ToArray();
                bool last=bodies.Any(header=>header.Id==ObexProtocol.EndBody);
                if(last && !final || final && !last && file.Length!=0)throw ObexProtocol.Invalid();
                if(!file.Accepted && (file.Name!=null && file.Length.HasValue || bodies.Length>0 || final))
                {
                    // Offer metadata and at most one bounded packet are held
                    // while the user decides; nothing is written beforehand.
                    if(!await Consent(file,token).ConfigureAwait(false))
                    {
                        await ObexProtocol.Write(stream,ObexProtocol.Forbidden,maximum,token).ConfigureAwait(false);
                        Finish(file,"rejected",null);file=null;continue;
                    }
                }
                using var payload=CancellationTokenSource.CreateLinkedTokenSource(token);payload.CancelAfter(TimeSpan.FromSeconds(45));
                if(bodies.Length>0 && !file.Accepted)throw ObexProtocol.Invalid();
                foreach(var body in bodies)
                {
                    if(body.Value.LongLength>review.MaximumBytes-file.Received ||
                        file.Length is long expected && body.Value.LongLength>expected-file.Received)
                        throw ObexProtocol.Invalid();
                    await file.Output!.WriteAsync(body.Value,payload.Token).ConfigureAwait(false);
                    file.Digest!.AppendData(body.Value);file.Received+=body.Value.Length;
                    Update(old=>old with{Received=file.Received,Total=file.Length});
                }
                if(final)
                {
                    if(!file.Accepted)throw ObexProtocol.Invalid();
                    await Save(file,payload.Token).ConfigureAwait(false);sent++;
                    await ObexProtocol.Write(stream,ObexProtocol.Success,maximum,payload.Token).ConfigureAwait(false);
                    Finish(file,file.Result?.State=="received"?"received":"saved-unindexed",null);file=null;
                    Update(old=>old with{Completed=sent});continue;
                }
                await ObexProtocol.Write(stream,ObexProtocol.Continue,maximum,payload.Token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException){issue="Bluetooth OBEX reception has been terminated.";}
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            issue=error is IOException or FormatException?TvLibrary.Title(error.Message,180):"Bluetooth OBEX file reception failed.";
            if(connected && Allowed())
            {
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try{await ObexProtocol.Write(stream,ObexProtocol.BadRequest,ObexProtocol.MaximumPacket,deadline.Token).ConfigureAwait(false);}
                catch(Exception e)when(e is IOException or OperationCanceledException or ObjectDisposedException){}
            }
        }
        finally
        {
            if(file!=null)Finish(file,file.Result!=null?"received-unconfirmed":"failed",issue);
            lock(gate){pending=null;status=status with{State="listening"};}
        }
    }
    public async ValueTask DisposeAsync()
    {
        if(disposed)return;disposed=true;await stop.CancelAsync().ConfigureAwait(false);await listener.DisposeAsync().ConfigureAwait(false);
        await Task.WhenAll(work,guard).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);stop.Dispose();
    }
}
