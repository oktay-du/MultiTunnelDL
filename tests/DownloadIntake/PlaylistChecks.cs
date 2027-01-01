using System.Text;
using System.Text.Json;
using MultiTunnelDL.Core;

internal static class PlaylistChecks
{
    internal static void Run()
    {
        static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
        static void Reject(Action action)
        {
            try {action();} catch(FormatException){return;}
            throw new Exception("Invalid playlist accepted.");
        }
        const string tv="#EXTM3U x-tvg-url=\"https://guide.example/feed?auth=hidden923\"\r\n#EXTINF:-1 tvg-id=\"trt\" tvg-logo=\"https://img.example/a?key=hidden923\" group-title=\"TV, HD\" tvg-language=\"Türkçe\" tvg-country=\"TR\" custom=\"hidden923\",TRT Türk\r\nrtsp://192.168.178.1:554/?freq=410&secret=hidden923";
        const string radio="#EXTM3U\n#EXTINF:-1 radio=\"true\" audio-track=\"ara\",إذاعة\nrtsp://fritz.box:554/?freq=402";
        var decoded=Engine.DecodePlaylist(Encoding.UTF8.GetBytes("\uFEFF"+tv));
        var channels=PlaylistReader.Parse(decoded,"http://fritz.box/41000_53626.m3u",true);
        var item=channels.Entries.Single();
        Check(item.Info is {Name:"TRT Türk",Language:"Türkçe",Group:"TV, HD",Id:"trt",Country:"TR",HasLogo:true,HasGuide:true,OtherAttributes:1}
            && item.Extra["custom"]=="hidden923" && item.Location!.Scheme=="rtsp","TV metadata");
        var sound=Engine.PreviewPlaylist(radio,"http://fritz.box/40200_10475.m3u",true);
        Check(sound.Channels.Single() is {Name:"إذاعة",Audio:"ara"},"Radio");
        Check(!JsonSerializer.Serialize(channels.Summary()).Contains("hidden923"),"private metadata");
        Check(Engine.PreviewPlaylist(tv).Blocked==1 && Engine.PreviewPlaylist(radio,"https://cdn.example/p.m3u",true).Blocked==1,"LAN escape");
        const string master="#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=900\nvideo.m3u8\n#EXT-X-STREAM-INF:BANDWIDTH=200\nlow.m3u8";
        Check(Engine.PreviewPlaylist(master) is {Kind:"HLS-Master",Channels.Length:1,Variants:2,Segments:0},"master variants");
        const string media="#EXTM3U\n#EXT-X-TARGETDURATION:10\n#EXTINF:5,\n1.ts\n#EXTINF:5,\n2.ts\n#EXT-X-ENDLIST";
        Check(Engine.PreviewPlaylist(media) is {Kind:"HLS media",Channels.Length:1,Variants:0,Segments:2},"media segments");
        const string relative="#EXTM3U\n#EXTINF:10,TV\n../stream.m3u8\n#EXTINF:-1,TV\nhttps://b.example/2";
        var both=PlaylistReader.Parse(relative,"https://a.example/sub/list.m3u");
        Check(both.Kind=="M3U" && both.Entries[0].Location!.AbsoluteUri=="https://a.example/stream.m3u8"
            && both.Entries[0].Info.Source!=both.Entries[1].Info.Source,"relative paths and distinct sources");
        Check(Engine.PreviewPlaylist(relative).Channels[0].Protocol=="Relative","relative preview");
        Check(Engine.ParseIntakeText(tv,true).Length==0,"logo extracted");
        Reject(()=>Engine.ParseIntakeText(media));
        const string root="https://a.example/list.m3u";
        var nested=new Dictionary<string,string>{{"https://a.example/b.m3u","#EXTM3U\nlist.m3u"}};
        Check(PlaylistReader.Parse("#EXTM3U\nb.m3u",root,documents:nested).Blocked==1,"cycle");
        Check(PlaylistReader.Parse("#EXTM3U\nb.m3u",root,redirects:new Dictionary<string,string>{{"https://a.example/b.m3u","http://127.0.0.1/"}}).Blocked==1,"redirect");
        var chain=Enumerable.Range(0,8).ToDictionary(i=>$"https://a.example/{i}",i=>$"{i+1}");
        Check(PlaylistReader.Parse("0",root,redirects:chain).Blocked==1 && PlaylistReader.Parse("0",root,documents:chain).Blocked==1,"depth and redirect bounds");
        foreach(var target in new[]{"file:///c:/secret","javascript:run","https://foo:bar@a.example/","http://localhost/","https://[::ffff:127.0.0.1]/",
            "http://10.0.0.1/","http://test.local/a","https://a.example/|cmd","https://a.example/%0ainvalid","data:text/html,bad","\\\\host\\path"})
            Check(Engine.PreviewPlaylist("#EXTM3U\n"+target,root).Blocked==1,"invalid target "+target);
        Reject(()=>Engine.PreviewPlaylist(master.Replace("low.m3u8","https://127.0.0.1/")));
        Reject(()=>Engine.PreviewPlaylist(media.Replace("1.ts","#EXT-X-KEY:METHOD=AES-128,URI=\"file:///private\"\n1.ts")));
        Reject(()=>Engine.DecodePlaylist([0xc3,0xff]));
        Reject(()=>Engine.PreviewPlaylist(new string('x',8193)));
        Reject(()=>Engine.PreviewPlaylist(new string('x',524289)));
        Reject(()=>Engine.PreviewPlaylist(new string('\n',20002)));
        Reject(()=>Engine.PreviewPlaylist(string.Concat(Enumerable.Repeat("https://a.example/\n",2001))));
        var features=JsonSerializer.Serialize(Engine.FeatureGroups());
        Check(!features.Contains("Pending")&&!features.Contains("References")&&!features.Contains("Mister Download Manager"),"internal catalog exposed");
        foreach (int code in new[]{0,10,11,12,13,14,15,44,50,51,52,53})
            Check(WindowsSilica.AllowsLocalAlternative(code)==(code is 11 or 14 or 15),"model fallback policy");
        Console.WriteLine("PASS playlist TV radio HLS metadata cycles limits privacy and Windows model policy");
    }
}
