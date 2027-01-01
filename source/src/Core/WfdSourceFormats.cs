using System.Globalization;

namespace MultiTunnelDL.Core;

internal sealed record WfdSourceSelection(int Width,int Height,int Fps,string Profile,string Level,uint Cea,
    string Video,string Audio,int RtpPort,int RtcpPort);

internal static class WfdSourceFormats
{
    // Progressive CEA timings supported by the H.264 encoder and the WFD
    // MPEG-TS receiver. The bit number is also the native-mode index.
    private static readonly (int Bit,int Width,int Height,int Fps,int Level,string EncoderLevel)[] Modes=
    [
        (0,640,480,60,1,"3.1"),(1,720,480,60,1,"3.1"),(3,720,576,50,1,"3.1"),
        (5,1280,720,30,1,"3.1"),(6,1280,720,60,2,"3.2"),
        (7,1920,1080,30,4,"4.0"),(8,1920,1080,60,16,"4.2"),
        (10,1280,720,25,1,"3.1"),(11,1280,720,50,2,"3.2"),
        (12,1920,1080,25,4,"4.0"),(13,1920,1080,50,16,"4.2"),
        (15,1280,720,24,1,"3.1"),(16,1920,1080,24,4,"4.0")
    ];
    internal const string Query="wfd_video_formats\r\nwfd_audio_codecs\r\nwfd_client_rtp_ports\r\nwfd_content_protection\r\n"+
        "wfd_idr_request_capability\r\nwfd_uibc_capability\r\n";
    private static uint Hex(string value)=>uint.TryParse(value,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out uint number)?number:
        throw new FormatException(I18n.Diagnostic("Invalid Wi-Fi display format.", "b817fcb6b4a4"));
    internal static WfdSourceSelection Select(string response,int height,int fps,bool audio)
    {
        var fields=WfdRtsp.Parameters(response,true);
        string raw=fields.GetValueOrDefault("wfd_video_formats")??"";
        var offers=new List<(uint Profile,uint Level,uint Cea,int? MaxWidth,int? MaxHeight)>();
        foreach(string group in raw.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).Take(16))
        {
            var values=group.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            int start=values.Length==13?2:values.Length==11?0:-1;
            if(start<0)continue;
            uint profiles=Hex(values[start]),levels=Hex(values[start+1]),cea=Hex(values[start+2]);
            int? width=values[start+9].Equals("none",StringComparison.OrdinalIgnoreCase)?null:checked((int)Hex(values[start+9]));
            int? maximumHeight=values[start+10].Equals("none",StringComparison.OrdinalIgnoreCase)?null:checked((int)Hex(values[start+10]));
            if((profiles&3)!=0&&(levels&31)!=0&&cea!=0)offers.Add((profiles,levels,cea,width,maximumHeight));
        }
        var choices=(from mode in Modes
            from sink in offers
            where mode.Height<=height&&mode.Fps<=fps&&(sink.Cea&(1U<<mode.Bit))!=0&&
                (sink.Level&(uint)mode.Level)!=0&&(!sink.MaxWidth.HasValue||mode.Width<=sink.MaxWidth.Value)&&
                (!sink.MaxHeight.HasValue||mode.Height<=sink.MaxHeight.Value)
            orderby mode.Height descending,mode.Fps descending,mode.Width descending,(sink.Profile&2) descending
            select(mode,sink)).ToArray();
        if(choices.Length==0)throw new IOException(I18n.Diagnostic("The Miracast receiver does not report a matching progressive H.264 image format.", "4ab0f8d1eab6"));
        var chosen=choices[0];uint profile=(chosen.sink.Profile&2)!=0?2U:1U;
        uint mask=1U<<chosen.mode.Bit;
        string video=$"{chosen.mode.Bit<<3:X2} 00 {profile:X2} {chosen.mode.Level:X2} {mask:X8} 00000000 00000000 00 0000 0000 00 none none";
        string codec="none";
        if(audio)
        {
            bool aac=fields.GetValueOrDefault("wfd_audio_codecs","").Split(',',StringSplitOptions.TrimEntries)
                .Select(item=>item.Split(' ',StringSplitOptions.RemoveEmptyEntries))
                .Any(item=>item.Length==3&&item[0]=="AAC"&&uint.TryParse(item[1],NumberStyles.HexNumber,CultureInfo.InvariantCulture,out uint modes)&&(modes&1)!=0);
            if(!aac)throw new IOException(I18n.Diagnostic("The selected Miracast receiver does not offer a supported AAC stereo track.", "e252fe350537"));
            codec="AAC 00000001 00";
        }
        var ports=fields.GetValueOrDefault("wfd_client_rtp_ports","").Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(ports.Length!=4||!ports[0].Equals("RTP/AVP/UDP;unicast",StringComparison.OrdinalIgnoreCase)||
            !int.TryParse(ports[1],NumberStyles.None,CultureInfo.InvariantCulture,out int rtp)||rtp is <1 or >65535||
            !int.TryParse(ports[2],NumberStyles.None,CultureInfo.InvariantCulture,out int rtcp)||rtcp is <0 or >65535||rtcp==rtp||
            !ports[3].Equals("mode=play",StringComparison.OrdinalIgnoreCase))
            throw new IOException(I18n.Diagnostic("The Miracast receiver does not report a valid private UDP transport.", "8a2ca995a056"));
        return new(chosen.mode.Width,chosen.mode.Height,chosen.mode.Fps,profile==2?"high":"baseline",chosen.mode.EncoderLevel,mask,video,codec,rtp,rtcp);
    }
    internal static bool ValidSetup(WfdMessage request,string target,WfdSourceSelection selected)
    {
        if(request.Method!="SETUP"||request.Target!=target)return false;
        string[] parts=request.Header("Transport").Split(';',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        if(parts.Length<2||parts[0] is not ("RTP/AVP/UDP" or "RTP/AVP")||!parts.Any(item=>item=="unicast")||
            parts.Any(item=>item=="multicast"||item.StartsWith("destination=",StringComparison.OrdinalIgnoreCase)||
                item.StartsWith("interleaved=",StringComparison.OrdinalIgnoreCase)))return false;
        var client=parts.Where(item=>item.StartsWith("client_port=",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(client.Length!=1)return false;
        var ports=client[0][12..].Split('-',StringSplitOptions.None);
        return ports.Length is 1 or 2&&int.TryParse(ports[0],NumberStyles.None,CultureInfo.InvariantCulture,out int first)&&first==selected.RtpPort&&
            (ports.Length==1||int.TryParse(ports[1],NumberStyles.None,CultureInfo.InvariantCulture,out int second)&&second==selected.RtcpPort);
    }
}
