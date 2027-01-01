using MultiTunnelDL.Core;

internal sealed partial class MediaPlayerWindow : Form
{
    private readonly Engine engine;
    private WindowsMediaSession? windowsMedia;
    private CancellationTokenSource? audioArtwork;
    private int artworkGeneration;
    private readonly MediaTrack[] library;
    private readonly Dictionary<string,DownloadItem> local=new();
    private bool completedPlayback,legacyAudio;
    private string SelectedFile()=>local.ContainsKey(trackId)?TheaterCatalog.PlaybackFile(trackId):engine.LocalPlaybackFile(trackId);
    private readonly ComboBox albums=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=180,AccessibleName=I18n.Get("Selecting the Album", "c3dfb1b934f3")};
    private readonly ListBox queue=new(){Dock=DockStyle.Fill,AccessibleName="Wiedergabeliste",HorizontalScrollbar=true};
    private readonly Panel picture=new(){Dock=DockStyle.Fill,BackColor=Color.Black};
    private readonly Label primary=new(){Dock=DockStyle.Fill,BackColor=Color.Black,ForeColor=Color.White,TextAlign=ContentAlignment.MiddleCenter,UseMnemonic=false,AccessibleName="Textspur"};
    private readonly Label translation=new(){Dock=DockStyle.Fill,BackColor=Color.Black,ForeColor=Color.LightSkyBlue,TextAlign=ContentAlignment.MiddleCenter,UseMnemonic=false,AccessibleName=I18n.Get("Second language", "fcdcdb1654ab")};
    private readonly Label status=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,TextAlign=ContentAlignment.MiddleLeft};
    private readonly Label clock=new(){Width=158,TextAlign=ContentAlignment.MiddleCenter};
    private readonly Button sample=new(){Text="Textprobe",AutoSize=true};
    private readonly System.Diagnostics.Stopwatch previewTime=new();
    private int previewStart;
    private readonly Button play=new(){Text=I18n.Get("Playing", "9551b722d7f8"),AutoSize=true};
    private readonly TrackBar seek=new(){TickStyle=TickStyle.None,Maximum=10000,Dock=DockStyle.Fill,Height=32,AccessibleName="Wiedergabeposition"};
    private readonly ComboBox encoding=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=85,AccessibleName=I18n.Get("Character set", "f6ac470b6113")};
    private readonly NumericUpDown offset=new(){Minimum=-600000,Maximum=600000,Increment=100,Width=85,AccessibleName=I18n.Get("Text offset in milliseconds", "1bc4f6452b23")};
    private readonly System.Windows.Forms.Timer timer=new(){Interval=100};
    private IPlaybackDevice? output;
    private readonly Panel surface=new(){Dock=DockStyle.Fill,BackColor=Color.Black,Visible=false};
    private readonly EnhancementWand wand;
    private readonly Button gear=new(){Text="⚙",AccessibleName=I18n.Get("Reproduction and image enhancement", "13cc0468bb57"),AutoSize=true};
    private readonly float[] peaks = new float[128];
    private readonly Button retry=new(){Text=I18n.Get("Try to sound again", "515cfefc8456"),AutoSize=true,Visible=false};
    private const string Hints="Spacebar · Start/Pause → / → · 5 s Ctrl+N · Next Ctrl+M · Miniplayer";
    private MediaTimeline? first,second;
    private string? secondFile;
    private string trackId="";
    private int length=1,position;
    private bool video,playing,mini,remember,selected;
    private Rectangle restored;
    private FormWindowState normalState;
    private bool fullscreen;
    private readonly string requestedId;
    private readonly FlowLayoutPanel tools=new(){AutoSize=true,Dock=DockStyle.Fill};
    private readonly TableLayoutPanel root=new(){ColumnCount=2,RowCount=6,Dock=DockStyle.Fill,Padding=new Padding(8)};
    private readonly List<MediaTrack> ordered=[];
    private bool changingPlaylist;
    private sealed record PlaylistChoice(MediaPlaylist Playlist)
    {
        public override string ToString()=>(I18n.Get("List ·", "f09a11e47e45") + " ")+Playlist.Name;
    }
    private readonly DesktopAppearance look=DesktopAppearance.Current;
    private Font captionFont;
    private TheaterCaptionStyle? overlayStyle;
    private bool renderFrame=true;
    private int lastSecond=-1;
    private int CaptionHeight=>Math.Max(mini?72:112,captionFont.Height*(mini?3:5)+12);
    private int QueueWidth=>mini || fullscreen?0:230*look.TextPercent/100;

    internal MediaPlayerWindow(Engine engine,DownloadItem job,IEnumerable<DownloadItem>? selection=null)
    {
        this.engine=engine;
        playbackOptions=TheaterCatalog.PlaybackOptions().Options;
        if(selection==null)library=engine.MediaQueue();
        else
        {
            var media=selection.Where(x=>x.Status=="Finished" && Engine.MediaType(x) is "episode" or "movie" or "music" or "audiobook" or "podcast")
                .DistinctBy(x=>x.Id).ToArray();
            local=media.Where(x=>x.Kind==TheaterCatalog.LocalKind).ToDictionary(x=>x.Id);
            library=media.Select(x=>Engine.DescribeMedia(x)).ToArray();
        }
        ServicesWindow.Style(this,I18n.Get("Player · Local", "a9d9b97931e6"),new Size(975,570));
        captionFont=new Font(Font.FontFamily,10f*look.CaptionPercent/100,FontStyle.Regular);
        primary.Font=translation.Font=captionFont;
        primary.AutoEllipsis=translation.AutoEllipsis=true;
        if(look.Contrast)
        {
            primary.BackColor=translation.BackColor=SystemColors.Window;
            primary.ForeColor=translation.ForeColor=SystemColors.WindowText;
        }
        FormBorderStyle=FormBorderStyle.Sizable;
        MinimumSize=new Size(485,300);
        KeyPreview=true;
        Controls.Add(root);
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,230));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        foreach(float h in new float[]{0,1,100,34,0,28})
            root.RowStyles.Add(h==0?new RowStyle(SizeType.AutoSize):h==1?new RowStyle(SizeType.Percent,100):new RowStyle(SizeType.Absolute,h));
        root.RowStyles[2].Height=CaptionHeight;
        ApplyCaptionAppearance();
        root.Controls.Add(albums,0,0);
        root.Controls.Add(queue,0,1);
        root.SetRowSpan(queue,2);
        root.Controls.Add(picture,1,1);
        picture.BackgroundImageLayout=ImageLayout.Zoom;
        picture.Controls.Add(surface);
        var text=new TableLayoutPanel{Dock=DockStyle.Fill,BackColor=Color.Black,RowCount=2,ColumnCount=1};
        text.RowStyles.Add(new RowStyle(SizeType.Percent,55));
        text.RowStyles.Add(new RowStyle(SizeType.Percent,45));
        text.Controls.Add(primary,0,0);
        text.Controls.Add(translation,0,1);
        root.Controls.Add(text,1,2);
        root.Controls.Add(seek,0,3);
        root.SetColumnSpan(seek,2);
        root.Controls.Add(tools,1,0);
        var controls=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill};
        root.Controls.Add(controls,0,4);
        root.SetColumnSpan(controls,2);
        root.Controls.Add(status,0,5);
        root.SetColumnSpan(status,2);
        void Add(FlowLayoutPanel panel,string name,Action action)
        {
            var b=new Button{Text=name,AutoSize=true,AccessibleName=name switch{
                "↑"=>I18n.Get("Move the title up", "0b98f7b8ef17"),"↓"=>I18n.Get("Move the title down", "ebabb01c7d3b"),
                "Hide"=>I18n.Get("Hide Second Language", "963181937d40"),_=>name}};
            b.Click+=(_,_)=>Try(action);
            panel.Controls.Add(b);
        }
        encoding.Items.AddRange(["utf-8","latin1","utf-16"]);
        encoding.SelectedIndex=0;
        tools.Controls.AddRange([encoding,new Label{Text=I18n.Get("offset (ms)", "86a837fb6856"),AutoSize=true,Padding=new Padding(0,6,0,0)},offset]);
        Add(tools,I18n.Get("Second language …", "c132eb629480"),()=>{
            using var open=new OpenFileDialog{Filter="Textspuren|*.srt;*.vtt;*.lrc"};
            if(open.ShowDialog(this)!=DialogResult.OK)return;
            second=MediaTimeline.Load(open.FileName,encoding.Text);
            secondFile=open.FileName;
            PaintTime();
        });
        Add(tools,I18n.Get("Hide", "042fae8a9e4a"),()=>{second=null;secondFile=null;PaintTime();});
        Add(tools,"↑",()=>Reorder(-1));
        Add(tools,"↓",()=>Reorder(1));
        Add(tools,I18n.Get("Playlists …", "062f65801072"),ManagePlaylists);
        Add(tools,I18n.Get("Chapter and bookmarks …", "99f15b64ee24"),ShowChapterDialog);
        Add(tools,"Cover …",()=>
        {
            if(picture.BackgroundImage is not Bitmap current){status.Text=I18n.Get("There is no local cover for this title.", "c52623ff29aa");return;}
            using var viewer=new ArtworkViewer((Bitmap)current.Clone(),Text,true);viewer.ShowDialog(this);
        });
        Add(tools,I18n.Get("Windows media controls …", "f7f98f76d77d"),()=>WindowsMediaSession.Configure(this));
        Add(tools,"Wiedergabeoptionen …",ShowPlaybackOptions);
        Add(tools,I18n.Get("Equalizer and sound filter …", "65d9b6922825"),()=>MediaAudioEffectsWindow.Show(this,
            (output as TheaterPlayer)?.AudioContext??MediaAudioEffects.Context(CurrentMediaType??"music"),
            output as TheaterPlayer,message=>status.Text=message));
        Add(controls,I18n.Get("Back", "548611ce58f7"),()=>Step(-1));
        controls.Controls.AddRange([play,sample,retry]);
        retry.Click+=(_,_)=>Try(()=>{ CloseDevice(); PlayPause(); });
        picture.Paint+=(_,e)=>{
            if(output?.Muted!=true || picture.Width<1 || picture.Height<1)return;
            float mid=picture.Height/2f;
            e.Graphics.DrawLine(Pens.SteelBlue,0,mid,picture.Width,mid);
            float step=picture.Width/(float)peaks.Length;
            for(int i=0;i<peaks.Length;i++){
                float height=peaks[i]*mid;
                e.Graphics.FillRectangle(Brushes.LightSkyBlue,i*step,mid-height,Math.Max(1,step-1),2*height);
            }
            TextRenderer.DrawText(e.Graphics,I18n.Get("without sound · waveform", "54ac80ef380c"),Font,picture.ClientRectangle,
                Color.White,Color.Black,TextFormatFlags.Left|TextFormatFlags.Top|TextFormatFlags.NoPrefix);
        };
        sample.Click+=(_,_)=>Try(()=>
        {
            if(previewTime.IsRunning){EndPreview();return;}
            if(first==null && second==null) throw new FormatException(I18n.Get("First link a timed text track.", "640b70045630"));
            CloseDevice();
            length=(int)Math.Clamp(Math.Max(first?.LengthMs??0,second?.LengthMs??0),1,int.MaxValue);
            if(position>=length)position=0;
            previewStart=position;
            previewTime.Restart();
            sample.Text=I18n.Get("Stop sample", "5e41337dd1ad");
            status.Text=I18n.Get("Text sample · Only the time stamps run, without image and sound.", "5f4ad7a84d86");
            timer.Start();
        });
        Add(controls,I18n.Get("Next", "1e14bdf34c3b"),()=>Step(1));
        controls.Controls.Add(clock);
        Add(controls,"Miniplayer",ToggleMini);
        Add(controls,I18n.Get("Reading the text", "b93d15fa808a"),ReadCaption);
        Add(controls,I18n.Get("Searching for text …", "b1ffbdd0d0a6"),SearchCaptions);
        DesktopAccess.Identify(controls.Controls[controls.Controls.Count-1],"playerFind",I18n.Get("Searching text tracks", "bb8e00a60335"));
        controls.Controls[controls.Controls.Count-1].AccessibleDescription=I18n.Get("Ctrl+F. Stops the playback and opens both tracks.", "8b3f301ee7d7");
        Add(controls,I18n.Get("Single image …", "ab67a7d7a720"),()=>{
            if(!video)throw new FormatException(I18n.Get("For a single image, select a video first.", "f7dc090bae83"));
            if(playing)PlayPause();
            using var details=new VisionWindow(SelectedFile(),position);
            details.ShowDialog(this);
        });
        wand=new EnhancementWand(picture,controls,value=>status.Text=value);
        var sync=MainWindow.Button("Ton / UT");
        sync.AccessibleName=I18n.Get("Move sound and subtitles in milliseconds", "f84e28d1ba74");
        sync.Click+=(_,_)=>Try(()=>TheaterPlayer.Timing(this,output as TheaterPlayer,t=>status.Text=t,offset));
        controls.Controls.AddRange([sync,gear]);
        gear.Click+=(_,_)=>Try(()=>TheaterPlayer.ShowOptions(this,gear,output as TheaterPlayer,wand,t=>status.Text=t,
            ToggleFull,offset,ApplyCaptionAppearance));
        albums.Name="playerAlbum";encoding.Name="playerEncoding";
        DesktopAccess.Identify(seek,"playerPosition","Wiedergabeposition");
        DesktopAccess.Identify(queue,"playerQueue","Wiedergabeliste");
        DesktopAccess.Status(status,"playerStatus",I18n.Get("Playback status", "2516bd0c092c"));
        DesktopAccess.Identify(clock,"playerClock",I18n.Get("Play time and duration", "4c9be52efc6c"));
        picture.AccessibleRole=AccessibleRole.Graphic;
        DesktopAccess.Identify(picture,"playerPicture",I18n.Get("Video or silent waveform", "ec2aa6e1aacf"));
        albums.TabIndex=0;queue.TabIndex=1;tools.TabIndex=2;seek.TabIndex=3;controls.TabIndex=4;
        encoding.SelectedIndexChanged+=(_,_)=>Try(LoadText);
        offset.ValueChanged+=(_,_)=>{
            PaintTime();
            if(output is TheaterPlayer {Ready:true} player && player.CaptionMs!=(int)offset.Value)
                Try(()=>player.SetTiming(player.AudioMs,(int)offset.Value));
        };
        play.Click+=(_,_)=>Try(PlayPause);
        queue.SelectedIndexChanged+=(_,_)=>Try(SelectTrack);
        queue.DoubleClick+=(_,_)=>Try(PlayPause);
        albums.SelectedIndexChanged+=(_,_)=>{if(!changingPlaylist)Try(()=>Filter(trackId));};
        seek.Scroll+=(_,_)=>Try(()=>Jump((int)((long)length*seek.Value/seek.Maximum)));
        picture.SizeChanged+=(_,_)=>Try(Fit);
        timer.Tick+=(_,_)=>Try(Tick);
        albums.Items.Add(I18n.Get("All albums and videos", "bd8bb568371f"));
        albums.Items.AddRange(library.Select(t=>t.Album).OfType<string>().Where(s=>s.Length>0).Distinct().Cast<object>().ToArray());
        trackId=requestedId=job.Id;
        albums.SelectedIndex=0;
        KeyDown+=(_,e)=>{
            if(e.KeyData==Keys.F11 && (video || fullscreen) || e.KeyData==Keys.Escape && fullscreen)
            {e.SuppressKeyPress=true;Try(ToggleFull);return;}
            if(video && wand.HandleKey(e))return;
            if(e.KeyCode==Keys.Escape && mini){ToggleMini();e.SuppressKeyPress=true;return;}
            string? id=KeyboardCommands.Resolve("player",e.KeyData,KeyboardCommands.Editing(this));
            if(e.KeyData==Keys.Space && DesktopAccess.Descendants(this).Any(c=>c is ButtonBase && c.Focused))return;
            if(e.KeyData==Keys.Enter && queue.Focused)id="play";
            Action? action=id switch{
                "play"=>PlayPause,"back"=>()=>Jump((long)position-PlaybackSkipMs),"ahead"=>()=>Jump((long)position+PlaybackSkipMs),
                "next"=>()=>Step(1),"prev"=>()=>Step(-1),"mini"=>ToggleMini,"caption"=>ReadCaption,"filter"=>SearchCaptions,
                "chapters"=>ShowChapterDialog,"bookmark"=>QuickBookmark,
                "help"=>()=>KeyboardCommands.Help(this,"player"),"stop"=>()=>{
                    if(playing && output!=null)position=output.Pause();
                    CloseDevice();PaintTime();status.Text=I18n.Get("Reproduction stopped.", "0bf16c728a75");
                },_=>null};
            if(action!=null){e.SuppressKeyPress=true;Try(action);}
        };
        DesktopAccess.AdaptiveDialog(this,root,()=>mini?new Size(490,335):new Size(960,600),albums,queue,tools,seek,controls);
        windowsMedia=new(this,WindowsPlaybackState,WindowsPlaybackCommand,engine);
    }

    private void ApplyCaptionAppearance()
    {
        TheaterCaptionStyle style;
        try{style=TheaterCatalog.CaptionPreferences();}
        catch(Exception e) when(e is IOException or FormatException or UnauthorizedAccessException or
            System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException){return;}
        if(style==overlayStyle)return;
        overlayStyle=style;
        var size=style.Enabled?Math.Clamp(style.Size/3f,8,32):10f;
        var font=style.Enabled?new Font(style.Font,size*look.CaptionPercent/100):new Font(Font.FontFamily,size*look.CaptionPercent/100);
        var previous=captionFont;
        primary.Font=translation.Font=captionFont=font;
        previous.Dispose();
        primary.BackColor=translation.BackColor=look.Contrast?SystemColors.Window:Color.Black;
        primary.ForeColor=look.Contrast?SystemColors.WindowText:style.Enabled && style.Contrast=="yellow"?Color.Yellow:Color.White;
        translation.ForeColor=look.Contrast?SystemColors.WindowText:style.Enabled && (style.Contrast is "high" or "yellow")?
            Color.White:Color.LightSkyBlue;
        if(root.RowStyles.Count>2)root.RowStyles[2].Height=fullscreen && first==null && second==null?0:CaptionHeight;
    }

    internal void StartSelected(bool fromStart=false)=>Shown+=(_,_)=>{
        if(LocalSessionGuard.Covered || playing)return;
        if(!selected || trackId!=requestedId || !ordered.Any(x=>x.Id==requestedId))
        {status.Text=I18n.Get("The chosen title is no longer available.", "1d49e1cc077c");return;}
        if(fromStart)position=0;
        Try(PlayPause);
    };

    private void SearchCaptions()
    {
        if(first==null && second==null){
            status.Text=I18n.Get("First, select a text track with time stamps.", "5451fd559119");
            return;
        }
        if(previewTime.IsRunning)EndPreview();
        if(playing)PlayPause();
        int limit=output!=null?length:(int)Math.Clamp(Math.Max(first?.LengthMs??0,second?.LengthMs??0)+(int)offset.Value,1,int.MaxValue);
        using var dialog=new TranscriptWindow(first,second,(int)offset.Value,position,limit);
        if(dialog.ShowDialog(this)!=DialogResult.OK || dialog.ChosenMs is not long time)return;
        if(output==null)length=limit;
        Jump(time);
        status.Text=(I18n.Get("Time stamp selected ·", "4eb0fb3aabeb") + " ")+clock.Text+(" " + I18n.Get("· Playback is stopped.", "afc3fce079c2"));
    }

    private void ReadCaption()
    {
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Text at the current position", "26c4d6c1142e"),new Size(615,340));
        dialog.FormBorderStyle=FormBorderStyle.Sizable;
        var text=new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,
            AccessibleName=I18n.Get("Current text tracks", "d603e0a802ff"),Font=captionFont,Text=string.Join(Environment.NewLine+Environment.NewLine,
                new[]{primary.Text,translation.Text}.Where(s=>s.Length>0))};
        if(text.Text.Length==0)text.Text=I18n.Get("No text is shown here.", "e69a317f9f21");
        text.SelectionStart=0;
        dialog.Controls.Add(text);
        dialog.CancelButton=new Button{Text=I18n.Get("Close", "b808f6e97075"),DialogResult=DialogResult.Cancel,Dock=DockStyle.Bottom,AutoSize=true};
        dialog.Controls.Add((Button)dialog.CancelButton);
        dialog.ShowDialog(this);
    }

    private void Filter(string id)
    {
        ordered.Clear();
        if(albums.SelectedItem is PlaylistChoice choice)
        {
            var available=library.ToDictionary(t=>t.Id,StringComparer.Ordinal);
            ordered.AddRange(choice.Playlist.Items.Where(available.ContainsKey).Select(item=>available[item]));
            ShuffleOrder(id);
            ShowOrder(ordered.FindIndex(t=>t.Id==id));
            status.Text=$"{choice.Playlist.Name} · {ordered.Count} von {choice.Playlist.Items.Length} {I18n.Get("Titles in this selection", "c9c8fcf9532c")}";
            return;
        }
        ordered.AddRange(library.Where(t=>albums.SelectedIndex<=0 || t.Album==albums.Text));
        ShuffleOrder(id);
        ShowOrder(ordered.FindIndex(t=>t.Id==id));
    }

    private void ManagePlaylists()
    {
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Playback lists", "ef960e5ffcef"),new Size(670,420));
        dialog.FormBorderStyle=FormBorderStyle.Sizable;
        var list=new ListBox{Dock=DockStyle.Fill,DisplayMember=nameof(MediaPlaylist.Name),AccessibleName=I18n.Get("Stored playlists", "792ad5d04495")};
        var name=new TextBox{Width=245,AccessibleName=I18n.Get("Name of the reproduction list", "1701fed454ce")};
        var info=new Label{Dock=DockStyle.Bottom,AutoSize=true,AccessibleName=I18n.Get("Availability and scope", "f10973e4be64")};
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,WrapContents=true};
        var available=library.Select(t=>t.Id).ToHashSet(StringComparer.Ordinal);
        MediaPlaylist? Selected()=>list.SelectedItem as MediaPlaylist;
        void Refresh(string? selectedId=null)
        {
            list.Items.Clear();
            foreach(var playlist in Engine.SavedMediaPlaylists())list.Items.Add(playlist);
            if(selectedId!=null)
                for(int i=0;i<list.Items.Count;i++)
                    if(list.Items[i] is MediaPlaylist p && p.Id==selectedId){list.SelectedIndex=i;break;}
        }
        void AddButton(string label,Action action)
        {
            var button=MainWindow.Button(label);
            button.Click+=(_,_)=>{
                try{action();}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
                {info.Text=I18n.Display(e.Message);}
            };
            buttons.Controls.Add(button);
        }
        MediaPlaylist? chosen=null;
        list.SelectedIndexChanged+=(_,_)=>{
            if(Selected() is not {} playlist)return;
            name.Text=playlist.Name;
            info.Text=$"{playlist.Items.Count(available.Contains)} von {playlist.Items.Length} {I18n.Get("Titles available. Current list:", "02605d945cbd")} {ordered.Count} {I18n.Get("Title.", "4cc579f40c02")}";
        };
        buttons.Controls.Add(new Label{Text="Name",AutoSize=true,Padding=new Padding(0,6,0,0)});
        buttons.Controls.Add(name);
        AddButton(I18n.Get("Re-save current list", "a1feaae757ef"),()=>{
            var saved=engine.SaveMediaPlaylist(new(name.Text,ordered.Select(t=>t.Id).ToArray(),Confirm:true));
            Refresh(saved.Id);
        });
        AddButton(I18n.Get("Rename", "83e07ed1f359"),()=>{
            var playlist=Selected()??throw new FormatException(I18n.Get("Select a list.", "bfb0462e60bd"));
            var saved=engine.SaveMediaPlaylist(new(name.Text,null,playlist.Id,playlist.Revision,true));
            Refresh(saved.Id);
        });
        AddButton(I18n.Get("Replace Order and Title", "7de1d9901675"),()=>{
            var playlist=Selected()??throw new FormatException(I18n.Get("Select a list.", "bfb0462e60bd"));
            if(MessageBox.Show(dialog,$"„{playlist.Name}{I18n.Get("‘ by means of the", "ecceb2a7664d")} {ordered.Count} {I18n.Get("Replace the title of the current list?", "2d2a1a65ee77")}",
                "Wiedergabeliste",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return;
            var saved=engine.SaveMediaPlaylist(new(name.Text,ordered.Select(t=>t.Id).ToArray(),playlist.Id,playlist.Revision,true));
            Refresh(saved.Id);
        });
        AddButton(I18n.Get("Remove", "3828375a2d45"),()=>{
            var playlist=Selected()??throw new FormatException(I18n.Get("Select a list.", "bfb0462e60bd"));
            if(MessageBox.Show(dialog,$"Wiedergabeliste „{playlist.Name}{I18n.Get("‘Remove?’", "33d13a5c66d8")}","Wiedergabeliste",
                MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return;
            engine.RemoveMediaPlaylist(new(playlist.Id,playlist.Revision,true));
            Refresh();
            info.Text=I18n.Get("Removal list removed.", "4c1dc71eab04");
        });
        AddButton("Laden",()=>{
            var playlist=Selected()??throw new FormatException(I18n.Get("Select a list.", "bfb0462e60bd"));
            if(!playlist.Items.Any(available.Contains))throw new FormatException(I18n.Get("No title in this list is available in the current selection.", "147cd16fe901"));
            chosen=playlist;dialog.DialogResult=DialogResult.OK;
        });
        var cancel=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));cancel.DialogResult=DialogResult.Cancel;buttons.Controls.Add(cancel);
        dialog.CancelButton=cancel;
        dialog.Controls.Add(list);dialog.Controls.Add(info);dialog.Controls.Add(buttons);
        var active=albums.SelectedItem as PlaylistChoice;
        Refresh(active?.Playlist.Id);
        dialog.ShowDialog(this);
        if(chosen==null && active==null)return;
        if(chosen==null)
        {
            chosen=Engine.SavedMediaPlaylists().FirstOrDefault(p=>p.Id==active!.Playlist.Id);
            if(chosen?.Revision==active!.Playlist.Revision)return;
        }
        changingPlaylist=true;
        try
        {
            for(int i=albums.Items.Count-1;i>=0;i--)
                if(albums.Items[i] is PlaylistChoice)albums.Items.RemoveAt(i);
            if(chosen==null)albums.SelectedIndex=0;
            else
            {
                albums.Items.Add(new PlaylistChoice(chosen));
                albums.SelectedIndex=albums.Items.Count-1;
            }
        }
        finally{changingPlaylist=false;}
        Filter(trackId);
    }
    private void ShowOrder(int index)
    {
        queue.BeginUpdate();
        try
        {
            queue.Items.Clear();
            foreach(var entry in ordered)
                queue.Items.Add((entry.Artist==null?"":entry.Artist+" · ")+entry.Title);
            if(ordered.Count>0)queue.SelectedIndex=Math.Max(0,index);
        }
        finally{queue.EndUpdate();}
    }
    private void Reorder(int step)
    {
        int i=queue.SelectedIndex,j=i+step;
        if(i<0 || j<0 || j>=ordered.Count)return;
        (ordered[i],ordered[j])=(ordered[j],ordered[i]);
        ShowOrder(j);
    }

    private void SelectTrack()
    {
        if(queue.SelectedIndex<0)return;
        var track=ordered[queue.SelectedIndex];
        if(selected && track.Id==trackId)return;
        selected=true;
        CloseDevice();
        trackId=track.Id;
        legacyAudio=false;
        Text="Player · "+track.Title;
        video=track.Type is "episode" or "movie";
        surface.Visible=wand.Visible=gear.Visible=video;
        _=LoadAudioArtwork();
        position=local.TryGetValue(trackId,out var linked)?linked.MediaPositionMs:engine.MediaResume(trackId);
        completedPlayback=false;
        length=Math.Max(position,1);
        second=null;
        secondFile=null;
        offset.Value=0;
        LoadText();
    }

    private void LoadText()
    {
        if(previewTime.IsRunning)EndPreview();
        first=second=null;
        var tracks=local.ContainsKey(trackId)?new TaskMediaSidecars(trackId,null,null):engine.MediaSidecars(trackId);
        string? path=video?tracks.Subtitle:tracks.Lyrics;
        status.Text=output?.Muted==true?output.Explanation:Hints;
        if(tracks.AutomaticSubtitle && video && output?.Muted!=true)status.Text=I18n.Get("Appropriate HLS subtitle track selected from the media library.", "720007e35273");
        try
        {
            if(path!=null)first=MediaTimeline.Load(path,encoding.Text);
            if(secondFile!=null)second=MediaTimeline.Load(secondFile,encoding.Text);
            if(output==null)length=(int)Math.Clamp(Math.Max(position,Math.Max(first?.LengthMs??0,second?.LengthMs??0)),1,int.MaxValue);
        }
        finally{PaintTime();}
    }
    private async Task LoadAudioArtwork()
    {
        int generation=++artworkGeneration;
        audioArtwork?.Cancel();
        var old=picture.BackgroundImage;picture.BackgroundImage=null;old?.Dispose();
        picture.AccessibleDescription="";
        if(video || LocalSessionGuard.Covered)return;
        using var cts=new CancellationTokenSource();audioArtwork=cts;
        var token=cts.Token;
        Bitmap? artwork=null;
        try
        {
            if(TheaterCatalog.Snapshot().HidePictures)return;
            string path=SelectedFile(),id=trackId;
            string? supplied=TheaterCatalog.Snapshot().Cards.GetValueOrDefault(id)?.Poster;
            artwork=await Task.Run(()=>Artwork.LocalMediaPicture(path,supplied??Artwork.Cover(path,false),1600,1080,token),token);
            if(artwork==null || token.IsCancellationRequested || IsDisposed || Disposing || LocalSessionGuard.Covered || artworkGeneration!=generation)return;
            picture.BackgroundImage=artwork;artwork=null;
            picture.AccessibleDescription=I18n.Get("Local cover of the selected audio track", "15461cef8f4e");
        }
        catch(Exception error)when(error is not OutOfMemoryException){}
        finally
        {
            artwork?.Dispose();
            if(ReferenceEquals(audioArtwork,cts))audioArtwork=null;
        }
    }

    private void PaintTime()
    {
        int delay=(int)offset.Value;
        primary.Text=first?.At(position,delay)??"";
        translation.Text=second?.At(position,delay)??"";
        seek.Value=(int)Math.Clamp((long)position*seek.Maximum/length,0,seek.Maximum);
        static string Time(int value)=>$"{value/3600000:D2}:{value/60000%60:D2}:{value/1000%60:D2}";
        int secondNow=position/1000;
        clock.Text=Time(position)+" / "+Time(length);
        if(secondNow!=lastSecond || seek.AccessibleDescription!=clock.Text)
        {
            lastSecond=secondNow;
            seek.AccessibleDescription=clock.AccessibleDescription=clock.Text;
        }
        if(output?.Muted==true && (renderFrame || !look.ReduceMotion || !playing))
        {
            renderFrame=false;
            output.Peaks(position,peaks);
            picture.Invalidate();
        }
    }

    private void PlayPause()
    {
        if(previewTime.IsRunning)EndPreview();
        if(playing && output!=null)
        {
            position=output.Pause();
            timer.Stop();
            playing=false;
            play.Text=I18n.Get("Resume", "76f6db6d9811");
            PaintTime();
            return;
        }
        if(output==null)
        {
            bool linked=local.ContainsKey(trackId);
            if(!legacyAudio && File.Exists(Path.Combine(AppContext.BaseDirectory,"libmpv-2.dll")))
            {
                try
                {
                    var player=new TheaterPlayer(surface.Handle,SelectedFile(),video:video,audioContext:CurrentMediaType);
                    output=player;
                    if(!video)player.AudioSpeed(playbackOptions.Speed(CurrentMediaType));
                    wand.Bind(player);
                }
                catch(Exception e) when(e is not OutOfMemoryException)
                {
                    output?.Dispose();output=null;wand.Bind(null);
                    if(linked)throw;
                }
            }
            if(linked && output==null)throw new IOException(I18n.Get("For own media files, the integrated video player is required.", "92579be0eb66"));
            output??=new LocalMediaDevice(engine,trackId,video?surface.Handle:IntPtr.Zero);
            if(output is not TheaterPlayer)length=output.Duration;
            renderFrame=true;
            retry.Visible=output.Muted;
            status.Text=output.Muted?output.Explanation:Hints;
            if(!video && playbackOptions.Speed(CurrentMediaType)!=1)
                status.Text=output is TheaterPlayer?PlaybackSpeedText():I18n.Get("Windows Audio Output · Playback at normal speed.", "4d740ae37267");
            Fit();
        }
        if(output is not TheaterPlayer {Ready:false} && position>=length)position=0;
        output.Move(position,true);
        remember=playing=true;completedPlayback=false;
        play.Text="Pause";
        PaintTime();
        timer.Start();
    }

    private void Jump(long value)
    {
        renderFrame=true;
        position=(int)Math.Clamp(value,0,length);
        if(previewTime.IsRunning){previewStart=position;previewTime.Restart();}
        if(output!=null)
        {
            if(playing && position==length){FinishTrack();return;}
            output.Move(position,playing);
            remember=true;
        }
        PaintTime();
    }

    private void Tick()
    {
        if(previewTime.IsRunning)
        {
            position=(int)Math.Min(length,previewStart+previewTime.ElapsedMilliseconds);
            if(position==length)EndPreview();
            PaintTime();
            return;
        }
        if(output==null)return;
        if(output is TheaterPlayer player)
        {
            player.Pump();
            if(player.Error)
            {
                bool fallback=!video && !legacyAudio && !local.ContainsKey(trackId);
                CloseDevice();
                if(fallback)
                {
                    legacyAudio=true;
                    PlayPause();
                    if(output?.Muted!=true)status.Text=I18n.Get("Playback via Windows audio.", "ef690b4b38c4");
                }
                else status.Text=I18n.Get("The media file could not be reproduced.", "c960a3f8b29d");
                return;
            }
            if(!player.Ready)return;
            wand.RefreshFrame();
            length=Math.Max(1,player.Duration);
        }
        if(!playing)return;
        position=output.Position;
        PaintTime();
        if(!output.Stopped)return;
        if((long)position+300<length){CloseDevice();status.Text=I18n.Get("The playback was stopped prematurely.", "a0d9b66c8980");return;}
        FinishTrack();
    }

    private void FinishTrack()
    {
        position=0;
        completedPlayback=output?.Muted!=true;
        // A silent visual preview must never start a different, possibly audible track.
        if(output?.Muted==true){CloseDevice();PaintTime();status.Text=I18n.Get("Silent preview ended.", "90c371b7dc52");return;}
        if(playbackOptions.Repeat=="title")
        {
            CloseDevice();PlayPause();return;
        }
        if(playbackOptions.Repeat=="list" && queue.SelectedIndex==ordered.Count-1 && ordered.Count>0)
        {
            CloseDevice();
            if(ordered.Count==1){PlayPause();return;}
            if(playbackOptions.Shuffle)ReshuffleNextCycle();
            else queue.SelectedIndex=0;
            PlayPause();return;
        }
        Step(1);
    }

    private void Step(int step)
    {
        int next=queue.SelectedIndex+step;
        bool resume=playing && output?.Muted!=true;
        CloseDevice();
        if(next<0 || next>=ordered.Count){PaintTime();return;}
        queue.SelectedIndex=next;
        if(resume)PlayPause();
    }

    internal void ControllerSeek(bool forward)=>Try(()=>Jump((long)position+(forward?PlaybackSkipMs:-PlaybackSkipMs)));
    internal bool ControllerActivate(Control? focus)
    {
        if(!ReferenceEquals(focus,queue) || queue.SelectedIndex<0)return false;
        Try(PlayPause);return true;
    }
    internal bool ControllerBack()
    {
        if(fullscreen)Try(ToggleFull);
        else if(mini)Try(ToggleMini);
        else Close();
        return true;
    }

    private void ToggleFull()
    {
        if(mini)ToggleMini();
        if(!fullscreen)
        {
            normalState=WindowState;
            var screen=Screen.FromControl(this).Bounds;
            WindowState=FormWindowState.Normal;
            restored=Bounds;
            FormBorderStyle=FormBorderStyle.None;
            Bounds=screen;
        }
        else
        {
            FormBorderStyle=FormBorderStyle.Sizable;
            Bounds=restored;
            WindowState=normalState;
        }
        fullscreen=!fullscreen;
        tools.Visible=albums.Visible=queue.Visible=status.Visible=!fullscreen;
        root.ColumnStyles[0].Width=QueueWidth;
        root.RowStyles[2].Height=fullscreen && first==null && second==null?0:CaptionHeight;
        root.RowStyles[5].Height=fullscreen?0:28;
        play.Focus();
        Fit();
    }

    private void ToggleMini()
    {
        if(fullscreen)ToggleFull();
        if(!mini){normalState=WindowState;WindowState=FormWindowState.Normal;restored=Bounds;}
        mini=!mini;
        TopMost=mini;
        tools.Visible=albums.Visible=queue.Visible=status.Visible=!mini;
        root.ColumnStyles[0].Width=QueueWidth;
        root.RowStyles[2].Height=CaptionHeight;
        if(mini)
        {
            int scale=look.TextPercent;
            var desktop=Screen.FromControl(this).WorkingArea;
            ClientSize=new Size(Math.Min(desktop.Width-24,520*scale/100),
                Math.Min(desktop.Height-65,(352+(look.TouchTargets?90:0))*scale/100));
            if(play.Parent?.ContainsFocus!=true)play.Focus();
        }
        else {Bounds=restored;WindowState=normalState;}
        Fit();
    }

    private void Fit()
    {
        if(video)output?.Fit(picture.ClientSize);
    }

    private void EndPreview()
    {
        timer.Stop();
        previewTime.Reset();
        sample.Text="Textprobe";
        status.Text=I18n.Get("Text sample stopped.", "eb2c9211e668");
    }
    private void CloseDevice()
    {
        if(previewTime.IsRunning)EndPreview();
        timer.Stop();
        wand.Bind(null);
        output?.Dispose();
        output=null;
        windowsMedia?.Disable();
        retry.Visible=false;
        picture.Invalidate();
        playing=false;
        play.Text=I18n.Get("Playing", "9551b722d7f8");
        if(remember)
        {
            remember=false;
            try
            {
                if(local.TryGetValue(trackId,out var linked))linked.MediaPositionMs=position;
                else engine.MediaResume(trackId,position);
                TheaterCatalog.Position(trackId,position,length,completedPlayback);
            }
            catch(Exception error){status.Text=I18n.Display(error.Message);}
        }
    }

    private void Try(Action action)
    {
        try{action();}
        catch(Exception error){CloseDevice();status.Text=I18n.Display(error.Message);if(mini)Text=error.Message;}
    }

    protected override void Dispose(bool disposing)
    {
        if(disposing && !IsDisposed)
        {
            artworkGeneration++;audioArtwork?.Cancel();
            var cover=picture.BackgroundImage;picture.BackgroundImage=null;cover?.Dispose();
            CloseDevice();windowsMedia?.Dispose();windowsMedia=null;timer.Dispose();captionFont.Dispose();
        }
        base.Dispose(disposing);
    }
    private WindowsMediaState? WindowsPlaybackState()
    {
        if(output==null || output.Muted || previewTime.IsRunning || queue.SelectedIndex<0 ||
            queue.SelectedIndex>=ordered.Count || output is TheaterPlayer {Ready:false})return null;
        var track=ordered[queue.SelectedIndex];
        return new(playing,video,length>1,queue.SelectedIndex<ordered.Count-1,queue.SelectedIndex>0,
            position,length,track.Title,track.Artist,track.Album,track.Private);
    }
    private void WindowsPlaybackCommand(int action,long value)=>Try(()=>
    {
        if(output==null)return;
        switch(action)
        {
            case 1:if(!playing)PlayPause();break;
            case 2:if(playing)PlayPause();break;
            case 3:if(playing)position=output.Pause();CloseDevice();PaintTime();break;
            case 5:Jump((long)position+PlaybackSkipMs);break;
            case 6:Jump((long)position-PlaybackSkipMs);break;
            case 7:if(queue.SelectedIndex+1<ordered.Count)Step(1);break;
            case 8:if(queue.SelectedIndex>0)Step(-1);break;
            case 20:Jump(value);break;
        }
    });
}
