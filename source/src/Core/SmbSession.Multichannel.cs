using System.Net.Sockets;

namespace MultiTunnelDL.Core;

internal sealed partial class SmbSession
{
    private readonly List<SmbSession> additionalChannels=[];
    private readonly List<SmbChannelView> failedChannels=[];
    private long confirmedBytes;
    private int channelSequence,disconnectRecorded;
    private SmbSession RootSession=>parent??this;
    private bool Usable=>authenticated&&!broken&&!disposed&&allowed()&&LinkAvailable();
    private SmbSession[] LiveChannels()=>new[]{RootSession}.Concat(RootSession.additionalChannels).Where(channel=>channel.Usable).ToArray();
    internal bool AnyChannelAvailable=>LiveChannels().Length>0;

    internal SmbSession TransferChannel()=>LiveChannels().FirstOrDefault()??
        throw new IOException(I18n.Diagnostic("No confirmed SMB channel is reachable.", "eb5d86f5ad39"));

    internal SmbChannelView[] ChannelViews()=>new[]{RootSession}.Concat(RootSession.additionalChannels).Select(channel=>
        new SmbChannelView(channel.channelRoute,channel.broken?"disconnected":channel.disposed?"closed":
            channel.Usable?"connected":"unavailable",Interlocked.Read(ref channel.confirmedBytes)))
        .Concat(RootSession.failedChannels).ToArray();

    internal async Task AttachChannels(SmbProfile profile,CancellationToken token)
    {
        if(parent!=null)throw new InvalidOperationException(I18n.Diagnostic("SMB channels are part of the main session.", "5d736680cdd4"));
        foreach(var route in (profile.ChannelRoutes??[]).Take(3))
        {
            token.ThrowIfCancellationRequested();
            if(!allowed())throw new OperationCanceledException(I18n.Diagnostic("The SMB profile has been changed.", "29b64801e73d"));
            if(!Negotiated.Multichannel)
            {
                failedChannels.Add(new(route,"unsupported",Issue:"The SMB server does not report multichannel support."));continue;
            }
            SmbSession? candidate=null;
            try
            {
                var path=LocalLink.Select(route.Adapter,route.AdapterId);var peer=path.Peer(route.Peer);
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(20));
                candidate=new(await path.Connect(peer,route.Port,deadline.Token).ConfigureAwait(false),allowed,path,peer,route.Port,this);
                if(candidate.channelRoute==channelRoute||additionalChannels.Any(value=>value.channelRoute==candidate.channelRoute))
                    throw new IOException(I18n.Diagnostic("The additional SMB channel has already been connected.", "6996a6508d28"));
                await candidate.Negotiate(false,Negotiated.Server,deadline.Token,multichannel:true,exactDialect:Negotiated.Dialect).ConfigureAwait(false);
                if(!candidate.Negotiated.Multichannel||candidate.Negotiated.Cipher!=Negotiated.Cipher)
                    throw new IOException(I18n.Diagnostic("The additional SMB channel has other negotiated capabilities.", "3b03c3610d62"));
                candidate.sessionId=sessionId;
                await candidate.Authenticate(profile.Server,profile.User,profile.Domain,profile.Secret,profile.RequireEncryption,
                    profile.Authentication,profile.AllowWindowsAuthentication,deadline.Token).ConfigureAwait(false);
                additionalChannels.Add(candidate);candidate=null;
            }
            catch(Exception error)when(error is not OutOfMemoryException&&!token.IsCancellationRequested&&allowed())
            {failedChannels.Add(new(route,"unavailable",Issue:TvLibrary.Title(error.Message,160)));}
            finally
            {
                if(candidate!=null)
                    try{await candidate.DisposeAsync().ConfigureAwait(false);}catch(Exception error)when(error is IOException or ObjectDisposedException){}
            }
        }
    }

    private sealed record ReadRange(SmbSession Channel,long Offset,int Count,byte[]? Data=null,Exception? Error=null);
    private sealed class FileEndedException:IOException
    {internal FileEndedException():base(I18n.Diagnostic("The SMB file is incomplete.", "e5d12b764bd8")){}}

    private void MarkDisconnected()
    {
        broken=true;
        if(Interlocked.Exchange(ref disconnectRecorded,1)==0)Interlocked.Increment(ref RootSession.channelSequence);
    }

    private async Task<ReadRange> ReadRangeAsync(byte[] file,long offset,int count,CancellationToken token)
    {
        try
        {
            byte[] result=new byte[count];int received=0;
            while(received<count)
            {
                byte[] part=await Read(file,(int)Math.Min(Negotiated.ReadSize,(uint)(count-received)),offset+received,token).ConfigureAwait(false);
                if(part.Length==0)throw new FileEndedException();
                part.CopyTo(result,received);received+=part.Length;
            }
            Interlocked.Add(ref confirmedBytes,result.Length);
            return new(this,offset,count,result);
        }
        catch(Exception error)when(!token.IsCancellationRequested&&allowed()&&
            error is IOException or SocketException or OperationCanceledException or System.Security.Cryptography.CryptographicException)
        {
            if(error is not (FileEndedException or SmbStatusException))MarkDisconnected();
            return new(this,offset,count,Error:error);
        }
    }

    // Each batch has disjoint offsets of the same open FileId. Only verified
    // responses are returned, in file order. A lost channel can repeat a read
    // on another bound channel before any bytes of that range are published.
    internal async Task<byte[][]> ReadBatch(byte[] file,long offset,long remaining,CancellationToken token)
    {
        if(remaining<=0)return [];
        var channels=LiveChannels();
        if(channels.Length==0)throw new IOException(I18n.Diagnostic("All SMB channels were separated.", "aa1ea8dcad31"));
        var pending=new List<Task<ReadRange>>();
        foreach(var channel in channels)
        {
            int count=(int)Math.Min(channel.Negotiated.ReadSize,remaining);
            if(count<=0)break;
            pending.Add(channel.ReadRangeAsync(file,offset,count,token));offset+=count;remaining-=count;
        }
        var ranges=await Task.WhenAll(pending).ConfigureAwait(false);
        var ordered=new List<byte[]>(ranges.Length);
        foreach(var range in ranges)
        {
            var selected=range;
            for(int attempt=0;selected.Error!=null;attempt++)
            {
                token.ThrowIfCancellationRequested();
                if(selected.Error is FileEndedException or SmbStatusException||attempt>=3)throw selected.Error;
                var replacement=LiveChannels().FirstOrDefault(value=>value!=selected.Channel);
                if(replacement==null)throw selected.Error;
                selected=await replacement.ReadRangeAsync(file,range.Offset,range.Count,token).ConfigureAwait(false);
            }
            ordered.Add(selected.Data!);
        }
        return ordered.ToArray();
    }
    internal int WriteBatchCapacity=>LiveChannels().Sum(channel=>(int)channel.Negotiated.WriteSize);
    private sealed record WriteRange(SmbSession Channel,long Offset,ReadOnlyMemory<byte> Data,Exception? Error=null);
    private async Task<WriteRange> WriteRangeAsync(byte[] file,long offset,ReadOnlyMemory<byte> data,CancellationToken token)
    {
        try
        {
            int written=0;
            while(written<data.Length)
            {
                int count=(int)Math.Min(Negotiated.WriteSize,(uint)(data.Length-written));
                written+=await Write(file,data.Slice(written,count),offset+written,token).ConfigureAwait(false);
            }
            return new(this,offset,data);
        }
        catch(Exception error)when(!token.IsCancellationRequested&&allowed()&&
            error is IOException or SocketException or OperationCanceledException or System.Security.Cryptography.CryptographicException)
        {
            if(error is not SmbStatusException)MarkDisconnected();
            return new(this,offset,data,error);
        }
    }
    // Used exclusively for the newly created, exclusively opened temporary
    // upload. Writing the same bytes at the same offset on an already bound
    // channel is idempotent. Publication itself is never retried.
    internal async Task WriteBatch(byte[] file,long offset,ReadOnlyMemory<byte> data,CancellationToken token)
    {
        int position=0;
        while(position<data.Length)
        {
            var channels=LiveChannels();
            if(channels.Length==0)throw new IOException(I18n.Diagnostic("All SMB channels were separated.", "aa1ea8dcad31"));
            var pending=new List<Task<WriteRange>>();
            foreach(var channel in channels)
            {
                int count=(int)Math.Min(channel.Negotiated.WriteSize,(uint)(data.Length-position));
                if(count<=0)break;
                pending.Add(channel.WriteRangeAsync(file,offset+position,data.Slice(position,count),token));position+=count;
            }
            var ranges=await Task.WhenAll(pending).ConfigureAwait(false);
            foreach(var range in ranges)
            {
                var selected=range;
                for(int attempt=0;selected.Error!=null;attempt++)
                {
                    token.ThrowIfCancellationRequested();
                    if(selected.Error is SmbStatusException||attempt>=3)throw selected.Error;
                    var replacement=LiveChannels().FirstOrDefault(value=>value!=selected.Channel);
                    if(replacement==null)throw selected.Error;
                    selected=await replacement.WriteRangeAsync(file,range.Offset,range.Data,token).ConfigureAwait(false);
                }
            }
        }
    }
    internal async Task FlushShared(byte[] file,CancellationToken token)
    {
        for(int attempt=0;;attempt++)
        {
            var channel=TransferChannel();
            try{await channel.Flush(file,token).ConfigureAwait(false);return;}
            catch(Exception error)when(!token.IsCancellationRequested&&channel.allowed()&&
                error is IOException or SocketException or OperationCanceledException or System.Security.Cryptography.CryptographicException)
            {
                if(error is SmbStatusException||attempt>=3)throw;
                channel.MarkDisconnected();
                if(!AnyChannelAvailable)throw;
            }
        }
    }
}
