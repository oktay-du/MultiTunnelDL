using System.Globalization;
using System.Net;
using System.Text;

namespace MultiTunnelDL.Core;

// Wi-Fi Display uses RTSP in both directions on a single control connection.
// This parser only accepts bounded RTSP 1.0 messages, with no redirect or
// independent socket creation based on a peer's presentation URL.
internal sealed record WfdMessage(string Method,string Target,int Status,int Sequence,
    IReadOnlyDictionary<string,string> Headers,string Body)
{
    internal bool Response=>Status!=0;
    internal string Header(string key)=>Headers.GetValueOrDefault(key)??"";
}

internal static class WfdRtsp
{
    internal const string Feature="org.wfa.wfd1.0";
    internal const string Methods=Feature+", OPTIONS, GET_PARAMETER, SET_PARAMETER, SETUP, PLAY, PAUSE, TEARDOWN";
    internal const string Control="rtsp://localhost/wfd1.0";
    private const int MaxHeader=16384,MaxBody=32768;

    private static bool Token(string text)=>text.Length is >0 and <=128 &&
        text.All(c=>char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    internal static async Task<WfdMessage> Read(Stream stream,CancellationToken token)
    {
        using var header=new MemoryStream();
        byte[] one=new byte[1];uint tail=0;
        do
        {
            await stream.ReadExactlyAsync(one,token).ConfigureAwait(false);
            byte b=one[0];
            if(b<32 && b is not (9 or 10 or 13) || b>126)throw new IOException(I18n.Diagnostic("Invalid Miracast RTSP head.", "f8f3b2b9cbfd"));
            header.WriteByte(b);tail=(tail<<8)|b;
            if(header.Length>MaxHeader)throw new IOException(I18n.Diagnostic("Miracast-RTSP head too big.", "08166b8b3321"));
        }while(tail!=0x0d0a0d0a);
        string[] lines=Encoding.ASCII.GetString(header.ToArray()).Split("\r\n",StringSplitOptions.None);
        var first=lines[0].Split(' ',3);
        if(first.Length!=3)throw new IOException(I18n.Diagnostic("Invalid Miracast RTSP starter.", "b5a60f7107c4"));
        string method="",target="";int status=0;
        if(first[0]=="RTSP/1.0")
        {
            if(!int.TryParse(first[1],NumberStyles.None,CultureInfo.InvariantCulture,out status) || status is <100 or >599)
                throw new IOException(I18n.Diagnostic("Invalid Miracast RTSP response.", "2d15f12d88e9"));
        }
        else
        {
            if(!Token(first[0]) || first[2]!="RTSP/1.0" || first[1].Length is <1 or >2048)
                throw new IOException(I18n.Diagnostic("Invalid Miracast RTSP request.", "4bb78e3cc1e0"));
            method=first[0];target=first[1];
        }
        var fields=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(string line in lines.Skip(1).TakeWhile(line=>line.Length>0))
        {
            int colon=line.IndexOf(':');
            if(colon<1 || !Token(line[..colon]) || line.Length>4096 || !fields.TryAdd(line[..colon],line[(colon+1)..].Trim()))
                throw new IOException(I18n.Diagnostic("Invalid Miracast RTSP field.", "223ddb8f3baf"));
        }
        if(!int.TryParse(fields.GetValueOrDefault("CSeq"),NumberStyles.None,CultureInfo.InvariantCulture,out int sequence) || sequence<0)
            throw new IOException(I18n.Diagnostic("Miracast RTSP sequence is missing.", "ce1569d44043"));
        int length=0;
        if(fields.ContainsKey("Transfer-Encoding") || fields.TryGetValue("Content-Length",out var size) &&
            (!int.TryParse(size,NumberStyles.None,CultureInfo.InvariantCulture,out length) || length is <0 or >MaxBody))
            throw new IOException(I18n.Diagnostic("Invalid Miracast RTSP data length.", "a3aafa90cc7c"));
        byte[] body=new byte[length];await stream.ReadExactlyAsync(body,token).ConfigureAwait(false);
        if(body.Any(b=>b<32 && b is not (9 or 10 or 13) || b>126))throw new IOException(I18n.Diagnostic("Invalid Miracast parameters.", "9fad9281331b"));
        return new(method,target,status,sequence,fields,Encoding.ASCII.GetString(body));
    }

    internal static Dictionary<string,string> Parameters(string body,bool values)
    {
        var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(string line in body.Split("\r\n",StringSplitOptions.RemoveEmptyEntries))
        {
            int colon=line.IndexOf(':');
            string name=(colon<0?line:line[..colon]).Trim();
            if(!Token(name) || values && colon<0 || !result.TryAdd(name,colon<0?"":line[(colon+1)..].Trim()) || result.Count>96)
                throw new IOException(I18n.Diagnostic("Invalid Wi-Fi display parameters.", "91634f38a462"));
        }
        return result;
    }
    internal const string XiaomiCameraProtection="4 1 0 1 1 1 0 0";
    internal static string Capabilities(string request,int port,int maxHeight,bool idr=true,bool inputBackChannel=false,bool xiaomi=false,bool camera=false)
    {
        uint modes=maxHeight<=720?0x00008c6bU:0x0001bdebU; // progressive CEA modes, up to selected height
        string native=maxHeight<=720?"30":"40";
        var values=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase)
        {
            ["wfd_video_formats"]=$"{native} 00 03 1F {modes:X8} 00000000 00000000 00 0000 0000 00 none none",
            ["wfd_audio_codecs"]="LPCM 00000002 00, AAC 00000001 00",
            ["wfd_client_rtp_ports"]=$"RTP/AVP/UDP;unicast {port} 0 mode=play",
            ["wfd_connector_type"]="05",
            ["wfd_idr_request_capability"]=idr?"1":"0",
            ["wfd_uibc_capability"]=inputBackChannel?MiracastUibcWire.Capability:"none"
        };
        if(xiaomi)
        {
            values["wfd_video_formats"]=maxHeight<=720?
                "28 00 03 1f 00000020 00000000 00000000 00 0000 0000 00 none none":
                "40 00 03 1f 00000080 00000000 00000000 00 0000 0000 00 none none";
            values["wfd_audio_codecs"]="AAC 00000001 00";
            values["wfd_audio_codecs_v2"]="0 2 0 0";
            values["wfd_coupled_sink"]="00 none";
            values["wfd_uibc_setting"]="disable";
        }
        if(camera)
        {
            values["wfd_video_formats"]=maxHeight switch
            {
                480=>"00 00 03 1f 00000001 00000000 00000000 00 0000 0000 00 none none",
                720=>"28 00 03 1f 00000060 00000000 00000000 00 0000 0000 00 none none",
                _=>"40 00 03 1f 00000180 00000000 00000000 00 0000 0000 00 none none"
            };
            values["wfd_content_SP_protection"]=XiaomiCameraProtection;
        }
        return string.Concat(Parameters(request,false).Keys.Select(name=>name+": "+values.GetValueOrDefault(name,"none")+"\r\n"));
    }
    internal static string Presentation(string value,LocalLink link,IPAddress source,int port,bool xiaomi=false)
    {
        string text=value.Split(' ',StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()??"";
        if(!Uri.TryCreate(text,UriKind.Absolute,out var uri) || uri.Scheme!="rtsp" || uri.UserInfo.Length>0 ||
            uri.Fragment.Length>0 || uri.PathAndQuery.Length>1024 || !uri.IsDefaultPort && uri.Port!=port ||
            !(IPAddress.TryParse(uri.DnsSafeHost.Replace("%25","%",StringComparison.Ordinal),out var host) && link.IsPeer(host,source) ||
              xiaomi&&uri.DnsSafeHost.Equals("localhost",StringComparison.OrdinalIgnoreCase)))
            throw new IOException(I18n.Diagnostic("Miracast source has offered another media endpoint.", "7089f9063412"));
        return text;
    }
    internal static void ValidateSelection(Dictionary<string,string> selected,int port,int maxHeight,bool camera=false)
    {
        if(selected.TryGetValue("wfd_content_protection",out var protection) &&
            !protection.Equals("none",StringComparison.OrdinalIgnoreCase))
            throw new IOException(I18n.Diagnostic("This screen broadcast requires a protected HDCP session.", "a943c97de728"));
        if(selected.TryGetValue("wfd_content_SP_protection",out var privateProtection)&&
            !privateProtection.Equals("none",StringComparison.OrdinalIgnoreCase)&&(!camera||privateProtection!=XiaomiCameraProtection))
            throw new IOException(I18n.Diagnostic("Unknown private camera encryption.", "aa09dd260360"));
        if(selected.TryGetValue("wfd_client_rtp_ports",out var transport))
        {
            var fields=transport.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            if(fields.Length!=4 || !fields[0].Equals("RTP/AVP/UDP;unicast",StringComparison.OrdinalIgnoreCase) ||
                fields[1]!=port.ToString(CultureInfo.InvariantCulture) ||
                fields[2]!="0" && fields[2]!=(port+1).ToString(CultureInfo.InvariantCulture) ||
                !fields[3].Equals("mode=play",StringComparison.OrdinalIgnoreCase))
                throw new IOException(I18n.Diagnostic("Miracast offers a different RTP transport.", "54d8f8c19764"));
        }
        if(selected.TryGetValue("wfd_audio_codecs",out var audio) && audio!="none" &&
            !audio.StartsWith("AAC ",StringComparison.OrdinalIgnoreCase) &&
            !audio.StartsWith("LPCM ",StringComparison.OrdinalIgnoreCase))
            throw new IOException(I18n.Diagnostic("Miracast offers an unagreed soundtrack.", "cf2f28df3fd3"));
        if(selected.TryGetValue("wfd_video_formats",out var video))
        {
            var fields=video.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            uint allowed=camera?(maxHeight switch{480=>1U,720=>0x60U,_=>0x180U}):maxHeight<=720?0x00008c6bU:0x0001bdebU;
            if(fields.Length!=13 || !uint.TryParse(fields[2],NumberStyles.HexNumber,null,out var profile) || profile is 0 or >3 ||
                !uint.TryParse(fields[4],NumberStyles.HexNumber,null,out var modes) || modes==0 || (modes&~allowed)!=0 ||
                fields[5]!="00000000" || fields[6]!="00000000")
                throw new IOException(I18n.Diagnostic("Miracast offers an unagreed video format.", "f4f25b95c6fb"));
        }
    }
    internal static string Session(WfdMessage message)
    {
        string value=message.Header("Session").Split(';',2)[0].Trim();
        if(value.Length>0 && !Token(value))throw new IOException(I18n.Diagnostic("Invalid Miracast session identifier.", "b05767da6c42"));
        return value;
    }
    internal static int ServerPort(WfdMessage message,int localPort)
    {
        var transport=message.Header("Transport").Split(';',StringSplitOptions.TrimEntries);
        if(transport.Length==0 || !transport[0].Equals("RTP/AVP/UDP",StringComparison.OrdinalIgnoreCase) &&
            !transport[0].Equals("RTP/AVP",StringComparison.OrdinalIgnoreCase) ||
            transport.Any(value=>value.Equals("multicast",StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("destination=",StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("interleaved=",StringComparison.OrdinalIgnoreCase)))
            throw new IOException(I18n.Diagnostic("Miracast has not confirmed the agreed UDP unicast transport.", "743991dc9a43"));
        string client=transport.FirstOrDefault(value=>value.StartsWith("client_port=",StringComparison.OrdinalIgnoreCase))??"";
        if(client.Length>0 && (!int.TryParse(client[12..].Split('-')[0],out int actual) || actual!=localPort))
            throw new IOException(I18n.Diagnostic("Miracast RTP destination port has been changed.", "95c3ff52553c"));
        string server=transport.FirstOrDefault(value=>value.StartsWith("server_port=",StringComparison.OrdinalIgnoreCase))??"";
        return server.Length>0 && int.TryParse(server[12..].Split('-')[0],out int port) && port is >0 and <=65535?port:0;
    }

    private static async Task Write(Stream stream,string first,int sequence,IReadOnlyDictionary<string,string>? fields,
        string body,CancellationToken token)
    {
        var head=new StringBuilder(first).Append("\r\nCSeq: ").Append(sequence).Append("\r\n");
        foreach(var field in fields??new Dictionary<string,string>())
            head.Append(field.Key).Append(": ").Append(field.Value).Append("\r\n");
        if(body.Length>0)head.Append("Content-Type: text/parameters\r\nContent-Length: ").Append(Encoding.ASCII.GetByteCount(body)).Append("\r\n");
        head.Append("\r\n").Append(body);
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()),token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }
    internal static Task Request(Stream stream,string method,string target,int sequence,string session,
        string body,CancellationToken token,Dictionary<string,string>? fields=null)
    {
        var headers=fields??new();
        if(session.Length>0)headers["Session"]=session;
        return Write(stream,$"{method} {target} RTSP/1.0",sequence,headers,body,token);
    }
    internal static Task Reply(Stream stream,WfdMessage request,int status,CancellationToken token,
        string body="",Dictionary<string,string>? fields=null)
    {
        string reason=status switch{200=>"OK",400=>"Bad Request",405=>"Method Not Allowed",451=>"Parameter Not Understood",
            455=>"Method Not Valid in This State",461=>"Unsupported Transport",_=>"Error"};
        var headers=fields??new();
        return Write(stream,$"RTSP/1.0 {status} {reason}",request.Sequence,headers,body,token);
    }
}
