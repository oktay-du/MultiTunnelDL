internal sealed partial class TheaterWindow
{
    private WindowsMediaSession? windowsMedia;
    private WindowsMediaState? WindowsLiveState()
    {
        if(channelPlayer is not {Ready:true} || playingVersion is not {} version || !television.Visible)return null;
        var station=version.Station;
        string label=station.Name+" "+station.Group;
        bool privateMedia=new[]{"18+","adult","xxx","erotik","porno","hentai"}.Any(word=>label.Contains(word,StringComparison.OrdinalIgnoreCase));
        string? song=station.Radio?liveRadio?.RadioTitle:null;
        return new(!paused,!station.Radio,false,false,false,0,0,
            string.IsNullOrWhiteSpace(song)?station.Name:song,station.Radio?station.Name:null,null,privateMedia);
    }
    private void WindowsLiveCommand(int action,long position)
    {
        if(channelPlayer==null)return;
        if(action==1 && paused || action==2 && !paused)pause.PerformClick();
        else if(action==3)StopLive();
    }
}
