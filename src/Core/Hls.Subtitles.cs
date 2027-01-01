using System.Globalization;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

internal static partial class Hls
{
    private sealed record ResolvedSubtitle(SubtitleRendition Track,MediaPlaylist Playlist,MediaSegment[] Segments,long OffsetMs,HlsMediaInfo Info,
        MediaSegment? Initialization=null);

    private static Dictionary<string,string> SubtitleFields(string attributes)
    {
        try{return Attributes(attributes);}
        catch(IOException){return new(StringComparer.Ordinal);}
    }

    private static SubtitleRendition ResolveSubtitleDeclaration(Uri root,SubtitleDeclaration item)
    {
        if(string.IsNullOrWhiteSpace(item.Link))return new(null,item.Option with{Available=false});
        try{return new(Segment(root,item.Link),item.Option);}
        catch(FormatException){return new(null,item.Option with{Available=false});}
    }

    private static async Task<ResolvedSubtitle> ResolveSubtitle(HttpClient client,Manifest manifest,int maximumHeight,
        string? language,string? name,DownloadHttpHeaders? headers,CancellationToken token)
    {
        language=AudioLanguage(language);name=AudioName(name);
        if(language==null && name==null)throw new FormatException(I18n.Diagnostic("Select an HLS subtitle language or the name of the track.", "ea6b984e2eeb"));
        var candidates=manifest.Subtitles.Where(item=>item.Address!=null && item.Option.Available &&
            (language==null || AudioMatches(item.Option.Language,language)) &&
            (name==null || item.Option.Name==name)).OrderByDescending(item=>item.Option.Default).ToArray();
        if(candidates.Length==0)throw new FormatException(I18n.Diagnostic("The selected HLS subtitle track was not found.", "7185d00632f3"));
        if(name!=null && candidates.Length>1)throw new FormatException(I18n.Diagnostic("The HLS subtitle track is not clear.", "9ce09239fc3f"));
        var track=candidates[0];
        var (address,lines)=await Playlist(client,track.Address!,token,headers).ConfigureAwait(false);
        var playlist=new MediaPlaylist(address,lines);
        bool live=playlist.Live || manifest.Video.Live;
        if(!live && lines.Contains("#EXT-X-DISCONTINUITY"))
            throw new FormatException(I18n.Diagnostic("These HLS subtitles change the time base within the playlist.", "47dd848e8174"));
        var (items,fragmented)=ReadMedia(address,lines,allowEmpty:live);
        var segments=items.Skip(fragmented?1:0).ToArray();
        if(segments.Length>10000 || !live && segments.Length==0)
            throw new FormatException(I18n.Diagnostic("Invalid number of WebVTT subtitle segments.", "90b9e92591d6"));
        long offset=0;
        var videoDates=LiveDates(manifest.Video.Uri,manifest.Video.Lines);
        var subtitleDates=LiveDates(address,lines);
        string alignment="playlist-start";
        if(!live && segments.Length>0 && videoDates.Length>0 && subtitleDates.Length>0 && subtitleDates[0].Sequence==segments[0].Sequence)
        {
            var (videoSegments,videoFragmented)=ReadMedia(manifest.Video.Uri,manifest.Video.Lines,allowEmpty:false);
            if(videoSegments.Length>(videoFragmented?1:0) && videoDates[0].Sequence==videoSegments[videoFragmented?1:0].Sequence)
            {
                double difference=(subtitleDates[0].Time-videoDates[0].Time).TotalMilliseconds;
                if(!double.IsFinite(difference) || Math.Abs(difference)>24*60*60*1000)
                    throw new FormatException(I18n.Diagnostic("The HLS subtitles are outside of video time.", "7929523101e5"));
                offset=(long)Math.Round(difference);
                alignment="program-date-time";
            }
        }
        var media=DescribeManifest(manifest,maximumHeight,out _);
        if(alignment=="playlist-start" && (media.Duration is not {} videoDuration ||
            MediaDuration(lines,segments.Length) is not {} subtitleDuration ||
            (videoDuration-subtitleDuration).Duration()>TimeSpan.FromSeconds(2)))
            alignment="playlist-start-unverified";
        if(live)alignment="live-media-clock";
        string fingerprint=HashChoice(media.Revision??"",live?"subtitle-live":"subtitle",track.Option.Name,track.Option.Language??"",
            address.AbsoluteUri,live?"":string.Join("\n",lines));
        string output=Path.GetFileNameWithoutExtension(MediaName(manifest.Video.Uri,".vtt"))+
            (track.Option.Language is {} code?"."+code:"")+".vtt";
        return new(track,playlist,segments,offset,media with
        {
            OutputName=output,RequestedSubtitleLanguage=language,RequestedSubtitleName=name,SubtitleLanguage=track.Option.Language,
            SubtitleName=track.Option.Name,SubtitleSegments=segments.Length,SubtitleAlignment=alignment,Revision=fingerprint,
            SubtitleForced=track.Option.Forced,SubtitleHearingImpaired=track.Option.HearingImpaired,Live=live,
            AudioLanguage=null,AudioName=null,SeparateAudio=false,AudioSegments=null,AudioDescription=false,AudioEnhancedSpeech=false,
            UsesAes128=items.Any(segment=>segment.Key!=null)
        },fragmented?items[0]:null);
    }

    private static async Task<string> SaveSubtitleFile(HttpClient client,ResolvedSubtitle subtitle,string staging,
        Action<long,long?> progress,DownloadPacer? pacer,DownloadHttpHeaders? headers,TrackCounter counter,CancellationToken token)
    {
        var captions=new HlsWebVtt(subtitle.OffsetMs);
        using var reader=new SubtitleSegmentReader();
        byte[]? initialization=null;
        long downloaded=0;
        if(subtitle.Initialization!=null)
        {
            initialization=await reader.Initialization(client,subtitle.Initialization,headers,token).ConfigureAwait(false);
            downloaded+=initialization.Length;counter.Initialization++;counter.Bytes=downloaded;counter.Publish();
            if(pacer!=null)await pacer.Pace(initialization.Length,token).ConfigureAwait(false);
        }
        foreach(var segment in subtitle.Segments)
        {
            token.ThrowIfCancellationRequested();
            byte[] bytes=await reader.Read(client,segment,headers,token).ConfigureAwait(false);
            downloaded=checked(downloaded+bytes.LongLength);
            if(downloaded>16*1024*1024)throw new IOException(I18n.Diagnostic("The HLS subtitles are too big.", "19fe4ff897bf"));
            if(pacer!=null)await pacer.Pace(bytes.Length,token).ConfigureAwait(false);
            captions.Append(SubtitleSegmentReader.WithHeader(bytes,initialization));
            counter.Completed++;
            counter.Bytes=downloaded;
            counter.LastSequence=segment.Sequence;
            counter.Publish();
            progress(downloaded,null);
        }
        string text=captions.Render();
        token.ThrowIfCancellationRequested();
        await File.WriteAllTextAsync(staging,text,new UTF8Encoding(false),token).ConfigureAwait(false);
        progress(new FileInfo(staging).Length,new FileInfo(staging).Length);
        return subtitle.Info.OutputName;
    }
    private sealed class SubtitleSegmentReader:IDisposable
    {
        private const int MaximumSegment=1024*1024;
        private KeyInfo? activeKey;
        private byte[]? key;
        internal async Task<byte[]> Read(HttpClient client,MediaSegment segment,DownloadHttpHeaders? headers,CancellationToken token)
        {
            if(!ReferenceEquals(activeKey,segment.Key))
            {
                Dispose();
                if(segment.Key!=null)
                {
                    key=await ReadKey(client,segment.Key.Address,token,headers).ConfigureAwait(false);
                    activeKey=segment.Key;
                }
            }
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            using var response=await GetSegment(client,segment,timeout.Token,headers).ConfigureAwait(false);
            if(ProviderFailureException.HasCooldown(response))
                throw new ProviderFailureException(ProviderFailureException.Http(response,accountApi:false));
            response.EnsureSuccessStatusCode();
            long? length=SegmentLength(response,segment);
            int maximum=MaximumSegment+(key!=null?16:0);
            if(length>maximum || length==0)throw new IOException(I18n.Diagnostic("An HLS subtitle segment is too large or empty.", "d0bc5e1f80cc"));
            await using var stream=await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            byte[] bytes=await Torrent.ReadBounded(stream,maximum,timeout.Token).ConfigureAwait(false);
            if(length is long expected && bytes.LongLength!=expected)
                throw new IOException(I18n.Diagnostic("An HLS subtitle segment was incompletely transferred.", "f782d8f80fd2"));
            if(key==null)return bytes;
            try
            {
                using var cipher=Aes.Create();cipher.Key=key;
                var decoded=cipher.DecryptCbc(bytes,SegmentIv(segment),PaddingMode.PKCS7);
                if(decoded.Length>MaximumSegment)throw new IOException(I18n.Diagnostic("An HLS subtitle segment is too large.", "52f319ab3d85"));
                return decoded;
            }
            catch(CryptographicException error){throw new IOException(I18n.Diagnostic("The HLS subtitle segment could not be decrypted.", "3a84dad55ac8"),error);}
        }
        internal async Task<byte[]> Initialization(HttpClient client,MediaSegment segment,DownloadHttpHeaders? headers,CancellationToken token)
        {
            byte[] bytes=await Read(client,segment,headers,token).ConfigureAwait(false);
            if(bytes.Length>256*1024)throw new IOException(I18n.Diagnostic("The initialization of WebVTT is too great.", "216c21943c37"));
            HlsWebVtt.ValidateInitialization(bytes);
            return bytes;
        }
        internal static byte[] WithHeader(byte[] bytes,byte[]? initialization)
        {
            if(initialization==null || bytes.AsSpan().StartsWith("WEBVTT"u8) ||
                bytes.AsSpan().StartsWith("\uFEFFWEBVTT"u8))return bytes;
            int start=bytes.AsSpan().StartsWith("\uFEFF"u8)?3:0;
            return [..initialization,.. "\n\n"u8,..bytes.AsSpan(start)];
        }
        public void Dispose()
        {
            if(key!=null)CryptographicOperations.ZeroMemory(key);
            activeKey=null;key=null;
        }
    }
    private static byte[] SegmentIv(MediaSegment segment)
    {
        if(segment.Key?.Iv is {} iv)return iv;
        var implicitIv=new byte[16];BinaryPrimitives.WriteUInt64BigEndian(implicitIv.AsSpan(8),segment.Sequence);return implicitIv;
    }
    private static long? SegmentLength(HttpResponseMessage response,MediaSegment segment)
    {
        if(response.Content.Headers.ContentType?.MediaType is "text/html" or "application/xhtml+xml" ||
            response.Content.Headers.ContentEncoding.Count>0)throw new IOException(I18n.Diagnostic("The HLS segment does not provide a supported representation.", "e6ad9ad12202"));
        if(segment.Range is {} range)
        {
            var confirmed=response.Content.Headers.ContentRange;
            if(response.StatusCode!=System.Net.HttpStatusCode.PartialContent || confirmed?.Unit!="bytes" ||
                confirmed.From!=range.Start || confirmed.To!=range.End ||
                response.Content.Headers.ContentLength is long length && length!=range.Length)
                throw new IOException(I18n.Diagnostic("The server did not confirm the HLS byte range.", "111b45ef8631"));
            return range.Length;
        }
        if(response.StatusCode==System.Net.HttpStatusCode.PartialContent)
            throw new IOException(I18n.Diagnostic("The full HLS segment was only partially delivered.", "0f6fb7879d28"));
        return response.Content.Headers.ContentLength;
    }

    private sealed class HlsWebVtt(long baseOffset)
    {
        private sealed record Cue(long Start,long End,string Settings,string Body);
        private static readonly Encoding Utf8=new UTF8Encoding(false,true);
        private static readonly Regex Timing=new(@"^(?<start>(?:\d{1,3}:)?\d{2}:\d{2}\.\d{3})\s+-->\s+(?<end>(?:\d{1,3}:)?\d{2}:\d{2}\.\d{3})(?<settings>[ \t].*)?$",
            RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
        private static readonly Regex Clock=new(@"^(?:(?<h>\d{1,3}):)?(?<m>\d{2}):(?<s>\d{2})\.(?<ms>\d{3})$",
            RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
        private static readonly Regex Inline=new(@"<((?:\d{1,3}:)?\d{2}:\d{2}\.\d{3})>",
            RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
        private readonly List<Cue> cues=[];
        private readonly HashSet<Cue> unique=[];
        private readonly List<string> definitions=[];
        private bool? usesMap;
        private long previousMap,extendedMap;
        private const long Wrap=1L<<33;

        private static IOException Invalid()=>new("An HLS WebVTT segment contains an invalid time base or subtitle structure.");
        private static long Time(string value)
        {
            var match=Clock.Match(value);
            if(!match.Success)throw Invalid();
            int Parse(string name)=>int.TryParse(match.Groups[name].Value,NumberStyles.None,CultureInfo.InvariantCulture,out int n)?n:0;
            int hours=Parse("h"),minutes=Parse("m"),seconds=Parse("s");
            if(minutes>59 || seconds>59 || hours>168)throw Invalid();
            return ((hours*60L+minutes)*60+seconds)*1000+Parse("ms");
        }
        private static string Format(long ms)=>FormattableString.Invariant($"{ms/3600000:00}:{ms/60000%60:00}:{ms/1000%60:00}.{ms%1000:000}");
        private static (long Local,long Mpeg)? ReadMap(string[] header)
        {
            var maps=header.Where(line=>line.StartsWith("X-TIMESTAMP-MAP=",StringComparison.Ordinal)).ToArray();
            if(maps.Length>1)throw Invalid();
            if(maps.Length==0)return null;
            string[] parts=maps[0]["X-TIMESTAMP-MAP=".Length..].Split(',',StringSplitOptions.TrimEntries);
            string? local=parts.FirstOrDefault(part=>part.StartsWith("LOCAL:",StringComparison.Ordinal));
            string? mpeg=parts.FirstOrDefault(part=>part.StartsWith("MPEGTS:",StringComparison.Ordinal));
            if(parts.Length!=2 || local==null || mpeg==null ||
                !long.TryParse(mpeg.AsSpan(7),NumberStyles.None,CultureInfo.InvariantCulture,out long ticks) || ticks<0 || ticks>=Wrap)
                throw Invalid();
            return (Time(local[6..]),ticks);
        }
        private long Offset(string[] header)
        {
            var map=ReadMap(header);
            if(usesMap.HasValue && usesMap!=map.HasValue)throw Invalid();
            if(map==null){usesMap=false;return baseOffset;}
            var (local,ticks)=map.Value;
            if(!usesMap.HasValue){previousMap=ticks;usesMap=true;}
            long delta=ticks-previousMap;
            if(delta>Wrap/2)delta-=Wrap;
            if(delta< -Wrap/2)delta+=Wrap;
            extendedMap=checked(extendedMap+delta);
            previousMap=ticks;
            return checked(baseOffset+(long)Math.Round(extendedMap/90d)-local);
        }
        private static List<string[]> ReadBlocks(byte[] bytes)
        {
            string text;
            try{text=Utf8.GetString(bytes).TrimStart('\uFEFF').Replace("\r\n","\n",StringComparison.Ordinal).Replace('\r','\n');}
            catch(DecoderFallbackException){throw Invalid();}
            if(text.Contains('\0'))throw Invalid();
            var blocks=new List<string[]>();
            var current=new List<string>();
            foreach(string line in text.Split('\n'))
            {
                if(string.IsNullOrWhiteSpace(line))
                {
                    if(current.Count>0){blocks.Add(current.ToArray());current.Clear();}
                }
                else current.Add(line);
            }
            if(current.Count>0)blocks.Add(current.ToArray());
            if(blocks.Count==0 || !(blocks[0][0]=="WEBVTT" || blocks[0][0].StartsWith("WEBVTT ",StringComparison.Ordinal) ||
                blocks[0][0].StartsWith("WEBVTT\t",StringComparison.Ordinal)))
                throw Invalid();
            return blocks;
        }
        internal static void ValidateInitialization(byte[] bytes)
        {
            var blocks=ReadBlocks(bytes);
            _=ReadMap(blocks[0]);
            if(blocks.Skip(1).Any(block=>!IsNote(block[0]) && block[0] is not ("STYLE" or "REGION")))
                throw Invalid();
        }
        private static bool IsNote(string first)=>first=="NOTE" || first.StartsWith("NOTE ",StringComparison.Ordinal) ||
            first.StartsWith("NOTE\t",StringComparison.Ordinal);
        private static (Match Timing,string Body) CueBlock(string[] block)
        {
            int line=block[0].Contains("-->",StringComparison.Ordinal)?0:1;
            if(line>=block.Length-1)throw Invalid();
            var timing=Timing.Match(block[line]);
            if(!timing.Success)throw Invalid();
            string body=string.Join("\n",block.Skip(line+1));
            if(body.Length>65536)throw Invalid();
            return (timing,body);
        }

        // WebVTT LOCAL/MPEGTS map relates every cue to the 33-bit media
        // presentation clock, even if the first available caption segment
        // starts in the middle of an already running broadcast.
        internal static (BroadcastCaptionCue[] Cues,int Unmatched) Live(byte[] bytes,long origin,long referenceMs,
            long minimumMs,long maximumMs)
        {
            var blocks=ReadBlocks(bytes);
            var (local,mpeg)=ReadMap(blocks[0])??(0L,0L);
            long reference=checked(origin+referenceMs*90);
            var result=new List<BroadcastCaptionCue>();
            int unmatched=0;
            foreach(var block in blocks.Skip(1))
            {
                if(IsNote(block[0]) || block[0] is "STYLE" or "REGION")continue;
                var (timing,body)=CueBlock(block);
                long rawStart=Time(timing.Groups["start"].Value),rawEnd=Time(timing.Groups["end"].Value);
                if(rawEnd<=rawStart || rawEnd-rawStart>3600000)throw Invalid();
                long mapped=checked(mpeg+(rawStart-local)*90);
                long start=checked(referenceMs+(long)Math.Round(TransportStreamSignal.UnwrapPts(mapped,reference)/90d));
                long end=checked(start+rawEnd-rawStart);
                if(end<minimumMs || start>maximumMs){unmatched++;continue;}
                if(end<=0)continue;
                string text=BroadcastCaptions.PlainText(body);
                if(text.Length!=0)result.Add(new(Math.Max(0,start),end,text));
                if(result.Count>10000)throw Invalid();
            }
            return (result.ToArray(),unmatched);
        }
        internal void Append(byte[] bytes)
        {
            var blocks=ReadBlocks(bytes);
            long offset=Offset(blocks[0]);
            foreach(var block in blocks.Skip(1))
            {
                string first=block[0];
                if(IsNote(first))continue;
                if(first is "STYLE" or "REGION")
                {
                    string definition=string.Join("\n",block);
                    if(definition.Length>16000)throw Invalid();
                    if(!definitions.Contains(definition,StringComparer.Ordinal))
                    {
                        if(definitions.Count>=128)throw Invalid();
                        definitions.Add(definition);
                    }
                    continue;
                }
                var (timing,body)=CueBlock(block);
                long start=checked(Time(timing.Groups["start"].Value)+offset),end=checked(Time(timing.Groups["end"].Value)+offset);
                if(end<=start || end>7L*24*60*60*1000)throw Invalid();
                if(end<=0)continue;
                start=Math.Max(0,start);
                body=Inline.Replace(body,match=>{
                    long instant=checked(Time(match.Groups[1].Value)+offset);
                    return instant>start && instant<end?"<"+Format(instant)+">":"";
                });
                var cue=new Cue(start,end,timing.Groups["settings"].Value,body);
                if(unique.Add(cue))cues.Add(cue);
                if(cues.Count>100000)throw Invalid();
            }
        }
        internal string Render()
        {
            var output=new StringBuilder("WEBVTT\n\n");
            foreach(string definition in definitions)output.Append(definition).Append("\n\n");
            foreach(var cue in cues.OrderBy(cue=>cue.Start).ThenBy(cue=>cue.End))
                output.Append(Format(cue.Start)).Append(" --> ").Append(Format(cue.End)).Append(cue.Settings)
                    .Append('\n').Append(cue.Body).Append("\n\n");
            return output.ToString();
        }
    }
}
