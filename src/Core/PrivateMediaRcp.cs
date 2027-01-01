using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal static partial class PrivateMediaControl
{
    // Roku SoundBridge RCP 2.0, direct TCP command interface on port 5555.
    // The shell on port 4444 and the generic socket commands are deliberately
    // outside this typed media-control interface.
    private const int RcpPageSize=12;
    private sealed record RcpList(int Total,int Offset,string[] Titles);
    private sealed class RcpSession(PrivateMediaLines wire,Func<bool> allowed,CancellationToken token):IDisposable
    {
        internal bool Linked;
        internal async Task Start()
        {
            if(!string.Equals(await wire.Read(2048,token).ConfigureAwait(false),"roku: ready",StringComparison.OrdinalIgnoreCase))
                throw new IOException(I18n.Diagnostic("The device does not report SoundBridge RCP service.", "2e22ae48ae4a"));
            Linked=await Single("GetConnectedServer").ConfigureAwait(false)=="OK";
        }
        private async Task<string> Read(string prefix)
        {
            for(int i=0;i<32;i++)
            {
                string line=await wire.Read(8192,token).ConfigureAwait(false);
                if(line.StartsWith(prefix,StringComparison.Ordinal))return line[prefix.Length..];
            }
            throw new IOException(I18n.Diagnostic("SoundBridge control response is missing.", "79eee5c514be"));
        }
        private async Task<string> Begin(string command)
        {
            if(!allowed())throw new IOException(I18n.Diagnostic("The SoundBridge release has been revoked.", "d4249af60329"));
            await wire.Write(command,token,true).ConfigureAwait(false);
            return command.Split(' ',2)[0]+": ";
        }
        internal async Task<string> Single(string command)
        {
            string prefix=await Begin(command).ConfigureAwait(false);
            return await Read(prefix).ConfigureAwait(false);
        }
        internal async Task<string[]> Transaction(string command)
        {
            string prefix=await Begin(command).ConfigureAwait(false);
            string first=await Read(prefix).ConfigureAwait(false);
            if(first!="TransactionInitiated")throw Error(first);
            var items=new List<string>();
            for(int i=0;i<256;i++)
            {
                string line=await Read(prefix).ConfigureAwait(false);
                if(line=="TransactionComplete")return items.ToArray();
                items.Add(line);
            }
            throw new IOException(I18n.Diagnostic("The SoundBridge transaction contains too much information.", "85578131a00f"));
        }
        internal async Task Ok(string command)
        {
            string result=await Single(command).ConfigureAwait(false);
            if(result=="PowerStateOn"&&command.StartsWith("PlayPreset ",StringComparison.Ordinal))
                return; // Playback is queued by the device as it leaves standby.
            if(result!="OK")throw Error(result);
        }
        private static IOException Error(string reply)=>new("SoundBridge: "+Display(reply,120));
        private static int Count(string value)
        {
            if(!value.StartsWith("ListResultSize ",StringComparison.Ordinal)||Int(value[15..]) is not int total||total<0||total>1000000)
                throw Error(value);
            return total;
        }
        private async Task<RcpList> Full(string command,int offset,bool transaction=false)
        {
            string prefix=await Begin(command).ConfigureAwait(false);
            string first=await Read(prefix).ConfigureAwait(false);
            if(transaction)
            {
                if(first!="TransactionInitiated")throw Error(first);
                first=await Read(prefix).ConfigureAwait(false);
            }
            int count=Count(first);
            if(count>4096)throw new IOException(I18n.Diagnostic("The undivided SoundBridge list is too large.", "8fcb69fbc65a"));
            var items=new List<string>();
            for(int i=0;i<count;i++)
            {
                string title=await Read(prefix).ConfigureAwait(false);
                if(i>=offset&&i<offset+RcpPageSize)items.Add(title);
            }
            if(await Read(prefix).ConfigureAwait(false)!="ListResultEnd")throw new IOException(I18n.Diagnostic("The SoundBridge list is incomplete.", "dd171ee99273"));
            if(transaction&&await Read(prefix).ConfigureAwait(false)!="TransactionComplete")throw new IOException(I18n.Diagnostic("The SoundBridge transaction is incomplete.", "f14b597cf050"));
            return new(count,offset,items.ToArray());
        }
        internal async Task<RcpList> List(string command,int offset,bool transaction)
        {
            if(!transaction)return await Full(command,offset).ConfigureAwait(false);
            if(await Single("SetListResultType partial").ConfigureAwait(false)!="OK")
                return await Full(command,offset,true).ConfigureAwait(false);
            var result=await Transaction(command).ConfigureAwait(false);
            if(result.Length!=1)throw new IOException(I18n.Diagnostic("The SoundBridge part list is invalid.", "348a7762cfbb"));
            int total=Count(result[0]);
            if(offset>=total)return new(total,offset,[]);
            int last=Math.Min(total-1,offset+RcpPageSize-1);
            var page=await Full(FormattableString.Invariant($"GetListResult {offset} {last}"),0).ConfigureAwait(false);
            if(page.Total!=last-offset+1)throw new IOException(I18n.Diagnostic("SoundBridge has delivered another subset.", "18029364cb87"));
            return new(total,offset,page.Titles);
        }
        internal async Task<Dictionary<string,string>> Song(string command)
        {
            string[] result=await Transaction(command).ConfigureAwait(false);
            if(result.Length==0||result[^1]!="OK")throw Error(result.LastOrDefault()??"Empty title response");
            var fields=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(string line in result)
            {
                int separator=line.IndexOf(": ",StringComparison.Ordinal);
                if(separator<=0)continue;
                string name=line[..separator];
                // Resource URLs and other connection parameters remain on the
                // selected device. Only musical metadata is read here.
                if(name is "id" or "title" or "artist" or "album" or "genre" or "composer" or "trackLengthMS" or "format")
                    fields.TryAdd(name,line[(separator+2)..]);
            }
            return fields;
        }
        public void Dispose()=>wire.Dispose();
    }
    private static string RcpHash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    private static string RcpId(string type,int index,string label,string? identity=null)=>
        FormattableString.Invariant($"rcp-{type}-{index}-{RcpHash(label+"\n"+identity)}");
    private static int RcpIndex(PrivateMediaRow row)
    {
        var parts=row.Id.Split('-');
        if(parts.Length!=4||parts[0]!="rcp"||Int(parts[2]) is not int index||index<0)throw new FormatException(I18n.Diagnostic("Invalid SoundBridge Index.", "fda9c47a8a9b"));
        return index;
    }
    private static string? RcpToken(string value)
    {
        if(value.Length is 0 or >512||value.Any(char.IsControl)||Encoding.UTF8.GetByteCount(value)>768)return null;
        return Convert.ToHexString(Encoding.UTF8.GetBytes(value));
    }
    private static string RcpUntoken(string value)
    {
        if(value.Length>1536||value.Length%2!=0||!value.All(char.IsAsciiHexDigit))throw new FormatException(I18n.Diagnostic("Invalid SoundBridge filter.", "dfa86d059994"));
        return Text(new UTF8Encoding(false,true).GetString(Convert.FromHexString(value)),512);
    }
    private static async Task<RcpSession> RcpOpen(PrivateMediaProfile profile,LocalLink link,IPAddress peer,Func<bool> allowed,CancellationToken token)
    {
        var session=new RcpSession(await Open(link,peer,profile.Port,allowed,token).ConfigureAwait(false),allowed,token);
        try{await session.Start().ConfigureAwait(false);return session;}
        catch{session.Dispose();throw;}
    }
    private static long? RcpTime(string value)=>TimeSpan.TryParseExact(value,@"h\:mm\:ss",CultureInfo.InvariantCulture,out var time)?(long)time.TotalMilliseconds:null;
    private static readonly (string Path,string Name)[] RcpCategories=[
        ("servers","Musikserver"),("songs","Title"),("artists","Interpreters"),("albums","Albums"),
        ("genres","Genres"),("composers","Composers"),("playlists","Playback lists"),
        ("queue","Current queue"),("presets","Favorites for devices")];
    private static string RcpFilter(string category)=>category switch
    {
        "artists"=>"SetBrowseFilterArtist","albums"=>"SetBrowseFilterAlbum","genres"=>"SetBrowseFilterGenre",
        "composers"=>"SetBrowseFilterComposer",_=>throw new FormatException(I18n.Diagnostic("Unknown SoundBridge filter.", "553e1bc35815"))
    };
    private static async Task<PrivateMediaView> RcpView(PrivateMediaProfile profile,RcpSession session,PrivateMediaBrowseRequest request)
    {
        string path=PathName(request.Path)??"",query=Text(request.Query,192).Trim();
        if(path.Length==0&&query.Length>0)path="songs";
        string status=await session.Single("GetTransportState").ConfigureAwait(false);
        int? volume=Int(await session.Single("GetVolume").ConfigureAwait(false));
        long? position=RcpTime(await session.Single("GetElapsedTime").ConfigureAwait(false));
        int? currentIndex=Int(await session.Single("GetCurrentNowPlayingIndex").ConfigureAwait(false));
        string? current=null;var rows=new List<PrivateMediaRow>();
        if(path.Length==0)
        {
            foreach(var item in RcpCategories)rows.Add(new("rcpnav",item.Path,item.Name,Parent:item.Path));
            if(session.Linked&&status is "Play" or "Pause" or "Buffering")
            {
                var info=await session.Song("GetCurrentSongInfo").ConfigureAwait(false);
                const string playing="playing";
                rows.Insert(0,new("rcpcurrent",playing,Display(info.GetValueOrDefault("title")??"Current title"),
                    Display(info.GetValueOrDefault("format")),Artist:Display(info.GetValueOrDefault("artist")),
                    Album:Display(info.GetValueOrDefault("album")),Genre:Display(info.GetValueOrDefault("genre"))));
                current=playing;
            }
        }
        else
        {
            string[] parts=path.Split('/');string category=parts[0];
            int offset=parts.Length>=2?Int(parts[^1])??-1:0;
            if(offset<0||offset>999999)throw new FormatException(I18n.Diagnostic("Invalid SoundBridge page.", "257f8874223e"));
            string basePath=parts.Length==1?path:string.Join('/',parts[..^1]);
            string command;string type;bool transacted;
            if(category=="filter"&&parts.Length==4)
            {
                if(session.Linked)await session.Ok(RcpFilter(parts[1])+" "+RcpUntoken(parts[2])).ConfigureAwait(false);
                command="ListSongs";type="song";transacted=true;
            }
            else if(category=="playlist"&&parts.Length==4)
            {
                int playlist=Int(parts[1])??-1;
                if(playlist<0||playlist>999999)throw new FormatException(I18n.Diagnostic("Invalid playlist index.", "3a18eb354ac2"));
                if(session.Linked)
                {
                    var selected=await session.List("ListPlaylists",playlist,true).ConfigureAwait(false);
                    if(selected.Titles.Length==0||RcpHash(selected.Titles[0])!=parts[2])throw new IOException(I18n.Diagnostic("The SoundBridge playlist has been changed.", "3e8d71c6d8ea"));
                }
                command=FormattableString.Invariant($"ListPlaylistSongs {playlist}");type="song";transacted=true;
            }
            else if(parts.Length<=2)
            {
                (command,type,transacted)=category switch
                {
                    "servers"=>("ListServers","server",false),"queue"=>("ListNowPlayingQueue","queue",false),
                    "presets"=>("ListPresets","preset",false),
                    "songs"=>(query.Length==0?"ListSongs":"SearchSongs "+query,"song",true),
                    "artists"=>(query.Length==0?"ListArtists":"SearchArtists "+query,"filter",true),
                    "albums"=>(query.Length==0?"ListAlbums":"SearchAlbums "+query,"filter",true),
                    "genres"=>("ListGenres","filter",true),
                    "composers"=>(query.Length==0?"ListComposers":"SearchComposers "+query,"filter",true),
                    "playlists"=>("ListPlaylists","playlist",true),
                    _=>throw new FormatException(I18n.Diagnostic("Unknown SoundBridge view.", "1e70faa2351e"))
                };
            }
            else throw new FormatException(I18n.Diagnostic("An unknown SoundBridge path.", "91b558eace38"));
            rows.Add(new("rcpnav","root","Overview",Parent:""));
            if(session.Linked||category is "servers" or "presets")
            {
                var list=await session.List(command,offset,transacted).ConfigureAwait(false);
                for(int i=0;i<list.Titles.Length;i++)
                {
                    int index=list.Offset+i;string title=list.Titles[i];string? identity=null;
                    string? parent=null,artist=null,album=null,genre=null,composer=null,detail=null;long? duration=null;
                    if(type=="song")
                    {
                        var info=await session.Song(FormattableString.Invariant($"GetSongInfo {index}")).ConfigureAwait(false);
                        identity=info.GetValueOrDefault("id");
                        artist=Display(info.GetValueOrDefault("artist"));album=Display(info.GetValueOrDefault("album"));
                        genre=Display(info.GetValueOrDefault("genre"));composer=Display(info.GetValueOrDefault("composer"));
                        duration=long.TryParse(info.GetValueOrDefault("trackLengthMS"),NumberStyles.None,CultureInfo.InvariantCulture,out long ms)?ms:null;
                        detail=Display(info.GetValueOrDefault("format"));
                    }
                    else if(type=="filter"&&RcpToken(title) is string filter)parent="filter/"+category+"/"+filter+"/0";
                    else if(type=="playlist")parent=FormattableString.Invariant($"playlist/{index}/{RcpHash(title)}/0");
                    else if(type=="preset")detail=FormattableString.Invariant($"{(char)('A'+index/6)}{index%6+1}");
                    string id=RcpId(type,index,title,identity);
                    rows.Add(new("rcp"+type,id,Display(title),detail,parent,DurationMs:duration,Artist:artist,Album:album,Genre:genre,Composer:composer));
                    if(type=="queue"&&currentIndex==index)current=id;
                }
                if(offset>0)rows.Add(new("rcppage","previous","Previous page",Parent:basePath+"/"+Math.Max(0,offset-RcpPageSize).ToString(CultureInfo.InvariantCulture)));
                if(offset+list.Titles.Length<list.Total)
                    rows.Add(new("rcppage","next","Next page",Parent:basePath+"/"+(offset+RcpPageSize).ToString(CultureInfo.InvariantCulture)));
            }
            else status="disconnected";
        }
        string state=status switch{"Play"=>"playing","Pause"=>"paused","Stop"=>"stopped","Standby"=>"standby","Disconnected"=>"disconnected",_=>Display(status)};
        return new(profile.Id,profile.Kind,"",state,rows.ToArray(),path,query,"RCP",current,volume,position);
    }
    internal static async Task<PrivateMediaView> RcpRead(PrivateMediaProfile profile,LocalLink link,IPAddress peer,PrivateMediaBrowseRequest request,
        Func<bool> allowed,CancellationToken token)
    {
        using var session=await RcpOpen(profile,link,peer,allowed,token).ConfigureAwait(false);
        return await RcpView(profile,session,request).ConfigureAwait(false);
    }
    internal static async Task RcpApply(PrivateMediaProfile profile,LocalLink link,IPAddress peer,PrivateMediaView review,PrivateMediaView fresh,
        PrivateMediaAction request,Func<bool> allowed,CancellationToken token)
    {
        using var session=await RcpOpen(profile,link,peer,allowed,token).ConfigureAwait(false);
        // Indexed RCP operations must refer to the list generated by this very
        // TCP session. Recreate the view and verify the selected row once more.
        string? rowType=request.Action switch
        {
            "connect-server"=>"rcpserver","add" or "play-one" or "play-list"=>"rcpsong",
            "play-index" or "remove"=>"rcpqueue","play-preset"=>"rcppreset",_=>null
        };
        int index=-1;
        if(rowType!=null)
        {
            _=Target(review,fresh,rowType,request.Target);
            var live=await RcpView(profile,session,new(profile.Id,review.Path,review.Query,true)).ConfigureAwait(false);
            var row=Target(review,live,rowType,request.Target);
            index=RcpIndex(row);
        }
        if(request.Action=="connect-server")
        {
            if(session.Linked)throw new IOException(I18n.Diagnostic("Please disconnect the previous SoundBridge music server first.", "0c8d9596a6f1"));
            if(!string.IsNullOrEmpty(request.ServerPassword))
            {
                string password=Text(request.ServerPassword,256);
                if(await session.Single("SetServerConnectPassword "+password).ConfigureAwait(false)!="OK")
                    throw new IOException(I18n.Diagnostic("SoundBridge rejected the library password.", "5a04681c541d"));
            }
            var result=await session.Transaction(FormattableString.Invariant($"ServerConnect {index}")).ConfigureAwait(false);
            if(result.Contains("ConnectionFailedPassword",StringComparer.Ordinal))
                throw new IOException(I18n.Diagnostic("The selected music server needs the correct library password.", "8dd5a401db8a"));
            if(!result.Contains("Connected",StringComparer.Ordinal))throw new IOException("SoundBridge music server could not be connected.");
            return;
        }
        if(request.Action=="disconnect-server")
        {
            if(!session.Linked)throw new IOException(I18n.Diagnostic("No SoundBridge music server connected.", "4f045a3280f1"));
            var result=await session.Transaction("ServerDisconnect").ConfigureAwait(false);
            if(!result.Contains("Disconnected",StringComparer.Ordinal))throw new IOException("SoundBridge music server could not be separated.");
            return;
        }
        string command=request.Action switch
        {
            "play" or "resume"=>"Play","pause"=>"Pause","stop"=>"Stop","next"=>"Next","previous"=>"Previous",
            "volume"=>FormattableString.Invariant($"SetVolume {Range(request.Value,0,100)}"),
            "random"=>"Shuffle "+(Toggle(request.Enabled)?"on":"off"),"repeat"=>"Repeat "+(Toggle(request.Enabled)?"all":"none"),
            "single"=>"Repeat "+(Toggle(request.Enabled)?"one":"none"),
            "add"=>FormattableString.Invariant($"NowPlayingInsert {index}"),"play-one"=>FormattableString.Invariant($"QueueAndPlayOne {index}"),
            "play-list"=>FormattableString.Invariant($"QueueAndPlay {index}"),"play-index"=>FormattableString.Invariant($"PlayIndex {index}"),
            "remove"=>FormattableString.Invariant($"NowPlayingRemoveAt {index}"),"clear"=>"NowPlayingClear",
            "play-preset" when index<18=>FormattableString.Invariant($"PlayPreset {index}"),
            _=>throw new FormatException(I18n.Diagnostic("Unknown SoundBridge action.", "93f0fb93e488"))
        };
        await session.Ok(command).ConfigureAwait(false);
    }

    internal static string RcpAudioFormat(string mime)=>mime switch
    {
        "audio/mpeg"=>"MP3","audio/aac" or "audio/mp4"=>"AAC","audio/wav"=>"WAV",
        "audio/aiff"=>"AIFF","audio/x-ms-wma"=>"WMA",
        _=>throw new FormatException(I18n.Diagnostic("SoundBridge requires MP3, AAC, WAV, AIFF or WMA.", "0a2f400fe73a"))
    };

    internal static async Task RcpWorkingSong(PrivateMediaProfile profile,LocalLink link,IPAddress peer,
        Uri address,string title,string format,Func<bool> allowed,CancellationToken token)
    {
        if(address.Scheme!="http"||!IPAddress.TryParse(address.IdnHost,out var host)||!host.Equals(link.Address)||
            address.UserInfo.Length!=0||address.Fragment.Length!=0)
            throw new FormatException(I18n.Diagnostic("The SoundBridge URL must come from local media sharing.", "e916d09dd85a"));
        using var session=await RcpOpen(profile,link,peer,allowed,token).ConfigureAwait(false);
        // RCP requires a connected media server even for a standalone file.
        // Reuse the currently connected server. Otherwise select the built-in
        // radio server by its documented type, never by a localized title.
        if(!session.Linked)
        {
            await session.Ok("SetServerFilter radio").ConfigureAwait(false);
            var servers=await session.List("ListServers",0,false).ConfigureAwait(false);
            if(servers.Total!=1)throw new IOException(I18n.Diagnostic("The built-in SoundBridge radio server is missing or ambiguous.", "e831fa87f4c5"));
            var linked=await session.Transaction("ServerConnect 0").ConfigureAwait(false);
            if(!linked.Contains("Connected",StringComparer.Ordinal))throw new IOException("SoundBridge radio server could not be connected.");
        }
        // Firmware generations use one of these names for the reset operation.
        if(await session.Single("ClearWorkingSong").ConfigureAwait(false)!="OK")
            await session.Ok("ClearWorkingSongInfo").ConfigureAwait(false);
        await session.Ok("SetWorkingSongInfo title "+Text(title,256)).ConfigureAwait(false);
        await session.Ok("SetWorkingSongInfo url "+Text(address.AbsoluteUri,2048)).ConfigureAwait(false);
        await session.Ok("SetWorkingSongInfo format "+format).ConfigureAwait(false);
        await session.Ok("QueueAndPlayOne working").ConfigureAwait(false);
    }
}
