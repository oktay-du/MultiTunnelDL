using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private sealed partial class CinemaClient
    {
        private static bool TranscodeShapeMatches(JsonElement stream,string format,int bitrate)
        {
            string container=Text(stream,"container"),codec=Text(stream,"codec"),protocol=Text(stream,"protocol");
            if(protocol!="http"||container!=format||format=="mp3"&&codec!="mp3"||
                format=="wav"&&codec is not ("pcm" or "pcm_s16le"))return false;
            if(SubsonicInt(stream,"audioChannels") is int channels&&channels>2)return false;
            return format!="mp3"||SubsonicNumber(stream,"audioBitrate") is long rate&&rate>0&&rate<=bitrate*1000L;
        }
        private static string TranscodeParameters(JsonElement decision)
        {
            string? value=Field(decision,"transcodeParams").ValueKind==JsonValueKind.String?
                Field(decision,"transcodeParams").GetString():null;
            if(value is not {Length:>0 and <=4096})throw new IOException(I18n.Diagnostic("The music server does not provide transcode release.", "6247e954fbb9"));
            for(int index=0;index<value.Length;index++)
            {
                char ch=value[index];
                if(char.IsAsciiLetterOrDigit(ch)||ch is '-' or '_' or '.' or '~' or '=' or '/')continue;
                if(ch=='%'&&index+2<value.Length&&char.IsAsciiHexDigit(value[index+1])&&char.IsAsciiHexDigit(value[index+2]))
                {index+=2;continue;}
                throw new IOException(I18n.Diagnostic("The music server does not provide a validly encoded transcode parameter.", "54399737c2f9"));
            }
            return value;
        }
        internal async Task<(Uri Address,int OffsetMs)> SubsonicPlaybackAddress(TheaterItem item,string format,int bitrate,int startPositionMs,CancellationToken token)
        {
            string id=SubsonicId(item.Id);
            if(format=="raw")return(SubsonicAddress("stream",[("id",id),("format","raw")]),0);
            if(format is not ("mp3" or "wav")||format=="mp3"&&(bitrate is <32 or >320))
                throw new FormatException(I18n.Diagnostic("Invalid audio quality of music servers.", "43714ba82600"));
            var capabilities=await SubsonicCapabilities(token).ConfigureAwait(false);
            if(!HasSubsonicExtension(capabilities,"transcoding"))
            {
                var classic=new List<(string Key,string Value)>{("id",id),("format",format)};
                if(format=="mp3")classic.Add(("maxBitRate",bitrate.ToString(CultureInfo.InvariantCulture)));
                int classicOffset=HasSubsonicExtension(capabilities,"transcodeOffset")?startPositionMs/1000:0;
                if(classicOffset>0)classic.Add(("timeOffset",classicOffset.ToString(CultureInfo.InvariantCulture)));
                return(SubsonicAddress("stream",classic),classicOffset*1000);
            }
            string codec=format=="mp3"?"mp3":"pcm_s16le";
            int maximum=format=="mp3"?bitrate*1000:0;
            var profile=new
            {
                name="MultiTunnelDL",platform="Windows",maxAudioBitrate=maximum,maxTranscodingAudioBitrate=maximum,
                directPlayProfiles=new[]{new{containers=new[]{format},audioCodecs=new[]{codec},protocols=new[]{"http"},maxAudioChannels=2}},
                transcodingProfiles=new[]{new{container=format,audioCodec=codec,protocol="http",maxAudioChannels=2}},
                codecProfiles=Array.Empty<object>()
            };
            using var message=new HttpRequestMessage(HttpMethod.Post,SubsonicAddress("getTranscodeDecision",[("mediaId",id),("mediaType","song")]));
            message.Options.Set(Transport.NoRedirect,true);
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            message.Content=new StringContent(JsonSerializer.Serialize(profile),Encoding.UTF8,"application/json");
            JsonElement decision;
            using(var reply=await http.SendAsync(message,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false))
                decision=Field(await SubsonicEnvelope(reply,token).ConfigureAwait(false),"transcodeDecision");
            if(Field(decision,"canDirectPlay").ValueKind==JsonValueKind.True&&TranscodeShapeMatches(Field(decision,"sourceStream"),format,bitrate))
                return(SubsonicAddress("stream",[("id",id),("format","raw")]),0);
            if(Field(decision,"canTranscode").ValueKind!=JsonValueKind.True||!TranscodeShapeMatches(Field(decision,"transcodeStream"),format,bitrate))
                throw new IOException(I18n.Diagnostic("The music server does not offer the desired HTTP audio quality.", "44b6661b6bba"));
            string parameters=TranscodeParameters(decision);
            int offset=Math.Max(0,startPositionMs/1000);
            var address=SubsonicAddress("getTranscodeStream",[("mediaId",id),("mediaType","song"),("offset",offset.ToString(CultureInfo.InvariantCulture))]);
            return(new UriBuilder(address){Query=address.Query.TrimStart('?')+"&transcodeParams="+parameters}.Uri,offset*1000);
        }
    }
}
