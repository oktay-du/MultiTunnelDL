using MultiTunnelDL.Core;

internal sealed record TheaterMediaSelection(string Revision,string Mode,string Profile,int? VideoStream,int? AudioStream,
    int? SubtitleStream,int MaximumHeight,string Encoder);

internal sealed class TheaterMediaOptionsWindow : Form
{
    internal TheaterMediaSelection? Selection{get;private set;}
    private sealed record Choice(string Text,string Id){public override string ToString()=>Text;}
    private sealed record TrackChoice(string Text,int? Id){public override string ToString()=>Text;}

    internal TheaterMediaOptionsWindow(string serviceKind,TheaterDevice device,TheaterMediaInspection inspection,TheaterMediaSelection? previous)
    {
        ServicesWindow.Style(this,(I18n.Get("Media format for", "6a0a292a9aee") + " ")+device.Name,new Size(790,565));
        FormBorderStyle=FormBorderStyle.Sizable;MinimumSize=new Size(650,520);
        var grid=ServicesWindow.Grid(this,10);
        grid.AutoScroll=true;
        grid.RowStyles[0].Height=62;grid.RowStyles[8].Height=92;
        var source=new Label{Dock=DockStyle.Fill,UseMnemonic=false,Text=inspection.Name+"\n"+inspection.Mime+
            (inspection.Container is {Length:>0} container?" · "+container:"")+" · "+Bytes(inspection.Bytes)+
            (inspection.Seconds is double seconds?" · "+TimeSpan.FromSeconds(Math.Min(seconds,604800)).ToString(@"hh\:mm\:ss"):""),
            AccessibleName=I18n.Get("Checked media file", "092bcb498fda")};
        var mode=Picker("Ausgabemodus",new Choice(I18n.Get("Original file", "87d62e18bdb3"),"direct"),new Choice(I18n.Get("Automatic by receiver", "7a27a27e61c1"),"auto"),
            new Choice(I18n.Get("Change containers only", "383b44235c4c"),"remux"),new Choice(I18n.Get("Creating a Compatible Version", "b503f1c59f08"),"transcode"));
        if(device.AirPlay2Audio)foreach(var format in AirPlaySendAudioFormat.Modes.Where(item=>item.Available(device.AirPlayAudioFormats,device.AirPlayBufferedFormats,device.AirPlayPtp)))
            mode.Items.Add(new Choice("AirPlay-Audio · "+format.Label,format.Mode));
        if(serviceKind=="raop")
        {
            mode.Items.Clear();
            mode.Items.AddRange([new Choice(I18n.Get("AirPlay 1 · ALAC with RSA/AES", "9b3eecf75f9f"),"raop1-rsa"),
                new Choice(I18n.Get("AirPlay 1 · ALAC unencrypted", "4e486d16c52a"),"raop1-alac"),new Choice(I18n.Get("AirPlay 1 · PCM unencrypted", "920d4f6d9d76"),"raop1-pcm")]);
            mode.SelectedIndex=0;
        }
        var profiles=Picker("Ausgabeformat",new Choice(I18n.Get("Automatic", "4c2a3993c15d"),"auto"),new Choice(I18n.Get("MP4 · H.264 and AAC", "fc040ab53993"),"mp4"),
            new Choice(I18n.Get("MPEG-TS · H.264 and AAC", "97cbdc0ef476"),"ts"),new Choice("MPEG-2 · Programmstrom","mpeg2"),
            new Choice("M4A · AAC","m4a"),new Choice("MP3","mp3"));
        var video=Tracks("Bildspur","Standard",inspection.Streams.Where(s=>s.Kind=="video" && !s.AttachedPicture));
        var audio=Tracks(I18n.Get("Soundtrack", "ba69d09bb277"),"Standard",inspection.Streams.Where(s=>s.Kind=="audio"));
        var captions=Tracks(I18n.Get("Subtitles", "7618f19c5dfa"),I18n.Get("No additional track", "a175f1266ffe"),inspection.Streams.Where(s=>s.Kind=="subtitle" && TheaterMediaPlanning.TextSubtitle(s.Codec)));
        var height=new NumericUpDown{Minimum=144,Maximum=4320,Increment=72,Value=Math.Clamp(previous?.MaximumHeight??1080,144,4320),
            Width=100,AccessibleName=I18n.Get("Maximum height for video conversion", "d01a4b4ee772")};
        var encoders=Picker(I18n.Get("Video coding", "a96fbf344a05"),new Choice(I18n.Get("Automatic · Hardware, then Software", "9dc54ddf4e47"),"auto"),new Choice("Software","software"),
            new Choice("NVIDIA NVENC","nvenc"),new Choice("Intel Quick Sync","qsv"),new Choice("AMD AMF","amf"));
        void Select(ComboBox box,string? id,int fallback=0)
        {
            int index=box.Items.Cast<Choice>().ToList().FindIndex(c=>c.Id==id);
            box.SelectedIndex=index<0?fallback:index;
        }
        static void SelectTrack(ComboBox box,int? id)
        {
            int index=box.Items.Cast<TrackChoice>().ToList().FindIndex(c=>c.Id==id);
            box.SelectedIndex=Math.Max(0,index);
        }
        Select(mode,previous?.Mode,serviceKind=="raop"?0:1);Select(profiles,previous?.Profile);Select(encoders,previous?.Encoder);
        SelectTrack(video,previous?.VideoStream);SelectTrack(audio,previous?.AudioStream);SelectTrack(captions,previous?.SubtitleStream);
        ServicesWindow.Row(grid,I18n.Get("File", "e9028a569297"),source,0);
        ServicesWindow.Row(grid,I18n.Get("Issued", "2044d31dfac7"),mode,1);
        ServicesWindow.Row(grid,"Format",profiles,2);
        ServicesWindow.Row(grid,"Bildspur",video,3);
        ServicesWindow.Row(grid,I18n.Get("Soundtrack", "ba69d09bb277"),audio,4);
        ServicesWindow.Row(grid,"Untertitelspur",captions,5);
        ServicesWindow.Row(grid,I18n.Get("Maximum image height", "2766540d9af0"),height,6);
        ServicesWindow.Row(grid,I18n.Get("Video coding", "a96fbf344a05"),encoders,7);
        var explanation=new Label{Dock=DockStyle.Fill,UseMnemonic=false,AccessibleName=I18n.Get("Media output and storage requirements", "dc706c180f98")};
        grid.Controls.Add(explanation,0,8);grid.SetColumnSpan(explanation,2);
        var save=MainWindow.Button(I18n.Get("Taking over the issue", "f4358cb2dee8"),true);
        save.DialogResult=DialogResult.OK;
        ServicesWindow.Actions(this,grid,save,9);
        TheaterMediaSelection Draft()
        {
            string chosen=((Choice)mode.SelectedItem!).Id;
            bool audioOnly=TheaterMediaPlanning.AirPlayAudioMode(chosen);
            return new(inspection.Revision,chosen,chosen=="direct" || audioOnly?"auto":((Choice)profiles.SelectedItem!).Id,
                chosen=="direct" || audioOnly?null:((TrackChoice)video.SelectedItem!).Id,
                chosen=="direct"?null:((TrackChoice)audio.SelectedItem!).Id,
                chosen=="direct" || audioOnly?null:((TrackChoice)captions.SelectedItem!).Id,
                audioOnly?1080:(int)height.Value,chosen=="direct" || audioOnly?"auto":((Choice)encoders.SelectedItem!).Id);
        }
        void Render()
        {
            var draft=Draft();
            bool convert=draft.Mode!="direct";
            audio.Enabled=convert;
            profiles.Enabled=video.Enabled=captions.Enabled=convert&&!TheaterMediaPlanning.AirPlayAudioMode(draft.Mode);
            height.Enabled=encoders.Enabled=convert&&draft.Mode!="remux"&&!TheaterMediaPlanning.AirPlayAudioMode(draft.Mode)&&inspection.Streams.Any(s=>s.Kind=="video" && !s.AttachedPicture);
            try
            {
                var plan=TheaterMediaPlanning.Plan(serviceKind,device.Capabilities,inspection.Mime,inspection.Bytes,inspection,
                    draft.Mode,draft.Profile,draft.VideoStream,draft.AudioStream,draft.SubtitleStream,draft.MaximumHeight,draft.Encoder,device.AirPlay2Audio,device.AirPlayAudioFormats,device.AirPlayBufferedFormats,device.AirPlayPtp);
                explanation.Text=Describe(plan)+(inspection.Status==null?"":"\r\n"+inspection.Status);
                save.Enabled=plan.CanPlay;
                Selection=plan.CanPlay?draft:null;
            }
            catch(FormatException error){explanation.Text=I18n.Display(error.Message);save.Enabled=false;Selection=null;}
        }
        foreach(var combo in new[]{mode,profiles,video,audio,captions,encoders})combo.SelectedIndexChanged+=(_,_)=>Render();
        height.ValueChanged+=(_,_)=>Render();
        Render();
    }
    private static ComboBox Picker(string name,params Choice[] options)
    {
        var box=new ComboBox{Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=name};
        box.Items.AddRange(options);box.SelectedIndex=0;return box;
    }
    private static ComboBox Tracks(string name,string initial,IEnumerable<TheaterMediaStream> streams)
    {
        var box=new ComboBox{Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=name};
        box.Items.Add(new TrackChoice(initial,null));
        foreach(var stream in streams)
        {
            string details=string.Join(" · ",new[]{stream.Codec,stream.Language,
                stream.Width is int w && stream.Height is int h?$"{w} × {h}":null,
                stream.Channels is int channels?$"{channels} Channels":null,stream.AudioDescription?I18n.Get("Audio description", "a91beb2910d6"):null,
                stream.HearingImpaired?"SDH":null,stream.Forced?I18n.Get("Enforced", "62a5ab50a9a5"):null}.Where(x=>!string.IsNullOrWhiteSpace(x)));
            box.Items.Add(new TrackChoice($"{stream.Index} · {details}",stream.Index));
        }
        box.SelectedIndex=0;return box;
    }
    internal static string Describe(TheaterMediaPlan plan)
    {
        string mode=plan.Mode switch{"direct"=>I18n.Get("Original file", "87d62e18bdb3"),"remux"=>"Containerwechsel","transcode"=>I18n.Get("Media conversion", "4148c30a0da4"),"raop"=>"AirPlay-Audio",
            "raop1-rsa" or "raop1-alac" or "raop1-pcm"=>"AirPlay 1 / RAOP",_=>"Medienausgabe"};
        string storage=plan.EstimatedBytes is long estimate?(" " + I18n.Get("· Storage requirements up to approximately", "acfbae045ede") + " ")+Bytes(estimate):"";
        string resolution=plan.MaximumHeight is int h?$" · up to {h}p":"";
        string encoder=plan.Encoder switch{"auto"=>(" " + I18n.Get("• Hardware automatically", "f2d030ebb691")),"nvenc"=>" · NVIDIA NVENC","qsv"=>" · Intel Quick Sync",
            "amf"=>" · AMD AMF","software"=>" · Software",_=>""};
        return $"{mode} · {plan.OutputMime}{resolution}{encoder}{storage}\r\n{plan.Explanation}"+
            (plan.ContainerAccepted==true?("\r\n" + I18n.Get("The recipient reports this container format.", "09b88599b5b9")):"");
    }
    internal static string Bytes(long value)=>value>=1073741824?$"{value/1073741824d:0.##} GiB":
        value>=1048576?$"{value/1048576d:0.##} MiB":$"{value/1024d:0.##} KiB";
}
