using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;

namespace MultiTunnelDL.Core;

public sealed record WebRtcRequest(string Adapter,string Peer,bool Offer=true,string? Directory=null,
    int Minutes=30,long MaximumBytes=1073741824,string? AdapterId=null,string? Revision=null,bool Confirm=false);
public sealed record WebRtcReview(string Revision,string Adapter,string AdapterId,string Peer,bool Offer,bool Receive,int Minutes,long MaximumBytes);
public sealed record WebRtcRemoteRequest(string Id,string Sdp,string Fingerprint,bool Confirm=false);
public sealed record WebRtcAccess(string Id,bool Confirm=false);
public sealed record WebRtcDescription(string Sdp,string Fingerprint);
public sealed record WebRtcFileOffer(string Id,string Revision,string Name,long Bytes,string Sha256,DateTimeOffset Deadline);
public sealed record WebRtcApproval(string Id,string Offer,string Revision,bool Accept,bool Confirm=false);
public sealed record WebRtcSendRequest(string Id,string[]? Items=null,string[]? Paths=null,string? Revision=null,bool Confirm=false);
public sealed record WebRtcSendReview(string Revision,string Id,LocalSendFile[] Files,long Bytes);
public sealed record WebRtcStop(string Id,bool Confirm=false);
public sealed record WebRtcStatus(string? Id=null,string State="idle",string? Peer=null,bool Offer=false,bool Receive=false,
    DateTimeOffset? Until=null,string? LocalFingerprint=null,string? RemoteFingerprint=null,WebRtcFileOffer? Pending=null,
    string? File=null,long Bytes=0,long Total=0,int Completed=0,string? Issue=null);
public sealed record WebRtcReceipt(string Id,string Direction,string Peer,DateTimeOffset Finished,string Name,long Bytes,
    string State,string? Sha256=null,string? Issue=null);

internal sealed class WebRtcSession:IAsyncDisposable
{
    private const byte Offer=1,Decision=2,Chunk=3,Finish=4,Receipt=5,Ack=6;
    private const int ChunkSize=32768;
    private sealed record FileMessage(Guid Id,string Name,long Bytes,string Sha256);
    private sealed record Reply(Guid Id,bool Accepted,long Bytes);
    private sealed class Consent(WebRtcFileOffer offer)
    {
        internal readonly WebRtcFileOffer Offer=offer;
        internal readonly TaskCompletionSource<bool> Decision=new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private readonly object gate=new();
    private readonly LocalLink link;
    private readonly IPAddress peer;
    private readonly string? directory;
    private readonly long maximumBytes;
    private readonly bool offerer;
    private readonly Func<bool> allowed;
    private readonly Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish;
    private readonly Action<WebRtcReceipt> history;
    private readonly CancellationTokenSource stop;
    private readonly WebRtcNative native;
    private readonly SemaphoreSlim signalling=new(1,1);
    private readonly Channel<byte[]> replies=Channel.CreateBounded<byte[]>(new BoundedChannelOptions(8){SingleReader=true,SingleWriter=true,FullMode=BoundedChannelFullMode.Wait});
    private readonly Task guard;
    private Task work=Task.CompletedTask,send=Task.CompletedTask;
    private Consent? pending;
    private WebRtcStatus status;
    private string? localSdp;
    private bool remoteApplied,transfer,connected,disposed;
    internal string Id{get;}=Guid.NewGuid().ToString("N");
    internal bool Active=>!stop.IsCancellationRequested&&!disposed;
    internal LocalLink SignalLink=>link;
    internal IPAddress SignalPeer=>peer;
    internal bool SignalOffer=>offerer;
    internal WebRtcSession(WebRtcReview review,LocalLink link,IPAddress peer,string? directory,Func<bool> allowed,
        Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish,Action<WebRtcReceipt> history,CancellationToken owner)
    {
        this.link=link;this.peer=peer;this.directory=directory;this.allowed=allowed;this.publish=publish;this.history=history;
        offerer=review.Offer;maximumBytes=review.MaximumBytes;
        stop=CancellationTokenSource.CreateLinkedTokenSource(owner);stop.CancelAfter(TimeSpan.FromMinutes(review.Minutes));
        status=new(Id,offerer?"preparing-offer":"awaiting-offer",review.Peer,offerer,review.Receive,DateTimeOffset.UtcNow.AddMinutes(review.Minutes));
        try{native=new WebRtcNative(link,peer,offerer,stop.Token);}catch{stop.Dispose();throw;}
        guard=Guard();
    }
    internal WebRtcStatus View(){lock(gate)return status with{Pending=pending?.Offer};}
    private bool Allowed()=>Active&&allowed()&&link.Available();
    private void Require(){if(!Allowed())throw new OperationCanceledException(I18n.Diagnostic("WebRTC device connection has been revoked.", "258f5fbd943c"),stop.Token);}
    private void Update(Func<WebRtcStatus,WebRtcStatus> update){lock(gate)status=update(status);}
    private async Task Guard()
    {
        try
        {
            while(Allowed())await Task.Delay(850,stop.Token).ConfigureAwait(false);
        }
        catch(OperationCanceledException){}
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            lock(gate){connected=false;status=status with{State="closed",Pending=null};}
            await signalling.WaitAsync().ConfigureAwait(false);
            try
            {
                await Task.WhenAll(work,send).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                await native.DisposeAsync().ConfigureAwait(false);
            }
            finally{signalling.Release();}
        }
    }
    private void SaveDescription(string sdp)
    {
        lock(gate){localSdp=sdp;status=status with{LocalFingerprint=WebRtcSdp.Fingerprint(sdp),State=offerer?"awaiting-answer":"connecting"};}
    }
    internal async Task Prepare(CancellationToken token)
    {
        if(!offerer)return;
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);
        await signalling.WaitAsync(linked.Token).ConfigureAwait(false);
        try{Require();SaveDescription(await native.Local(true,linked.Token).ConfigureAwait(false));}
        finally{signalling.Release();}
    }
    internal WebRtcDescription Description(WebRtcAccess request)
    {
        if(!request.Confirm||request.Id!=Id)throw new FormatException(I18n.Diagnostic("expressly release WebRTC connection data.", "45bf1c787ee3"));
        Require();
        lock(gate)return localSdp!=null?new(localSdp,status.LocalFingerprint!):throw new IOException(I18n.Diagnostic("Local WebRTC description is not yet available.", "9ee33c1a09f2"));
    }
    internal async Task<WebRtcStatus> Remote(WebRtcRemoteRequest request,CancellationToken token)
    {
        if(!request.Confirm||request.Id!=Id)throw new FormatException(I18n.Diagnostic("Confirm WebRTC counterpart and certificate fingerprint.", "9611e3fd5324"));
        string pin=WebRtcSdp.Validate(request.Sdp,link,peer,true);
        if(pin!=LocalSendProtocol.Pin(request.Fingerprint))throw new FormatException(I18n.Diagnostic("WebRTC fingerprint does not match the confirmed counterpart.", "d31a0770b687"));
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);
        await signalling.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            Require();if(remoteApplied)throw new IOException(I18n.Diagnostic("WebRTC counterpart has already been established.", "e4b8df3d2f1e"));
            try
            {
                native.Remote(request.Sdp,!offerer);remoteApplied=true;
                Update(old=>old with{RemoteFingerprint=pin,State="connecting"});
                if(!offerer)SaveDescription(await native.Local(false,linked.Token).ConfigureAwait(false));
                work=ConnectAndRead();return View();
            }
            catch{await stop.CancelAsync().ConfigureAwait(false);throw;}
        }
        finally{signalling.Release();}
    }
    private async Task ConnectAndRead()
    {
        try
        {
            await native.Ready(stop.Token).ConfigureAwait(false);Require();
            lock(gate){connected=true;status=status with{State="connected",Issue=null};}
            while(Allowed())
            {
                byte[] data=await native.Read(stop.Token).ConfigureAwait(false);
                if(data[0]==Offer)
                {
                    var value=Read<FileMessage>(data,Offer);bool busy;
                    lock(gate){busy=transfer;if(!busy)transfer=true;}
                    if(busy){await native.Send(Frame(Decision,new Reply(value.Id,false,0)),stop.Token).ConfigureAwait(false);continue;}
                    try{await Receive(value,stop.Token).ConfigureAwait(false);}
                    finally{lock(gate){transfer=false;pending=null;if(connected)status=status with{State="connected",Pending=null};}}
                }
                else if(data[0] is Decision or Receipt or Ack)
                {
                    lock(gate)if(!transfer)throw new IOException(I18n.Diagnostic("Unexpected WebRTC file confirmation.", "3b3e3b5b25bc"));
                    if(!replies.Writer.TryWrite(data))throw new IOException(I18n.Diagnostic("Too many WebRTC file confirmations.", "1fef218e087f"));
                }
                else throw new IOException(I18n.Diagnostic("Unexpected WebRTC file message.", "85bdc2bbf6ca"));
            }
        }
        catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException)
        {Update(old=>old with{Issue=TvLibrary.Title(error.Message,180)});}
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);replies.Writer.TryComplete();
            lock(gate){connected=false;status=status with{State="closed",Pending=null};}
        }
    }
    private static byte[] Frame<T>(byte kind,T value)
    {
        byte[] payload=JsonSerializer.SerializeToUtf8Bytes(value,Storage.Json);
        if(payload.Length>8192)throw new IOException(I18n.Diagnostic("WebRTC file metadata is too large.", "54d8c6d225d1"));
        var frame=new byte[payload.Length+1];frame[0]=kind;payload.CopyTo(frame,1);return frame;
    }
    private static T Read<T>(byte[] frame,byte kind) where T:class
    {
        if(frame.Length is <2 or >8193||frame[0]!=kind)throw new IOException(I18n.Diagnostic("Invalid WebRTC file metadata.", "09b3c5a8bcd8"));
        return JsonSerializer.Deserialize<T>(frame.AsSpan(1),Storage.Json)??throw new IOException(I18n.Diagnostic("Empty WebRTC file metadata.", "b93afa252272"));
    }
    internal bool Approve(WebRtcApproval request)
    {
        Require();if(!request.Confirm||request.Id!=Id)throw new FormatException(I18n.Diagnostic("Confirm the exact WebRTC file offer.", "68f4c4c39cd1"));
        lock(gate)return pending!=null&&pending.Offer.Id==request.Offer&&pending.Offer.Revision==request.Revision&&
            pending.Offer.Deadline>=DateTimeOffset.UtcNow&&pending.Decision.TrySetResult(request.Accept);
    }
    private async Task Receive(FileMessage value,CancellationToken token)
    {
        string name=LocalSendProtocol.FileName(value.Name),id=value.Id.ToString("N");
        string hash=LocalSendProtocol.Pin(value.Sha256);
        if(value.Id==Guid.Empty||value.Bytes<0)throw new IOException(I18n.Diagnostic("Invalid WebRTC file offer.", "05fc771eb2e3"));
        var offer=new Consent(new(id,Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)),name,value.Bytes,hash,DateTimeOffset.UtcNow.AddSeconds(90)));
        bool accepted=false;
        if(directory!=null&&value.Bytes<=maximumBytes)
        {
            lock(gate){pending=offer;status=status with{State="approval",File=name,Bytes=0,Total=value.Bytes,Issue=null};}
            try{accepted=await offer.Decision.Task.WaitAsync(TimeSpan.FromSeconds(90),token).ConfigureAwait(false);}
            catch(TimeoutException){}
            finally{lock(gate)pending=null;}
            if(accepted)accepted=LocalShareFiles.ValidateLocalOutputDirectory(directory)==directory&&Directory.Exists(directory)&&
                new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace>=value.Bytes;
        }
        Require();await native.Send(Frame(Decision,new Reply(value.Id,accepted,0)),token).ConfigureAwait(false);
        if(!accepted){history(new(id,"receive",peer.ToString(),DateTimeOffset.UtcNow,name,0,"rejected"));return;}
        string staging=Path.Combine(directory!,".mtdl-webrtc-"+Guid.NewGuid().ToString("N")+".part");
        long received=0;bool complete=false;
        try
        {
            using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Update(old=>old with{State="receiving"});
            await using(var output=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous))
            {
                while(received<value.Bytes)
                {
                    Require();
                    byte[] frame=await native.Read(token).WaitAsync(TimeSpan.FromSeconds(30),token).ConfigureAwait(false);
                    if(frame.Length is <26 or >ChunkSize+25||frame[0]!=Chunk||new Guid(frame.AsSpan(1,16))!=value.Id||
                        BinaryPrimitives.ReadInt64BigEndian(frame.AsSpan(17,8))!=received||frame.Length-25>value.Bytes-received)
                        throw new IOException(I18n.Diagnostic("Invalid or missing WebRTC file block.", "484b65e1cec7"));
                    await output.WriteAsync(frame.AsMemory(25),token).ConfigureAwait(false);digest.AppendData(frame.AsSpan(25));
                    received+=frame.Length-25;Update(old=>old with{Bytes=received});
                    await native.Send(Frame(Ack,new Reply(value.Id,true,received)),token).ConfigureAwait(false);
                }
                await output.FlushAsync(token).ConfigureAwait(false);
            }
            byte[] end=await native.Read(token).WaitAsync(TimeSpan.FromSeconds(30),token).ConfigureAwait(false);
            var finish=Read<Reply>(end,Finish);string actual=Convert.ToHexStringLower(digest.GetHashAndReset());
            if(finish.Id!=value.Id||finish.Bytes!=received||actual!=hash)throw new IOException(I18n.Diagnostic("WebRTC file has an invalid checksum.", "81902012892a"));
            Require();var result=publish(staging,new(id,name,value.Bytes,LocalSendProtocol.FileType(name),hash),hash,token);
            complete=true;history(new(id,"receive",peer.ToString(),DateTimeOffset.UtcNow,name,received,"received",hash));
            Update(old=>old with{Completed=old.Completed+1});
            await native.Send(Frame(Receipt,new Reply(value.Id,true,received)),token).ConfigureAwait(false);
        }
        finally
        {
            if(!complete)history(new(id,"receive",peer.ToString(),DateTimeOffset.UtcNow,name,received,"incomplete"));
            try{if(File.Exists(staging))File.Delete(staging);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
    internal void StartSend(Func<CancellationToken,Task> operation)
    {
        lock(gate)
        {
            if(!connected||transfer||!Active)throw new IOException(I18n.Diagnostic("WebRTC data channel is busy or not yet connected.", "842d1610a97f"));
            transfer=true;
            send=Task.Run(async()=>
            {
                try{await operation(stop.Token).ConfigureAwait(false);}
                catch(OperationCanceledException){}
                catch(Exception error)when(error is not OutOfMemoryException)
                {Update(old=>old with{Issue=TvLibrary.Title(error.Message,180)});await stop.CancelAsync().ConfigureAwait(false);}
                finally{lock(gate){transfer=false;if(connected)status=status with{State="connected"};}}
            });
        }
    }
    private async Task<Reply> WaitReply(Guid id,byte kind,long bytes,TimeSpan timeout,CancellationToken token)
    {
        byte[] data=await replies.Reader.ReadAsync(token).AsTask().WaitAsync(timeout,token).ConfigureAwait(false);
        var value=Read<Reply>(data,kind);
        if(value.Id!=id||value.Bytes!=bytes)throw new IOException(I18n.Diagnostic("WebRTC file confirmation does not match the job.", "6574717c8ed5"));
        return value;
    }
    internal async Task SendFile(string name,FileStream input,CancellationToken token)
    {
        Require();Guid id=Guid.NewGuid();long bytes=input.Length,sent=0;string? hash=null;string stage="incomplete";
        try
        {
            input.Position=0;hash=Convert.ToHexStringLower(await SHA256.HashDataAsync(input,token).ConfigureAwait(false));input.Position=0;
            Update(old=>old with{State="awaiting-approval",File=name,Bytes=0,Total=bytes,Issue=null});
            await native.Send(Frame(Offer,new FileMessage(id,name,bytes,hash)),token).ConfigureAwait(false);
            if(!(await WaitReply(id,Decision,0,TimeSpan.FromSeconds(100),token).ConfigureAwait(false)).Accepted){stage="rejected";return;}
            Update(old=>old with{State="sending"});byte[] buffer=new byte[ChunkSize+25];buffer[0]=Chunk;id.TryWriteBytes(buffer.AsSpan(1,16));
            while(sent<bytes)
            {
                Require();int count=(int)Math.Min(ChunkSize,bytes-sent);
                await input.ReadExactlyAsync(buffer.AsMemory(25,count),token).ConfigureAwait(false);
                BinaryPrimitives.WriteInt64BigEndian(buffer.AsSpan(17,8),sent);
                await native.Send(count==ChunkSize?buffer:buffer[..(25+count)],token).ConfigureAwait(false);
                sent+=count;if(!(await WaitReply(id,Ack,sent,TimeSpan.FromSeconds(30),token).ConfigureAwait(false)).Accepted)
                    throw new IOException(I18n.Diagnostic("WebRTC file block was rejected.", "c81c26f014ed"));
                Update(old=>old with{Bytes=sent});
            }
            await native.Send(Frame(Finish,new Reply(id,true,sent)),token).ConfigureAwait(false);
            if(!(await WaitReply(id,Receipt,sent,TimeSpan.FromSeconds(45),token).ConfigureAwait(false)).Accepted)throw new IOException(I18n.Diagnostic("WebRTC file was not confirmed.", "f05fe1e4f949"));
            stage="sent";Update(old=>old with{Completed=old.Completed+1});
        }
        finally{history(new(id.ToString("N"),"send",peer.ToString(),DateTimeOffset.UtcNow,name,sent,stage,hash));}
    }
    public async ValueTask DisposeAsync()
    {
        lock(gate){if(disposed)return;disposed=true;}
        await stop.CancelAsync().ConfigureAwait(false);
        await guard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        stop.Dispose();
    }
}
