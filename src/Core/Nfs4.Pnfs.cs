using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;

namespace MultiTunnelDL.Core;

internal sealed partial class Nfs4
{
    private const uint FileLayout=1,FlexLayout=4,LayoutRead=1,LayoutWrite=2,GetDeviceInfo=47,LayoutCommit=49,LayoutGet=50,LayoutReturn=51;
    private readonly object layoutGate=new();
    private bool layoutPending,pendingLayoutInvalidation,pendingLayoutWrite;
    private uint pendingLayoutType;
    private LayoutGrant? activeLayout;
    private sealed record LayoutSegment(ulong Offset,ulong Length,byte[] Device,uint Unit,bool Dense,bool CommitThroughMds,uint First,ulong Pattern,byte[][] Handles)
    {
        internal bool Covers(ulong offset)=>offset>=Offset&&(Length==ulong.MaxValue||offset-Offset<Length);
    }
    private sealed record LayoutDevice(uint[] Stripes,NfsLayoutRoute[][] Routes);
    private sealed record LayoutRange(long Offset,int Count,ulong DataOffset,byte[] Handle,NfsLayoutRoute[] Routes,bool CommitThroughMds,
        byte[]? State=null,uint Minor=0,int TransferLimit=MaximumBlock,byte[]? Device=null,bool NoLayoutCommit=false,
        LayoutRange[]? Mirrors=null,bool WriteOne=false,uint Major=4,bool Loose=false,uint Uid=0,uint Gid=0)
    {
        internal DataKey Key(NfsLayoutRoute route)=>new(route,Major,Minor,Loose,Uid,Gid);
    }
    private sealed record LayoutBlock(byte[] Data,NfsLayoutRoute Route);
    private sealed record LayoutWriteBlock(LayoutRange Range,byte[] Data);
    private sealed record LayoutWriteReceipt(LayoutWriteBlock Block,NfsLayoutRoute Route,byte[] Verifier,LayoutWriteReceipt[]? Replicas=null)
    {
        internal IEnumerable<LayoutWriteReceipt> All()=>Replicas==null?[this]:Replicas;
    }
    private sealed class NoLayoutWriteIssuedException(string message,Exception? reason):IOException(message,reason){}
    private sealed record DataKey(NfsLayoutRoute Route,uint Major,uint Minor,bool Loose,uint Uid,uint Gid);
    private sealed class DataSession(Nfs4? session,OncRpc? versionThree):IAsyncDisposable
    {
        internal readonly SemaphoreSlim Calls=new(1,1);
        internal int TransferBlock=>session?.transferBlock??MaximumBlock;
        internal async Task<(byte[] Data,bool Eof)> Read(LayoutRange range,byte[] state,ulong offset,int count,CancellationToken token)
        {
            if(versionThree!=null)return await Nfs3.ReadLayout(versionThree,range.Handle,offset,count,token).ConfigureAwait(false);
            var reply=await session!.Compound(token,Nfs4.File(range.Handle),new(ReadOp,new XdrWriter().Fixed(state).ULong(offset).UInt((uint)count))).ConfigureAwait(false);
            Expect(reply,PutFile);Expect(reply,ReadOp);bool eof=reply.Bool();byte[] bytes=reply.Opaque(count);
            if(reply.Remaining!=0)throw new IOException(I18n.Diagnostic("Invalid NFS reading response.", "298e91059c74"));
            return (bytes,eof);
        }
        internal async Task<(uint Accepted,uint Stable,byte[] Verifier)> Write(LayoutRange range,byte[] state,ulong offset,
            byte[] data,int position,int count,CancellationToken token)
        {
            if(versionThree!=null)return await Nfs3.WriteLayout(versionThree,range.Handle,offset,data,position,count,token).ConfigureAwait(false);
            var reply=await session!.Compound(token,Nfs4.File(range.Handle),new(WriteOp,new XdrWriter().Fixed(state).ULong(offset).UInt(2)
                .Opaque(data.AsSpan(position,count)))).ConfigureAwait(false);
            Expect(reply,PutFile);Expect(reply,WriteOp);uint accepted=reply.UInt(),stable=reply.UInt();byte[] verifier=reply.Fixed(8);
            if(reply.Remaining!=0)throw new IOException(I18n.Diagnostic("Invalid NFS letter response.", "923735494186"));
            return (accepted,stable,verifier);
        }
        internal async Task<byte[]> Commit(LayoutRange range,CancellationToken token)
        {
            if(versionThree!=null)return await Nfs3.CommitLayout(versionThree,range.Handle,range.DataOffset,range.Count,token).ConfigureAwait(false);
            var reply=await session!.Compound(token,Nfs4.File(range.Handle),new(CommitOp,new XdrWriter()
                .ULong(range.DataOffset).UInt((uint)range.Count))).ConfigureAwait(false);
            Expect(reply,PutFile);Expect(reply,CommitOp);byte[] verifier=reply.Fixed(8);
            if(reply.Remaining!=0)throw new IOException(I18n.Diagnostic("Invalid NFS Commit Response.", "3d64446fd2f4"));
            return verifier;
        }
        public async ValueTask DisposeAsync()
        {
            try
            {
                if(session!=null)await session.DisposeAsync().ConfigureAwait(false);
                if(versionThree!=null)await versionThree.DisposeAsync().ConfigureAwait(false);
            }
            finally{Calls.Dispose();}
        }
    }

    private uint RecallLayout(NfsLayoutRecall recall)
    {
        lock(layoutGate)
        {
            if(activeLayout is not {} grant)return layoutPending?10008U:10060U;
            if(grant.Type!=recall.Type||recall.Mode!=3&&(recall.Mode==LayoutWrite)!=grant.Writing)return 10060;
            if(grant.Returning)return 10008;
            if(recall.Kind==1)
            {
                if(recall.Handle==null||!recall.Handle.AsSpan().SequenceEqual(grant.File.Handle))return 10060;
                if(grant.Type==FileLayout&&grant.Segments.Length>0&&!grant.Segments.Any(segment=>Overlaps(segment.Offset,segment.Length,recall))||
                    grant.Type==FlexLayout&&grant.FlexibleSegments.Length>0&&!grant.FlexibleSegments.Any(segment=>Overlaps(segment.Offset,segment.Length,recall)))return 10060;
                if(recall.State is not {Length:16} state||!state.AsSpan(4).SequenceEqual(grant.State.AsSpan(4)))return 10025;
                grant.RecallState=state;
            }
            grant.RecallKind=Math.Max(grant.RecallKind,recall.Kind);
            grant.Revoke();
            return 0;
        }
    }
    private static bool Overlaps(ulong offset,ulong length,NfsLayoutRecall recall)
    {
        ulong firstEnd=length>ulong.MaxValue-offset?ulong.MaxValue:offset+length;
        ulong secondEnd=recall.Length>ulong.MaxValue-recall.Offset?ulong.MaxValue:recall.Offset+recall.Length;
        return offset<secondEnd&&recall.Offset<firstEnd;
    }
    private uint RecallAnyLayout(uint keep,uint[] words)
    {
        uint mask=words.Length==0?0:words[0];
        const uint known=0x0003f31f;
        if((mask&~known)!=0||words.Skip(1).Any(value=>value!=0))return 22;
        if(keep>0)return 0; // At most one layout can be held by this client session.
        bool Matches(uint type,bool write)=>type==FileLayout?(mask&(1U<<3))!=0:
            type==FlexLayout&&(mask&(1U<<(write?17:16)))!=0;
        lock(layoutGate)
        {
            if(layoutPending&&Matches(pendingLayoutType,pendingLayoutWrite))pendingLayoutInvalidation=true;
            if(activeLayout is {} grant&&Matches(grant.Type,grant.Writing))grant.Revoke();
        }
        return 0;
    }

    private void NotifyLayoutDevice(NfsDeviceNotice notice)
    {
        lock(layoutGate)
        {
            if(layoutPending&&pendingLayoutType==notice.Type)pendingLayoutInvalidation=true;
            if(activeLayout is not {} grant||grant.Type!=notice.Type)return;
            bool affected=grant.Type==FileLayout?
                grant.Segments.Length==0||grant.Segments.Any(segment=>segment.Device.AsSpan().SequenceEqual(notice.Device)):
                grant.FlexibleSegments.Length==0||grant.FlexibleSegments.SelectMany(segment=>segment.Mirrors)
                    .SelectMany(mirror=>mirror).Any(server=>server.Device.AsSpan().SequenceEqual(notice.Device));
            // A changed mapping is fetched afresh from the metadata server
            // and reviewed against the approved storage routes on the next layout.
            if(affected)grant.Revoke();
        }
    }

    private void InvalidateLayout()
    {
        lock(layoutGate)
        {
            if(layoutPending)pendingLayoutInvalidation=true;
            activeLayout?.Revoke();
        }
    }
    private async Task<LayoutGrant?> TryLayout(OpenFile file,long size,CancellationToken token,bool write=false)
    {
        if(!layoutEnabled||layoutOptions==null||size==0||!rpc.BackchannelAvailable||write&&!layoutOptions.Write)return null;
        if(layoutOptions.Mode=="flex")return await TryLayoutType(file,size,token,write,FlexLayout).ConfigureAwait(false);
        var layout=await TryLayoutType(file,size,token,write,FileLayout).ConfigureAwait(false);
        if(layout==null&&layoutEnabled&&layoutOptions.Mode!="file")
            layout=await TryLayoutType(file,size,token,write,FlexLayout).ConfigureAwait(false);
        return layout;
    }
    private async Task<LayoutGrant?> TryLayoutType(OpenFile file,long size,CancellationToken token,bool write,uint layoutType)
    {
        if(layoutOptions==null)return null;
        lock(layoutGate){layoutPending=true;pendingLayoutInvalidation=false;pendingLayoutType=layoutType;pendingLayoutWrite=write;}
        LayoutGrant? grant=null;
        try
        {
            var reply=await Compound(token,File(file.Handle),new(LayoutGet,new XdrWriter().Bool(false).UInt(layoutType).UInt(write?LayoutWrite:LayoutRead)
                .ULong(0).ULong(ulong.MaxValue).ULong((ulong)Math.Min(size,MaximumBlock)).Fixed(file.State).UInt(65536))).ConfigureAwait(false);
            Expect(reply,PutFile);Expect(reply,LayoutGet);
            _=reply.Bool();byte[] state=reply.Fixed(16);
            if(state.AsSpan(4).ToArray().All(value=>value==0))throw new IOException(I18n.Diagnostic("NFS layout does not contain a valid state.", "b106b91a50ea"));
            grant=new(this,file,state,layoutOptions,layoutType,write);
            lock(layoutGate){activeLayout=grant;layoutPending=false;if(pendingLayoutInvalidation||!layoutEnabled)grant.Revoke();}
            uint count=reply.UInt();if(count is <1 or >64)throw new IOException(I18n.Diagnostic("NFS layout contains too many or no areas.", "a7b96a1113ac"));
            if(layoutType==FlexLayout)
            {
                await ReadFlexibleLayout(grant,reply,count,write,token).ConfigureAwait(false);
                if(grant.Revoked){await grant.DisposeAsync().ConfigureAwait(false);return null;}
                return grant;
            }
            var segments=new List<LayoutSegment>();
            for(int i=0;i<count;i++)
            {
                ulong offset=reply.ULong(),length=reply.ULong();
                uint mode=reply.UInt(),type=reply.UInt();
                var body=new XdrReader(reply.Opaque(65536));
                if(length==0||mode is not (1U or 2U)||write&&mode!=LayoutWrite||type!=FileLayout)throw new IOException(I18n.Diagnostic("Unsupported NFS file layout.", "d542d166cc90"));
                byte[] device=body.Fixed(16);uint util=body.UInt(),first=body.UInt();ulong pattern=body.ULong();uint handles=body.UInt();
                uint unit=util&0xffffffc0;
                if((util&0x3c)!=0||unit==0||pattern>offset||handles>64)throw new IOException(I18n.Diagnostic("Invalid NFS strip arrangement.", "1647822101a1"));
                byte[][] fileHandles=new byte[handles][];
                for(int j=0;j<handles;j++)fileHandles[j]=Handle(body);
                if(body.Remaining!=0)throw new IOException(I18n.Diagnostic("Invalid NFS layout description.", "f91df8fb20bf"));
                segments.Add(new(offset,length,device,unit,(util&1)!=0,(util&2)!=0,first,pattern,fileHandles));
            }
            if(reply.Remaining!=0)throw new IOException(I18n.Diagnostic("The NFS layout contains additional data.", "86c1d5b7ca51"));
            grant.Segments=segments.OrderBy(item=>item.Offset).ToArray();
            // No overlapping descriptions are selected automatically.
            for(int i=1;i<grant.Segments.Length;i++)if(grant.Segments[i-1].Covers(grant.Segments[i].Offset))
                throw new IOException(I18n.Diagnostic("Overlapping NFS layout areas.", "93b7ba1f19b4"));
            if(grant.Revoked){await grant.DisposeAsync().ConfigureAwait(false);return null;}
            foreach(var device in grant.Segments.Select(item=>item.Device).DistinctBy(value=>Convert.ToHexString(value)).Take(17))
            {
                if(grant.Devices.Count>=16)throw new IOException(I18n.Diagnostic("Too many NFS data server groups.", "756caed8971b"));
                if(grant.Revoked)break;
                grant.Devices.Add(Convert.ToHexString(device),await DeviceInfo(device,layoutOptions.Routes,token).ConfigureAwait(false));
            }
            if(grant.Revoked){await grant.DisposeAsync().ConfigureAwait(false);return null;}
            return grant;
        }
        catch(NfsStatusException error)when(grant==null&&error.Status is 10004 or 10044 or 10048 or 10058 or 10059 or 10061 or 10062)
        {layoutOptions.Report?.Invoke(new("metadata-server",Issue:"The counterpart does not currently provide a usable file layout."));return null;}
        catch(Exception error)when(grant!=null&&error is IOException or FormatException or SocketException or AuthenticationException)
        {
            await grant.DisposeAsync().ConfigureAwait(false);
            layoutOptions.Report?.Invoke(new("metadata-server",Issue:TvLibrary.Title(error.Message,180)));
            return null;
        }
        catch
        {
            if(grant!=null)await grant.DisposeAsync().ConfigureAwait(false);throw;
        }
        finally{lock(layoutGate)layoutPending=false;}
    }
    private async Task<LayoutDevice> DeviceInfo(byte[] device,NfsLayoutRoute[] approved,CancellationToken token)
    {
        var reply=await Compound(token,new Operation(GetDeviceInfo,new XdrWriter().Fixed(device).UInt(FileLayout).UInt(65536).UInt(1).UInt(6))).ConfigureAwait(false);
        Expect(reply,GetDeviceInfo);if(reply.UInt()!=FileLayout)throw new IOException(I18n.Diagnostic("NFS device uses a different type of layout.", "698e8bbaaf2d"));
        var body=new XdrReader(reply.Opaque(65536));_=ReadBitmap(reply);
        if(reply.Remaining!=0)throw new IOException(I18n.Diagnostic("Invalid NFS device response.", "c7798a683b6f"));
        uint count=body.UInt();if(count is <1 or >64)throw new IOException(I18n.Diagnostic("Invalid NFS strip list.", "e5dc2d2c6c87"));
        var stripes=new uint[count];for(int i=0;i<stripes.Length;i++)stripes[i]=body.UInt();
        uint groups=body.UInt();if(groups is <1 or >64||stripes.Any(index=>index>=groups))throw new IOException(I18n.Diagnostic("Invalid NFS data server groups.", "408f53da8a19"));
        var routes=new NfsLayoutRoute[groups][];
        for(int i=0;i<routes.Length;i++)
        {
            uint paths=body.UInt();if(paths is <1 or >16)throw new IOException(I18n.Diagnostic("Invalid NFS data server paths.", "201d3e75160c"));
            var choices=new List<NfsLayoutRoute>();
            for(int j=0;j<paths;j++)
            {
                string protocol=body.String(32),address=body.String(256);
                if(ParseDataAddress(protocol,address) is not {} peer)continue;
                foreach(var route in approved)
                {
                    if(!IPAddress.TryParse(route.Peer,out var configured)||configured.AddressFamily!=peer.Address.AddressFamily||
                        !configured.GetAddressBytes().AsSpan().SequenceEqual(peer.Address.GetAddressBytes())||route.Port!=peer.Port)continue;
                    if(!choices.Contains(route))choices.Add(route);
                }
            }
            routes[i]=choices.ToArray();
        }
        if(body.Remaining!=0)throw new IOException(I18n.Diagnostic("Invalid NFS data server address list.", "80eb51429190"));
        return new(stripes,routes);
    }
    private static IPEndPoint? ParseDataAddress(string protocol,string value)
    {
        if(protocol is not ("tcp" or "tcp6"))return null;
        int last=value.LastIndexOf('.');if(last<1)return null;int before=value.LastIndexOf('.',last-1);if(before<1)return null;
        if(!byte.TryParse(value.AsSpan(before+1,last-before-1),NumberStyles.None,CultureInfo.InvariantCulture,out byte high)||
            !byte.TryParse(value.AsSpan(last+1),NumberStyles.None,CultureInfo.InvariantCulture,out byte low)||high==0&&low==0||
            !IPAddress.TryParse(value[..before],out var address)||!LocalLink.Private(address)||
            (protocol=="tcp6")!=(address.AddressFamily==AddressFamily.InterNetworkV6))return null;
        return new(address,high*256+low);
    }
    private async Task ReturnLayout(LayoutGrant grant)
    {
        byte[] state;uint kind;
        lock(layoutGate)
        {
            if(activeLayout!=grant)return;
            grant.Returning=true;state=grant.RecallState??grant.State;kind=grant.RecallKind;
        }
        try
        {
            if(allowed()&&!broken41)
            {
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var args=new XdrWriter().Bool(false).UInt(grant.Type).UInt(3).UInt(kind==0?1U:kind);
                if(kind is 0 or 1)args.ULong(0).ULong(ulong.MaxValue).Fixed(state).Opaque(grant.Type==FlexLayout?grant.FlexReturnBody():[]);
                var reply=kind==3?await Compound(timeout.Token,new Operation(LayoutReturn,args)).ConfigureAwait(false):
                    await Compound(timeout.Token,File(grant.File.Handle),new(LayoutReturn,args)).ConfigureAwait(false);
                if(kind!=3)Expect(reply,PutFile);Expect(reply,LayoutReturn);
                if(reply.Bool())_=reply.Fixed(16);
                if(reply.Remaining!=0)throw new IOException(I18n.Diagnostic("Invalid NFS layout return.", "d7abd8586b7c"));
            }
        }
        catch(Exception error)when(error is IOException or SocketException or OperationCanceledException)
        {
            layoutEnabled=false;
            layoutOptions?.Report?.Invoke(new("metadata-server",grant.Sources(),"NFS layout return could not be confirmed."));
        }
        finally{lock(layoutGate)if(activeLayout==grant){activeLayout=null;grant.Returning=false;}}
    }
    private sealed partial class LayoutGrant:IAsyncDisposable
    {
        private readonly Nfs4 metadata;
        private readonly NfsLayoutOptions options;
        private readonly CancellationTokenSource revoked=new();
        private readonly ConcurrentDictionary<DataKey,Lazy<Task<DataSession>>> connections=new();
        private readonly Dictionary<NfsLayoutRoute,long> sources=new();
        private readonly Dictionary<NfsLayoutRoute,byte[]> writeVerifiers=new();
        private byte[]? metadataVerifier;
        private long lastLease;
        private int disposed;
        internal readonly OpenFile File;
        internal readonly byte[] State;
        internal readonly uint Type;
        private readonly bool writing;
        internal bool Writing=>writing;
        internal LayoutSegment[] Segments=[];
        internal readonly Dictionary<string,LayoutDevice> Devices=new(StringComparer.Ordinal);
        internal uint RecallKind;
        internal byte[]? RecallState;
        internal bool Returning;
        internal string? Issue;
        internal bool Revoked=>revoked.IsCancellationRequested;
        internal LayoutGrant(Nfs4 metadata,OpenFile file,byte[] state,NfsLayoutOptions options,uint type,bool writing)
        {this.metadata=metadata;File=file;State=state;this.options=options;Type=type;this.writing=writing;}
        internal void Revoke(){try{revoked.Cancel();}catch(ObjectDisposedException){}}
        private LayoutRange? Range(long offset,long fileSize)
        {
            if(Type==FlexLayout)return FlexRange(offset,fileSize);
            var segment=Segments.FirstOrDefault(item=>item.Covers((ulong)offset));
            if(segment==null||!Devices.TryGetValue(Convert.ToHexString(segment.Device),out var device))return null;
            if(segment.First>=device.Stripes.Length)return null;
            ulong relative=(ulong)offset-segment.Pattern,unit=segment.Unit;
            ulong stripe=relative/unit,index=(segment.First+stripe%(ulong)device.Stripes.Length)%(ulong)device.Stripes.Length;
            uint group=device.Stripes[(int)index];var routes=device.Routes[group];if(routes.Length==0)return null;
            byte[] handle;
            if(segment.Dense)
            {
                if(segment.Handles.Length!=device.Stripes.Length)return null;
                handle=segment.Handles[(int)index];
            }
            else
            {
                if(segment.Handles.Length==0)handle=File.Handle;
                else if(segment.Handles.Length==1)handle=segment.Handles[0];
                else if(segment.Handles.Length==device.Routes.Length)handle=segment.Handles[group];
                else return null;
            }
            ulong dataOffset=segment.Dense?relative/(unit*(ulong)device.Stripes.Length)*unit+relative%unit:(ulong)offset;
            ulong remaining=segment.Length==ulong.MaxValue?ulong.MaxValue:segment.Length-((ulong)offset-segment.Offset);
            int count=(int)Math.Min((ulong)Math.Min(MaximumBlock,fileSize-offset),Math.Min(unit-relative%unit,remaining));
            return count>0?new(offset,count,dataOffset,handle,routes,segment.CommitThroughMds):null;
        }
        internal async Task<LayoutWriteReceipt[]> WriteBatch(Stream input,long offset,long fileSize,CancellationToken token)
        {
            if(Revoked||!metadata.layoutEnabled||!metadata.rpc.BackchannelAvailable||!metadata.allowed())
                throw new IOException(I18n.Diagnostic("The pNFS write layout is no longer available.", "b853e865b109"));
            using var owner=CancellationTokenSource.CreateLinkedTokenSource(token,revoked.Token);
            if(lastLease==0||System.Diagnostics.Stopwatch.GetElapsedTime(lastLease)>TimeSpan.FromSeconds(4))
            {
                _=await metadata.Compound(owner.Token).ConfigureAwait(false);
                lastLease=System.Diagnostics.Stopwatch.GetTimestamp();
            }
            var blocks=new List<LayoutWriteBlock>(4);long cursor=offset;
            while(cursor<fileSize&&blocks.Count<4&&Range(cursor,fileSize) is {} range)
            {
                byte[] data=new byte[range.Count];
                await input.ReadExactlyAsync(data,owner.Token).ConfigureAwait(false);
                blocks.Add(new(range,data));cursor+=range.Count;
            }
            if(blocks.Count==0)throw new IOException(I18n.Diagnostic("The next pNFS write range does not have a confirmed data server.", "312e5f07ef32"));
            var receipts=await Task.WhenAll(blocks.Select(block=>WriteRange(block,owner.Token))).ConfigureAwait(false);
            if(Revoked||!metadata.rpc.BackchannelAvailable)throw new IOException(I18n.Diagnostic("The pNFS write layout was recalled.", "141e490dcac6"));
            foreach(var receipt in receipts.SelectMany(item=>item.All()))
            {
                if(writeVerifiers.TryGetValue(receipt.Route,out var prior)&&!prior.AsSpan().SequenceEqual(receipt.Verifier))
                    throw new IOException(I18n.Diagnostic("The pNFS data server write verifier has been changed.", "1a31780a2555"));
                writeVerifiers[receipt.Route]=receipt.Verifier;
                if(receipt.Block.Range.CommitThroughMds)
                {
                    if(metadataVerifier!=null&&!metadataVerifier.AsSpan().SequenceEqual(receipt.Verifier))
                        throw new IOException(I18n.Diagnostic("The pNFS data servers report different metadata writeer.", "7d154792d3c6"));
                    metadataVerifier=receipt.Verifier;
                }
            }
            foreach(var receipt in receipts.Where(x=>x.Block.Range.CommitThroughMds))
            {
                // For dense layouts the metadata server receives logical file offsets.
                var commit=await metadata.Compound(owner.Token,Nfs4.File(File.Handle),new(CommitOp,
                    new XdrWriter().ULong((ulong)receipt.Block.Range.Offset).UInt((uint)receipt.Block.Range.Count))).ConfigureAwait(false);
                Expect(commit,PutFile);Expect(commit,CommitOp);
                if(metadataVerifier==null||!metadataVerifier.AsSpan().SequenceEqual(commit.Fixed(8))||commit.Remaining!=0)
                    throw new IOException(I18n.Diagnostic("The pNFS metadata server did not confirm the write verifier.", "dbfa5bfa9933"));
            }
            if(Revoked)throw new IOException(I18n.Diagnostic("The pNFS write layout was recalled.", "141e490dcac6"));
            var commitRanges=new List<(long Start,long End)>();
            foreach(var block in blocks.Where(item=>!item.Range.NoLayoutCommit))
            {
                long end=block.Range.Offset+block.Range.Count;
                if(commitRanges.Count>0&&commitRanges[^1].End==block.Range.Offset)
                    commitRanges[^1]=(commitRanges[^1].Start,end);
                else commitRanges.Add((block.Range.Offset,end));
            }
            foreach(var range in commitRanges)
            {
                var args=new XdrWriter().ULong((ulong)range.Start).ULong((ulong)(range.End-range.Start)).Bool(false).Fixed(State)
                    .Bool(true).ULong((ulong)(range.End-1)).Bool(false).UInt(Type).Opaque([]);
                var reply=await metadata.Compound(owner.Token,Nfs4.File(File.Handle),new(LayoutCommit,args)).ConfigureAwait(false);
                Expect(reply,PutFile);Expect(reply,LayoutCommit);
                if(reply.Bool())
                {
                    ulong newSize=reply.ULong();
                    if(newSize<(ulong)range.End||newSize>(ulong)fileSize)throw new IOException(I18n.Diagnostic("The pNFS file size was not confirmed.", "64a1e3fc6cab"));
                }
                if(reply.Remaining!=0||Revoked)throw new IOException(I18n.Diagnostic("The pNFS layout write confirmation is incomplete.", "563ba8b6227a"));
            }
            await ReportFlexErrors(owner.Token).ConfigureAwait(false);
            await ReportFlexStatistics(owner.Token).ConfigureAwait(false);
            if(Revoked||!metadata.rpc.BackchannelAvailable)throw new IOException(I18n.Diagnostic("The pNFS write layout was recalled.", "141e490dcac6"));
            return receipts;
        }
        private async Task<LayoutWriteReceipt> WriteRange(LayoutWriteBlock block,CancellationToken token)
        {
            var range=block.Range;Exception? last=null;
            if(range.Mirrors!=null)
            {
                var replicas=new List<LayoutWriteReceipt>();
                // Once a mirror has accepted a write, a subsequent failure cancels this
                // layout. The caller only retries using a fresh temporary file.
                foreach(var replica in range.Mirrors)
                {
                    try{replicas.Add(await WriteRange(new(replica,block.Data),token).ConfigureAwait(false));}
                    catch(NoLayoutWriteIssuedException error)when(range.WriteOne){last=error;continue;}
                    if(range.WriteOne)break;
                }
                if(replicas.Count==0)throw new NoLayoutWriteIssuedException(I18n.Diagnostic("No confirmed Flexfiles mirror.", "c8e88f2cf14d"),last);
                return replicas[0] with{Block=block,Replicas=replicas.ToArray()};
            }
            foreach(var route in range.Routes)
            {
                token.ThrowIfCancellationRequested();bool issued=false;uint operation=WriteOp;
                try
                {
                    var lazy=connections.GetOrAdd(range.Key(route),value=>new(()=>OpenDataServer(value,token),LazyThreadSafetyMode.ExecutionAndPublication));
                    var connection=await lazy.Value.ConfigureAwait(false);
                    await connection.Calls.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        byte[] current=(range.State??File.State).ToArray();current.AsSpan(0,4).Clear();
                        byte[]? verifier=null;bool needsCommit=false;int written=0;
                        while(written<block.Data.Length)
                        {
                            int count=Math.Min(range.TransferLimit,Math.Min(connection.TransferBlock,block.Data.Length-written));
                            ulong offset=range.DataOffset+(ulong)written;
                            // Once a WRITE might have reached a device, do not
                            // retry it blindly against another path.
                            issued=true;
                            using var measurement=MeasureFlex(range,route,WriteOp,written,count);
                            var (accepted,stable,observed)=await connection.Write(range,current,offset,block.Data,written,count,token).ConfigureAwait(false);
                            if(accepted==0||accepted>count||stable>2||verifier!=null&&!verifier.AsSpan().SequenceEqual(observed))
                                throw new IOException(I18n.Diagnostic("The pNFS data server did not confirm the write block.", "829fb554471a"));
                            measurement?.Complete((int)accepted);verifier=observed;needsCommit|=stable!=2;written+=(int)accepted;
                        }
                        if(!range.CommitThroughMds&&needsCommit)
                        {
                            operation=CommitOp;using var measurement=MeasureFlex(range,route,CommitOp,0,range.Count);
                            byte[] observed=await connection.Commit(range,token).ConfigureAwait(false);
                            if(verifier==null||!verifier.AsSpan().SequenceEqual(observed))
                                throw new IOException(I18n.Diagnostic("The pNFS data server did not confirm the commit checksum.", "874399822293"));
                            measurement?.Complete(0);
                        }
                        return new(block,route,verifier??throw new IOException(I18n.Diagnostic("pNFS writer is missing.", "60384db124f3")));
                    }
                    finally{connection.Calls.Release();}
                }
                catch(Exception error)when(error is IOException or SocketException or AuthenticationException or OperationCanceledException or TimeoutException or FormatException or UnauthorizedAccessException)
                {
                    token.ThrowIfCancellationRequested();
                    if(issued){RecordFlexError(range,error,operation);throw;}
                    last=error;
                }
            }
            if(last!=null)RecordFlexError(range,last,WriteOp);
            throw new NoLayoutWriteIssuedException(I18n.Diagnostic("No confirmed pNFS data server could take over the write range.", "10ab0a0eb604"),last);
        }
        internal async Task<LayoutBlock[]?> ReadBatch(long offset,long fileSize,CancellationToken token)
        {
            if(Revoked||!metadata.layoutEnabled||!metadata.rpc.BackchannelAvailable||!metadata.allowed())
            {Issue="The NFS layout was recalled or the return channel disconnected.";return null;}
            using var owner=CancellationTokenSource.CreateLinkedTokenSource(token,revoked.Token);
            try
            {
                if(lastLease==0||System.Diagnostics.Stopwatch.GetElapsedTime(lastLease)>TimeSpan.FromSeconds(4))
                {
                    _=await metadata.Compound(owner.Token).ConfigureAwait(false);
                    lastLease=System.Diagnostics.Stopwatch.GetTimestamp();
                }
                if(Revoked){Issue="The NFS layout was recalled.";return null;}
                var ranges=new List<LayoutRange>(4);long cursor=offset;
                while(cursor<fileSize&&ranges.Count<4&&Range(cursor,fileSize) is {} range)
                {ranges.Add(range);cursor+=range.Count;}
                if(ranges.Count==0){Issue="For the next file area, no confirmed pNFS data server is available.";return null;}
                var blocks=await Task.WhenAll(ranges.Select(range=>ReadRange(range,owner.Token))).ConfigureAwait(false);
                if(Revoked||!metadata.rpc.BackchannelAvailable){Issue="The NFS layout was recalled during the reading.";return null;}
                await ReportFlexErrors(owner.Token).ConfigureAwait(false);
                await ReportFlexStatistics(owner.Token).ConfigureAwait(false);
                if(Revoked||!metadata.rpc.BackchannelAvailable){Issue="The NFS layout was recalled during the statistics report.";return null;}
                return blocks;
            }
            catch(Exception error)when(error is IOException or SocketException or AuthenticationException or OperationCanceledException or TimeoutException or FormatException or UnauthorizedAccessException)
            {
                token.ThrowIfCancellationRequested();
                if(!Revoked)await ReportFlexErrors(token).ConfigureAwait(false);
                Issue=TvLibrary.Title(error.Message,180);
                options.Report?.Invoke(new("metadata-server",Sources(),Issue));
                return null;
            }
        }
        private async Task<LayoutBlock> ReadRange(LayoutRange range,CancellationToken token)
        {
            Exception? last=null;
            if(range.Mirrors!=null)
            {
                foreach(var replica in range.Mirrors)
                {
                    try{return await ReadRange(replica,token).ConfigureAwait(false);}
                    catch(IOException error){last=error;}
                }
                throw new IOException(I18n.Diagnostic("No confirmed Flexfiles mirror could read the stripe.", "e765e2d16736"),last);
            }
            foreach(var route in range.Routes)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var lazy=connections.GetOrAdd(range.Key(route),value=>new(()=>OpenDataServer(value,token),LazyThreadSafetyMode.ExecutionAndPublication));
                    var connection=await lazy.Value.ConfigureAwait(false);
                    await connection.Calls.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        byte[] current=(range.State??File.State).ToArray();current.AsSpan(0,4).Clear();
                        byte[] result=new byte[range.Count];int copied=0;
                        while(copied<result.Length)
                        {
                            int count=Math.Min(range.TransferLimit,Math.Min(connection.TransferBlock,result.Length-copied));
                            using var measurement=MeasureFlex(range,route,ReadOp,copied,count);
                            var (data,eof)=await connection.Read(range,current,range.DataOffset+(ulong)copied,count,token).ConfigureAwait(false);
                            if(data.Length==0)throw new EndOfStreamException(I18n.Diagnostic("NFS data servers provided the strip incompletely.", "4f8b823be555"));
                            measurement?.Complete(data.Length);data.CopyTo(result,copied);copied+=data.Length;
                            if(eof&&copied!=result.Length)throw new EndOfStreamException(I18n.Diagnostic("NFS data servers provided the strip incompletely.", "4f8b823be555"));
                        }
                        return new(result,route);
                    }
                    finally{connection.Calls.Release();}
                }
                catch(Exception error)when(error is IOException or SocketException or AuthenticationException or OperationCanceledException or TimeoutException or FormatException or UnauthorizedAccessException)
                {token.ThrowIfCancellationRequested();last=error;}
            }
            if(last!=null)RecordFlexError(range,last,ReadOp);
            throw new IOException(I18n.Diagnostic("No confirmed data server could deliver the NFS strip.", "b465169f13fb"),last);
        }
        private async Task<DataSession> OpenDataServer(DataKey key,CancellationToken token)
        {
            var route=key.Route;
            var link=LocalLink.Select(route.Adapter,route.AdapterId);var peer=link.Peer(route.Peer);
            string pin=RpcTls.Fingerprint(route.TlsFingerprint)??throw new IOException(I18n.Diagnostic("NFS data server fingerprint is missing.", "3461326bb435"));
            bool Allowed()=>metadata.allowed()&&link.Available();
            var identity=key.Loose?new RpcIdentity(key.Uid,key.Gid,[]):options.Identity;
            var rpc=await OncRpc.ConnectTls(link,peer,route.Port,Allowed,identity,pin,options.TlsIdentity,token).ConfigureAwait(false);
            if(key.Major==3)return new(null,rpc);
            uint minor=key.Loose?key.Minor:key.Minor==0?metadata.minor:key.Minor;
            var session=new Nfs4(rpc,Allowed,minor){dataServer=!key.Loose};
            try
            {
                if(options.Kerberos!=null)
                {
                    var kerberos=options.Kerberos with{Server=RpcGssOptions.ServerName(route.KerberosServer)};
                    await rpc.EstablishGss(kerberos,100003,4,token).ConfigureAwait(false);
                }
                if(minor>=1)
                    await session.Initialize41(token,key.Loose?null:metadata.clientOwner,key.Loose?null:metadata.clientVerifier).ConfigureAwait(false);
                return new(session,null);
            }
            catch{await session.DisposeAsync().ConfigureAwait(false);throw;}
        }
        internal NfsLayoutSource[] Sources()
        {
            var metrics=RouteIo();
            return sources.Keys.Union(metrics.Keys).Select(route=>new NfsLayoutSource(route.Adapter,route.Peer,route.Port,sources.GetValueOrDefault(route),
                metrics.GetValueOrDefault(route))).ToArray();
        }
        internal void CarrySources(LayoutGrant prior)
        {
            var previousMetrics=prior.RouteIo();
            lock(flexStatsGate)
                foreach(var metric in previousMetrics)
                    earlierIo[metric.Key]=earlierIo.TryGetValue(metric.Key,out var previous)?MergeIo(previous,metric.Value):metric.Value;
            foreach(var item in prior.sources)
                sources[item.Key]=sources.GetValueOrDefault(item.Key)+item.Value;
        }
        internal void Delivered(LayoutBlock block)
        {
            sources[block.Route]=sources.GetValueOrDefault(block.Route)+block.Data.Length;
            options.Report?.Invoke(new("parallel-read",Sources()));
        }
        internal void Written(LayoutWriteReceipt receipt)
        {
            foreach(var replica in receipt.All())
                sources[replica.Route]=sources.GetValueOrDefault(replica.Route)+replica.Block.Data.Length;
            options.Report?.Invoke(new("parallel-write",Sources()));
        }
        public async ValueTask DisposeAsync()
        {
            if(Interlocked.Exchange(ref disposed,1)!=0)return;
            try
            {
                await metadata.ReturnLayout(this).ConfigureAwait(false);
                foreach(var item in connections.Values.Where(item=>item.IsValueCreated))
                {
                    try
                    {
                        var connection=await item.Value.ConfigureAwait(false);
                        await connection.DisposeAsync().ConfigureAwait(false);
                    }
                    catch(Exception error)when(error is not OutOfMemoryException){}
                }
            }
            finally{revoked.Dispose();}
        }
    }
}
