namespace MultiTunnelDL.Core;

public sealed record DlnaCapabilitySource(string Kind,string Url);
public sealed record TheaterReceiverFormat(string Protocol,string Mime,string? Profile=null,
    bool? ByteSeek=null,bool? TimeSeek=null);
public sealed record TheaterReceiverCapabilities(string Evidence,bool FormatsReported,TheaterReceiverFormat[] Formats,
    string[] MediaTypes,string[] Features,string? Model=null,string? Status=null);

internal static class TheaterCapabilities
{
    internal static TheaterReceiverCapabilities Unknown(string evidence,string? model=null,string? status=null,
        string[]? mediaTypes=null,string[]? features=null)=>
        new(evidence,false,[],mediaTypes??[],features??[],model,status);

    internal static bool MimeMatches(string offered,string actual)
    {
        offered=offered.ToLowerInvariant();actual=actual.ToLowerInvariant();
        if(offered=="*" || offered=="*/*")return true;
        if(offered.EndsWith("/*",StringComparison.Ordinal))
            return actual.StartsWith(offered[..^1],StringComparison.OrdinalIgnoreCase);
        return offered==actual ||
            (offered is "application/x-mpegurl" or "application/vnd.apple.mpegurl") &&
                (actual is "application/x-mpegurl" or "application/vnd.apple.mpegurl") ||
            (offered is "audio/wav" or "audio/x-wav") && (actual is "audio/wav" or "audio/x-wav") ||
            (offered is "audio/flac" or "audio/x-flac") && (actual is "audio/flac" or "audio/x-flac");
    }
    internal static bool? AcceptsMedia(TheaterReceiverCapabilities? capabilities,string mime,string? video,string? audio)
    {
        if(capabilities?.FormatsReported!=true)return null;
        var formats=capabilities.Formats.Where(format=>format.Protocol.Equals("http-get",StringComparison.OrdinalIgnoreCase) &&
            MimeMatches(format.Mime,mime)).ToArray();
        if(formats.Length==0)return false;
        bool unknown=false;
        foreach(var format in formats)
        {
            bool? match=ProfileMatches(format.Profile,video,audio);
            if(match==true)return true;
            unknown|=!match.HasValue;
        }
        return unknown?null:false;
    }
    // Only infer codec restrictions from the unambiguous DLNA profile
    // families. A container or a vendor-specific profile is not proof of
    // decoder, level, subtitle or resolution compatibility.
    private static bool? ProfileMatches(string? profile,string? video,string? audio)
    {
        if(string.IsNullOrWhiteSpace(profile))return null;
        profile=profile.ToUpperInvariant();
        string? expectedVideo=profile.StartsWith("AVC_",StringComparison.Ordinal)?"h264":
            profile.StartsWith("HEVC_",StringComparison.Ordinal)?"hevc":
            profile.StartsWith("MPEG_PS_",StringComparison.Ordinal) || profile.StartsWith("MPEG_TS_",StringComparison.Ordinal)?
                "mpeg2video":null;
        string? expectedAudio=profile.StartsWith("MP3",StringComparison.Ordinal)?"mp3":
            profile.StartsWith("AAC",StringComparison.Ordinal) || profile.Contains("_AAC",StringComparison.Ordinal)?"aac":
            profile.Contains("_AC3",StringComparison.Ordinal)?"ac3":
            profile.Contains("_MP2",StringComparison.Ordinal)?"mp2":null;
        if(expectedVideo!=null && video!=null && expectedVideo!=video ||
            expectedAudio!=null && audio!=null && expectedAudio!=audio)return false;
        if(expectedVideo==null && expectedAudio==null)return null;
        if(expectedVideo!=null && video==null || expectedAudio!=null && audio==null)return null;
        // Matching the known codec family is still not a complete capability
        // check of the particular DLNA profile's level and bit rate.
        return null;
    }
    internal static bool? AcceptsHttp(TheaterReceiverCapabilities? capabilities,string mime)
    {
        if(capabilities?.FormatsReported!=true)return null;
        return capabilities.Formats.Any(format=>format.Protocol.Equals("http-get",StringComparison.OrdinalIgnoreCase) &&
            MimeMatches(format.Mime,mime));
    }
    internal static string[] MediaTypes(IEnumerable<TheaterReceiverFormat> formats)=>formats.Select(format=>format.Mime switch
    {
        "*" or "*/*"=>"all",
        var mime when mime.StartsWith("audio/",StringComparison.OrdinalIgnoreCase)=>"audio",
        var mime when mime.StartsWith("video/",StringComparison.OrdinalIgnoreCase) ||
            mime is "application/x-mpegurl" or "application/vnd.apple.mpegurl" or "application/dash+xml"=>"video",
        var mime when mime.StartsWith("image/",StringComparison.OrdinalIgnoreCase)=>"image",
        _=>"other"
    }).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
}
