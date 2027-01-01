namespace MultiTunnelDL.Core;

public sealed record TvEmbeddedRecordingSelection(int? Programme=null,int? VideoPid=null,int[]? AudioPids=null,int[]? SubtitlePids=null,int[]? DescriptionPids=null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    internal string Identity=>string.Join(":",Programme?.ToString()??"auto",VideoPid?.ToString()??"auto",
        AudioPids==null?"auto":string.Join(",",AudioPids),SubtitlePids==null?"auto":string.Join(",",SubtitlePids))+
        (DescriptionPids==null?"":":ad="+string.Join(",",DescriptionPids));
}

public static partial class TvLibrary
{
    internal static TvEmbeddedRecordingSelection? RecordingStreams(TvEmbeddedRecordingSelection? requested,string? audioName,bool radio)
    {
        if(requested==null)return null;
        if(audioName!=null||requested.Programme is <=0 or >65535||requested.VideoPid is <=0 or >=8191||
            radio&&requested.VideoPid.HasValue)
            throw new FormatException(I18n.Diagnostic("Select a valid embedded program. The named manifest audio track is part of another recording mode.", "7f67f724786d"));
        static int[]? Pids(int[]? values,int maximum,bool allowEmpty)
        {
            if(values==null)return null;
            if(values.Length>maximum||!allowEmpty&&values.Length==0||values.Any(pid=>pid is <=0 or >=8191)||
                values.Distinct().Count()!=values.Length)
                throw new FormatException(I18n.Diagnostic("The MPEG-TS tracking codes selected are invalid.", "c621907ffc19"));
            return values.Order().ToArray();
        }
        int[]? audio=Pids(requested.AudioPids,16,false),subtitles=Pids(requested.SubtitlePids,32,true);
        int[]? descriptions=Pids(requested.DescriptionPids,8,false);
        var all=(audio??[]).Concat(subtitles??[]).Concat(descriptions??[]).Concat(requested.VideoPid.HasValue?[requested.VideoPid.Value]:[]).ToArray();
        if(all.Distinct().Count()!=all.Length)throw new FormatException(I18n.Diagnostic("A track identifier can be assigned to only one type of media.", "a3ffcdcaeebc"));
        return new(requested.Programme,requested.VideoPid,audio,subtitles,descriptions);
    }
}
