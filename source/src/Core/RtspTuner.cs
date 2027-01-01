using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

internal static class RtspTuner
{
    private sealed record Message(int Channel,byte[]? Packet,int Status,Dictionary<string,string>? Headers);

    // The single, explicitly configured private endpoint is the only target.
    internal static async Task Receive(Uri address,IPEndPoint endpoint,bool useUdp,
        Func<ReadOnlyMemory<byte>,ValueTask> write,Action readyToPlay,Action<int> packetGaps,
        Action ensureAllowed,CancellationToken token)
    {
        OfflineTestGuard.RequireLive("RTSP-Tuner");
        ensureAllowed();
        using var socket=new TcpClient(AddressFamily.InterNetwork);
        using(var connect=CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            connect.CancelAfter(TimeSpan.FromSeconds(10));
            await socket.ConnectAsync(endpoint.Address,endpoint.Port,connect.Token).ConfigureAwait(false);
        }
        using var stream=socket.GetStream();
        using var udp=useUdp?UdpPair.Bind(((IPEndPoint)socket.Client.LocalEndPoint!).Address):null;
        int sequence=0;
        string? session=null;
        Uri control=address;
        int channel=0;
        TimeSpan keepAlive=TimeSpan.FromSeconds(20);

        async Task<int> Send(string method,Uri target,CancellationToken ct,string extra="")
        {
            int number=++sequence;
            string text=$"{method} {target.AbsoluteUri} RTSP/1.0\r\nCSeq: {number}\r\n"+
                (session==null?"":$"Session: {session}\r\n")+extra+"\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(text),ct).ConfigureAwait(false);
            return number;
        }
        async Task<Dictionary<string,string>> Request(string method,Uri target,string extra="")
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            int expected=await Send(method,target,timeout.Token,extra).ConfigureAwait(false);
            for(int n=0;n<32;n++)
            {
                var answer=await Read(stream,timeout.Token).ConfigureAwait(false);
                if(answer.Packet!=null)continue;
                return Reply(answer,expected);
            }
            throw new IOException(I18n.Diagnostic("The tuner did not confirm the RTSP request.", "1bbe1e688145"));
        }
        try
        {
            string requestedTransport=udp==null?"RTP/AVP/TCP;unicast;interleaved=0-1":
                $"RTP/AVP;unicast;client_port={udp.Port}-{udp.Port+1}";
            var setup=await Request("SETUP",address,"Transport: "+requestedTransport+"\r\n").ConfigureAwait(false);
            var fields=(setup.GetValueOrDefault("Session")??"").Split(';',StringSplitOptions.TrimEntries);
            session=fields[0];
            if(session.Length is 0 or >128 || session.Any(c=>c is <'!' or >'~' or ';'))
            {
                session=null;
                throw new IOException(I18n.Diagnostic("The tuner did not provide a valid session identifier.", "018f93f0ee72"));
            }
            foreach(var field in fields.Skip(1))
                if(field.StartsWith("timeout=",StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(field[8..],NumberStyles.None,CultureInfo.InvariantCulture,out int seconds) && seconds>0)
                    keepAlive=TimeSpan.FromSeconds(Math.Clamp(seconds/2d,1,20));
            var transport=setup.GetValueOrDefault("Transport")??"";
            if(udp!=null)udp.Configure(transport,endpoint.Address);
            else
            {
                var match=Regex.Match(transport,@"(?i)(?:^|;)\s*interleaved=(\d{1,3})-(\d{1,3})(?:;|$)");
                if(!transport.Contains("RTP/AVP/TCP",StringComparison.OrdinalIgnoreCase) || !match.Success ||
                    !int.TryParse(match.Groups[1].Value,out channel) || channel>254 ||
                    !int.TryParse(match.Groups[2].Value,out int rtcp) || rtcp!=channel+1)
                    throw new IOException(I18n.Diagnostic("The tuner does not offer RTP reception over the existing TCP session.", "90de1048c6a7"));
            }
            if(uint.TryParse(setup.GetValueOrDefault("com.ses.streamID"),NumberStyles.None,CultureInfo.InvariantCulture,out uint streamId))
                control=new UriBuilder(address){Path="/stream="+streamId.ToString(CultureInfo.InvariantCulture),Query=""}.Uri;
            await Request("PLAY",control).ConfigureAwait(false);
            if(udp!=null)
            {
                await ReceiveUdp(stream,udp,keepAlive,ct=>Send("OPTIONS",control,ct),write,readyToPlay,packetGaps,
                    ensureAllowed,token).ConfigureAwait(false);
                return;
            }
            var next=DateTimeOffset.UtcNow+keepAlive;
            int? pending=null;
            DateTimeOffset pendingUntil=default;
            ushort? lastSequence=null;
            uint? source=null;
            bool ready=false;
            while(true)
            {
                token.ThrowIfCancellationRequested();
                var now=DateTimeOffset.UtcNow;
                if(pending!=null && now>=pendingUntil)throw new IOException(I18n.Diagnostic("The sign of life of the tuner has failed.", "fd5de111f5e2"));
                if(now>=next && pending==null)
                {
                    ensureAllowed();
                    pending=await Send("OPTIONS",control,token).ConfigureAwait(false);
                    pendingUntil=now.AddSeconds(10);
                    next=now+keepAlive;
                }
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                var frame=await Read(stream,timeout.Token).ConfigureAwait(false);
                if(frame.Packet==null)
                {
                    if(pending==null)throw new IOException(I18n.Diagnostic("Unexpected RTSP response.", "8e55e95d42dd"));
                    Reply(frame,pending.Value);
                    pending=null;
                    continue;
                }
                if(frame.Channel!=channel)continue;
                var data=Payload(frame.Packet,out ushort current,out uint ssrc);
                if(source!=ssrc){source=ssrc;lastSequence=null;}
                if(lastSequence is ushort last)
                {
                    int step=(ushort)(current-last);
                    if(step==0 || step>32768)continue;
                    if(step>1)packetGaps(step-1);
                }
                lastSequence=current;
                if(!ready){readyToPlay();ready=true;}
                await write(data).ConfigureAwait(false);
            }
        }
        finally
        {
            if(session!=null)
            {
                try
                {
                    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    await Send("TEARDOWN",control,timeout.Token).ConfigureAwait(false);
                }
                catch(Exception e) when(e is IOException or SocketException or OperationCanceledException or ObjectDisposedException){}
            }
        }
    }

    private sealed class UdpPair(UdpClient rtp,UdpClient rtcp,IPAddress local):IDisposable
    {
        private IPAddress? sender;
        private int? senderPort;
        internal int Port=>((IPEndPoint)rtp.Client.LocalEndPoint!).Port;
        internal static UdpPair Bind(IPAddress local)
        {
            for(int attempt=0;attempt<16;attempt++)
            {
                OfflineTestGuard.RequireLive();
                var first=new UdpClient(AddressFamily.InterNetwork);
                UdpClient? second=null;
                try
                {
                    first.Client.ExclusiveAddressUse=true;
                    first.Client.Bind(new IPEndPoint(local,0));
                    int port=((IPEndPoint)first.Client.LocalEndPoint!).Port;
                    if(port%2!=0 || port==65535){first.Dispose();continue;}
                    OfflineTestGuard.RequireLive();
                    second=new UdpClient(AddressFamily.InterNetwork);
                    second.Client.ExclusiveAddressUse=true;
                    second.Client.Bind(new IPEndPoint(local,port+1));
                    return new(first,second,local);
                }
                catch(SocketException){first.Dispose();second?.Dispose();}
            }
            throw new IOException(I18n.Diagnostic("For the tuner, no local RTP/RTCP port pair could be opened.", "a9286aea282a"));
        }
        internal void Configure(string header,IPAddress approved)
        {
            string[] values=header.Split(';',StringSplitOptions.TrimEntries);
            if(values.Length==0 || !(values[0].Equals("RTP/AVP",StringComparison.OrdinalIgnoreCase) ||
                values[0].Equals("RTP/AVP/UDP",StringComparison.OrdinalIgnoreCase)) ||
                !values.Any(x=>x.Equals("unicast",StringComparison.OrdinalIgnoreCase)))
                throw new IOException(I18n.Diagnostic("The tuner does not offer UDP unicast reception.", "87f1c24956cc"));
            string? Field(string key)
            {
                var value=values.Skip(1).FirstOrDefault(x=>x.StartsWith(key+"=",StringComparison.OrdinalIgnoreCase));
                return value==null?null:value[(key.Length+1)..].Trim('"');
            }
            if(Field("source") is {} source && (!IPAddress.TryParse(source,out var ip) || !ip.Equals(approved)) ||
                Field("destination") is {} target && (!IPAddress.TryParse(target,out var dest) || !dest.Equals(local)))
                throw new IOException(I18n.Diagnostic("The tuner has announced a different RTP address.", "c1e238047073"));
            if(Field("client_port") is string ports && ports!=$"{Port}-{Port+1}")
                throw new IOException(I18n.Diagnostic("The tuner has announced other reception ports.", "6c069156e778"));
            if(Field("server_port") is string server)
            {
                if(!int.TryParse(server.Split('-')[0],NumberStyles.None,CultureInfo.InvariantCulture,out int port) || port is <1 or >65535)
                    throw new IOException(I18n.Diagnostic("Invalid RTP sender port.", "39816ffb0f6f"));
                senderPort=port;
            }
            sender=approved;
        }
        internal Task<UdpReceiveResult> Read(CancellationToken token)=>rtp.ReceiveAsync(token).AsTask();
        internal bool Accept(IPEndPoint remote)=>sender!=null && sender.Equals(remote.Address) &&
            (senderPort==null || senderPort==remote.Port);
        internal void Pin(IPEndPoint remote)=>senderPort??=remote.Port;
        public void Dispose(){rtp.Dispose();rtcp.Dispose();}
    }

    private static async Task ReceiveUdp(Stream control,UdpPair udp,TimeSpan keepAlive,
        Func<CancellationToken,Task<int>> ping,Func<ReadOnlyMemory<byte>,ValueTask> write,Action readyToPlay,
        Action<int> packetGaps,Action ensureAllowed,CancellationToken token)
    {
        using var session=CancellationTokenSource.CreateLinkedTokenSource(token);
        var ct=session.Token;
        var packet=udp.Read(ct);
        var response=Read(control,ct);
        var tick=Task.Delay(100,ct);
        var next=DateTimeOffset.UtcNow+keepAlive;
        int? pending=null;
        DateTimeOffset pendingUntil=default;
        long lastMedia=Environment.TickCount64;
        long firstGap=0;
        ushort? expected=null;
        uint? source=null;
        bool ready=false;
        var reordered=new Dictionary<ushort,ReadOnlyMemory<byte>>();
        async Task Drain(bool force)
        {
            if(expected==null || reordered.Count==0)return;
            if(!reordered.ContainsKey(expected.Value))
            {
                if(!force)return;
                ushort nearest=reordered.Keys.MinBy(s=>(ushort)(s-expected.Value));
                packetGaps((ushort)(nearest-expected.Value));
                expected=nearest;
            }
            while(reordered.Remove(expected.Value,out var bytes))
            {
                if(!ready){readyToPlay();ready=true;}
                await write(bytes).ConfigureAwait(false);
                expected=(ushort)(expected.Value+1);
            }
            firstGap=reordered.Count==0?0:Environment.TickCount64;
        }
        try
        {
            while(true)
            {
                ct.ThrowIfCancellationRequested();
                var now=DateTimeOffset.UtcNow;
                if(pending!=null && now>=pendingUntil)throw new IOException(I18n.Diagnostic("The sign of life of the tuner has failed.", "fd5de111f5e2"));
                if(now>=next && pending==null)
                {
                    ensureAllowed();
                    using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromSeconds(5));
                    pending=await ping(timeout.Token).ConfigureAwait(false);
                    pendingUntil=now.AddSeconds(10);
                    next=now+keepAlive;
                }
                if(Environment.TickCount64-lastMedia>15000)throw new IOException("No valid RTP signal from the home tuner.");
                await Task.WhenAny(packet,response,tick).ConfigureAwait(false);
                if(response.IsCompleted)
                {
                    var message=await response.ConfigureAwait(false);
                    if(message.Packet!=null || pending==null)throw new IOException(I18n.Diagnostic("Unexpected RTSP response.", "8e55e95d42dd"));
                    Reply(message,pending.Value);
                    pending=null;
                    response=Read(control,ct);
                }
                if(packet.IsCompleted)
                {
                    var received=await packet.ConfigureAwait(false);
                    packet=udp.Read(ct);
                    if(udp.Accept(received.RemoteEndPoint))
                    {
                        ReadOnlyMemory<byte> data;
                        ushort sequence;
                        uint ssrc;
                        try{data=Payload(received.Buffer,out sequence,out ssrc);}
                        catch(IOException){continue;}
                        if(source!=null && source!=ssrc)continue;
                        udp.Pin(received.RemoteEndPoint);
                        source=ssrc;
                        expected??=sequence;
                        lastMedia=Environment.TickCount64;
                        if((ushort)(sequence-expected.Value)<32768)
                        {
                            reordered.TryAdd(sequence,data);
                            if(firstGap==0)firstGap=Environment.TickCount64;
                            if(reordered.ContainsKey(expected.Value))await Drain(false).ConfigureAwait(false);
                        }
                    }
                }
                if(tick.IsCompleted)tick=Task.Delay(100,ct);
                if(reordered.Count>=32 || firstGap!=0 && Environment.TickCount64-firstGap>=100)
                    await Drain(true).ConfigureAwait(false);
            }
        }
        finally
        {
            session.Cancel();
            try{await Task.WhenAll(packet,response,tick).ConfigureAwait(false);}
            catch(Exception e) when(e is OperationCanceledException or IOException or SocketException or ObjectDisposedException){}
        }
    }

    private static Dictionary<string,string> Reply(Message answer,int expected)
    {
        if(answer.Status!=200 || answer.Headers==null ||
            !int.TryParse(answer.Headers.GetValueOrDefault("CSeq"),NumberStyles.None,CultureInfo.InvariantCulture,out int actual) ||
            actual!=expected)
            throw new IOException($"{I18n.Diagnostic("RTSP request failed (status)", "948f85a7d817")} {answer.Status}).");
        return answer.Headers;
    }

    private static async Task<Message> Read(Stream stream,CancellationToken token)
    {
        byte[] head=new byte[4];
        await stream.ReadExactlyAsync(head.AsMemory(0,1),token).ConfigureAwait(false);
        if(head[0]=='$')
        {
            await stream.ReadExactlyAsync(head.AsMemory(1),token).ConfigureAwait(false);
            int length=BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(2));
            byte[] packet=new byte[length];
            await stream.ReadExactlyAsync(packet,token).ConfigureAwait(false);
            return new(head[1],packet,0,null);
        }
        using var header=new MemoryStream();
        header.WriteByte(head[0]);
        uint tail=head[0];
        while(tail!=0x0d0a0d0a)
        {
            if(header.Length>=16384)throw new IOException(I18n.Diagnostic("RTSP response head too large.", "8f105e4b703b"));
            await stream.ReadExactlyAsync(head.AsMemory(0,1),token).ConfigureAwait(false);
            header.WriteByte(head[0]);
            tail=(tail<<8)|head[0];
        }
        var lines=Encoding.ASCII.GetString(header.ToArray()).Split("\r\n",StringSplitOptions.RemoveEmptyEntries);
        if(lines.Length==0)throw new IOException(I18n.Diagnostic("Empty RTSP response.", "aaa2527becf3"));
        var status=lines[0].Split(' ',3,StringSplitOptions.RemoveEmptyEntries);
        if(status.Length<2 || status[0]!="RTSP/1.0" || !int.TryParse(status[1],out int code))
            throw new IOException(I18n.Diagnostic("Invalid RTSP response.", "166fa8f5776c"));
        var fields=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var line in lines.Skip(1))
        {
            int colon=line.IndexOf(':');
            if(colon<=0)throw new IOException(I18n.Diagnostic("Invalid RTSP response head.", "7e3d2d7331f2"));
            string key=line[..colon].Trim(),value=line[(colon+1)..].Trim();
            if(!fields.TryAdd(key,value) && key is not ("Public" or "Allow"))
                throw new IOException(I18n.Diagnostic("Duplicate RTSP response.", "4e3babb388a1"));
        }
        if(fields.TryGetValue("Content-Length",out var size))
        {
            if(!int.TryParse(size,NumberStyles.None,CultureInfo.InvariantCulture,out int length) || length is <0 or >65536)
                throw new IOException(I18n.Diagnostic("Invalid RTSP response length.", "830d3b1feff9"));
            await stream.ReadExactlyAsync(new byte[length],token).ConfigureAwait(false);
        }
        return new(-1,null,code,fields);
    }

    internal static ReadOnlyMemory<byte> Payload(byte[] packet,out ushort sequence,out uint source)
    {
        if(packet.Length<12 || packet[0]>>6!=2)
            throw new IOException(I18n.Diagnostic("Invalid RTP package.", "6e8c8e1460c8"));
        sequence=BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(2));
        source=BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(8));
        int offset=12+4*(packet[0]&15);
        if(offset>packet.Length)throw new IOException(I18n.Diagnostic("Incomplete RTP head.", "a5b6a1e51f60"));
        if((packet[0]&16)!=0)
        {
            if(offset+4>packet.Length)throw new IOException(I18n.Diagnostic("Incomplete RTP extension.", "eb7cbd1bd903"));
            offset+=4+4*BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(offset+2));
        }
        int padding=(packet[0]&32)!=0?packet[^1]:0;
        if((packet[0]&32)!=0 && padding==0)throw new IOException(I18n.Diagnostic("Invalid RTP filling bytes.", "cd2470a810de"));
        int length=packet.Length-offset-padding;
        if(length<=0 || length%188!=0)throw new IOException(I18n.Diagnostic("RTP does not contain a complete MPEG-TS data block.", "3dc307a75896"));
        for(int i=offset;i<offset+length;i+=188)
            if(packet[i]!=0x47)throw new IOException(I18n.Diagnostic("MPEG-TS synchronization lost.", "bf28c3ca625c"));
        return packet.AsMemory(offset,length);
    }
}
