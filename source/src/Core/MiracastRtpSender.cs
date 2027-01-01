using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal sealed class MiracastRtpSender:IDisposable
{
    private const int Ts=188,PacketsPerDatagram=7;
    private readonly Socket media;
    private readonly Socket? reports;
    private readonly int[] continuity=Enumerable.Repeat(-1,8192).ToArray();
    private readonly ushort initialSequence=BinaryPrimitives.ReadUInt16BigEndian(RandomNumberGenerator.GetBytes(2));
    private readonly uint initialStamp=BinaryPrimitives.ReadUInt32BigEndian(RandomNumberGenerator.GetBytes(4));
    private readonly uint source=BinaryPrimitives.ReadUInt32BigEndian(RandomNumberGenerator.GetBytes(4));
    private readonly Func<byte[],byte[]>? protect;
    private readonly Stopwatch clock=Stopwatch.StartNew();
    private readonly byte[] packet=new byte[12+Ts*PacketsPerDatagram];
    private int used,requestKey=1,paused;
    private ushort sequence;
    private byte[]? pat,pmt;
    private long packets,bytes,videoUnits,lastReport;
    private bool marker=true;
    internal int Port=>((IPEndPoint)media.LocalEndPoint!).Port;
    internal int ReportPort=>reports==null?0:((IPEndPoint)reports.LocalEndPoint!).Port;
    internal long Packets=>Interlocked.Read(ref packets);
    internal long Bytes=>Interlocked.Read(ref bytes);
    internal long VideoUnits=>Interlocked.Read(ref videoUnits);
    internal bool Paused=>Volatile.Read(ref paused)!=0;
    internal MiracastRtpSender(LocalLink link,IPAddress receiver,WfdSourceSelection selected,Func<byte[],byte[]>? protect=null)
    {
        this.protect=protect;sequence=initialSequence;
        Socket? m=null,r=null;
        for(int attempt=0;attempt<20;attempt++)
        {
            try
            {
                int port=RandomNumberGenerator.GetInt32(20000,60000)&~1;
                m=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);m.Bind(new IPEndPoint(link.Address,port));
                if(selected.RtcpPort!=0){r=link.NewSocket(SocketType.Dgram,ProtocolType.Udp);r.Bind(new IPEndPoint(link.Address,port+1));}
                break;
            }
            catch(SocketException error)when(error.SocketErrorCode==SocketError.AddressAlreadyInUse&&attempt<19)
            {m?.Dispose();r?.Dispose();m=r=null;}
            catch{m?.Dispose();r?.Dispose();throw;}
        }
        if(m==null)throw new IOException(I18n.Diagnostic("Miracast-RTP port is not available.", "bb7aba4d0f59"));
        try
        {
            m.Connect(new IPEndPoint(link.Peer(receiver.ToString()),selected.RtpPort));
            if(r!=null)r.Connect(new IPEndPoint(link.Peer(receiver.ToString()),selected.RtcpPort));
            media=m;reports=r;
        }
        catch{m.Dispose();r?.Dispose();throw;}
    }
    internal string Transport(WfdSourceSelection selected)
    {
        string client=selected.RtpPort.ToString(CultureInfo.InvariantCulture)+(selected.RtcpPort==0?"":"-"+selected.RtcpPort.ToString(CultureInfo.InvariantCulture));
        string server=Port.ToString(CultureInfo.InvariantCulture)+(ReportPort==0?"":"-"+ReportPort.ToString(CultureInfo.InvariantCulture));
        return "RTP/AVP/UDP;unicast;client_port="+client+";server_port="+server+";ssrc="+source.ToString("X8",CultureInfo.InvariantCulture);
    }
    internal void Pause(bool value)
    {
        if(value)Volatile.Write(ref paused,1);
        else if(Interlocked.Exchange(ref paused,0)!=0)Interlocked.Exchange(ref requestKey,1);
    }
    internal void RequestKeyframe()=>Interlocked.Exchange(ref requestKey,1);
    private uint Timestamp()=>unchecked(initialStamp+(uint)(clock.ElapsedTicks*90000/Stopwatch.Frequency));
    private void CopyPacket(byte[] ts)
    {
        int pid=((ts[1]&31)<<8)|ts[2],mode=(ts[3]>>4)&3;
        int counter=continuity[pid];
        if(mode is 1 or 3)counter=(counter+1)&15;
        else if(counter<0)counter=0;
        continuity[pid]=counter;ts[3]=(byte)((ts[3]&0xf0)|counter);
        ts.CopyTo(packet,12+used);used+=Ts;
    }
    private async Task Flush(CancellationToken token)
    {
        if(used==0)return;
        uint stamp=Timestamp();
        packet[0]=0x80;packet[1]=(byte)(33|(marker?0x80:0));marker=false;
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2),sequence++);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4),stamp);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8),source);
        var output=packet.AsMemory(0,12+used);
        int sent=protect==null?await media.SendAsync(output,SocketFlags.None,token).ConfigureAwait(false):
            await media.SendAsync(protect(output.ToArray()).AsMemory(),SocketFlags.None,token).ConfigureAwait(false);
        if(sent<=0)throw new IOException(I18n.Diagnostic("Miracast RTP package could not be sent.", "18361f5010d7"));
        Interlocked.Increment(ref packets);Interlocked.Add(ref bytes,used);used=0;
        long now=Environment.TickCount64;
        if(reports!=null&&protect==null&&now-lastReport>=1000)
        {
            // Compound SR + SDES with a session-specific CNAME.
            byte[] cname=System.Text.Encoding.ASCII.GetBytes("mtdl-"+source.ToString("x8",CultureInfo.InvariantCulture));
            int sdesLength=(4+4+2+cname.Length+1+3)&~3;
            byte[] report=new byte[28+sdesLength];report[0]=0x80;report[1]=200;report[3]=6;
            BinaryPrimitives.WriteUInt32BigEndian(report.AsSpan(4),source);
            AirPlayTiming.WriteTimestamp(report.AsSpan(8),DateTimeOffset.UtcNow);
            BinaryPrimitives.WriteUInt32BigEndian(report.AsSpan(16),stamp);
            BinaryPrimitives.WriteUInt32BigEndian(report.AsSpan(20),(uint)Packets);
            BinaryPrimitives.WriteUInt32BigEndian(report.AsSpan(24),(uint)Bytes);
            report[28]=0x81;report[29]=202;
            BinaryPrimitives.WriteUInt16BigEndian(report.AsSpan(30),(ushort)(sdesLength/4-1));
            BinaryPrimitives.WriteUInt32BigEndian(report.AsSpan(32),source);
            report[36]=1;report[37]=(byte)cname.Length;cname.CopyTo(report,38);
            await reports.SendAsync(report.AsMemory(),SocketFlags.None,token).ConfigureAwait(false);lastReport=now;
        }
    }
    internal async Task Run(Stream input,Func<bool> allowed,CancellationToken token)
    {
        var ts=new byte[Ts];bool waiting=true;
        while(allowed())
        {
            await input.ReadExactlyAsync(ts,token).ConfigureAwait(false);
            if(ts[0]!=0x47||(ts[1]&0x80)!=0||(ts[3]&0xc0)!=0)throw new IOException(I18n.Diagnostic("Invalid transport packages of the Miracast encoder.", "be781ad247fc"));
            int pid=((ts[1]&31)<<8)|ts[2],mode=(ts[3]>>4)&3;
            if(mode==0||(mode is 2 or 3)&&ts[4]>183)throw new IOException(I18n.Diagnostic("Invalid MPEG-TS header.", "52755fa2c623"));
            bool start=(ts[1]&0x40)!=0;
            bool key=pid==256&&start&&mode==3&&ts[4]>0&&(ts[5]&0x40)!=0;
            if(start&&pid==0)pat=ts.ToArray();
            if(start&&pid==4096)pmt=ts.ToArray();
            if(pid==256&&start)Interlocked.Increment(ref videoUnits);
            if(Paused){waiting=true;used=0;continue;}
            if(Interlocked.Exchange(ref requestKey,0)!=0){waiting=true;used=0;}
            if(waiting)
            {
                if(!key||pat==null||pmt==null)continue;
                CopyPacket(pat.ToArray());CopyPacket(pmt.ToArray());
                waiting=false;marker=true;
            }
            CopyPacket(ts);
            if(used==PacketsPerDatagram*Ts)await Flush(token).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
    }
    public void Dispose(){media.Dispose();reports?.Dispose();}
}
