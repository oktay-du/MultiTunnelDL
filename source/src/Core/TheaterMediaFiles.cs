namespace MultiTunnelDL.Core;

public sealed record TheaterMediaStream(int Index,string Kind,string Codec,int? Width=null,int? Height=null,int? Channels=null,
    string? Language=null,bool Default=false,bool AttachedPicture=false,bool HearingImpaired=false,bool AudioDescription=false,bool Forced=false,
    string? ColorTransfer=null,string? ColorPrimaries=null,string? PixelFormat=null,double? FrameRate=null,
    int? SampleRate=null,long? Bitrate=null,string? ChannelLayout=null,string? Profile=null,int? BitDepth=null,string? Title=null);
public sealed record TheaterMediaInspection(string Id,string Name,string Mime,long Bytes,string Revision,bool Probed,
    string? Container,double? Seconds,TheaterMediaStream[] Streams,bool CanConvert,string? Status=null,
    long? Bitrate=null,Dictionary<string,string>? Tags=null);
public sealed record TheaterMediaPlan(string Mode,string Profile,string SourceMime,string OutputMime,bool CanPlay,
    bool? ReceiverAccepts,string Explanation,string? Evidence=null,int? VideoStream=null,int? AudioStream=null,int? SubtitleStream=null,
    int? MaximumHeight=null,string? Encoder=null,long? EstimatedBytes=null,bool ToneMap=false,bool? ContainerAccepted=null);

internal static class TheaterMediaFiles
{
    internal static string Mime(string path)=>MimeOrNull(path)??
        throw new FormatException(I18n.Diagnostic("This local file format is not set up for device transfer.", "015c799ca3f5"));
    internal static bool Supported(string path)=>MimeOrNull(path)!=null;
    private static string? MimeOrNull(string path)=>Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp4" or ".m4v"=>"video/mp4",".mkv"=>"video/x-matroska",".webm"=>"video/webm",
        ".ts" or ".m2ts" or ".mts"=>"video/mp2t",".mpg" or ".mpeg" or ".vob"=>"video/mpeg",
        ".avi"=>"video/x-msvideo",".mov"=>"video/quicktime",".wmv"=>"video/x-ms-wmv",
        ".mp3"=>"audio/mpeg",".aac"=>"audio/aac",".m4a" or ".m4b"=>"audio/mp4",".flac"=>"audio/flac",
        ".ogg" or ".opus"=>"audio/ogg",".wav"=>"audio/wav",".aiff" or ".aif"=>"audio/aiff",".wma"=>"audio/x-ms-wma",
        ".jpg" or ".jpeg"=>"image/jpeg",".png"=>"image/png",".webp"=>"image/webp",".gif"=>"image/gif",".bmp"=>"image/bmp",
        _=>null
    };
    internal static bool IsImage(string mime)=>mime.StartsWith("image/",StringComparison.Ordinal);
}
