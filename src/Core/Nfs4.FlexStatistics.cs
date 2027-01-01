using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace MultiTunnelDL.Core;

internal sealed partial class Nfs4
{
    private const uint LayoutError=64,LayoutStats=65;

    private sealed record FlexStatsKey(string Device,NfsLayoutRoute Route,string Handle);
    private sealed record FlexLatency(ulong Requested,ulong RequestedBytes,ulong Completed,ulong CompletedBytes,
        ulong Undelivered,long BusyTicks,long CompletionTicks,ulong CompletedIo,ulong Failed);
    private sealed class FlexCounter
    {
        private ulong requested,requestedBytes,completed,completedBytes,undelivered,completedIo,failed;
        private int outstanding;
        private long busyStart,busyTicks,completionTicks;
        internal void Begin(int bytes,long now)
        {
            requested++;requestedBytes+=(ulong)bytes;
            if(outstanding++==0)busyStart=now;
        }
        internal void End(int requestedCount,int delivered,bool success,bool dataOperation,long started,long now)
        {
            if(--outstanding==0)busyTicks+=now-busyStart;
            if(success)
            {
                completed++;completedBytes+=(ulong)delivered;completionTicks+=now-started;
                undelivered+=(ulong)Math.Max(0,requestedCount-delivered);
                if(dataOperation)completedIo++;
            }
            else{failed++;undelivered+=(ulong)requestedCount;}
        }
        internal FlexLatency Snapshot(long now)=>new(requested,requestedBytes,completed,completedBytes,undelivered,
            busyTicks+(outstanding>0?now-busyStart:0),completionTicks,completedIo,failed);
    }

    private sealed record FlexStatsSnapshot(FlexStatsKey Key,ulong Offset,ulong Length,FlexLatency Read,FlexLatency Write,long DurationTicks);

    private sealed class FlexStatistics(FlexStatsKey key)
    {
        private readonly object gate=new();
        private readonly FlexCounter read=new(),write=new();
        private ulong first=ulong.MaxValue,end;
        private long started;
        internal FlexMeasurement Begin(uint operation,ulong offset,int requested,int extent)
        {
            long now=Stopwatch.GetTimestamp();
            lock(gate)
            {
                if(started==0)started=now;
                first=Math.Min(first,offset);end=Math.Max(end,checked(offset+(ulong)extent));
                (operation==ReadOp?read:write).Begin(requested,now);
            }
            return new(this,operation,requested,now);
        }
        internal void End(uint operation,int requested,int delivered,bool success,long begin)
        {
            long now=Stopwatch.GetTimestamp();
            lock(gate)(operation==ReadOp?read:write).End(requested,delivered,success,operation!=CommitOp,begin,now);
        }
        internal FlexStatsSnapshot Snapshot()
        {
            long now=Stopwatch.GetTimestamp();
            lock(gate)return new(key,first==ulong.MaxValue?0:first,first==ulong.MaxValue?0:end-first,
                read.Snapshot(now),write.Snapshot(now),started==0?0:now-started);
        }
    }

    private sealed class FlexMeasurement(FlexStatistics statistics,uint operation,int requested,long began):IDisposable
    {
        private bool success,disposed;
        private int delivered;
        internal void Complete(int count){success=true;delivered=count;}
        public void Dispose()
        {
            if(disposed)return;disposed=true;statistics.End(operation,requested,delivered,success,began);
        }
    }

    private sealed partial class LayoutGrant
    {
        private readonly object flexStatsGate=new();
        private readonly Dictionary<FlexStatsKey,FlexStatistics> flexStatistics=new();
        private readonly Dictionary<NfsLayoutRoute,NfsLayoutIo> earlierIo=new();
        private long lastFlexStats;
        private int nextFlexStat;
        private bool flexStatsUnsupported,flexErrorsUnsupported;

        private FlexMeasurement? MeasureFlex(LayoutRange range,NfsLayoutRoute route,uint operation,int position,int count)
        {
            if(Type!=FlexLayout||range.Device==null)return null;
            var key=new FlexStatsKey(Convert.ToHexString(range.Device),route,Convert.ToHexString(range.Handle));
            FlexStatistics stats;
            lock(flexStatsGate)
            {
                if(flexStatistics.TryGetValue(key,out var existing))stats=existing;
                else
                {
                    if(flexStatistics.Count>=64)return null;
                    stats=new(key);flexStatistics.Add(key,stats);
                }
            }
            return stats.Begin(operation,(ulong)range.Offset+(ulong)position,operation==CommitOp?0:count,count);
        }

        private FlexStatsSnapshot[] FlexSnapshots()
        {
            lock(flexStatsGate)return flexStatistics.Values.Select(item=>item.Snapshot()).Where(item=>item.Length>0).ToArray();
        }

        private static NfsLayoutIo MergeIo(NfsLayoutIo first,NfsLayoutIo second)=>new(
            first.Requests+second.Requests,first.Completed+second.Completed,first.Failed+second.Failed,
            first.ReadBytes+second.ReadBytes,first.WrittenBytes+second.WrittenBytes,
            first.BusyMilliseconds+second.BusyMilliseconds,first.CompletionMilliseconds+second.CompletionMilliseconds);

        private Dictionary<NfsLayoutRoute,NfsLayoutIo> RouteIo()
        {
            Dictionary<NfsLayoutRoute,NfsLayoutIo> result;
            lock(flexStatsGate)result=new(earlierIo);
            foreach(var item in FlexSnapshots())
            {
                var r=item.Read;var w=item.Write;
                long requests=(long)(r.Requested+w.Requested),completed=(long)(r.Completed+w.Completed);
                var metrics=new NfsLayoutIo(requests,completed,(long)(r.Failed+w.Failed),(long)r.CompletedBytes,(long)w.CompletedBytes,
                    (r.BusyTicks+w.BusyTicks)*1000d/Stopwatch.Frequency,(r.CompletionTicks+w.CompletionTicks)*1000d/Stopwatch.Frequency);
                result[item.Key.Route]=result.TryGetValue(item.Key.Route,out var previous)?MergeIo(previous,metrics):metrics;
            }
            return result;
        }

        private static XdrWriter Duration(XdrWriter body,long ticks)
        {
            ticks=Math.Max(0,ticks);
            long seconds=ticks/Stopwatch.Frequency;
            uint nanoseconds=(uint)((decimal)(ticks%Stopwatch.Frequency)*1000000000m/Stopwatch.Frequency);
            return body.ULong((ulong)seconds).UInt(nanoseconds);
        }

        private static void Latency(XdrWriter body,FlexLatency item)
        {
            body.ULong(item.Requested).ULong(item.RequestedBytes).ULong(item.Completed).ULong(item.CompletedBytes).ULong(item.Undelivered);
            Duration(body,item.BusyTicks);Duration(body,item.CompletionTicks);
        }

        private byte[] FlexStatPrefix(FlexStatsSnapshot item)=>new XdrWriter().ULong(item.Offset).ULong(item.Length).Fixed(RecallState??State)
            .ULong(item.Read.CompletedIo).ULong(item.Read.CompletedBytes)
            .ULong(item.Write.CompletedIo).ULong(item.Write.CompletedBytes).Fixed(Convert.FromHexString(item.Key.Device)).Bytes();

        private static byte[] FlexLayoutUpdate(FlexStatsSnapshot item)
        {
            var ip=IPAddress.Parse(item.Key.Route.Peer);
            string protocol=ip.AddressFamily==AddressFamily.InterNetworkV6?"tcp6":"tcp";
            string universal=new IPAddress(ip.GetAddressBytes())+"."+(item.Key.Route.Port/256).ToString(System.Globalization.CultureInfo.InvariantCulture)+
                "."+(item.Key.Route.Port%256).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var body=new XdrWriter().String(protocol).String(universal).Opaque(Convert.FromHexString(item.Key.Handle));
            Latency(body,item.Read);Latency(body,item.Write);Duration(body,item.DurationTicks).Bool(false);
            return body.Bytes();
        }

        private async Task ReportFlexErrors(CancellationToken token)
        {
            if(Type!=FlexLayout||metadata.minor!=2||Revoked||flexErrorsUnsupported)return;
            for(int count=0;count<4&&flexErrors.TryPeek(out var item);count++)
            {
                token.ThrowIfCancellationRequested();if(Revoked)return;
                try
                {
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(3));
                    var args=new XdrWriter().ULong(item.Offset).ULong(item.Length).Fixed(item.State).UInt(1)
                        .Fixed(item.Device).UInt(item.Status).UInt(item.Operation);
                    var reply=await metadata.Compound(timeout.Token,Nfs4.File(File.Handle),new(LayoutError,args)).ConfigureAwait(false);
                    Expect(reply,PutFile);Expect(reply,LayoutError);
                    if(reply.Remaining!=0)throw new IOException(I18n.Diagnostic("Invalid NFS layout error response.", "665a9a7bd2d5"));
                    flexErrors.TryDequeue(out _);
                }
                catch(Exception error)when(error is IOException or SocketException or OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();flexErrorsUnsupported=true;return;
                }
            }
        }

        private async Task ReportFlexStatistics(CancellationToken token)
        {
            if(Type!=FlexLayout||metadata.minor!=2||Revoked||flexStatsUnsupported)return;
            uint hint=FlexibleSegments.Where(item=>item.StatisticsHint>0).Select(item=>item.StatisticsHint).DefaultIfEmpty(60U).Min();
            long now=Stopwatch.GetTimestamp();
            if(lastFlexStats==0){lastFlexStats=now;return;}
            if(Stopwatch.GetElapsedTime(lastFlexStats,now)<TimeSpan.FromSeconds(Math.Clamp(hint,5U,300U)))return;
            var stats=FlexSnapshots();if(stats.Length==0)return;
            lastFlexStats=now;
            // Keep optional metadata reporting bounded even for many mirrored paths.
            for(int count=0;count<Math.Min(4,stats.Length);count++)
            {
                token.ThrowIfCancellationRequested();if(Revoked)return;
                var item=stats[nextFlexStat%stats.Length];nextFlexStat=(nextFlexStat+1)%stats.Length;
                try
                {
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(3));
                    var args=new XdrWriter().Raw(FlexStatPrefix(item)).UInt(FlexLayout).Opaque(FlexLayoutUpdate(item));
                    var reply=await metadata.Compound(timeout.Token,Nfs4.File(File.Handle),new(LayoutStats,args)).ConfigureAwait(false);
                    Expect(reply,PutFile);Expect(reply,LayoutStats);
                    if(reply.Remaining!=0)throw new IOException(I18n.Diagnostic("Invalid NFS layout statistics response.", "aa614ddaa2b2"));
                }
                catch(Exception error)when(error is IOException or SocketException or OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();flexStatsUnsupported=true;return;
                }
            }
        }
    }
}
