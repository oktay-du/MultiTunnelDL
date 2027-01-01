using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal sealed partial class DaapLibraryServer
{
    private sealed record SonicRepresentation(string Container,string? Codec,int? Channels,long? Bitrate,int? Rate,int? Bits,string? Profile=null)
    {
        internal Dictionary<string,object?> Describe()=>SonicMap(("protocol","http"),("container",Container),("codec",Codec),
            ("audioChannels",Channels),("audioBitrate",Bitrate),("audioSamplerate",Rate),("audioBitdepth",Bits),("audioProfile",Profile));
    }
    private sealed record SonicConversionTicket(uint Track,string Client,string Format,int Bitrate,DateTimeOffset Until);
    private readonly Dictionary<string,SonicConversionTicket> sonicConversions=new(StringComparer.Ordinal);
    private readonly object sonicConversionGate=new();
    private static JsonElement JsonField(JsonElement value,string key)=>value.ValueKind==JsonValueKind.Object&&value.TryGetProperty(key,out var field)?field:default;
    private static string? JsonString(JsonElement value,string key,int maximum=256)
    {
        var field=JsonField(value,key);
        if(field.ValueKind!=JsonValueKind.String)return null;
        string? text=field.GetString();
        return text!=null&&text.Length<=maximum&&!text.Any(char.IsControl)?text:null;
    }
    private static long JsonLimit(JsonElement value,string key)
    {
        var field=JsonField(value,key);
        if(field.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)return 0;
        if(field.ValueKind!=JsonValueKind.Number||!field.TryGetInt64(out long result)||result<0||result>10000000000L)
            throw new SonicError(10,"Invalid client playback limit");
        return result;
    }
    private static JsonElement[] JsonItems(JsonElement value,string key)
    {
        var field=JsonField(value,key);
        if(field.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)return [];
        if(field.ValueKind!=JsonValueKind.Array||field.GetArrayLength()>64)throw new SonicError(10,"Invalid client playback profile");
        return field.EnumerateArray().ToArray();
    }
    private static string[] JsonNames(JsonElement value,string key)
    {
        var items=JsonItems(value,key);
        return items.Select(item=>
        {
            if(item.ValueKind!=JsonValueKind.String||item.GetString() is not {Length:>0 and <=128} text||text.Any(char.IsControl))
                throw new SonicError(10,"Invalid client profile value");
            return text;
        }).ToArray();
    }
    private static bool NameMatches(IEnumerable<string> values,string? expected)
    {
        string[] all=values.ToArray();
        return all.Length==0||expected!=null&&all.Contains(expected,StringComparer.OrdinalIgnoreCase);
    }
    private static bool Within(long? actual,long limit)=>limit==0||actual.HasValue&&actual.Value<=limit;
    private static SonicRepresentation SourceRepresentation(DaapLibraryTrack track)
    {
        string container=track.Format switch{"m4a" or "m4b"=>"mp4","aif"=>"aiff","opus"=>"ogg",_=>track.Format};
        string? codec=track.Codec??(track.Format switch{"mp3"=>"mp3","flac"=>"flac","aac"=>"aac","opus"=>"opus",_=>null});
        return new(container,codec,track.Channels,track.BitrateKbps is >0?track.BitrateKbps.Value*1000L:null,
            track.SampleRate,track.BitDepth,track.AudioProfile);
    }
    private static bool CodecAllows(JsonElement[] profiles,SonicRepresentation representation)
    {
        foreach(var profile in profiles)
        {
            if(JsonString(profile,"type")!="AudioCodec")continue;
            if(!string.Equals(JsonString(profile,"name"),representation.Codec,StringComparison.OrdinalIgnoreCase))continue;
            foreach(var limit in JsonItems(profile,"limitations"))
            {
                string? name=JsonString(limit,"name"),comparison=JsonString(limit,"comparison");
                bool required=JsonField(limit,"required").ValueKind==JsonValueKind.True;
                string[] values=JsonNames(limit,"values");
                object? actual=name switch
                {
                    "audioChannels"=>representation.Channels,"audioBitrate"=>representation.Bitrate,"audioSamplerate"=>representation.Rate,
                    "audioBitdepth"=>representation.Bits,"audioProfile"=>representation.Profile,_=>null
                };
                if(actual==null||values.Length==0)
                {if(required)return false;continue;}
                string text=Convert.ToString(actual,CultureInfo.InvariantCulture)??"";
                bool matches=comparison switch
                {
                    "Equals"=>values.Contains(text,StringComparer.OrdinalIgnoreCase),
                    "NotEquals"=>!values.Contains(text,StringComparer.OrdinalIgnoreCase),
                    "LessThanEqual" or "GreaterThanEqual" when long.TryParse(text,NumberStyles.Integer,CultureInfo.InvariantCulture,out long a)&&
                        long.TryParse(values[0],NumberStyles.Integer,CultureInfo.InvariantCulture,out long b)=>comparison=="LessThanEqual"?a<=b:a>=b,
                    _=>!required
                };
                if(!matches)return false;
            }
        }
        return true;
    }
    private static bool DirectAllows(JsonElement[] profiles,JsonElement[] codecs,SonicRepresentation source,long maximum)
    {
        if(!Within(source.Bitrate,maximum)||!CodecAllows(codecs,source))return false;
        foreach(var profile in profiles)
            if(NameMatches(JsonNames(profile,"containers"),source.Container)&&NameMatches(JsonNames(profile,"audioCodecs"),source.Codec)&&
                NameMatches(JsonNames(profile,"protocols"),"http")&&Within(source.Channels,JsonLimit(profile,"maxAudioChannels")))return true;
        return false;
    }
    private static (SonicRepresentation Shape,string Format,int Bitrate)? TargetRepresentation(JsonElement[] profiles,JsonElement[] codecs,long max,long maxTranscode)
    {
        long cap=Math.Min(max==0?long.MaxValue:max,maxTranscode==0?long.MaxValue:maxTranscode);
        foreach(var profile in profiles)
        {
            if(JsonString(profile,"protocol")!="http"||!Within(2,JsonLimit(profile,"maxAudioChannels")))continue;
            string? container=JsonString(profile,"container"),codec=JsonString(profile,"audioCodec");
            if(container=="mp3"&&codec=="mp3")
            {
                int[] rates=[320,256,224,192,160,128,112,96,80,64,56,48,40,32];
                long mp3Cap=cap==long.MaxValue?192000:cap;
                foreach(int rate in rates)
                {
                    var shape=new SonicRepresentation("mp3","mp3",2,rate*1000L,44100,null);
                    if(Within(shape.Bitrate,mp3Cap)&&CodecAllows(codecs,shape))return(shape,"mp3",rate);
                }
            }
            else if(container=="wav"&&(codec is "pcm_s16le" or "pcm"))
            {
                var shape=new SonicRepresentation("wav","pcm_s16le",2,1411200,44100,16);
                if(Within(shape.Bitrate,cap)&&CodecAllows(codecs,shape))return(shape,"wav",RokuAudioTranscode.Mp3Kbps);
            }
        }
        return null;
    }
    private string StoreSonicConversion(uint track,string client,string format,int bitrate)
    {
        lock(sonicConversionGate)
        {
            DateTimeOffset now=DateTimeOffset.UtcNow;
            foreach(var item in sonicConversions.Where(item=>item.Value.Until<=now).Select(item=>item.Key).ToArray())sonicConversions.Remove(item);
            if(sonicConversions.Count>=128)sonicConversions.Remove(sonicConversions.MinBy(item=>item.Value.Until).Key);
            string ticket=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
            sonicConversions[ticket]=new(track,client,format,bitrate,Until);return ticket;
        }
    }
    private async Task SonicModernDecision(Stream network,Request request,SonicCatalog music,CancellationTokenSource idle)
    {
        if(!review.SubsonicTranscode||rokuAudio==null)throw new SonicError(0,"Transcoding is disabled");
        if(request.Method!="POST"||request.Query.GetValueOrDefault("mediaType")!="song")
            throw new SonicError(10,"A song and a JSON capability request are required");
        var track=music.Track(SonicRequired(request,"mediaId"))??throw new SonicError(70,"Media not found");
        int length=int.Parse(request.Headers["Content-Length"],CultureInfo.InvariantCulture);
        if(length==0)throw new SonicError(10,"Missing client capabilities");
        if(request.Headers.ContainsKey("Expect"))await network.WriteAsync("HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray(),idle.Token).ConfigureAwait(false);
        byte[] body=new byte[length];
        try
        {
            await network.ReadExactlyAsync(body,idle.Token).ConfigureAwait(false);
            using var document=JsonDocument.Parse(body,new JsonDocumentOptions{MaxDepth=20});
            JsonElement client=document.RootElement;
            if(client.ValueKind!=JsonValueKind.Object||JsonString(client,"name") is not {Length:>0}||
                JsonString(client,"platform") is not {Length:>0})throw new SonicError(10,"Invalid client capabilities");
            long maximum=JsonLimit(client,"maxAudioBitrate"),maxConvert=JsonLimit(client,"maxTranscodingAudioBitrate");
            var codecs=JsonItems(client,"codecProfiles");var source=SourceRepresentation(track);
            bool direct=DirectAllows(JsonItems(client,"directPlayProfiles"),codecs,source,maximum);
            var result=TargetRepresentation(JsonItems(client,"transcodingProfiles"),codecs,maximum,maxConvert);
            string? parameters=result is {} offer?StoreSonicConversion(track.Id,SonicClient(request),offer.Format,offer.Bitrate):null;
            var decision=SonicMap(("canDirectPlay",direct),("canTranscode",result.HasValue),
                ("transcodeReason",direct?Array.Empty<string>():new[]{"Source does not match a direct play profile"}),
                ("errorReason",!direct&&!result.HasValue?"No supported HTTP audio profile":""),("transcodeParams",parameters),
                ("sourceStream",source.Describe()),("transcodeStream",result is {} selected?selected.Shape.Describe():null));
            await SonicReply(network,request,idle.Token,SonicMap(("transcodeDecision",decision))).ConfigureAwait(false);
        }
        catch(JsonException){throw new SonicError(10,"Invalid client capability JSON");}
        finally{CryptographicOperations.ZeroMemory(body);}
    }
    private async Task SonicModernStream(Stream network,Request request,SonicCatalog music,CancellationTokenSource idle)
    {
        if(!review.SubsonicTranscode||rokuAudio==null)throw new SonicError(0,"Transcoding is disabled");
        if(request.Method is not ("GET" or "HEAD")||request.Query.GetValueOrDefault("mediaType")!="song")
            throw new SonicError(10,"Invalid transcoding stream request");
        var track=music.Track(SonicRequired(request,"mediaId"))??throw new SonicError(70,"Media not found");
        string parameters=SonicRequired(request,"transcodeParams");
        SonicConversionTicket ticket;
        lock(sonicConversionGate)
        {
            if(!sonicConversions.TryGetValue(parameters,out var found)||found.Until<=DateTimeOffset.UtcNow||
                found.Track!=track.Id||found.Client!=SonicClient(request))throw new SonicError(10,"Transcode decision is expired or belongs to another media item");
            ticket=found;
        }
        int offset=0;
        if(request.Query.TryGetValue("offset",out string? raw)&&(!int.TryParse(raw,NumberStyles.None,CultureInfo.InvariantCulture,out offset)||offset<0||offset>604800))
            throw new SonicError(10,"Invalid transcode offset");
        if(track.DurationMs is >0&&offset>0&&offset*1000L>=track.DurationMs.Value)throw new SonicError(10,"Offset exceeds media duration");
        Interlocked.Increment(ref subsonicStreams);
        if(!await SendRokuConverted(network,request,track.Id,ticket.Format,idle,ticket.Bitrate,offset,true,rawErrors:true).ConfigureAwait(false))
            throw new SonicError(70,"Media no longer available");
    }
}
