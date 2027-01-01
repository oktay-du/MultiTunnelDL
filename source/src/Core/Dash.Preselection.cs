using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

internal static partial class Dash
{
    private sealed record DashPreselection(string SelectionId,string[] Components,string? Language,string? Label,
        string? Role,bool Description,bool Enhanced,bool IndependentDescription);
    private static bool IndependentAudioCodec(Representation track)
    {
        if(track.Mime!="audio/mp4")return false;
        string codec=(Inherit(track.Levels,"codecs")??"").ToLowerInvariant();
        return !codec.Contains(',')&&(codec.StartsWith("mp4a.",StringComparison.Ordinal)||codec is "ac-3" or "ec-3" or "opus");
    }
    private static bool SupportsPreselectionPair(Representation track,Representation baseTrack)=>
        IndependentAudioCodec(track)&&IndependentAudioCodec(baseTrack)&&!baseTrack.ReceiverMix&&!baseTrack.AudioDescription&&
        (track.ReceiverMix||track.Role=="commentary"||track.AudioDescription)&&
        (track.Dependencies.Length==0||baseTrack.Id!=null&&track.Dependencies.Contains(baseTrack.Id,StringComparer.Ordinal))&&
        (track.MixAdaptations.Length==0||track.MixAdaptations.Length==1&&track.MixAdaptations[0]==baseTrack.AdaptationId);
    private static DashPreselection[] ReadPreselections(XElement period,Representation[] tracks)
    {
        var result=new List<DashPreselection>();
        foreach(var selection in period.Elements(Mpd+"Preselection").Take(100))
        {
            string[] components=((string?)selection.Attribute("preselectionComponents")??"")
                .Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if(components.Length is <1 or >16||components.Distinct(StringComparer.Ordinal).Count()!=components.Length||
                components.Any(component=>component.Length>128||tracks.Where(track=>track.AdaptationId==component&&track.Mime=="audio/mp4")
                    .Select(track=>track.Levels[^2]).Distinct().Count()!=1))continue;
            string? label=ShortText(selection.Element(Mpd+"Label")?.Value,100),language=LanguageTag((string?)selection.Attribute("lang"));
            string? role=ShortText((string?)selection.Elements(Mpd+"Role")
                .FirstOrDefault(element=>(string?)element.Attribute("schemeIdUri")=="urn:mpeg:dash:role:2011")?.Attribute("value"),40);
            bool Purpose(string value)=>selection.Elements(Mpd+"Accessibility").Any(element=>
                (string?)element.Attribute("schemeIdUri")=="urn:tva:metadata:cs:AudioPurposeCS:2007"&&(string?)element.Attribute("value")==value);
            bool description=Purpose("1")||role=="description",enhanced=Purpose("2")||role=="enhanced-audio-intelligibility";
            string selectionId="dash:"+Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n',
                "preselection",(string?)selection.Attribute("id")??"", (string?)selection.Attribute("tag")??"",
                string.Join(' ',components),language??"",label??"",role??"",description.ToString(),enhanced.ToString()))));
            if(result.Any(item=>item.SelectionId==selectionId))continue;
            // A two-component description may be mixed locally only when
            // the components are individually coded audio streams and the
            // second one is signalled as dependent commentary/description.
            // NGA presentation IDs in AC-4/MPEG-H/DTS need a codec-specific
            // presentation decoder or bitstream selection step.
            bool independent=false;
            if(description&&components.Length==2)
            {
                var main=tracks.Where(track=>track.AdaptationId==components[0]&&IndependentAudioCodec(track)&&
                    !track.ReceiverMix&&!track.AudioDescription).ToArray();
                var commentary=tracks.Where(track=>track.AdaptationId==components[1]&&IndependentAudioCodec(track)&&
                    (track.ReceiverMix||track.Role=="commentary"||track.AudioDescription)).ToArray();
                independent=commentary.Any(track=>main.Any(baseTrack=>SupportsPreselectionPair(track,baseTrack)));
            }
            result.Add(new(selectionId,components,language,label,role,description,enhanced,independent));
        }
        return result.ToArray();
    }
}
