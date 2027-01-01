using System.Collections.Concurrent;
using System.Globalization;
using System.Net;

namespace MultiTunnelDL.Core;

internal sealed partial class Nfs4
{
    private const uint FlexNoLayoutCommit=1,FlexNoMdsIo=2,FlexNoRead=4,FlexWriteOneMirror=8;
    private sealed record FlexServer(byte[] Device,uint Efficiency,byte[] State,byte[][] Handles,string User,string Group);
    private sealed record FlexSegment(ulong Offset,ulong Length,ulong Unit,uint Flags,uint Mode,FlexServer[][] Mirrors,uint StatisticsHint)
    {
        internal bool Covers(ulong offset)=>offset>=Offset&&(Length==ulong.MaxValue||offset-Offset<Length);
    }
    private sealed record FlexVersion(uint Major,uint Minor,uint ReadSize,uint WriteSize,bool Tight);
    private sealed record FlexDevice(NfsLayoutRoute[] Routes,FlexVersion[] Versions);
    private sealed record FlexIoError(ulong Offset,ulong Length,byte[] State,byte[] Device,uint Status,uint Operation);

    private async Task ReadFlexibleLayout(LayoutGrant grant,XdrReader reply,uint count,bool write,CancellationToken token)
    {
        var segments=new List<FlexSegment>();
        for(int i=0;i<count;i++)
        {
            ulong offset=reply.ULong(),length=reply.ULong();
            uint mode=reply.UInt(),type=reply.UInt();
            var body=new XdrReader(reply.Opaque(65536));
            if(length==0||mode is not (LayoutRead or LayoutWrite)||write&&mode!=LayoutWrite||type!=FlexLayout)
                throw new IOException(I18n.Diagnostic("Invalid Flexfiles layout area.", "bef6eebbf81d"));
            ulong unit=body.ULong();uint mirrorCount=body.UInt();
            if(mirrorCount is <1 or >8)throw new IOException(I18n.Diagnostic("Invalid number of Flexfiles mirrors.", "d0236d1d46c3"));
            var mirrors=new FlexServer[mirrorCount][];
            for(int mirror=0;mirror<mirrors.Length;mirror++)
            {
                uint stripeCount=body.UInt();
                if(stripeCount is <1 or >64||mirror>0&&stripeCount!=mirrors[0].Length||stripeCount>1&&unit==0)
                    throw new IOException(I18n.Diagnostic("Invalid flexfiles strip arrangement.", "a8fa62af97b6"));
                var servers=new FlexServer[stripeCount];
                for(int stripe=0;stripe<servers.Length;stripe++)
                {
                    byte[] device=body.Fixed(16);uint efficiency=body.UInt();byte[] state=body.Fixed(16);uint handles=body.UInt();
                    if(handles is <1 or >16)throw new IOException(I18n.Diagnostic("Invalid Flexfiles file references.", "b2591131bac0"));
                    var fileHandles=new byte[handles][];
                    for(int handle=0;handle<fileHandles.Length;handle++)fileHandles[handle]=Handle(body);
                    servers[stripe]=new(device,efficiency,state,fileHandles,body.String(256),body.String(256));
                }
                mirrors[mirror]=servers;
            }
            if(mirrors[0].Length==1)unit=0;
            uint flags=body.UInt(),statisticsHint=body.UInt();
            if(body.Remaining!=0||(flags&~15U)!=0||!write&&mode==LayoutWrite&&(flags&FlexNoRead)!=0)
                throw new IOException(I18n.Diagnostic("Flexfiles layout does not allow this operation.", "2691ca18d5a8"));
            segments.Add(new(offset,length,unit,flags,mode,mirrors,statisticsHint));
        }
        if(reply.Remaining!=0)throw new IOException(I18n.Diagnostic("Flexfiles layout contains additional data.", "3bdd3519ab39"));
        grant.FlexibleSegments=segments.OrderBy(segment=>segment.Offset).ToArray();
        for(int i=1;i<grant.FlexibleSegments.Length;i++)
            if(grant.FlexibleSegments[i-1].Covers(grant.FlexibleSegments[i].Offset))
                throw new IOException(I18n.Diagnostic("Overlapping flexfiles regions.", "bb0cd13e6e37"));
        foreach(var device in segments.SelectMany(segment=>segment.Mirrors).SelectMany(mirror=>mirror)
            .Select(server=>server.Device).DistinctBy(value=>Convert.ToHexString(value)).Take(17))
        {
            if(grant.FlexibleDevices.Count>=16)throw new IOException(I18n.Diagnostic("Too many Flexfiles data servers.", "1d27249939c6"));
            if(grant.Revoked)break;
            grant.FlexibleDevices.Add(Convert.ToHexString(device),await FlexDeviceInfo(device,grant.ApprovedRoutes,token).ConfigureAwait(false));
        }
    }

    private async Task<FlexDevice> FlexDeviceInfo(byte[] device,NfsLayoutRoute[] approved,CancellationToken token)
    {
        var reply=await Compound(token,new Operation(GetDeviceInfo,new XdrWriter().Fixed(device).UInt(FlexLayout).UInt(65536).UInt(1).UInt(6))).ConfigureAwait(false);
        Expect(reply,GetDeviceInfo);
        if(reply.UInt()!=FlexLayout)throw new IOException(I18n.Diagnostic("NFS device uses a different type of layout.", "698e8bbaaf2d"));
        var body=new XdrReader(reply.Opaque(65536));_=ReadBitmap(reply);
        if(reply.Remaining!=0)throw new IOException(I18n.Diagnostic("Invalid Flexfiles device response.", "f531248a8991"));
        uint paths=body.UInt();
        if(paths is <1 or >16)throw new IOException(I18n.Diagnostic("Invalid Flexfiles data server paths.", "701ed86e96d4"));
        var routes=new List<NfsLayoutRoute>();
        for(int index=0;index<paths;index++)
        {
            string protocol=body.String(32),address=body.String(256);
            if(ParseDataAddress(protocol,address) is not {} peer)continue;
            foreach(var route in approved)
            {
                if(!IPAddress.TryParse(route.Peer,out var configured)||configured.AddressFamily!=peer.Address.AddressFamily||
                    !configured.GetAddressBytes().AsSpan().SequenceEqual(peer.Address.GetAddressBytes())||route.Port!=peer.Port)continue;
                if(!routes.Contains(route))routes.Add(route);
            }
        }
        uint count=body.UInt();
        if(count is <1 or >16)throw new IOException(I18n.Diagnostic("Invalid Flexfiles protocol versions.", "560ce680a811"));
        var versions=new FlexVersion[count];
        for(int index=0;index<versions.Length;index++)
            versions[index]=new(body.UInt(),body.UInt(),body.UInt(),body.UInt(),body.Bool());
        if(body.Remaining!=0)throw new IOException(I18n.Diagnostic("Invalid Flexfiles device description.", "1f0a57c27d96"));
        return new(routes.ToArray(),versions);
    }

    private sealed partial class LayoutGrant
    {
        internal FlexSegment[] FlexibleSegments=[];
        internal readonly Dictionary<string,FlexDevice> FlexibleDevices=new(StringComparer.Ordinal);
        private readonly ConcurrentQueue<FlexIoError> flexErrors=new();
        private int flexHadError;
        internal NfsLayoutRoute[] ApprovedRoutes=>options.Routes;

        private LayoutRange? FlexRange(long offset,long fileSize)
        {
            var segment=FlexibleSegments.FirstOrDefault(item=>item.Covers((ulong)offset));
            if(segment==null)return null;
            int stripe=segment.Unit==0?0:(int)(((ulong)offset/segment.Unit)%(ulong)segment.Mirrors[0].Length);
            ulong stripeRemaining=segment.Unit==0?ulong.MaxValue:segment.Unit-(ulong)offset%segment.Unit;
            ulong segmentRemaining=segment.Length==ulong.MaxValue?ulong.MaxValue:segment.Length-((ulong)offset-segment.Offset);
            int count=(int)Math.Min((ulong)Math.Min(MaximumBlock,fileSize-offset),Math.Min(stripeRemaining,segmentRemaining));
            if(count<=0)return null;
            bool one=(segment.Flags&FlexWriteOneMirror)!=0,noCommit=(segment.Flags&FlexNoLayoutCommit)!=0;
            var choices=new List<LayoutRange>();
            foreach(var server in segment.Mirrors.Select(mirror=>mirror[stripe]).OrderByDescending(server=>server.Efficiency))
            {
                var candidate=FlexMirror(server,offset,count,noCommit);
                if(candidate!=null)choices.Add(candidate);
                else if(writing&&!one)return null;
            }
            if(choices.Count==0)return null;
            return choices[0] with{Mirrors=choices.ToArray(),WriteOne=one};
        }

        private LayoutRange? FlexMirror(FlexServer server,long offset,int count,bool noCommit)
        {
            if(!FlexibleDevices.TryGetValue(Convert.ToHexString(server.Device),out var device)||device.Routes.Length==0||
                device.Versions.Length!=server.Handles.Length)return null;
            // Use the explicitly confirmed TLS data routes. Loose coupling has
            // a separate per-layout identity, with no authentication downgrade.
            bool hasGlobalState=server.State.AsSpan(4).IndexOfAnyExcept((byte)0)>=0;
            int index=!hasGlobalState?-1:Array.FindIndex(device.Versions,version=>version.Major==4&&version.Minor is 1 or 2&&
                version.Tight&&version.Minor==metadata.minor&&(writing?version.WriteSize:version.ReadSize)>0);
            if(index<0&&hasGlobalState)index=Array.FindIndex(device.Versions,version=>version.Major==4&&version.Minor is 1 or 2&&
                version.Tight&&(writing?version.WriteSize:version.ReadSize)>0);
            bool loose=false;uint uid=0,gid=0;
            if(index<0&&options.Loose&&options.Kerberos==null&&server.State.All(value=>value==0)&&
                SyntheticId(server.User,out uid)&&SyntheticId(server.Group,out gid))
            {
                index=Array.FindIndex(device.Versions,version=>!version.Tight&&
                    (version.Major==3&&version.Minor==0||version.Major==4&&version.Minor<=2)&&
                    (writing?version.WriteSize:version.ReadSize)>0);
                loose=index>=0;
            }
            if(index<0||!loose&&!hasGlobalState)return null;
            var selected=device.Versions[index];
            if(selected.Major==3&&server.Handles[index].Length>64)return null;
            int maximum=(int)Math.Min((uint)MaximumBlock,writing?selected.WriteSize:selected.ReadSize);
            return new(offset,count,(ulong)offset,server.Handles[index],device.Routes,false,server.State,
                selected.Minor,maximum,server.Device,noCommit,Major:selected.Major,Loose:loose,Uid:uid,Gid:gid);
        }

        private static bool SyntheticId(string value,out uint id)
        {
            return uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out id)&&id!=0&&id!=uint.MaxValue&&
                value==id.ToString(CultureInfo.InvariantCulture);
        }

        private void RecordFlexError(LayoutRange range,Exception error,uint operation)
        {
            if(Type!=FlexLayout||range.Device==null||range.State==null||flexErrors.Count>=64)return;
            uint status=error is NfsStatusException nfs?nfs.Status:error is System.Net.Sockets.SocketException?6U:5U;
            if(range.Major==3&&status==10002)status=5; // NFS3ERR_NOT_SYNC has no NFSv4 equivalent.
            Interlocked.Exchange(ref flexHadError,1);
            flexErrors.Enqueue(new((ulong)range.Offset,(ulong)range.Count,State,range.Device,status,operation));
        }

        internal byte[] FlexReturnBody()
        {
            var errors=flexErrors.ToArray();
            var body=new XdrWriter().UInt((uint)errors.Length);
            foreach(var item in errors)
                body.ULong(item.Offset).ULong(item.Length).Fixed(item.State).UInt(1).Fixed(item.Device).UInt(item.Status).UInt(item.Operation);
            var statistics=FlexSnapshots();body.UInt((uint)statistics.Length);
            foreach(var item in statistics)body.Raw(FlexStatPrefix(item)).Raw(FlexLayoutUpdate(item));
            return body.Bytes();
        }
        internal bool PreferFreshLayout=>FlexibleSegments.Any(segment=>(segment.Flags&FlexNoMdsIo)!=0)||Volatile.Read(ref flexHadError)!=0;
    }
}
