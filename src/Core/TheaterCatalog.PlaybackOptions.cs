namespace MultiTunnelDL.Core;

public sealed record MediaPlaybackOptions(double MusicSpeed=1,double AudiobookSpeed=1,double PodcastSpeed=1,
    bool Shuffle=false,string Repeat="off",int SpeechSkipSeconds=30)
{
    public double Speed(string? type)=>type switch{"music"=>MusicSpeed,"audiobook"=>AudiobookSpeed,"podcast"=>PodcastSpeed,_=>1};
    internal bool Valid=>ValidSpeed(MusicSpeed) && ValidSpeed(AudiobookSpeed) && ValidSpeed(PodcastSpeed) &&
        Repeat is ("off" or "list" or "title") && SpeechSkipSeconds is >=5 and <=120;
    private static bool ValidSpeed(double value)=>double.IsFinite(value) && value is >=.5 and <=3;
}
public sealed record MediaPlaybackOptionsView(MediaPlaybackOptions Options,string Revision);
public sealed record MediaPlaybackOptionsChange(MediaPlaybackOptions Options,string Revision,bool Confirm=false);

internal static partial class TheaterCatalog
{
    internal static MediaPlaybackOptionsView PlaybackOptions()
    {
        lock(Gate)
        {
            var options=Read().PlaybackOptions;
            if(options?.Valid!=true)options=new();
            return new(options,MetadataRevision(new{Profile=Storage.Root,Options=options}));
        }
    }
    internal static MediaPlaybackOptionsView ChangePlaybackOptions(MediaPlaybackOptionsChange change)
    {
        lock(Gate)
        {
            if(!change.Confirm || change.Options?.Valid!=true || change.Revision!=PlaybackOptions().Revision)
                throw new FormatException(I18n.Diagnostic("Re-check and confirm playback settings.", "37b1009ab24b"));
            Save(Read() with{PlaybackOptions=change.Options});
            return PlaybackOptions();
        }
    }
}
public sealed partial class Engine
{
    public static MediaPlaybackOptionsView MediaPlaybackPreferences()=>TheaterCatalog.PlaybackOptions();
    public static MediaPlaybackOptionsView ChangeMediaPlaybackPreferences(MediaPlaybackOptionsChange change)=>
        TheaterCatalog.ChangePlaybackOptions(change);
}
