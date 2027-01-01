using System.Net;
using System.Text;

namespace MultiTunnelDL.Core;

internal sealed record WebRtcMediaTrack(string Kind,string Mid,int Payload,int Channels=0,string? Profile=null)
{
    internal int Clock=>Kind=="video"?90000:48000;
}

internal static class WebRtcMediaSdp
{
    internal sealed record Description(string Fingerprint,WebRtcMediaTrack[] Tracks);
    private sealed record Section(string Kind,int Port,string[] Payloads,List<string> Lines);
    internal static WebRtcMediaTrack[] Defaults(bool video,bool audio)
    {
        var tracks=new List<WebRtcMediaTrack>();
        if(video)tracks.Add(new("video","video",102,Profile:"42e028"));
        if(audio)tracks.Add(new("audio","audio",111,2));
        return tracks.ToArray();
    }
    internal static Description Validate(string sdp,LocalLink link,IPAddress expected,bool remote,bool send,bool video,bool audio)
    {
        if(sdp.Length is <1 or >65536||sdp.Any(c=>char.IsControl(c)&&c is not ('\r' or '\n')))
            throw new FormatException(I18n.Diagnostic("Invalid WebRTC media description.", "d4590966df50"));
        string[] lines=sdp.Split('\n',StringSplitOptions.RemoveEmptyEntries).Select(line=>line.TrimEnd('\r')).ToArray();
        if(lines.Length>512||lines.Any(line=>line.Length>4096))throw new FormatException(I18n.Diagnostic("WebRTC media description is too big.", "597ff7959890"));
        if(lines.Any(line=>line.StartsWith("a=remote-candidates:",StringComparison.OrdinalIgnoreCase)||
            line.StartsWith("a=crypto:",StringComparison.OrdinalIgnoreCase)))throw new FormatException("Unsupported WebRTC media route.");
        bool Matches(IPAddress address)=>remote?link.IsPeer(address,expected):
            address.AddressFamily==link.Family&&address.GetAddressBytes().AsSpan().SequenceEqual(expected.GetAddressBytes());
        var candidates=lines.Where(line=>line.StartsWith("a=candidate:",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(candidates.Length is <1 or >32||candidates.Any(candidate=>!Matches(WebRtcSdp.Candidate(candidate))))
            throw new FormatException(I18n.Diagnostic("WebRTC media candidates are outside the selected address pair.", "b6c105507361"));
        foreach(var line in lines.Where(line=>line.StartsWith("c=",StringComparison.Ordinal)))
        {
            string[] words=line.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            if(words.Length!=3||!IPAddress.TryParse(words[2],out var address)||
                !address.Equals(IPAddress.Any)&&!address.Equals(IPAddress.IPv6Any)&&!Matches(address))
                throw new FormatException(I18n.Diagnostic("WebRTC media description contains another connection address.", "5905a974dbd5"));
        }
        var session=new List<string>();var sections=new List<Section>();Section? current=null;
        foreach(string line in lines)
        {
            if(line.StartsWith("m=",StringComparison.Ordinal))
            {
                string[] fields=line[2..].Split(' ',StringSplitOptions.RemoveEmptyEntries);
                if(fields.Length<4||fields[0] is not ("video" or "audio")||!int.TryParse(fields[1],out int port)||port is <0 or >65535||
                    !fields[2].Equals("UDP/TLS/RTP/SAVPF",StringComparison.OrdinalIgnoreCase))
                    throw new FormatException(I18n.Diagnostic("WebRTC requires encrypted RTP media channels.", "fd30d9a3ac62"));
                current=new(fields[0],port,fields[3..],[]);sections.Add(current);
            }
            else if(current==null)session.Add(line);else current.Lines.Add(line);
        }
        var active=sections.Where(section=>section.Port!=0).ToArray();
        if(sections.Count>2||active.Count(section=>section.Kind=="video")!=(video?1:0)||active.Count(section=>section.Kind=="audio")!=(audio?1:0))
            throw new FormatException(I18n.Diagnostic("WebRTC image and sound channels do not match the selection.", "9f223f0a2b77"));
        var tracks=new List<WebRtcMediaTrack>();var mids=new HashSet<string>(StringComparer.Ordinal);
        foreach(var section in active)
        {
            string mid=Single(section.Lines,"a=mid:")??throw new FormatException(I18n.Diagnostic("WebRTC media channel has no identifier.", "a21deeaf0771"));
            if(mid.Length is <1 or >32||mid.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c is not ('-' or '_'))||!mids.Add(mid))
                throw new FormatException(I18n.Diagnostic("Invalid WebRTC media channel identifier.", "d7243b2ddff8"));
            string direction=section.Lines.FirstOrDefault(IsDirection)??session.FirstOrDefault(IsDirection)??"a=sendrecv";
            bool shouldSend=remote?!send:send;
            if(direction=="a=inactive"||shouldSend&&direction=="a=recvonly"||!shouldSend&&direction=="a=sendonly")
                throw new FormatException(I18n.Diagnostic("WebRTC media direction does not match the release.", "df7b639dbf98"));
            if(!section.Lines.Contains("a=rtcp-mux")&&!session.Contains("a=rtcp-mux"))
                throw new FormatException(I18n.Diagnostic("WebRTC media channel requires RTCP multiplexing.", "4426aa2024e0"));
            if(Single(section.Lines,"a=ice-ufrag:")==null&&Single(session,"a=ice-ufrag:")==null||
                Single(section.Lines,"a=ice-pwd:")==null&&Single(session,"a=ice-pwd:")==null)
                throw new FormatException(I18n.Diagnostic("WebRTC media channel does not have ICE access data.", "5a6a99946256"));
            WebRtcMediaTrack? track=null;
            foreach(string payload in section.Payloads)
            {
                if(!int.TryParse(payload,out int id)||id is <0 or >127)throw new FormatException(I18n.Diagnostic("Invalid WebRTC-RTP payload type.", "3dce76f119bd"));
                string? map=Single(section.Lines,"a=rtpmap:"+id+" ");
                if(section.Kind=="audio"&&map is not null&&map.StartsWith("opus/48000",StringComparison.OrdinalIgnoreCase))
                {
                    string[] parts=map.Split('/');
                    if(parts.Length!=3||parts[2]!="2")continue;
                    track=new("audio",mid,id,2);break;
                }
                if(section.Kind=="video"&&map?.Equals("H264/90000",StringComparison.OrdinalIgnoreCase)==true)
                {
                    string format=Single(section.Lines,"a=fmtp:"+id+" ")??"";
                    var parameters=format.Split(';',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
                        .Select(item=>item.Split('=',2)).Where(item=>item.Length==2)
                        .ToLookup(item=>item[0],item=>item[1],StringComparer.OrdinalIgnoreCase);
                    if(parameters["packetization-mode"].SingleOrDefault()!="1")continue;
                    string profile=parameters["profile-level-id"].SingleOrDefault()??"42e01f";
                    if(profile.Length!=6||!profile.All(char.IsAsciiHexDigit))continue;
                    // The sender encodes constrained baseline. The receiver
                    // may decode other negotiated AVC profiles.
                    if(shouldSend&&!remote&&!profile.StartsWith("42",StringComparison.OrdinalIgnoreCase)||
                        remote&&send&&!profile.StartsWith("42",StringComparison.OrdinalIgnoreCase))continue;
                    track=new("video",mid,id,Profile:profile);break;
                }
            }
            tracks.Add(track??throw new FormatException(section.Kind=="video"?I18n.Diagnostic("WebRTC requires H.264 with Packetization Mode 1.", "75026c01bcb7"):I18n.Diagnostic("WebRTC requires Opus with 48 kHz.", "38dbf72f2a22")));
        }
        if(tracks.Count>1)
        {
            string? bundle=Single(session,"a=group:BUNDLE ");
            if(bundle==null||!mids.All(mid=>bundle.Split(' ',StringSplitOptions.RemoveEmptyEntries).Contains(mid)))
                throw new FormatException(I18n.Diagnostic("WebRTC image and sound require a common BUNDLE session.", "e2b3e431638f"));
        }
        return new(WebRtcSdp.Fingerprint(sdp),tracks.ToArray());
    }
    private static bool IsDirection(string line)=>line is "a=sendonly" or "a=recvonly" or "a=sendrecv" or "a=inactive";
    private static string? Single(IEnumerable<string> lines,string prefix)
    {
        var values=lines.Where(line=>line.StartsWith(prefix,StringComparison.Ordinal)).Select(line=>line[prefix.Length..]).Take(2).ToArray();
        if(values.Length>1)throw new FormatException(I18n.Diagnostic("Dual WebRTC media property.", "c7488a711ae4"));
        return values.FirstOrDefault();
    }
}
