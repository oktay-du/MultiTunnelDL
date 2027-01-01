using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

internal static partial class Dash
{
    // Resolve templates in the existing DASH parser. The renderer receives an
    // explicit, bounded SegmentList whose addresses are local session tokens.
    internal static async Task<byte[]> TheaterRelayManifest(HttpClient http,Uri origin,Func<Uri,string,string> register,
        int height,string? language,string[] preferredLanguages,CancellationToken token,bool preferAudioDescription=false,bool preferEnhancedSpeech=false)
    {
        var window=await BroadcastManifest(http,origin,height,language,token,preferredLanguages,
            preferAudioDescription:preferAudioDescription,preferEnhancedSpeech:preferEnhancedSpeech).ConfigureAwait(false);
        var plan=window.Plan;
        if(plan.RequiresPeriodSelection || plan.Sections.Length>1 || plan.Video==null && plan.Audio==null)
            throw new FormatException(I18n.Diagnostic("A unique media section is required for this DASH transfer.", "d1f39b908b50"));
        var manifest=new XElement(Mpd+"MPD",new XAttribute("type",window.Live?"dynamic":"static"),
            new XAttribute("profiles",window.Live?"urn:mpeg:dash:profile:isoff-live:2011":"urn:mpeg:dash:profile:isoff-on-demand:2011"),
            new XAttribute("minBufferTime","PT2S"));
        if(window.Live)
        {
            if(window.AvailabilityStart is not {} available || window.AvailableUntil==null)
                throw new FormatException(I18n.Diagnostic("The DASH live segment time requires a clear availability start.", "114392cc58a0"));
            manifest.Add(new XAttribute("availabilityStartTime",available.ToUniversalTime().ToString("O",CultureInfo.InvariantCulture)),
                new XAttribute("publishTime",DateTimeOffset.UtcNow.ToString("O",CultureInfo.InvariantCulture)),
                new XAttribute("minimumUpdatePeriod",XmlConvert.ToString(window.Refresh)),
                new XAttribute("timeShiftBufferDepth",XmlConvert.ToString(window.BufferDepth is {} depth && depth<TimeSpan.FromMinutes(2)?
                    depth:TimeSpan.FromMinutes(2))));
        }
        else if(plan.Duration is {} duration)manifest.Add(new XAttribute("mediaPresentationDuration",XmlConvert.ToString(duration)));
        string id="p"+Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(window.Period)))[..16];
        var period=new XElement(Mpd+"Period",new XAttribute("id",id),
            new XAttribute("start",XmlConvert.ToString(window.PeriodStart??TimeSpan.Zero)));
        if(!window.Live && plan.Duration is {} length)period.Add(new XAttribute("duration",XmlConvert.ToString(length)));
        manifest.Add(period);
        if(plan.Video!=null)period.Add(RelayTrack(plan.Video,"video",window,register));
        if(plan.Audio is {} mainAudio)
        {
            var original=mainAudio.SourceAudioInfo;
            var baseAudio=original==null?mainAudio:mainAudio with{Info=original};
            var mainGroup=RelayTrack(baseAudio,"audio",window,register);
            period.Add(mainGroup);
            if(plan.DescriptionMix is {} description)
            {
                var descriptionGroup=RelayTrack(description with{Info=description.Info with{Role="commentary",AudioDescription=false}},
                    "audio",window,register,3);
                descriptionGroup.Add(new XElement(Mpd+"Accessibility",
                    new XAttribute("schemeIdUri","urn:tva:metadata:cs:AudioPurposeCS:2007"),new XAttribute("value","1")));
                descriptionGroup.Add(new XElement(Mpd+"SupplementalProperty",
                    new XAttribute("schemeIdUri","urn:mpeg:dash:audio-receiver-mix:2014"),new XAttribute("value","2")));
                descriptionGroup.Element(Mpd+"Representation")!.SetAttributeValue("dependencyId",
                    mainGroup.Element(Mpd+"Representation")!.Attribute("id")!.Value);
                period.Add(descriptionGroup);
            }
        }
        var captionIds=new HashSet<int>();
        foreach(var caption in plan.CaptionTracks)
        {
            int captionId=4+Convert.ToInt32(caption.Key[5..12],16);
            if(!captionIds.Add(captionId))continue;
            try{period.Add(RelayTrack(caption.Track,"text",window,register,captionId,caption.View.Forced));}
            catch(Exception error) when(error is FormatException or IOException){}
        }
        var bytes=Encoding.UTF8.GetBytes(new XDocument(manifest).ToString(SaveOptions.DisableFormatting));
        if(bytes.Length>MaximumManifestBytes)throw new IOException(I18n.Diagnostic("The local DASH segment list is too large.", "d77c0548ba5f"));
        return bytes;
    }
    private static XElement RelayTrack(Track track,string kind,BroadcastWindow window,Func<Uri,string,string> register,
        int? trackId=null,bool forced=false)
    {
        var info=track.Info;
        var adaptation=new XElement(Mpd+"AdaptationSet",new XAttribute("id",trackId??(kind=="video"?1:2)),
            new XAttribute("contentType",kind),new XAttribute("mimeType",info.MimeType));
        if(info.Language is {Length:>0})adaptation.Add(new XAttribute("lang",info.Language));
        if(info.Role is {Length:>0})adaptation.Add(new XElement(Mpd+"Role",
            new XAttribute("schemeIdUri","urn:mpeg:dash:role:2011"),new XAttribute("value",info.Role)));
        if(info.AudioDescription)adaptation.Add(new XElement(Mpd+"Accessibility",
            new XAttribute("schemeIdUri","urn:mpeg:dash:role:2011"),new XAttribute("value","description")));
        if(info.EnhancedSpeech)adaptation.Add(new XElement(Mpd+"Accessibility",
            new XAttribute("schemeIdUri","urn:mpeg:dash:role:2011"),new XAttribute("value","enhanced-audio-intelligibility")));
        if(info.HearingImpaired)adaptation.Add(new XElement(Mpd+"Accessibility",
            new XAttribute("schemeIdUri","urn:mpeg:dash:role:2011"),new XAttribute("value","caption")));
        if(forced && info.Role!="forced-subtitle")adaptation.Add(new XElement(Mpd+"Role",
            new XAttribute("schemeIdUri","urn:mpeg:dash:role:2011"),new XAttribute("value","forced-subtitle")));
        if(info.Label is {Length:>0})adaptation.Add(new XElement(Mpd+"Label",info.Label));
        var representation=new XElement(Mpd+"Representation",new XAttribute("id",trackId==null?kind:kind+trackId),
            new XAttribute("bandwidth",Math.Max(1,info.Bandwidth??1)));
        if(info.Height is >0)representation.Add(new XAttribute("height",info.Height.Value));
        if(info.Codecs is {Length:>0})representation.Add(new XAttribute("codecs",info.Codecs));
        adaptation.Add(representation);
        if(track.Segments.Length==1 && !window.Live && track.Segments[0].Range==null)
        {
            representation.Add(new XElement(Mpd+"BaseURL",register(track.Segments[0].Address,"file")));
            return adaptation;
        }
        var media=track.Segments.Skip(1).ToArray();
        if(media.Any(segment=>segment.StartUnits==null || segment.DurationUnits<=0 || segment.TimeScale<=0))
            throw new FormatException(I18n.Diagnostic("For this DASH segment list, there is no clear media time.", "3fc4e0d9cb62"));
        if(window.AvailableUntil is long until)
            media=media.Where(segment=>((decimal)segment.StartUnits!.Value-segment.PresentationOffset+segment.DurationUnits)/
                segment.TimeScale*TimeSpan.TicksPerSecond<=until).ToArray();
        if(media.Length==0)throw new IOException(I18n.Diagnostic("No complete DASH segments are yet available.", "40204e19983e"));
        var first=media[0];
        if(media.Any(segment=>segment.TimeScale!=first.TimeScale || segment.PresentationOffset!=first.PresentationOffset))
            throw new FormatException(I18n.Diagnostic("The DASH media time changes within a track.", "5f27183d62ea"));
        var list=new XElement(Mpd+"SegmentList",new XAttribute("timescale",first.TimeScale),
            new XAttribute("presentationTimeOffset",first.PresentationOffset),new XAttribute("startNumber",first.Sequence??1));
        var init=track.Segments[0];
        var initialization=new XElement(Mpd+"Initialization",new XAttribute("sourceURL",register(init.Address,"media")));
        if(init.Range is {} initRange)initialization.Add(new XAttribute("range",Bounds(initRange)));
        list.Add(initialization);
        list.Add(new XElement(Mpd+"SegmentTimeline",media.Select(segment=>new XElement(Mpd+"S",
            new XAttribute("t",segment.StartUnits!.Value),new XAttribute("d",segment.DurationUnits)))));
        foreach(var segment in media)
        {
            var url=new XElement(Mpd+"SegmentURL",new XAttribute("media",register(segment.Address,"media")));
            if(segment.Range is {} range)url.Add(new XAttribute("mediaRange",Bounds(range)));
            list.Add(url);
        }
        representation.Add(list);return adaptation;
    }
    private static string Bounds(ByteRange range)=>FormattableString.Invariant($"{range.First}-{range.Last}");
}
