using MultiTunnelDL.Core;

internal sealed partial class MediaPlayerWindow
{
    private MediaPlaybackOptions playbackOptions=new();
    private string? CurrentMediaType=>queue.SelectedIndex>=0 && queue.SelectedIndex<ordered.Count?ordered[queue.SelectedIndex].Type:null;
    private int PlaybackSkipMs=>CurrentMediaType is "audiobook" or "podcast"?playbackOptions.SpeechSkipSeconds*1000:5000;
    private string PlaybackSpeedText()=>$"Reproduction · {playbackOptions.Speed(CurrentMediaType):0.##}× · Maintain pitch";

    private void ShuffleOrder(string current)
    {
        if(!playbackOptions.Shuffle || ordered.Count<2)return;
        int start=0;
        int selected=ordered.FindIndex(track=>track.Id==current);
        if(selected>=0)
        {
            (ordered[0],ordered[selected])=(ordered[selected],ordered[0]);
            start=1;
        }
        for(int index=ordered.Count-1;index>start;index--)
        {
            int replacement=Random.Shared.Next(start,index+1);
            (ordered[index],ordered[replacement])=(ordered[replacement],ordered[index]);
        }
    }
    private void ReshuffleNextCycle()
    {
        string previous=trackId;
        ShuffleOrder("");
        if(ordered.Count>1 && ordered[0].Id==previous)
            (ordered[0],ordered[1])=(ordered[1],ordered[0]);
        ShowOrder(0);
    }
    private void ShowPlaybackOptions()
    {
        var reviewed=TheaterCatalog.PlaybackOptions();
        var options=reviewed.Options;
        using var dialog=new Form();
        ServicesWindow.Style(dialog,"Wiedergabeoptionen",new Size(690,420));
        dialog.FormBorderStyle=FormBorderStyle.Sizable;
        var grid=ServicesWindow.Grid(dialog,8);
        NumericUpDown Speed(string title,double value)=>new()
        {
            Minimum=.5m,Maximum=3m,Increment=.05m,DecimalPlaces=2,Value=(decimal)value,Width=128,AccessibleName=title
        };
        var music=Speed(I18n.Get("Speed music", "5d3a4a8ab01f"),options.MusicSpeed);
        var audiobook=Speed(I18n.Get("Speed of audiobooks", "d49fa10d26a6"),options.AudiobookSpeed);
        var podcast=Speed(I18n.Get("Speed Podcasts", "98e4a63535c1"),options.PodcastSpeed);
        var repeat=new ComboBox{Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Repeat", "899f808d595f")};
        repeat.Items.AddRange([I18n.Get("Off", "f0ce94502ed9"),I18n.Get("Repeat the entire list", "3107e32e124d"),I18n.Get("Repeat current titles", "fe2b2ba95a1f")]);
        repeat.SelectedIndex=options.Repeat switch{"list"=>1,"title"=>2,_=>0};
        var shuffle=new CheckBox{Text=I18n.Get("Arrange titles randomly", "0d1f6ea76601"),AutoSize=true,Checked=options.Shuffle,
            AccessibleName=I18n.Get("Random order", "2b6cf80733ce")};
        var seekTime=new NumericUpDown{Minimum=5,Maximum=120,Increment=5,Value=options.SpeechSkipSeconds,Width=128,
            AccessibleName=I18n.Get("Jump in seconds for audiobook and podcast", "0c15baa9af6c")};
        ServicesWindow.Row(grid,I18n.Get("Music · Tempo", "bc0af86056bd"),music,0);
        ServicesWindow.Row(grid,I18n.Get("Audiobooks · Tempo", "f4f1c6fb75d8"),audiobook,1);
        ServicesWindow.Row(grid,"Podcasts · Tempo",podcast,2);
        ServicesWindow.Row(grid,I18n.Get("Repeat", "899f808d595f"),repeat,3);
        ServicesWindow.Row(grid,I18n.Get("Order of order", "667a554f16af"),shuffle,4);
        ServicesWindow.Row(grid,I18n.Get("Audiobook and Podcast · Jump(s)", "bc0de9114ce2"),seekTime,5);
        var note=new Label{Dock=DockStyle.Fill,UseMnemonic=false,
            Text=I18n.Get("The integrated player retains the pitch when changing the tempo, and the jump applies to keyboard, controllers and Windows media buttons.", "93a911afce42")};
        grid.RowStyles[6].Height=66;grid.Controls.Add(note,0,6);grid.SetColumnSpan(note,2);
        var save=MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"),true);save.DialogResult=DialogResult.OK;
        ServicesWindow.Actions(dialog,grid,save,7);
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        var changed=new MediaPlaybackOptions((double)music.Value,(double)audiobook.Value,(double)podcast.Value,shuffle.Checked,
            repeat.SelectedIndex switch{1=>"list",2=>"title",_=>"off"},(int)seekTime.Value);
        var saved=TheaterCatalog.ChangePlaybackOptions(new(changed,reviewed.Revision,true));
        bool reorder=playbackOptions.Shuffle!=saved.Options.Shuffle;
        playbackOptions=saved.Options;
        if(reorder)Filter(trackId);
        if(output is TheaterPlayer player && !video)
        {
            player.AudioSpeed(playbackOptions.Speed(CurrentMediaType));
            status.Text=PlaybackSpeedText();
        }
        else if(output!=null && !video && playbackOptions.Speed(CurrentMediaType)!=1)
            status.Text=I18n.Get("The current Windows audio driver plays at normal speed.", "30fd6a8303a9");
        else status.Text=I18n.Get("Playback options are stored.", "95da35a06f07");
    }
}
