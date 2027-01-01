using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record KdeClipboardRequest(string Session,string Text,string? Revision=null,bool Confirm=false);
public sealed record KdeClipboardReview(string Revision,string Session,string Peer,string Fingerprint,int Bytes);
public sealed record KdeMediaPlayer(string Id,string? Title=null,string? Artist=null,string? Album=null,long? Position=null,long? Duration=null,
    int? Volume=null,bool Playing=false,bool CanPlay=false,bool CanPause=false,bool CanNext=false,bool CanPrevious=false,bool CanSeek=false,
    bool? Shuffle=null,string? Repeat=null,DateTimeOffset? Updated=null);
public sealed record KdeMediaRequest(string Session,string Action,string? Player=null,long? Value=null,bool Confirm=false);
public sealed record KdeFindRequest(string Session,bool Confirm=false);
internal sealed record KdeLocalPlayer(string Id,string Profile,bool Playing,bool Video,bool CanSeek,bool CanNext,bool CanPrevious,
    long Position,long Duration,string Title,string? Artist,string? Album,bool Private);
internal sealed record KdeLocalPlayerCommand(string Session,string Player,string Profile,string Action,long? Value,DateTimeOffset Expires);

internal sealed partial class KdeConnectSession
{
    private readonly Func<KdeLocalPlayer?>? player;
    private readonly Func<string,KdeLocalPlayer,string,long?,bool>? playerCommand;
    private readonly Dictionary<string,KdeMediaPlayer> remotePlayers=new(StringComparer.Ordinal);
    private string? lastClipboardHash;
    private long clipboardTimestamp;
    private long nextExtraUpdate;
    private KdeLocalPlayer? lastPlayer;
    private (int Level,bool Charging)? lastPower;
    private DateTimeOffset lastFind=DateTimeOffset.MinValue;

    private string[] IncomingCapabilities()
    {
        var result=new List<string>(KdeConnectWire.Incoming);
        if(review.Clipboard)result.AddRange([KdeConnectWire.Clipboard,KdeConnectWire.ClipboardConnect,KdeConnectWire.ClipboardFile]);
        if(review.RemoteMedia)result.Add(KdeConnectWire.Mpris);
        if(review.SharePlayer)result.Add(KdeConnectWire.MprisRequest);
        if(review.ShareBattery)result.Add(KdeConnectWire.BatteryRequest);
        if(review.FindDevice)result.Add(KdeConnectWire.FindPhone);
        if(review.ReceiveNotifications)result.Add(KdeConnectWire.Notification);
        if(review.ShareNotifications)result.Add(KdeConnectWire.NotificationRequest);
        if(review.RemoteInput)result.AddRange([KdeConnectWire.MousepadEcho,KdeConnectWire.MousepadKeyboardState]);
        if(review.ReceiveInput)result.Add(KdeConnectWire.MousepadRequest);
        if(review.RemoteCommands)result.AddRange([KdeConnectWire.RunCommand,KdeConnectWire.RunCommandOutput]);
        if(review.ShareCommands)result.Add(KdeConnectWire.RunCommandRequest);
        if(review.RemoteVolume)result.Add(KdeConnectWire.SystemVolume);
        if(review.ShareSystemVolume)result.Add(KdeConnectWire.SystemVolumeRequest);
        if(review.ReceiveCalls)result.Add(KdeConnectWire.Telephony);
        if(review.ReceiveConnectivity)result.Add(KdeConnectWire.Connectivity);
        if(review.RemoteSftp)result.Add(KdeConnectWire.Sftp);
        if(review.ShareSftp)result.Add(KdeConnectWire.SftpRequest);
        if(review.ReceivePresenter)result.Add(KdeConnectWire.Presenter);
        return result.ToArray();
    }
    private string[] OutgoingCapabilities()
    {
        var result=new List<string>(KdeConnectWire.Outgoing){KdeConnectWire.FindPhone};
        if(review.Clipboard)result.AddRange([KdeConnectWire.Clipboard,KdeConnectWire.ClipboardConnect]);
        if(review.RemoteMedia)result.Add(KdeConnectWire.MprisRequest);
        if(review.SharePlayer)result.Add(KdeConnectWire.Mpris);
        if(review.ShareBattery)result.Add(KdeConnectWire.Battery);
        if(review.ReceiveNotifications)result.AddRange([KdeConnectWire.NotificationRequest,KdeConnectWire.NotificationAction,KdeConnectWire.NotificationReply]);
        if(review.ShareNotifications)result.Add(KdeConnectWire.Notification);
        if(review.RemoteInput)result.Add(KdeConnectWire.MousepadRequest);
        if(review.ReceiveInput)result.AddRange([KdeConnectWire.MousepadEcho,KdeConnectWire.MousepadKeyboardState]);
        if(review.RemoteCommands)result.Add(KdeConnectWire.RunCommandRequest);
        if(review.ShareCommands)result.AddRange([KdeConnectWire.RunCommand,KdeConnectWire.RunCommandOutput]);
        if(review.RemoteVolume)result.Add(KdeConnectWire.SystemVolumeRequest);
        if(review.ShareSystemVolume)result.Add(KdeConnectWire.SystemVolume);
        if(review.ReceiveCalls)result.Add(KdeConnectWire.TelephonyMute);
        if(review.ReceiveConnectivity)result.Add(KdeConnectWire.ConnectivityRequest);
        if(review.RemoteSftp)result.Add(KdeConnectWire.SftpRequest);
        if(review.ShareSftp)result.Add(KdeConnectWire.Sftp);
        if(review.RemotePresenter)result.Add(KdeConnectWire.Presenter);
        return result.ToArray();
    }
    private void RequireCapability(string id,string packet)
    {
        RequireSession(id);
        var current=View();
        if(!current.Paired||!remoteIncoming.Contains(packet,StringComparer.Ordinal))
            throw new IOException(I18n.Diagnostic("The coupled device does not offer this KDE Connect function.", "435124c24104"));
    }
    internal KdeClipboardReview ClipboardReview(KdeClipboardRequest request)
    {
        RequireCapability(request.Session,KdeConnectWire.Clipboard);
        int bytes=Encoding.UTF8.GetByteCount(request.Text);
        if(!review.Clipboard||bytes>16384)throw new FormatException(I18n.Diagnostic("KDE Connect clipboard is disabled or the text is too long.", "c5092ce93ded"));
        var view=View();string fingerprint=view.Fingerprint!;
        string digest=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(request.Text)));
        string revision=Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{Session=Id,Fingerprint=fingerprint,Text=digest})));
        return new(revision,Id,view.RemoteName??view.Peer!,fingerprint,bytes);
    }
    internal async Task<bool> SendClipboard(KdeClipboardRequest request,CancellationToken token)
    {
        var selection=ClipboardReview(request);
        if(!request.Confirm||request.Revision!=selection.Revision)throw new FormatException(I18n.Diagnostic("Confirm the exact clipboard text.", "e0de566165a0"));
        await Write(KdeConnectWire.Clipboard,new{content=request.Text},token).ConfigureAwait(false);return true;
    }
    private async Task ReceiveClipboard(KdePacket packet)
    {
        if(!review.Clipboard||packet.Size.HasValue||!packet.Body.TryGetProperty("content",out var content)||content.ValueKind!=JsonValueKind.String)return;
        string text=packet.Text("content");
        if(Encoding.UTF8.GetByteCount(text)>16384)return;
        if(packet.Type==KdeConnectWire.ClipboardConnect)
        {
            long timestamp=packet.Number("timestamp");
            if(timestamp<=0||timestamp<=clipboardTimestamp||timestamp>DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeMilliseconds())return;
            clipboardTimestamp=timestamp;
        }
        string hash=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        if(hash==lastClipboardHash)return;
        lastClipboardHash=hash;
        string id=Guid.NewGuid().ToString("N");
        if(await Consent(new(id,OfferToken(),"clipboard","Clipboard",null,text,DateTimeOffset.UtcNow.AddSeconds(25))).ConfigureAwait(false))
            Update(old=>old with{LastText=text,LastLink=null});
    }
    private static string MediaText(string? text)=>TvLibrary.Title(text,256);
    private static string? PlayerId(string? value)=>value is {Length:>0 and <=256}&&!value.Any(char.IsControl)?value:null;
    private void ReceivePlayers(KdePacket packet)
    {
        if(!review.RemoteMedia||packet.Size.HasValue)return;
        lock(gate)
        {
            if(packet.Body.TryGetProperty("playerList",out var list)&&list.ValueKind==JsonValueKind.Array)
            {
                string[] names=list.EnumerateArray().Take(64)
                    .Where(item=>item.ValueKind==JsonValueKind.String).Select(item=>PlayerId(item.GetString()))
                    .OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
                foreach(string key in remotePlayers.Keys.Where(key=>!names.Contains(key,StringComparer.Ordinal)).ToArray())remotePlayers.Remove(key);
                foreach(string id in names)remotePlayers.TryAdd(id,new(id));
            }
            string? playerId=PlayerId(packet.Text("player"));
            if(playerId!=null&&(remotePlayers.ContainsKey(playerId)||remotePlayers.Count<64))
            {
                var old=remotePlayers.GetValueOrDefault(playerId)??new(playerId);
                string Text(string key,string? prior)=>packet.Has(key)?MediaText(packet.Text(key)):prior??"";
                bool Flag(string key,bool prior)=>packet.Has(key)?packet.Flag(key):prior;
                long? Time(string key,long? prior)=>packet.Has(key)?Math.Clamp(packet.Number(key),0,604800000):prior;
                int? volume=packet.Has("volume")?(int)Math.Clamp(packet.Number("volume"),0,100):old.Volume;
                remotePlayers[playerId]=old with{Title=Text("title",old.Title),Artist=Text("artist",old.Artist),Album=Text("album",old.Album),
                    Position=Time("pos",old.Position),Duration=Time("length",old.Duration),Volume=volume,
                    Playing=Flag("isPlaying",old.Playing),CanPlay=Flag("canPlay",old.CanPlay),CanPause=Flag("canPause",old.CanPause),
                    CanNext=Flag("canGoNext",old.CanNext),CanPrevious=Flag("canGoPrevious",old.CanPrevious),CanSeek=Flag("canSeek",old.CanSeek),
                    Shuffle=packet.Has("shuffle")?packet.Flag("shuffle"):old.Shuffle,Repeat=Text("loopStatus",old.Repeat),Updated=DateTimeOffset.UtcNow};
            }
            status=status with{Players=remotePlayers.Values.OrderBy(value=>value.Id,StringComparer.CurrentCultureIgnoreCase).ToArray()};
        }
    }
    internal async Task<bool> ControlRemoteMedia(KdeMediaRequest request,CancellationToken token)
    {
        RequireCapability(request.Session,KdeConnectWire.MprisRequest);
        if(!review.RemoteMedia||!request.Confirm)throw new FormatException(I18n.Diagnostic("KDE Connect media action confirmed.", "154d0891387c"));
        if(request.Action=="list")
        {
            await Write(KdeConnectWire.MprisRequest,new{requestPlayerList=true},token).ConfigureAwait(false);return true;
        }
        KdeMediaPlayer selected;
        lock(gate)selected=request.Player!=null&&remotePlayers.TryGetValue(request.Player,out var found)?found:
            throw new FormatException(I18n.Diagnostic("Select a found remote player.", "f312e8dd772e"));
        var body=new Dictionary<string,object>{{"player",selected.Id},{"requestNowPlaying",true},{"requestVolume",true}};
        string action=request.Action;
        switch(action)
        {
            case "status":break;
            case "play" when selected.CanPlay:body["action"]="Play";break;
            case "pause" when selected.CanPause:body["action"]="Pause";break;
            case "toggle" when selected.CanPlay||selected.CanPause:body["action"]="PlayPause";break;
            case "stop":body["action"]="Stop";break;
            case "next" when selected.CanNext:body["action"]="Next";break;
            case "previous" when selected.CanPrevious:body["action"]="Previous";break;
            case "position" when selected.CanSeek&&request.Value is >=0 and <=604800000:body["SetPosition"]=request.Value.Value;break;
            case "seek" when selected.CanSeek&&request.Value is >=-600000 and <=600000:body["Seek"]=request.Value.Value*1000;break;
            case "volume" when selected.Volume.HasValue&&request.Value is >=0 and <=100:body["setVolume"]=request.Value.Value;break;
            case "shuffle" when selected.Shuffle.HasValue&&request.Value is 0 or 1:body["setShuffle"]=request.Value==1;break;
            case "repeat" when (selected.Repeat is "None" or "Track" or "Playlist")&&request.Value is >=0 and <=2:
                body["setLoopStatus"]=new[]{"None","Track","Playlist"}[(int)request.Value.Value];break;
            default:throw new FormatException(I18n.Diagnostic("This media action is not available for the selected player.", "7b940e5f5baa"));
        }
        await Write(KdeConnectWire.MprisRequest,body,token).ConfigureAwait(false);return true;
    }
    private async Task SendLocalPlayer(KdeLocalPlayer? current,bool list,CancellationToken token)
    {
        if(!review.SharePlayer||!remoteIncoming.Contains(KdeConnectWire.Mpris,StringComparer.Ordinal))return;
        if(list)await Write(KdeConnectWire.Mpris,new{playerList=current==null?Array.Empty<string>():new[]{current.Id},
            supportAlbumArtPayload=false},token).ConfigureAwait(false);
        if(current==null)return;
        bool details=review.SharePlayerDetails&&!current.Private;
        await Write(KdeConnectWire.Mpris,new{player=current.Id,title=details?MediaText(current.Title):current.Video?"Video":"Audio",
            artist=details?MediaText(current.Artist):"",album=details?MediaText(current.Album):"",
            nowPlaying=details?MediaText(current.Title):"MultiTunnelDL",pos=current.Position,length=current.Duration,
            isPlaying=current.Playing,canPlay=true,canPause=true,canGoNext=current.CanNext,canGoPrevious=current.CanPrevious,canSeek=current.CanSeek},token).ConfigureAwait(false);
    }
    private async Task ReceiveMediaRequest(KdePacket packet)
    {
        if(!review.SharePlayer||packet.Size.HasValue)return;
        var current=player?.Invoke();string id=packet.Text("player");
        if(packet.Flag("requestPlayerList")||current==null||current.Id!=id)
        {await SendLocalPlayer(current,true,stop.Token).ConfigureAwait(false);return;}
        string? action=packet.Text("action") switch
        {
            "Play"=>"play","Pause"=>"pause","PlayPause"=>"toggle","Stop"=>"stop",
            "Next" when current.CanNext=>"next","Previous" when current.CanPrevious=>"previous",_=>null
        };
        long? value=null;
        if(action==null&&current.CanSeek&&packet.Has("SetPosition"))
        {long candidate=packet.Number("SetPosition",-1);if(candidate>=0&&candidate<=current.Duration){action="position";value=candidate;}}
        if(action==null&&current.CanSeek&&packet.Has("Seek"))
        {long shift=packet.Number("Seek")/1000;if(shift is >=-600000 and <=600000){action="position";value=Math.Clamp(current.Position+shift,0,current.Duration);}}
        if(action!=null)_=playerCommand?.Invoke(Id,current,action,value);
        if(packet.Flag("requestNowPlaying")||packet.Flag("requestVolume"))await SendLocalPlayer(current,false,stop.Token).ConfigureAwait(false);
    }
    internal async Task<bool> Find(KdeFindRequest request,CancellationToken token)
    {
        RequireCapability(request.Session,KdeConnectWire.FindPhone);
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Let the coupled device ring confirm.", "1182ecada132"));
        await Write(KdeConnectWire.FindPhone,new{},token).ConfigureAwait(false);return true;
    }
    private async Task ReceiveExtra(KdePacket packet)
    {
        switch(packet.Type)
        {
            case KdeConnectWire.RunCommand when review.RemoteCommands:ReceiveCommandList(packet);break;
            case KdeConnectWire.RunCommandOutput when review.RemoteCommands:ReceiveCommandOutput(packet);break;
            case KdeConnectWire.RunCommandRequest when review.ShareCommands:await ReceiveCommandRequest(packet).ConfigureAwait(false);break;
            case KdeConnectWire.SystemVolume when review.RemoteVolume:ReceiveVolume(packet);break;
            case KdeConnectWire.SystemVolumeRequest when review.ShareSystemVolume:await ReceiveVolumeRequest(packet).ConfigureAwait(false);break;
            case KdeConnectWire.Telephony when review.ReceiveCalls:ReceiveCall(packet);break;
            case KdeConnectWire.Connectivity when review.ReceiveConnectivity:ReceiveConnectivity(packet);break;
            case KdeConnectWire.Sftp when review.RemoteSftp:ReceiveSftp(packet);break;
            case KdeConnectWire.SftpRequest when review.ShareSftp:ReceiveSftpShareRequest(packet);break;
            case KdeConnectWire.Presenter when review.ReceivePresenter:ReceivePresenter(packet);break;
            case KdeConnectWire.Clipboard:case KdeConnectWire.ClipboardConnect:await ReceiveClipboard(packet).ConfigureAwait(false);break;
            case KdeConnectWire.ClipboardFile when review.Clipboard&&packet.Size.HasValue:
                await Receive(packet).ConfigureAwait(false);break;
            case KdeConnectWire.Mpris:ReceivePlayers(packet);break;
            case KdeConnectWire.MprisRequest:await ReceiveMediaRequest(packet).ConfigureAwait(false);break;
            case KdeConnectWire.Notification when review.ReceiveNotifications:ReceiveNotification(packet);break;
            case KdeConnectWire.NotificationRequest when review.ShareNotifications:
                await ReceiveNotificationRequest(packet).ConfigureAwait(false);break;
            case KdeConnectWire.MousepadKeyboardState when review.RemoteInput:
                if(packet.Has("state"))Update(old=>old with{RemoteKeyboardReady=packet.Flag("state")});break;
            case KdeConnectWire.MousepadRequest when review.ReceiveInput:
                await ReceiveInput(packet).ConfigureAwait(false);break;
            case KdeConnectWire.BatteryRequest when review.ShareBattery:
                await SendPower(stop.Token,true).ConfigureAwait(false);break;
            case KdeConnectWire.FindPhone when review.FindDevice:
                var now=DateTimeOffset.UtcNow;
                if(now-lastFind>TimeSpan.FromSeconds(10)){lastFind=now;Update(old=>old with{RingRequested=now});}
                break;
        }
    }
    private async Task RefreshExtras(CancellationToken token)
    {
        if(!View().Paired||Environment.TickCount64<nextExtraUpdate)return;
        nextExtraUpdate=Environment.TickCount64+1000;
        if(review.ReceiveNotifications)await RequestNotificationList(token).ConfigureAwait(false);
        if(review.RemoteCommands||review.ShareCommands)await RefreshCommands(token).ConfigureAwait(false);
        if(review.RemoteVolume||review.ShareSystemVolume)await RefreshVolume(token).ConfigureAwait(false);
        if(review.ReceiveCalls)RefreshCalls();
        if(review.RemoteSftp)RefreshSftp();
        if(review.ShareSftp)RefreshSftpShare();
        if(review.ReceiveConnectivity)await RefreshConnectivity(token).ConfigureAwait(false);
        if(review.SharePlayer)
        {
            var current=player?.Invoke();
            bool list=current?.Id!=lastPlayer?.Id;
            bool changed=list||current!=null&&lastPlayer!=null&&
                ((current with{Position=lastPlayer.Position})!=lastPlayer||Math.Abs(current.Position-lastPlayer.Position)>5000);
            if(changed){await SendLocalPlayer(current,list,token).ConfigureAwait(false);lastPlayer=current;}
            Update(old=>old with{SharingPlayer=current!=null});
        }
        if(review.ShareBattery)await SendPower(token,false).ConfigureAwait(false);
        if(review.ReceiveInput)await SendInputState(token).ConfigureAwait(false);
    }
    internal bool CanControlLocalPlayer=>(review.SharePlayer||review.PausePlayerOnCall)&&Active&&View().Paired;
    private async Task SendPower(CancellationToken token,bool force)
    {
        if(!OperatingSystem.IsWindows()||!remoteIncoming.Contains(KdeConnectWire.Battery,StringComparer.Ordinal)||
            !GetSystemPowerStatus(out var power)||power.Percent>100||(power.BatteryFlag&128)!=0)return;
        var current=((int)power.Percent,power.AcLine==1);
        if(!force&&lastPower==current)return;
        await Write(KdeConnectWire.Battery,new{currentCharge=current.Item1,isCharging=current.Item2,thresholdEvent=0},token).ConfigureAwait(false);
        lastPower=current;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        internal byte AcLine,BatteryFlag,Percent,SystemStatus;
        internal uint RemainingSeconds,TotalSeconds;
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);
}
