using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record KdeVolumeSink(string Name,string Description,int Volume,int MaxVolume,bool Muted,bool Enabled);
public sealed record KdeVolumeListRequest(string Session,bool Confirm=false);
public sealed record KdeVolumeRequest(string Session,string Name,int? Volume=null,bool? Muted=null,bool Enable=false,string? Revision=null,bool Confirm=false);
public sealed record KdeVolumeReview(string Revision,string Session,string Peer,string Fingerprint,KdeVolumeSink Sink,
    int? Volume,bool? Muted,bool Enable);

internal sealed partial class KdeConnectSession
{
    private readonly Dictionary<string,KdeVolumeSink> remoteSinks=new(StringComparer.Ordinal);
    private KdeVolumeSink[] localSinks=[];
    private bool volumeRequested,volumePublished;
    private long nextLocalVolume;
    private void ClearVolume()
    {
        lock(gate)
        {
            remoteSinks.Clear();localSinks=[];volumeRequested=volumePublished=false;nextLocalVolume=0;
            status=status with{RemoteVolumeCount=0};
        }
    }
    private async Task RefreshVolume(CancellationToken token)
    {
        bool request;
        lock(gate)
        {
            request=review.RemoteVolume&&!volumeRequested&&remoteIncoming.Contains(KdeConnectWire.SystemVolumeRequest,StringComparer.Ordinal);
            if(request)volumeRequested=true;
        }
        if(request)await Write(KdeConnectWire.SystemVolumeRequest,new{requestSinks=true},token).ConfigureAwait(false);
        if(review.ShareSystemVolume&&Environment.TickCount64>=Interlocked.Read(ref nextLocalVolume))
        {
            Interlocked.Exchange(ref nextLocalVolume,Environment.TickCount64+3000);
            await PublishVolume(false,token).ConfigureAwait(false);
        }
    }
    private async Task PublishVolume(bool force,CancellationToken token)
    {
        if(!review.ShareSystemVolume||!remoteIncoming.Contains(KdeConnectWire.SystemVolume,StringComparer.Ordinal)||!View().Paired)return;
        KdeVolumeSink[] current;
        try{current=WindowsAudioVolume.Sinks();}
        catch(Exception error)when(error is IOException or System.Runtime.InteropServices.COMException or PlatformNotSupportedException)
        {Update(old=>old with{Issue="Windows audio outputs could not be read."});return;}
        lock(gate)
        {
            if(!status.Paired||!force&&volumePublished&&localSinks.SequenceEqual(current))return;
            localSinks=current;volumePublished=true;
        }
        await Write(KdeConnectWire.SystemVolume,new{sinkList=current},token).ConfigureAwait(false);
    }
    private static bool SinkName(string id)=>id.Length is >0 and <=512&&!id.Any(char.IsControl);
    private static int Integer(JsonElement value,string key,int fallback=-1)=>value.TryGetProperty(key,out var child)&&
        child.ValueKind==JsonValueKind.Number&&child.TryGetInt32(out int number)?number:fallback;
    private static bool? Flag(JsonElement value,string key)=>value.TryGetProperty(key,out var child)&&
        child.ValueKind is JsonValueKind.True or JsonValueKind.False?child.GetBoolean():null;
    private static string String(JsonElement value,string key)=>value.TryGetProperty(key,out var child)&&child.ValueKind==JsonValueKind.String?
        child.GetString()??"":"";
    private void ReceiveVolume(KdePacket packet)
    {
        if(packet.Size.HasValue)return;
        lock(gate)
        {
            if(!status.Paired)return;
            if(packet.Body.TryGetProperty("sinkList",out var list)&&list.ValueKind==JsonValueKind.Array)
            {
                var sinks=new Dictionary<string,KdeVolumeSink>(StringComparer.Ordinal);
                foreach(var item in list.EnumerateArray().Take(64))
                {
                    if(item.ValueKind!=JsonValueKind.Object)continue;
                    string name=String(item,"name");int limit=Integer(item,"maxVolume",100),value=Integer(item,"volume");
                    if(!SinkName(name)||limit is <1 or >10000000||value<0||value>limit||Flag(item,"muted") is not bool muted)continue;
                    sinks.TryAdd(name,new(name,TvLibrary.Title(String(item,"description"),160),value,limit,muted,Flag(item,"enabled")??false));
                }
                remoteSinks.Clear();foreach(var item in sinks)remoteSinks.Add(item.Key,item.Value);
            }
            else
            {
                string name=packet.Text("name");
                if(remoteSinks.TryGetValue(name,out var sink))
                {
                    var body=packet.Body;int limit=Integer(body,"maxVolume",sink.MaxVolume);
                    if(limit is <1 or >10000000)return;
                    int volume=Integer(body,"volume",sink.Volume);
                    if(volume<0||volume>limit)return;
                    bool enabled=Flag(body,"enabled")??sink.Enabled;
                    if(enabled&&Flag(body,"enabled")==true)
                        foreach(string other in remoteSinks.Keys.Where(key=>key!=name).ToArray())remoteSinks[other]=remoteSinks[other] with{Enabled=false};
                    remoteSinks[name]=sink with{Volume=volume,MaxVolume=limit,Muted=Flag(body,"muted")??sink.Muted,Enabled=enabled};
                }
            }
            status=status with{RemoteVolumeCount=remoteSinks.Count};
        }
    }
    internal KdeVolumeSink[] VolumeSinks(KdeVolumeListRequest request)
    {
        RequireCapability(request.Session,KdeConnectWire.SystemVolumeRequest);
        if(!review.RemoteVolume||!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm audio outputs of the coupled device.", "325defa02009"));
        lock(gate)return remoteSinks.Values.OrderBy(item=>item.Description,StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
    internal async Task<bool> RequestVolume(KdeVolumeListRequest request,CancellationToken token)
    {
        _=VolumeSinks(request);
        await Write(KdeConnectWire.SystemVolumeRequest,new{requestSinks=true},token).ConfigureAwait(false);return true;
    }
    internal KdeVolumeReview VolumeReview(KdeVolumeRequest request)
    {
        RequireCapability(request.Session,KdeConnectWire.SystemVolumeRequest);
        if(!review.RemoteVolume||request.Volume==null&&request.Muted==null&&!request.Enable)throw new FormatException(I18n.Diagnostic("Select an audio action.", "1b96b996e53f"));
        lock(gate)
        {
            if(!status.Paired||!remoteSinks.TryGetValue(request.Name,out var sink))throw new IOException(I18n.Diagnostic("This audio output is no longer available.", "51c3256e20b4"));
            if(request.Volume<0||request.Volume>sink.MaxVolume)throw new FormatException(I18n.Diagnostic("Check the volume limit of the device.", "697049f41d88"));
            string fingerprint=status.Fingerprint!;
            string revision=Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{
                Session=Id,Fingerprint=fingerprint,Sink=sink,request.Volume,request.Muted,request.Enable})));
            return new(revision,Id,status.RemoteName??status.Peer!,fingerprint,sink,request.Volume,request.Muted,request.Enable);
        }
    }
    internal async Task<bool> SetRemoteVolume(KdeVolumeRequest request,CancellationToken token)
    {
        var selection=VolumeReview(request);
        if(!request.Confirm||request.Revision!=selection.Revision)throw new FormatException(I18n.Diagnostic("Confirm the exact audio output and the change.", "b47d705deee6"));
        var body=new Dictionary<string,object>{{"name",selection.Sink.Name}};
        if(selection.Volume is int volume)body["volume"]=volume;
        if(selection.Muted is bool muted)body["muted"]=muted;
        if(selection.Enable)body["enabled"]=true;
        await Write(KdeConnectWire.SystemVolumeRequest,body,token).ConfigureAwait(false);return true;
    }
    private async Task ReceiveVolumeRequest(KdePacket packet)
    {
        if(packet.Size.HasValue)return;
        if(packet.Flag("requestSinks")){await PublishVolume(true,stop.Token).ConfigureAwait(false);return;}
        string id=packet.Text("name");
        if(!SinkName(id))return;
        int? volume=packet.Has("volume")?Integer(packet.Body,"volume"):null;
        bool? muted=Flag(packet.Body,"muted");
        if(volume is <0 or >100||packet.Has("muted")&&muted==null||volume==null&&muted==null)return;
        try
        {
            var sink=WindowsAudioVolume.Sinks().FirstOrDefault(item=>item.Name==id);
            if(sink==null||packet.Flag("enabled")&&!sink.Enabled)return;
            string change=(volume.HasValue?"Noise at "+volume.Value+" %":"")+
                (muted.HasValue?(volume.HasValue?" · ":"")+(muted.Value?"Muting":"Cancel the muting"):"");
            if(!await Consent(new(Guid.NewGuid().ToString("N"),OfferToken(),"volume",sink.Description,null,change,
                DateTimeOffset.UtcNow.AddSeconds(25))).ConfigureAwait(false))return;
            Require();if(!View().Paired)return;
            WindowsAudioVolume.Apply(id,volume,muted);
            await PublishVolume(true,stop.Token).ConfigureAwait(false);
        }
        catch(Exception error)when(error is IOException or System.Runtime.InteropServices.COMException or PlatformNotSupportedException or FormatException)
        {Update(old=>old with{Issue="Windows audio output could not be changed."});}
    }
}
