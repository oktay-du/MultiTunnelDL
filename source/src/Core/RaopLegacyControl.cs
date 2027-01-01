using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

internal sealed class RaopLegacyControl:IDisposable
{
    internal sealed record SetupResult(int AudioPort,int ControlPort,int LatencyFrames);
    private sealed class Digest
    {
        private static readonly Regex Parameter=new("\\G\\s*(?<name>[a-zA-Z][a-zA-Z0-9_-]*)\\s*=\\s*(?:\"(?<string>(?:\\\\.|[^\"\\\\])*)\"|(?<token>[^,\\s]+))\\s*(?:,|$)",
            RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
        private readonly string user,password,realm,nonce,algorithm;
        private readonly string? opaque;
        private readonly bool qop;
        private uint count;
        internal Digest(string challenge,string user,string password)
        {
            if(!challenge.StartsWith("Digest ",StringComparison.OrdinalIgnoreCase)||challenge.Length>4096)
                throw new IOException(I18n.Diagnostic("The older AirPlay device requires an unknown authentication.", "56301cf4c303"));
            var values=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            string text=challenge[7..];int offset=0;
            while(offset<text.Length)
            {
                var match=Parameter.Match(text,offset);
                if(!match.Success||!values.TryAdd(match.Groups["name"].Value,match.Groups["string"].Success?
                    Regex.Replace(match.Groups["string"].Value,@"\\(.)","$1"):match.Groups["token"].Value))
                    throw new IOException(I18n.Diagnostic("Invalid RAOP digest requirement.", "4377d3dd3487"));
                offset+=match.Length;
            }
            realm=values.GetValueOrDefault("realm")??throw new IOException(I18n.Diagnostic("RAOP login area missing.", "6bc169104b44"));
            nonce=values.GetValueOrDefault("nonce")??throw new IOException(I18n.Diagnostic("RAOP registration number is missing.", "ad7f4744dd3c"));
            algorithm=values.GetValueOrDefault("algorithm","MD5").ToUpperInvariant();
            opaque=values.GetValueOrDefault("opaque");this.user=user;this.password=password;
            string? quality=values.GetValueOrDefault("qop");
            qop=quality!=null;
            if(nonce.Length is <1 or >512||realm.Length>512||algorithm is not ("MD5" or "MD5-SESS")||
                quality!=null&&!quality.Split(',').Any(item=>item.Trim().Equals("auth",StringComparison.OrdinalIgnoreCase)))
                throw new IOException(I18n.Diagnostic("RAOP digest method not supported.", "bcdf125c0cd6"));
        }
        private static string Quote(string value)=>"\""+value.Replace("\\","\\\\",StringComparison.Ordinal).Replace("\"","\\\"",StringComparison.Ordinal)+"\"";
        private static string Hash(string text)=>Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(text)));
        internal string Authorization(string method,string target)
        {
            string cnonce=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12)),nc=checked(++count).ToString("x8",CultureInfo.InvariantCulture);
            string ha1=Hash(user+":"+realm+":"+password),ha2=Hash(method+":"+target);
            if(algorithm=="MD5-SESS")ha1=Hash(ha1+":"+nonce+":"+cnonce);
            string response=Hash(qop?ha1+":"+nonce+":"+nc+":"+cnonce+":auth:"+ha2:ha1+":"+nonce+":"+ha2);
            string header="Digest username="+Quote(user)+", realm="+Quote(realm)+", nonce="+Quote(nonce)+", uri="+Quote(target)+
                ", response="+Quote(response)+", algorithm="+algorithm;
            if(opaque!=null)header+=", opaque="+Quote(opaque);
            if(qop)header+=", qop=auth, nc="+nc+", cnonce="+Quote(cnonce);
            else if(algorithm=="MD5-SESS")header+=", cnonce="+Quote(cnonce);
            return header;
        }
    }
    private readonly AirPlayHapTransport control;
    private readonly Service service;
    private readonly uint sessionId=(uint)RandomNumberGenerator.GetInt32(1,int.MaxValue);
    private readonly string target;
    private Digest? digest;
    private RaopLegacyControl(AirPlayHapTransport control,Service service)
    {this.control=control;this.service=service;target="rtsp://"+control.LocalAddress+"/"+sessionId;}
    internal static async Task<RaopLegacyControl> Open(Service service,LocalLink link,CancellationToken token)
    {
        if(service.Kind!="raop"||link.IsIpv6)throw new FormatException(I18n.Diagnostic("Select an older private RAOP device.", "8c8273405e98"));
        var address=AirPlayRenderer.Address(service.Url);
        _=link.Peer(address.IdnHost);
        var transport=await AirPlayHapTransport.Connect(address,token,link.Address,new(link.View.Address,link.View.Id)).ConfigureAwait(false);
        return new(transport,service);
    }
    private async Task<AirPlayHapTransport.LegacyReply> Send(string method,CancellationToken token,
        Dictionary<string,string>? fields=null,byte[]? body=null,string? contentType=null,bool optional=false)
    {
        string uri=method=="OPTIONS"?"*":target;
        var headers=fields==null?new Dictionary<string,string>():new Dictionary<string,string>(fields,StringComparer.OrdinalIgnoreCase);
        if(digest!=null)headers["Authorization"]=digest.Authorization(method,uri);
        var reply=await control.LegacyExchange(method,uri,headers,token,body,contentType).ConfigureAwait(false);
        if(reply.Status==401)
        {
            if(service.Secret.Length==0)throw new IOException(I18n.Diagnostic("The RAOP device requires a password.", "126239639a71"));
            string user=service.User.Length==0?"iTunes":service.User;
            digest=new Digest(reply.Headers.GetValueOrDefault("WWW-Authenticate")??"",user,service.Secret);
            headers["Authorization"]=digest.Authorization(method,uri);
            reply=await control.LegacyExchange(method,uri,headers,token,body,contentType).ConfigureAwait(false);
        }
        if(reply.Status is 401 or 403)throw new IOException(I18n.Diagnostic("The RAOP device has refused registration or audio art.", "ecc391942bbd"));
        if(reply.Status is >=200 and <300||optional&&reply.Status is 404 or 405 or 501)return reply;
        throw new AirPlayResponseException(reply.Status);
    }
    internal Task<AirPlayHapTransport.LegacyReply> Options(CancellationToken token)=>Send("OPTIONS",token);
    internal async Task<SetupResult> Setup(RaopLegacyCodec codec,int localControl,int localTiming,ushort sequence,uint timestamp,CancellationToken token)
    {
        await Options(token).ConfigureAwait(false);
        var challenge=new Dictionary<string,string>();
        if(codec.Challenge!=null)challenge["Apple-Challenge"]=Convert.ToBase64String(codec.Challenge).TrimEnd('=');
        var announced=await Send("ANNOUNCE",token,challenge,Encoding.ASCII.GetBytes(codec.Sdp(control.LocalAddress,control.PeerAddress,sessionId)),
            "application/sdp").ConfigureAwait(false);
        codec.VerifyChallenge(announced.Headers.GetValueOrDefault("Apple-Response"),control.PeerAddress);
        string transport="RTP/AVP/UDP;unicast;mode=record;control_port="+localControl+";timing_port="+localTiming;
        var setup=await Send("SETUP",token,new Dictionary<string,string>{{"Transport",transport}}).ConfigureAwait(false);
        if(!control.LegacyHasSession||!setup.Headers.TryGetValue("Transport",out string? selected)||selected.Length>4096)
            throw new IOException(I18n.Diagnostic("The RAOP receiver does not report a UDP session.", "3afe02a5d5e0"));
        string[] segments=selected.Split(';',StringSplitOptions.TrimEntries);
        if(segments.Length==0||!segments[0].Equals("RTP/AVP/UDP",StringComparison.OrdinalIgnoreCase)&&
            !segments[0].Equals("RTP/AVP",StringComparison.OrdinalIgnoreCase)||segments.Contains("multicast",StringComparer.OrdinalIgnoreCase))
            throw new IOException(I18n.Diagnostic("The RAOP receiver does not use an allowed RTP-UDP transport.", "f9268dbc483a"));
        var parameters=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(string segment in segments.Skip(1))
        {
            int equal=segment.IndexOf('=');
            if(equal>0&&!parameters.TryAdd(segment[..equal].Trim(),segment[(equal+1)..].Trim()))
                throw new IOException(I18n.Diagnostic("Duplicate RAOP transport information.", "a8fc6ec7e739"));
        }
        int Port(string name)=>parameters.TryGetValue(name,out var value)&&int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int port)&&
            port is >=1 and <=65535?port:throw new IOException(I18n.Diagnostic("Invalid RAOP UDP port.", "4d8469f8e9c8"));
        int audio=Port("server_port"),feedback=Port("control_port");
        if(audio==feedback)throw new IOException(I18n.Diagnostic("RAOP audio and control ports must be separate.", "93a018b4f044"));
        var record=await Send("RECORD",token,StartHeaders(sequence,timestamp,true)).ConfigureAwait(false);
        int latency=int.TryParse(record.Headers.GetValueOrDefault("Audio-Latency"),NumberStyles.None,CultureInfo.InvariantCulture,out int frames)&&
            frames is >=11025 and <=176400?frames:88200;
        return new(audio,feedback,latency);
    }
    private static Dictionary<string,string> StartHeaders(ushort sequence,uint timestamp,bool record)
    {
        var fields=new Dictionary<string,string>{{"RTP-Info",FormattableString.Invariant($"seq={sequence};rtptime={timestamp}")}};
        if(record)fields["Range"]="npt=0-";
        return fields;
    }
    internal async Task Request(string method,CancellationToken token,byte[]? body=null,string contentType="text/parameters",
        (ushort Sequence,uint Timestamp)? start=null)
    {
        Dictionary<string,string>? fields=start is {} position?StartHeaders(position.Sequence,position.Timestamp,false):null;
        _=await Send(method,token,fields,body,body!=null?contentType:null,optional:method=="TEARDOWN").ConfigureAwait(false);
    }
    internal static async Task<TheaterPage> List(Service service,CancellationToken token)
    {
        if(service.TheaterBinding==null)throw new FormatException(I18n.Diagnostic("For the older RAOP device, store a private home network adapter.", "5f5b02bdf3e9"));
        var link=LocalTheaterTransport.Link(AirPlayRenderer.Address(service.Url),service.TheaterBinding)!;
        using var reader=await Open(service,link,token).ConfigureAwait(false);
        var response=await reader.Options(token).ConfigureAwait(false);
        var methods=response.Headers.GetValueOrDefault("Public","").Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        if(methods.Length>0&&!methods.Contains("ANNOUNCE",StringComparer.OrdinalIgnoreCase))
            throw new IOException(I18n.Diagnostic("The RTSP endpoint selected does not report RAOP audio acceptance.", "bfab2dce3543"));
        return new([new("raop",service.Name,"Ready",["play"],PlaybackMode:"AirPlay 1 / RAOP",ActionsReported:methods.Length>0,
            AcceptsLocal:true,Capabilities:TheaterCapabilities.Unknown("RAOP OPTIONS","AirPlay 1","Audio format and protection are chosen before playback."))],[],"raop");
    }
    public void Dispose()=>control.Dispose();
}
