using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

// AirPlay's authenticated /command transport. The MediaRemote field numbers
// and property names follow the public protocol notes in airplay-cli DESIGN.md
// and the pyatv DeviceInfoMessage / NowPlayingClient protobuf definitions.
internal sealed class AirPlayMediaRemote(string deviceId,string sessionId,string? groupId)
{
    private const string InfoPrefix="kMRMediaRemoteNowPlayingInfo";
    private readonly ulong itemId=BinaryPrimitives.ReadUInt64LittleEndian(RandomNumberGenerator.GetBytes(8))&0x7fffffffffffffffUL;
    private readonly string artworkId=Guid.NewGuid().ToString("D");
    private readonly long attached=Environment.TickCount64;
    internal static bool Supported(string model)=>model.StartsWith("AppleTV",StringComparison.OrdinalIgnoreCase)||
        model.StartsWith("AudioAccessory",StringComparison.OrdinalIgnoreCase)||model.StartsWith("Mac",StringComparison.OrdinalIgnoreCase);

    private static void Varint(Stream stream,ulong value)
    {
        while(value>=128){stream.WriteByte((byte)((value&127)|128));value>>=7;}
        stream.WriteByte((byte)value);
    }
    private static void Number(Stream stream,int field,ulong value)
    {
        Varint(stream,(ulong)field<<3);Varint(stream,value);
    }
    private static void Data(Stream stream,int field,ReadOnlySpan<byte> value)
    {
        Varint(stream,((ulong)field<<3)|2);Varint(stream,(ulong)value.Length);stream.Write(value);
    }
    private static void Text(Stream stream,int field,string value)=>Data(stream,field,Encoding.UTF8.GetBytes(value));

    internal byte[] Registration()
    {
        using var info=new MemoryStream();
        Text(info,1,deviceId);Text(info,2,"MultiTunnelDL");Text(info,3,"Windows");
        Text(info,4,Environment.OSVersion.Version.ToString());Text(info,5,"MultiTunnelDL");
        Number(info,7,1);Number(info,8,139);Text(info,19,deviceId);Number(info,22,1);
        Text(info,41,sessionId);if(groupId!=null)Text(info,42,groupId);
        using var message=new MemoryStream();
        Number(message,1,15);Data(message,20,info.ToArray());Text(message,85,Guid.NewGuid().ToString("D"));
        using var framed=new MemoryStream();
        Varint(framed,(ulong)message.Length);message.Position=0;message.CopyTo(framed);
        return AirPlayPlist.WriteBinary(new Dictionary<string,object>
        {["params"]=new Dictionary<string,object>{["data"]=framed.ToArray()}});
    }

    private static byte[] Message(string type,Dictionary<string,object> parameters)=>AirPlayPlist.WriteBinary(
        new Dictionary<string,object>{["type"]=type,["params"]=parameters},extended:true);

    internal byte[] Client()
    {
        using var client=new MemoryStream();
        Number(client,1,(uint)Environment.ProcessId);Text(client,7,"MultiTunnelDL");
        return Message("updateMRNowPlayingClient",new(){["mrNowPlayingClient"]=client.ToArray()});
    }

    internal static byte[] State(int state)=>Message("updateMRPlaybackState",new(){["mrPlaybackState"]=state});

    internal static byte[] Commands(bool seek)
    {
        var commands=new List<object>();
        foreach(int command in seek?new[]{0,1,2,3,24}:new[]{0,1,2,3})
        {
            var properties=new Dictionary<string,object>{["kCommandInfoCommandKey"]=command,["kCommandInfoEnabledKey"]=true};
            if(command==24)properties["kCommandInfoOptionsKey"]=new Dictionary<string,object>
            {
                ["kMRMediaRemoteCommandInfoCanBeControlledByScrubbingKey"]=true,
                ["kMRMediaRemoteCommandInfoSupportsReferencePosition"]=false
            };
            commands.Add(AirPlayPlist.WriteBinary(properties));
        }
        return Message("updateMRSupportedCommands",new(){["mrSupportedCommandsFromSender"]=commands.ToArray()});
    }

    internal byte[] NowPlaying(string title,string artist,string album,double? duration,double position,int state,
        bool update,EmbeddedArtwork? artwork=null)
    {
        var info=new Dictionary<string,object>
        {
            [InfoPrefix+"ElapsedTime"]=Math.Max(0,position),[InfoPrefix+"PlaybackRate"]=state==1?1d:0d,
            [InfoPrefix+"DefaultPlaybackRate"]=1d,[InfoPrefix+"Timestamp"]=DateTimeOffset.UtcNow
        };
        if(!update)
        {
            info[InfoPrefix+"Title"]=title;info[InfoPrefix+"Artist"]=artist;info[InfoPrefix+"Album"]=album;
            if(duration is >0)info[InfoPrefix+"Duration"]=duration.Value;
            else info[InfoPrefix+"IsAlwaysLive"]=true;
            info[InfoPrefix+"MediaType"]="MRMediaRemoteMediaTypeMusic";info[InfoPrefix+"UniqueIdentifier"]=itemId;
            if(ArtworkUsable(artwork))
            {
                info[InfoPrefix+"ArtworkIdentifier"]=artworkId;
                info[InfoPrefix+"ArtworkMIMEType"]="image/jpeg";info[InfoPrefix+"ArtworkData"]=artwork!.Bytes;
            }
        }
        return Message("updateMRNowPlayingInfo",new(){["type"]="npi-text",["mergePolicy"]=update?"update":"replace",["params"]=info});
    }

    // The existing binary-plist writer is limited to 128 KiB per binary item.
    internal static bool ArtworkUsable(EmbeddedArtwork? image)=>image is {Mime:"image/jpeg",Bytes.Length:>=4 and <=128*1024}
        &&image.Bytes.AsSpan().StartsWith(new byte[]{0xff,0xd8})&&image.Bytes.AsSpan().EndsWith(new byte[]{0xff,0xd9});

    internal sealed record ReceiverMetadata(bool Replace,string? Title,string? Artist,string? Album,
        long? PositionMs,long? DurationMs,EmbeddedArtwork? Artwork);
    internal static ReceiverMetadata? ReadReceiverMetadata(byte[] payload)
    {
        if(payload.Length>256*1024)throw new FormatException(I18n.Diagnostic("AirPlay media data is too big.", "049d6d8b74f8"));
        var root=AirPlayPlist.ReadObject(payload);
        if(root.GetValueOrDefault("params") is not Dictionary<string,object?> parameters)
            throw new FormatException(I18n.Diagnostic("AirPlay media data is missing.", "5abe710b3e82"));
        // These messages announce the sender's MediaRemote client or its
        // capabilities. No executable action or callback is accepted here.
        if(root.GetValueOrDefault("type") is not string type)
        {
            if(parameters.GetValueOrDefault("data") is byte[]{Length:>0 and <=65536})return null;
            throw new FormatException(I18n.Diagnostic("Unknown AirPlay media event.", "36644fcf8fb7"));
        }
        if(type is "updateMRNowPlayingClient" or "updateMRPlaybackState" or "updateMRSupportedCommands")return null;
        if(type!="updateMRNowPlayingInfo"||parameters.GetValueOrDefault("params") is not Dictionary<string,object?> info||
            parameters.GetValueOrDefault("mergePolicy") is not ("replace" or "update"))
            throw new FormatException(I18n.Diagnostic("Unknown AirPlay media data.", "3349a3c873c1"));
        string? TextValue(string name)=>info.GetValueOrDefault(InfoPrefix+name) is string value?TvLibrary.Title(value,350):null;
        long? TimeValue(string name)
        {
            double? seconds=info.GetValueOrDefault(InfoPrefix+name) switch{double real=>real,long integer=>integer,_=>null};
            return seconds is double amount&&double.IsFinite(amount)&&amount is >=0 and <=604800?
                (long)Math.Round(amount*1000):null;
        }
        EmbeddedArtwork? artwork=null;
        if(info.GetValueOrDefault(InfoPrefix+"ArtworkData") is byte[]{Length:>=24 and <=128*1024} bytes&&
            info.GetValueOrDefault(InfoPrefix+"ArtworkMIMEType") is string mime)
            artwork=AirPlayReceiveProtocol.Artwork(bytes,mime);
        return new(Equals(parameters["mergePolicy"],"replace"),TextValue("Title"),TextValue("Artist"),TextValue("Album"),
            TimeValue("ElapsedTime"),TimeValue("Duration"),artwork);
    }

    internal sealed record RemoteCommand(string Name,double? Position=null,bool Relative=false);
    internal RemoteCommand? Parse(byte[] payload)
    {
        if(payload.Length>64*1024)return null;
        var root=AirPlayPlist.ReadObject(payload);
        if(!Equals(root.GetValueOrDefault("type"),"sendMediaRemoteCommand"))return null;
        string? name=root.GetValueOrDefault("value") as string;
        if(string.IsNullOrEmpty(name))
        {
            name=(root.GetValueOrDefault("modernMediaRemoteCommand") as string) switch
            {"0"=>"play","1"=>"paus","2"=>"plps","3"=>"stop","24"=>"spos",_=>null};
        }
        if(name=="paus"&&!root.ContainsKey("params")&&Environment.TickCount64-attached<30000)return null;
        if(name=="spos"||name is "skpf" or "skpb")
        {
            string option=name=="spos"?"kMRMediaRemoteOptionPlaybackPosition":"kMRMediaRemoteOptionSkipInterval";
            double? value=FindNumber(root.GetValueOrDefault("params"),option,0);
            if(value is not double seconds||!double.IsFinite(seconds)||seconds<0||seconds>604800)return null;
            return new("seek",name=="skpb"?-seconds:seconds,name!="spos");
        }
        return name switch{"play"=>new("resume"),"paus"=>new("pause"),"plps"=>new("toggle"),"stop"=>new("stop"),_=>null};
    }

    private static double? FindNumber(object? item,string key,int depth)
    {
        if(depth>6)return null;
        if(item is Dictionary<string,object?> map)
        {
            if(map.TryGetValue(key,out var value))
                return value switch{double real=>real,long integer=>integer,_=>null};
            foreach(var child in map.Values)
                if(FindNumber(child,key,depth+1) is {} match)return match;
        }
        else if(item is object?[] array)
            foreach(var child in array)if(FindNumber(child,key,depth+1) is {} match)return match;
        return null;
    }
}
