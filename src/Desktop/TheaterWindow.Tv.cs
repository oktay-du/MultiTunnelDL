using MultiTunnelDL.Core;

internal sealed partial class TheaterWindow
{
    private readonly TextBox stationSearch=SearchBox(I18n.Get("Searching for a transmitter or broadcast", "3a63b9627393"),257);
    private readonly ComboBox channelGroup=Picker(I18n.Get("Transmitter group", "6c1fea4b104c"),170);
    private readonly ComboBox tvFilter=Picker(I18n.Get("Filtering transmitters", "ca8344fe43ba"),160,I18n.Get("All broadcasters", "fd3e38d685ca"),I18n.Get("Favorites", "b4f83e2e6b86"),"TV","Radio",I18n.Get("With programme", "c7bf3d93667a"),I18n.Get("Alternative sources", "d9a73238ff76"));
    private readonly ComboBox lineSource=Picker(I18n.Get("Active list", "d05a7cb541e8"),176);
    private readonly ComboBox quality=Picker(I18n.Get("Maximum stream resolution", "6f695cf0635c"),128,I18n.Get("Best quality", "551236dd36fa"),"1080p","720p","576p","480p","360p");
    private readonly Panel tvPicture=new(){Dock=DockStyle.Fill,BackColor=Color.Black,AccessibleName=I18n.Get("Live image", "717142b17622")};
    private readonly Panel liveSurface=new(){Dock=DockStyle.Fill,BackColor=Color.Black};
    private readonly Panel tvDetails=new(){Dock=DockStyle.Bottom,Height=168};
    private readonly PictureBox logo=new(){Dock=DockStyle.Left,SizeMode=PictureBoxSizeMode.Zoom,Width=95,AccessibleName=I18n.Get("Selected station logo", "e36c38cf1103")};
    private readonly Label nowPlaying=new(){Dock=DockStyle.Top,Height=33,UseMnemonic=false,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};
    private readonly Label instruction=new(){Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleCenter,ForeColor=Color.Silver,BackColor=Color.Black,UseMnemonic=false};
    private readonly ListBox channelList=new(){Dock=DockStyle.Left,Width=296,DrawMode=DrawMode.OwnerDrawFixed,
        BorderStyle=BorderStyle.None,AccessibleName=I18n.Get("Transmitter and current broadcast", "dfafad448d4c"),IntegralHeight=false};
    private readonly ProgrammeGrid timeGrid=new(){Dock=DockStyle.Fill,Visible=false};
    private readonly System.Windows.Forms.Timer stationDelay=new(){Interval=220};
    private ListView schedule=null!;
    private EnhancementWand tvWand=null!;
    private Button favorite=null!,toggleGuide=null!,pause=null!,mute=null!,zoomTv=null!,miniTvButton=null!;
    private FlowLayoutPanel tvTools=null!,transport=null!;
    private readonly List<Control> concealed=[];
    private bool grouping,fullTv,miniTv;
    private int stationRevision;
    private FormWindowState beforeFull;
    private Rectangle tvBounds;
    private Size tvMinimum;
    private Padding tvPadding;
    private bool tvTopMost;
    private readonly HashSet<Control> compactTransport=[];
    private readonly Panel guideContext=new(){Dock=DockStyle.Right,Visible=false,Padding=new Padding(10,5,6,3)};
    private readonly Label guideHeadline=new(){Dock=DockStyle.Top,TextAlign=ContentAlignment.MiddleLeft,UseMnemonic=false,AutoEllipsis=true};
    private readonly TextBox guideBody=new(){Dock=DockStyle.Fill,BorderStyle=BorderStyle.None,Multiline=true,ReadOnly=true,
        ScrollBars=ScrollBars.Vertical,AccessibleName=I18n.Get("Information on the marked consignment", "95697b0fddca")};
    private Airing? focusedAiring;
    private TvStation[] stations=[],visibleChannels=[];
    private Dictionary<string,TvProgramme[]> schedules=[];
    private CancellationTokenSource? liveSession;
    private TheaterPlayerPreview? pictureInPicture;
    private TheaterPlayer? channelPlayer;
    private BroadcastSink? liveRadio;
    private string? liveRadioRoute;
    private string? playingStation;
    private bool paused;
    private long lastMinute;
    private TvStation? Chosen=>channelList.SelectedItem as TvStation;
    private Action Async(Func<Task> run)
    {
        bool running=false;
        return async ()=>{
            if(running)return;
            running=true;
            try{await run();}
            catch(Exception e) when(e is not OutOfMemoryException){Problem(e);}
            finally{running=false;}
        };
    }
    private void Drop(Control row,string title,params (string label,Action run)[] options)
    {
        var menu=new ContextMenuStrip{Renderer=new AppearanceMenuRenderer(),ShowImageMargin=false};
        var button=MainWindow.Button(title+" ▾");
        button.AccessibleName=title;button.AccessibleDescription=I18n.Get("Open menu", "ac3b2ef4fee1");
        button.Disposed+=(_,_)=>menu.Dispose();
        foreach(var opt in options)menu.Items.Add(opt.label,null,(_,_)=>{
            try{opt.run();}catch(Exception e) when(e is not OutOfMemoryException){Problem(e);}
        });
        button.Click+=(_,_)=>menu.Show(button,new Point(0,button.Height));
        row.Controls.Add(button);
    }
    private void BuildTv()
    {
        tvTools=Bar();transport=Bar(DockStyle.Bottom);
        tvTools.Controls.AddRange([stationSearch,tvFilter,channelGroup,lineSource]);
        toggleGuide=ActionButton(tvTools,I18n.Get("Schedule", "e1ad30dfb0f5"),()=>SwitchGrid(!timeGrid.Visible));
        ActionButton(tvTools,"− 1 h",()=>{SwitchGrid(true);timeGrid.Shift(-60);});
        ActionButton(tvTools,I18n.Get("Now", "43c73f447cc5"),()=>{SwitchGrid(true);timeGrid.Today();});
        ActionButton(tvTools,"+ 1 h",()=>{SwitchGrid(true);timeGrid.Shift(60);});
        ActionButton(tvTools,"Programmsuche …",SearchProgrammes);
        Drop(tvTools,I18n.Get("Channel", "c299f9b85cb2"),(I18n.Get("Languages …", "74b76ce7b51b"),PreferencesDialog),(I18n.Get("Sources and quality …", "5620d38faa4b"),Async(SignalDetails)),
            (I18n.Get("Assigning transmitters …", "e582e589bdc6"),GroupStation),("Empfangsreihenfolge …",ReceptionPreferences),
            (I18n.Get("Combining consignments …", "4948a7f913f3"),ManageEventGroups),(I18n.Get("Sources", "c7860048458f"),()=>ShowPage(sources)));
        Drop(tvTools,I18n.Get("Recordings", "e80dd0e998f2"),(I18n.Get("Reception rules …", "c37ac5958ab4"),ManageRules),(I18n.Get("Recordings …", "8d2a69a62b77"),ManageRecordings),(I18n.Get("Memories …", "5092eb5b15b0"),ManageReminders));
        channelList.BackColor=timeGrid.BackColor=card;channelList.ForeColor=timeGrid.ForeColor=ink;
        channelList.DisplayMember=nameof(TvStation.Name);
        channelList.ItemHeight=Math.Max(54,Font.Height*2+19);
        channelList.DrawItem+=PaintChannel;
        stationDelay.Tick+=(_,_)=>{stationDelay.Stop();FilterStations();};
        stationSearch.TextChanged+=(_,_)=>{stationDelay.Stop();stationDelay.Start();};
        foreach(var combo in new[]{channelGroup,tvFilter,lineSource})
            combo.SelectedIndexChanged+=(_,_)=>{if(!grouping)FilterStations();};
        channelList.SelectedIndexChanged+=(_,_)=>{if(!grouping)ShowSchedule();};
        channelList.DoubleClick+=(_,_)=>StartLive();
        channelList.KeyDown+=(_,e)=>{if(e.KeyData==Keys.Enter){e.SuppressKeyPress=true;StartLive();}};
        var guideOps=Bar(DockStyle.Bottom);
        ActionButton(guideOps,I18n.Get("Watch live", "94236d955ca5"),StartLive);
        ActionButton(guideOps,I18n.Get("Recording …", "0dd5f6673bc1"),()=>{
            if(focusedAiring is {} a)Record(a.Station,a.Show);else Record();
        },true);
        ActionButton(guideOps,I18n.Get("Rule …", "d755affd06b6"),()=>CreateRule(Chosen,focusedAiring?.Show.Title??"",this));
        ActionButton(guideOps,I18n.Get("Remembering …", "90498325626a"),RemindProgramme);
        guideHeadline.ForeColor=accent;
        guideHeadline.Height=Font.Height+14;
        guideBody.BackColor=guideContext.BackColor=card;guideBody.ForeColor=ink;
        guideContext.Controls.AddRange([guideBody,guideHeadline,guideOps]);
        tvPicture.Controls.AddRange([instruction,liveSurface,guideContext]);
        instruction.Text=I18n.Get("Under Sources & EPG, select and load a list.", "d2a0121fe51d");
        timeGrid.Picked+=(s,p)=>{
            channelList.SelectedItem=s;
            focusedAiring=p==null?null:new(s,p);
            guideHeadline.Text=p==null?s.Name:$"{s.Name}   ·   {p.Start.LocalDateTime:ddd dd.MM. HH:mm} – {p.End.LocalDateTime:t}   ·   {p.Caption}";
            guideBody.Text=p==null?I18n.Get("No suitable program entry. A recording time can be specified manually.", "a0916f155788"):
                string.Join(Environment.NewLine,new[]{p.Details,p.Description??p.Caption}.Where(t=>!string.IsNullOrEmpty(t)));
            if(p!=null)
                foreach(ListViewItem row in schedule.Items)
                    if(row.Tag is TvProgramme show && show==p){row.Selected=true;row.EnsureVisible();break;}
        };
        timeGrid.OpenDetails+=()=>{SwitchGrid(false);schedule.Focus();};
        schedule=Table(I18n.Get("Program of the selected transmitter", "a31e40294428"),(I18n.Get("Starting date", "0d95fd6a769f"),153),(I18n.Get("End", "2ddcd606c872"),82),(I18n.Get("Program", "3bd0d3a22e4a"),370),(I18n.Get("Category", "52f2a87a419c"),154),("EPG",150));
        schedule.ItemActivate+=(_,_)=>{try{Record();}catch(Exception ex){Problem(ex);}};
        var commands=Bar(DockStyle.Bottom);
        favorite=ActionButton(commands,I18n.Get("Favorite", "e2325be783c5"),()=>{
            if(Chosen==null)return;
            TvLibrary.Bookmark(Chosen.Id);_=LoadStations();
        });
        ActionButton(commands,I18n.Get("Recording …", "0dd5f6673bc1"),Record,true);
        ActionButton(commands,I18n.Get("Remembering …", "90498325626a"),RemindProgramme);
        AsyncButton(commands,I18n.Get("EPG-ID and time …", "b4c34823b13d"),MapProgramme);
        ActionButton(commands,I18n.Get("Replacement EPG …", "18c6794d6a06"),ManageGuideFallbacks);
        ActionButton(commands,I18n.Get("EPG variants …", "fd925cd62b9f"),()=> {
            var station=Chosen??throw new FormatException(I18n.Get("Select a transmitter.", "3f15027ce342"));
            var show=schedule.SelectedItems.Count>0?schedule.SelectedItems[0].Tag as TvProgramme:station.Now;
            if(show==null||show.ConflictCount<=0)throw new FormatException(I18n.Get("No contradictory variants are stored for this date.", "e3d7bcef7582"));
            if(ChooseGuideVariant(station.SourceId,station.Id,show.Start,this))_=LoadStations();
        });
        AsyncButton(commands,"Logo laden",LoadLogo);
        AsyncButton(commands,I18n.Get("Transferred …", "021f3d9ced52"),async ()=>{
            if(Chosen is not {} station)throw new FormatException(I18n.Get("First select a transmitter.", "f6bfa66c6927"));
            using var devices=new TheaterServicesWindow(engine,station,initialStreamRoute:(route.SelectedItem as Choice)?.Id);
            await SettingsNavigator.Edit(this,devices,I18n.Get("Playback devices", "13804fcf3664"));
        });
        logo.Click+=(_,_)=>{
            if(logo.Image is not Bitmap source)return;
            using var viewer=new ArtworkViewer(new Bitmap(source),Chosen?.Name??"Senderlogo");
            viewer.ShowDialog(this);
        };
        tvDetails.Controls.AddRange([schedule,logo,commands]);
        var startLiveButton=ActionButton(transport,"Live",StartLive,true);
        ((AccentButton)startLiveButton).Glyph="\uE768";
        startLiveButton.MinimumSize=new(88,38);
        pause=ActionButton(transport,"Pause",()=>{
            if(channelPlayer is not {} player)return;
            if(paused)player.Resume();else player.Pause();
            paused=!paused;pause.Text=paused?I18n.Get("Resume", "76f6db6d9811"):"Pause";
        });
        var stopLiveButton=ActionButton(transport,I18n.Get("Stop", "268829685bf7"),()=>StopLive());
        Drop(transport,"Audio",("Radio-Puffer …",ConfigureRadioBuffer),
            (I18n.Get("Equalizer and sound filter …", "65d9b6922825"),()=>MediaAudioEffectsWindow.Show(this,
                channelPlayer?.AudioContext??(Chosen?.Radio==true?"radio":"video"),channelPlayer,Tell)),
            ("Titelwunsch …",ConfigureRadioWish),(I18n.Get("Keeping radio clippings …", "b839a54c1c9e"),Async(SaveRadioBuffer)));
        mute=ActionButton(transport,I18n.Get("Clay of clay", "53b5658e3ccd"),()=>{
            if(channelPlayer is not {} player)return;
            player.Silent=!player.Silent;mute.Text=player.Silent?"Ton an":I18n.Get("Clay of clay", "53b5658e3ccd");
        });
        var volume=new TrackBar{Minimum=0,Maximum=100,Value=85,Width=92,AccessibleName=I18n.Get("Volume", "3d1236b60cb9"),TickStyle=TickStyle.None,AutoSize=false,Height=30};
        volume.Scroll+=(_,_)=>{
            try{if(channelPlayer!=null)channelPlayer.Volume=volume.Value;}
            catch(Exception e){Problem(e);}
        };
        transport.Controls.AddRange([volume,quality]);
        tvWand=new EnhancementWand(tvPicture,transport,Tell);
        var gear=MainWindow.Button(I18n.Get("Picture", "375e84034b8f"));gear.IconOnly=true;gear.Glyph="\uE713";gear.MinimumSize=new(42,38);gear.AccessibleName=I18n.Get("Reproduction and image enhancement", "13cc0468bb57");
        gear.Click+=(_,_)=>{try{TheaterPlayer.ShowOptions(this,gear,channelPlayer,tvWand,Tell,FullTv);}catch(Exception error){Tell(error.Message);}};
        ActionButton(transport,"Ton / UT",()=>TheaterPlayer.Timing(this,channelPlayer,Tell))
            .AccessibleName=I18n.Get("Move sound and subtitles in milliseconds", "f84e28d1ba74");
        transport.Controls.Add(gear);
        zoomTv=ActionButton(transport,I18n.Get("Full screen", "8dc5f1f92eb5"),FullTv);
        miniTvButton=ActionButton(transport,"Miniplayer",ToggleMiniTv);
        ActionButton(transport,I18n.Get("Image in the picture", "e81013faa1c8"),OpenPictureInPicture);
        ActionButton(transport,I18n.Get("Two transmitters …", "9580072cc12e"),OpenMultiView);
        compactTransport.UnionWith([startLiveButton,stopLiveButton,pause,mute,zoomTv,miniTvButton,tvWand]);
        television.Controls.AddRange([timeGrid,tvPicture,tvDetails,nowPlaying,channelList,transport,tvTools]);
        television.SizeChanged+=(_,_)=>{
            channelList.Width=Math.Clamp(television.Width/4,220,360);
            tvDetails.Height=Math.Clamp(television.Height/3,136,243);
            FitGuideContext();
        };
        pause.Enabled=mute.Enabled=false;
    }
    private void OpenPictureInPicture()
    {
        if(pictureInPicture is {IsDisposed:false} existing){existing.Activate();return;}
        var station=playingVersion?.Station??Chosen??throw new FormatException(I18n.Get("Select a TV station.", "2f0c2694fac7"));
        if(station.Radio)throw new FormatException(I18n.Get("Select a television station for picture in the picture.", "504d3f6c971f"));
        var version=playingVersion??Best(Feeds(station,null),TvLibrary.Fiction(station.Now),playback:true).FirstOrDefault()
            ??throw new FormatException(I18n.Get("No suitable language version available.", "ed5b508bcd88"));
        string routeId=version.Station.LocalTuner?TunerConfig.Route:Route();
        int height=HeightLimit;
        var active=channelPlayer is {Ready:true}?channelPlayer:null;
        int audio=active?.AudioMs??0,caption=active?.CaptionMs??0,volume=active?.Volume??85;
        bool silent=active?.Silent??false;
        var chosenCaption=active?.CurrentBroadcastCaptionChoice();
        StopLive();
        var preview=new TheaterPlayerPreview((I18n.Get("Image in the image ·", "86992a68b81f") + " ")+version.Station.Name,(sink,token)=>
            engine.PlayBroadcast(version.Station.SourceId,version.Station.Id,routeId,sink,height,token,version.BroadcastTrack,
                audioName:version.BroadcastAudioName,requireAudioDescription:version.BroadcastAudioDescription),true,silent,audio,caption,volume,
                version,policy,TvLibrary.Fiction(version.Show),chosenCaption);
        pictureInPicture=preview;
        var screen=Screen.FromControl(this).WorkingArea;
        preview.Location=new Point(screen.Right-preview.Width-12,screen.Bottom-preview.Height-12);
        preview.FormClosed+=(_,_)=>{if(ReferenceEquals(pictureInPicture,preview))pictureInPicture=null;};
        preview.Show(this);
    }
    private void ClosePictureInPicture()
    {
        var preview=pictureInPicture;pictureInPicture=null;
        if(preview!=null && !preview.IsDisposed)preview.Close();
    }
    private async Task Configure(Func<Task> open)
    {
        try{await open();}
        catch(Exception error) when(error is not OutOfMemoryException){if(!IsDisposed)Problem(error);}
    }
    private void ConfigureRadioBuffer()=>_ = Configure(ConfigureRadioBufferAsync);
    private async Task ConfigureRadioBufferAsync()
    {
        using var dialog=new Form();
        ServicesWindow.Style(dialog,"Radio-Puffer",new Size(480,230));
        var duration=Picker(I18n.Get("Maximum buffer duration", "7929471f2e3d"),310,I18n.Get("Off", "f0ce94502ed9"),I18n.Get("15 seconds", "7c071e5d39fa"),I18n.Get("30 seconds", "e3e996069f58"),I18n.Get("60 seconds", "e424cf255b0c"),I18n.Get("120 seconds", "8ed6c77a33fd"));
        int[] values=[0,15,30,60,120];
        duration.SelectedIndex=Math.Max(0,Array.IndexOf(values,TvLibrary.RadioBufferDuration()));
        var grid=ServicesWindow.Grid(dialog,3);
        grid.Controls.Add(new Label{Text="Pufferdauer",AutoSize=true},0,0);grid.Controls.Add(duration,1,0);
        var note=new Label{Text=I18n.Get("Up to 8 MiB in the memory of the currently running MP3, AAC, Ogg or FLAC transmitter. Ogg and FLAC clips contain decoder headers and complete audio frames.", "7a9064b6bf08"),
            Dock=DockStyle.Fill,AutoSize=true,MaximumSize=new Size(430,0)};
        grid.Controls.Add(note,0,1);grid.SetColumnSpan(note,2);
        var save=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);save.DialogResult=DialogResult.OK;
        grid.Controls.Add(save,1,2);dialog.AcceptButton=save;
        if(await SettingsNavigator.Edit(this,dialog,I18n.Get("Public sources", "04f814d84fad"))!=DialogResult.OK)return;
        int seconds=values[duration.SelectedIndex];
        TvLibrary.RadioBufferDuration(seconds);liveRadio?.RadioBuffer.Configure(seconds);
        Tell(seconds==0?I18n.Get("Radio buffer off.", "1f6e6fd6d3e9"):$"{I18n.Get("Radio buffer up to", "ff798f7ffc7e")} {seconds} {I18n.Get("Seconds on.", "6bb98d4dcb4a")}");
    }
    private async Task SaveRadioBuffer()
    {
        if(liveRadio is not {} output || liveRadioRoute is not {} selectedRoute || playingVersion?.Station is not {Radio:true} station)
            throw new FormatException(I18n.Get("First, play a radio station with buffer activated.", "e05fedeca277"));
        if(!output.RadioBuffer.Supported)throw new FormatException(I18n.Get("The buffer supports direct MP3, AAC, Ogg and FLAC streams.", "8a18b2fb529b"));
        if(MessageBox.Show(this,"Now save the existing radio clipping in the download folder? Title limits are only approximately known by the transmitter data.",
            "Radioausschnitt",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        var result=await engine.SaveRadioClip(station.SourceId,station.Id,selectedRoute,output,lifetime.Token);
        Tell(result.Name+" · "+Measure(result.Bytes)+" gespeichert.");
    }
    private void ConfigureRadioWish()=>_ = Configure(ConfigureRadioWishAsync);
    private async Task ConfigureRadioWishAsync()
    {
        if(liveRadio is not {} output || !output.RadioBuffer.WishSupported)
            throw new FormatException(I18n.Get("First, play a direct MP3, AAC, Ogg or FLAC radio station.", "dfcc35e3830b"));
        using var dialog=new Form();
        ServicesWindow.Style(dialog,"Radio · Titelwunsch",new Size(590,280));
        var grid=ServicesWindow.Grid(dialog,5);
        var phrase=SearchBox(I18n.Get("Title or interpreter", "477094b01744"),315);phrase.MaxLength=120;
        var exact=new CheckBox{Text=I18n.Get("Compare the entire title of the channel exactly", "df2b6b63f223"),AutoSize=true};
        var before=Picker(I18n.Get("Preliminary", "eedcafb9fc68"),250,I18n.Get("Without forward", "7da3120126c4"),I18n.Get("5 seconds", "ff6c145eae83"),I18n.Get("10 seconds", "1674fd2a4bd9"),I18n.Get("15 seconds", "7c071e5d39fa"));
        var note=new Label{Text=I18n.Get("The request is valid for the currently running transmitter. When changing titles, a single section is stored. Maximum 20 minutes or 32 MiB, from the existing lead.", "94c761770b98"),
            AutoSize=true,MaximumSize=new Size(535,0)};
        ServicesWindow.Row(grid,I18n.Get("Search term", "aaf6d58fe799"),phrase,0);
        ServicesWindow.Row(grid,I18n.Get("Comparison", "79a63c24b8cc"),exact,1);
        ServicesWindow.Row(grid,I18n.Get("Preliminary", "eedcafb9fc68"),before,2);
        grid.Controls.Add(note,0,3);grid.SetColumnSpan(note,2);
        var bar=Bar();
        var arm=ActionButton(bar,I18n.Get("Wish to receive", "7cd564196235"),()=>dialog.DialogResult=DialogResult.OK,true);
        ActionButton(bar,I18n.Get("Delete the wish", "6e683d56c7e4"),()=>dialog.DialogResult=DialogResult.Yes);
        dialog.CancelButton=ActionButton(bar,I18n.Get("Cancel", "f7ff1178af20"),()=>dialog.Close());
        grid.Controls.Add(bar,0,4);grid.SetColumnSpan(bar,2);dialog.AcceptButton=arm;
        var choice=await SettingsNavigator.Edit(this,dialog,I18n.Get("Public sources", "04f814d84fad"));
        if(!ReferenceEquals(liveRadio,output))return;
        if(choice==DialogResult.Yes){output.RadioBuffer.CancelWish();Tell(I18n.Get("Title Wish Deleted.", "bb7813fead6e"));}
        else if(choice==DialogResult.OK)
        {
            output.RadioBuffer.ArmWish(phrase.Text,exact.Checked,before.SelectedIndex*5);
            Tell(output.RadioBuffer.WishStatus);
        }
    }
    private async Task LoadStations()
    {
        int rev=++stationRevision;
        try
        {
            var token=lifetime.Token;
            var data=await Task.Run(()=>{
                var entries=TvLibrary.Stations();
                return (entries,guide:TvLibrary.Schedule(entries,token),lists:TvLibrary.Sources());
            },token);
            if(IsDisposed || rev!=stationRevision || token.IsCancellationRequested)return;
            grouping=true;stations=data.entries;schedules=data.guide;policy=TvLibrary.Preferences();IndexSchedule();
            lastMinute=DateTimeOffset.UtcNow.ToUnixTimeSeconds()/60;
            var oldGroup=channelGroup.Text;var sourceId=(lineSource.SelectedItem as Choice)?.Id;
            channelGroup.Items.Clear();channelGroup.Items.Add(I18n.Get("All groups", "5fb59d169e89"));
            channelGroup.Items.AddRange(stations.Select(s=>s.Group).Where(g=>!string.IsNullOrWhiteSpace(g)).Distinct()
                .Order(StringComparer.CurrentCultureIgnoreCase).Cast<object>().ToArray());
            channelGroup.SelectedIndex=Math.Max(0,channelGroup.Items.IndexOf(oldGroup));
            lineSource.Items.Clear();lineSource.Items.Add(new Choice("",I18n.Get("All lists", "a3d572e89c40")));
            foreach(var item in data.lists.Where(x=>x.Enabled && x.Kind!="EPG"))lineSource.Items.Add(new Choice(item.Id,item.Name+" · "+item.Publisher));
            lineSource.SelectedIndex=Math.Max(0,lineSource.Items.Cast<Choice>().ToList().FindIndex(s=>s.Id==sourceId));
            grouping=false;
            FilterStations();
            if(library.Visible)LoadShelf();
        }
        catch(Exception e) when(e is not OutOfMemoryException){grouping=false;Problem(e);}
    }

    private void FilterStations()
    {
        if(grouping || IsDisposed)return;
        string? id=Chosen?.Id;
        var needle=stationSearch.Text.Trim();
        var list=(lineSource.SelectedItem as Choice)?.Id;
        var selected=stations.Where(s=>string.IsNullOrEmpty(list)||s.SourceId==list)
            .Where(s=>channelGroup.SelectedIndex<=0 || channelGroup.Text==s.Group)
            .Where(s=>needle=="" || $"{s.Name} {s.Group} {s.Country} {s.Language} {s.Now?.Title} {s.Next?.Title}"
                .Contains(needle,StringComparison.CurrentCultureIgnoreCase));
        visibleChannels=(tvFilter.SelectedIndex switch
        {
            1=>selected.Where(s=>s.Favorite),2=>selected.Where(s=>!s.Radio),3=>selected.Where(s=>s.Radio),
            4=>selected.Where(s=>schedules.ContainsKey(s.Id)),
            5=>selected.GroupBy(TvLibrary.Family).Where(g=>g.Count()>1).SelectMany(g=>g),
            _=>selected
        }).GroupBy(TvLibrary.Family).Select(g=>g.OrderByDescending(s=>s.Id==id)
            .ThenByDescending(s=>s.Favorite).ThenByDescending(s=>s.Now!=null)
            .ThenBy(s=>policy.CountryRank(TvLibrary.Region(s))).First()).ToArray();
        grouping=true;channelList.BeginUpdate();
        try
        {
            channelList.Items.Clear();channelList.Items.AddRange(visibleChannels);
            if(visibleChannels.Length!=0)channelList.SelectedIndex=Math.Max(0,Array.FindIndex(visibleChannels,s=>s.Id==id));
        }
        finally{channelList.EndUpdate();grouping=false;}
        ShowSchedule();
        if(visibleChannels.Length==0){focusedAiring=null;guideHeadline.Text=I18n.Get("No transmitters in the filter", "2d1fd0c0548f");guideBody.Clear();}
        timeGrid.Bind(visibleChannels,schedules,Chosen?.Id);
        Tell($"{visibleChannels.Length:N0} {I18n.Get("Sender · Double click or input starts playback · F8 improves image · F11 full screen", "0580b3f7c9d8")}");
        if(channelPlayer==null && liveSession==null)instruction.Text=visibleChannels.Length==0?
            I18n.Get("Change filters or load an activated list under \"Sources & EPG\".", "52e933e52bfb"):
            I18n.Get("Choose a station and start with “Live”.", "5802fbf1d0ae");
    }
    private void PaintChannel(object? sender,DrawItemEventArgs e)
    {
        if(e.Index<0 || e.Index>=channelList.Items.Count || channelList.Items[e.Index] is not TvStation s)return;
        var g=e.Graphics;var area=e.Bounds;
        bool selected=(e.State&DrawItemState.Selected)!=0;
        bool hc=SystemInformation.HighContrast;
        using var background=new SolidBrush(selected?(hc?SystemColors.Highlight:DesktopAppearance.Current.Selected):card);
        g.FillRectangle(background,area);
        void Label(string value,int y,Color color)=>TextRenderer.DrawText(g,value,channelList.Font,
            new Rectangle(9,area.Top+y,Math.Max(1,area.Width-16),channelList.Font.Height+1),
            hc && selected?SystemColors.HighlightText:color,TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix);
        Label((s.Id==playingStation?"▶  ":s.Favorite?"★  ":"")+s.Name,4,ink);
        var now=s.Now;Label(now?.Title??(s.Group.Length==0?s.Network:s.Group),channelList.Font.Height+5,muted);
        if(now!=null)
        {
            var ratio=Math.Clamp((DateTimeOffset.Now-now.Start).TotalSeconds/(now.End-now.Start).TotalSeconds,0,1);
            using var bar=new SolidBrush(hc && selected?SystemColors.HighlightText:accent);
            g.FillRectangle(bar,11,area.Bottom-6,(int)((area.Width-22)*ratio),3);
        }
        e.DrawFocusRectangle();
    }
    private void ShowSchedule()
    {
        schedule.BeginUpdate();
        try
        {
            schedule.Items.Clear();SetLogo(null);
            if(Chosen is not {} s)return;
            favorite.Text=s.Favorite?I18n.Get("★ Favorite", "dacb6377a982"):I18n.Get("☆ Remembering", "b1fffff779cb");
            if(schedules.TryGetValue(s.Id,out var programmes))
            {
                var labels=TvLibrary.Sources().ToDictionary(source=>source.Id,source=>source.Name);
                ListViewItem? focus=null;
                foreach(var show in programmes)
                {
                    var row=new ListViewItem(new[]{show.Start.LocalDateTime.ToString("ddd dd.MM. HH:mm"),
                        (show.EndEstimated?"≈ ":"")+show.End.LocalDateTime.ToString("HH:mm"),
                        show.Caption,show.Category,(show.GuideFallback?(I18n.Get("Replacement ·", "615dcceb51ca") + " "):"")+
                            (show.GuideSource==null?"":labels.GetValueOrDefault(show.GuideSource)??"EPG")}){Tag=show,ToolTipText=string.Join("\n",new[]{show.Caption,show.Details,show.Description}
                            .Where(x=>!string.IsNullOrWhiteSpace(x)))};
                    if(show.Start<=DateTimeOffset.Now && show.End>DateTimeOffset.Now){row.ForeColor=accent;focus=row;}
                    schedule.Items.Add(row);
                }
                focus??=schedule.Items.Cast<ListViewItem>().FirstOrDefault(x=>x.Tag is TvProgramme p && p.Start>=DateTimeOffset.Now);
                if(focus!=null){focus.Selected=true;focus.EnsureVisible();}
            }
            if(schedule.Items.Count==0)schedule.Items.Add(new ListViewItem(new[]{"–","–",I18n.Get("No EPG · recording time freely selectable", "841334fffeb3"),""}));
            if(liveSession==null)nowPlaying.Text=s.Name+"   ·   "+(s.Now?.Title??s.Network)+"   ·   "+s.Country+
                (s.LastSuccess is {} success?("   " + I18n.Get("· List", "992c067bc692") + " ")+success.LocalDateTime.ToString("g"):"");
        }
        finally{schedule.EndUpdate();}
    }

    private void GroupStation()=>_ = Configure(GroupStationAsync);
    private async Task GroupStationAsync()
    {
        var selected=Chosen??throw new FormatException(I18n.Get("Please select a channel.", "87f42c85db24"));
        using var form=new Form();
        ServicesWindow.Style(form,(I18n.Get("Transmitter allocation ·", "29b700440483") + " ")+selected.Name,new Size(850,460));
        var search=SearchBox(I18n.Get("Search for sender, country or language", "5a8ed1715fdc"),400);
        var top=Bar();top.Controls.Add(search);
        var table=Table(I18n.Get("Other transmitters", "7e8fe982c26b"),(I18n.Get("Channel", "c299f9b85cb2"),240),(I18n.Get("Country", "b6baff9358dd"),90),("Language",100),(I18n.Get("List of lists", "7343841e724e"),200),(I18n.Get("Assignment", "750995d65d65"),170));
        var labels=TvLibrary.Sources().ToDictionary(s=>s.Id,s=>s.Name);
        void Render()
        {
            string term=search.Text.Trim();
            table.BeginUpdate();
            try
            {
                table.Items.Clear();
                foreach(var channel in stations.Where(s=>s.Id!=selected.Id && s.Radio==selected.Radio &&
                    (s.Name+" "+s.Country+" "+s.Language).Contains(term,StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(s=>TvLibrary.Family(s)==TvLibrary.Family(selected)).ThenBy(s=>s.Name).Take(2000))
                    table.Items.Add(new ListViewItem(new[]{channel.Name,channel.Country,channel.Language,
                        labels.GetValueOrDefault(channel.SourceId)??"–",
                        TvLibrary.Family(channel)==TvLibrary.Family(selected)?I18n.Get("Already together", "34be09d9f75b"):I18n.Get("Other sources", "18e0e7968a0d")}){Tag=channel});
            }
            finally{table.EndUpdate();}
        }
        search.TextChanged+=(_,_)=>Render();
        var bottom=Bar(DockStyle.Bottom);
        void Save(TvStation? target,bool separate)
        {
            TvLibrary.SetStationFamily(selected,target,separate);
            form.Close();
            _=LoadStations();
            Tell(I18n.Get("transmitter assignment is stored.", "1f11da0d8b9a"));
        }
        ActionButton(bottom,I18n.Get("Bringing together with selection", "7e1868c68a95"),()=>{
            if(table.SelectedItems.Count==0 || table.SelectedItems[0].Tag is not TvStation target)
                throw new FormatException(I18n.Get("Select a second source.", "0edfb6cf8222"));
            Save(target,false);
        },true);
        ActionButton(bottom,I18n.Get("Show individually", "0e5a3135ee4c"),()=>Save(null,true));
        ActionButton(bottom,I18n.Get("Automatic assignment", "51c7ba3d521a"),()=>Save(null,false));
        form.CancelButton=ActionButton(bottom,I18n.Get("Close", "b808f6e97075"),()=>form.Close());
        form.Controls.AddRange([table,bottom,top]);Render();await SettingsNavigator.Edit(this,form,I18n.Get("Public sources", "04f814d84fad"));
    }

    private void ReceptionPreferences()=>_ = Configure(ReceptionPreferencesAsync);
    private async Task ReceptionPreferencesAsync()
    {
        var selected=Chosen??throw new FormatException(I18n.Get("Please select a channel.", "87f42c85db24"));
        using var form=new Form();
        ServicesWindow.Style(form,"Empfangsreihenfolge · "+selected.Name,new Size(820,465));
        var table=Table("Empfangsquellen",(I18n.Get("Channel", "c299f9b85cb2"),190),(I18n.Get("List of lists", "7343841e724e"),215),(I18n.Get("Country", "b6baff9358dd"),60),("Language",75),
            (I18n.Get("Priority", "787e02f4cc65"),80),(I18n.Get("Receiving", "8e6e9ad4d24a"),160));
        var labels=TvLibrary.Sources().ToDictionary(s=>s.Id,s=>s.Name);
        void Render(string? selection=null)
        {
            var rows=TvLibrary.Stations().Where(s=>TvLibrary.Family(s)==TvLibrary.Family(selected))
                .OrderByDescending(s=>s.AutomaticReception).ThenByDescending(s=>s.ReceptionPriority)
                .ThenBy(s=>s.Name).ToArray();
            table.BeginUpdate();
            try
            {
                table.Items.Clear();
                foreach(var row in rows)
                {
                    var item=new ListViewItem(new[]{row.Name,labels.GetValueOrDefault(row.SourceId)??"–",
                        row.Country,row.Language,row.ReceptionPriority.ToString(),
                        row.AutomaticReception?I18n.Get("Automatic", "4c2a3993c15d"):I18n.Get("Only manually", "ba716048ad60")}){Tag=row};
                    table.Items.Add(item);
                    if(row.Id==selection)item.Selected=true;
                }
            }
            finally{table.EndUpdate();}
        }
        async Task Edit()
        {
            if(table.SelectedItems.Count!=1||table.SelectedItems[0].Tag is not TvStation station)
                throw new FormatException(I18n.Get("Select a receiving source.", "d1f03be1d9cd"));
            var current=TvLibrary.Reception(station.SourceId,station.Id);
            using var editor=new Form();ServicesWindow.Style(editor,station.Name,new Size(570,255));
            var grid=ServicesWindow.Grid(editor,3);
            var priority=new NumericUpDown{Minimum=-10,Maximum=10,Value=current.Priority,Width=110,
                AccessibleName=I18n.Get("Received priority", "63b6730bd5fd")};
            var automatic=new CheckBox{Text=I18n.Get("Allow automatic selection and replacement source", "d7da22ad426e"),
                Checked=current.Automatic,AutoSize=true};
            ServicesWindow.Row(grid,I18n.Get("Prefer Source (−10 to 10)", "14bc02c4b319"),priority,0);
            ServicesWindow.Row(grid,I18n.Get("Receiving", "8e6e9ad4d24a"),automatic,1);
            var save=MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"),true);save.DialogResult=DialogResult.OK;
            ServicesWindow.Actions(editor,grid,save,2);
            if(await SettingsNavigator.Edit(form,editor)!=DialogResult.OK)return;
            TvLibrary.SaveReception(new(current.Source,current.Station,(int)priority.Value,automatic.Checked,
                current.Revision,true));
            Render(station.Id);
            _=LoadStations();
            Tell(I18n.Get("receive setting is stored.", "26ab0eb1b9bc"));
        }
        var bar=Bar(DockStyle.Bottom);
        var edit=AsyncButton(bar,I18n.Get("Edit …", "92b34c61f484"),Edit,true);
        edit.Enabled=false;
        table.SelectedIndexChanged+=(_,_)=>edit.Enabled=table.SelectedItems.Count==1;
        table.ItemActivate+=(_,_)=>edit.PerformClick();
        form.CancelButton=ActionButton(bar,I18n.Get("Close", "b808f6e97075"),()=>form.Close());
        form.Controls.AddRange([table,bar]);
        Render(selected.Id);await SettingsNavigator.Edit(this,form,I18n.Get("Public sources", "04f814d84fad"));
    }

    private void SetLogo(Bitmap? image)
    {
        var prior=logo.Image;logo.Image=image;prior?.Dispose();logo.Visible=image!=null;
    }
    private async Task LoadLogo()
    {
        if(Chosen is not {} station || !station.HasLogo)throw new FormatException(I18n.Get("This list lacks a retrievable logo.", "a6d78634ff9b"));
        var data=await engine.BroadcastLogo(station.SourceId,station.Id,Route(),lifetime.Token);
        if(IsDisposed || Chosen?.Id!=station.Id)return;
        using var input=new MemoryStream(data,false);
        using var file=Image.FromStream(input,false,true);
        using var original=Artwork.Fit(file,480,280);
        var options=AiPreferences.Load();
        if(options.EnhancePosters && !options.LocalDisabled)
        {
            var result=await Artwork.Enlarge(original,"auto",lifetime.Token);
            if(IsDisposed || Chosen?.Id!=station.Id){result.Image.Dispose();return;}
            SetLogo(result.Image);
        }
        else SetLogo(new Bitmap(original));
        Tell(I18n.Get("The logo of the station is loaded. Clicking on the image opens the full view.", "197e4dbe55cc"));
    }
    private async Task MapProgramme()
    {
        if(Chosen is not {} station)return;
        var guideOptions=TvLibrary.GuideOptions(station.SourceId,station.Id);
        var currentGuide=guideOptions.FirstOrDefault(g=>g.Current);
        var defaultGuide=guideOptions.FirstOrDefault(g=>g.Default);
        if(currentGuide==null || defaultGuide==null)throw new FormatException(I18n.Get("No program guide is provided for this transmitter.", "d31c280879ad"));
        var initialMapping=TvLibrary.GuideMapping(station.SourceId,station.Id);
        var candidates=await Task.Run(()=>TvLibrary.GuideCandidates(station,lifetime.Token,guideId:currentGuide.Id),lifetime.Token);
        if(IsDisposed)return;
        using var form=new Form();ServicesWindow.Style(form,(I18n.Get("Programme for", "e13ff838dbd6") + " ")+station.Name,new Size(800,386));
        var grid=ServicesWindow.Grid(form,6);
        var guidePicker=Picker(I18n.Get("Programme leaders", "271d52ddff6b"),440);
        foreach(var option in guideOptions)
            guidePicker.Items.Add(new Choice(option.Id,option.Name+(option.Default?" · Listenstandard":"")+
                (option.Enabled?"":(" " + I18n.Get("· Deactivated", "00dc2ae54942")))));
        guidePicker.SelectedIndex=Array.FindIndex(guideOptions,g=>g.Current);
        ServicesWindow.Row(grid,I18n.Get("Programme leaders", "271d52ddff6b"),guidePicker,0);
        var key=SearchBox(I18n.Get("XMLTV transmitter detection", "4962d6acb3b9"),311);key.Text=station.GuideKey;
        ServicesWindow.Row(grid,"EPG-ID",key,1);
        var suggestions=Picker(I18n.Get("Proposed EPG transmitters", "6f35f8d0cd2b"),440);
        void Suggest(TvGuideCandidate[] values)
        {
            suggestions.Items.Clear();
            foreach(var candidate in values)
                suggestions.Items.Add(new Choice(candidate.Key,candidate.Name+" · "+candidate.Reason+" · "+candidate.Programmes+(" " + I18n.Get("Consignments", "d3b1699ac49b"))));
            suggestions.SelectedIndex=-1;suggestions.Enabled=values.Length>0;
        }
        Suggest(candidates);
        suggestions.SelectedIndexChanged+=(_,_)=>{if(suggestions.SelectedItem is Choice pick)key.Text=pick.Id;};
        ServicesWindow.Row(grid,I18n.Get("Proposals", "4238ec18355e"),suggestions,2);
        var stationOnly=new CheckBox{Text=I18n.Get("Only for this channel", "0b6d6ec54060"),Checked=TvLibrary.HasStationCorrection(station.Id),AutoSize=true};
        var shift=new NumericUpDown{Minimum=-840,Maximum=840,Increment=15,Width=140,AccessibleName=I18n.Get("Time correction in minutes", "20717ea6fb10"),
            Value=Math.Clamp(TvLibrary.TimeCorrection(station.SourceId,station.Id),-840,840)};
        ServicesWindow.Row(grid,I18n.Get("Time · ± minutes", "2e0836132d31"),shift,3);
        var options=Bar();options.Controls.Add(stationOnly);
        ActionButton(options,I18n.Get("Restoring List EPG", "60cbcf4b06a7"),()=>{
            guidePicker.SelectedIndex=Array.FindIndex(guideOptions,g=>g.Default);
            key.Clear();suggestions.SelectedIndex=-1;
        });
        AsyncButton(options,I18n.Get("Compare programs …", "75f5f252372f"),async ()=>{
            if(guidePicker.SelectedItem is not Choice picked)return;
            string rightKey=key.Text.Trim();
            if(rightKey=="")rightKey=TvLibrary.Station(station.SourceId,station.Id).GuideKey;
            var request=new TvGuideCompareRequest(station.SourceId,station.Id,
                new(initialMapping.Guide,initialMapping.Key,initialMapping.Correction),
                new(picked.Id,rightKey,(int)shift.Value));
            using var comparison=new TvGuideComparisonWindow(request,lifetime.Token);
            if(await SettingsNavigator.Edit(form,comparison)==DialogResult.OK&&comparison.SuggestedCorrection is int correction)
                shift.Value=correction;
        });
        ServicesWindow.Row(grid,I18n.Get("Assignment", "750995d65d65"),options,4);
        var save=MainWindow.Button(I18n.Get("Assignments", "24d2a7619446"),true);save.DialogResult=DialogResult.OK;
        ServicesWindow.Actions(form,grid,save,5);
        int guideRevision=0;
        guidePicker.SelectedIndexChanged+=async (_,_)=>{
            if(guidePicker.SelectedItem is not Choice picked)return;
            int revision=++guideRevision;
            Suggest([]);save.Enabled=false;
            try
            {
                key.Text=picked.Id==currentGuide.Id?station.GuideKey:TvLibrary.Station(station.SourceId,station.Id).GuideKey;
                var values=await Task.Run(()=>TvLibrary.GuideCandidates(station,lifetime.Token,guideId:picked.Id),lifetime.Token);
                if(!form.IsDisposed && revision==guideRevision)Suggest(values);
            }
            catch(Exception e) when(e is not OutOfMemoryException)
            {if(!form.IsDisposed && revision==guideRevision)Problem(e);}
            finally{if(!form.IsDisposed && revision==guideRevision)save.Enabled=true;}
        };
        if(await SettingsNavigator.Edit(this,form,I18n.Get("Public sources", "04f814d84fad"))!=DialogResult.OK)return;
        if(guidePicker.SelectedItem is not Choice selected)return;
        var current=TvLibrary.GuideMapping(station.SourceId,station.Id);
        if(current.Guide!=initialMapping.Guide||current.Key!=initialMapping.Key||
            current.Correction!=initialMapping.Correction||current.StationCorrection!=initialMapping.StationCorrection)
            throw new FormatException(I18n.Get("The station allocation has been changed in the meantime.", "4ab4836c18ae"));
        var change=new TvGuideMapChange(station.SourceId,station.Id,selected.Id==defaultGuide.Id?null:selected.Id,
            key.Text.Trim(),(int)shift.Value,stationOnly.Checked);
        var review=TvLibrary.PreviewGuideMap(change);
        TvLibrary.SaveGuideMap(change with{Revision=review.Revision,Confirm=true});
        _=LoadStations();
    }
    private void Record()
    {
        if(Chosen is not {} station)throw new FormatException(I18n.Get("Please select a channel.", "87f42c85db24"));
        Record(station,schedule.SelectedItems.Count==0?null:schedule.SelectedItems[0].Tag as TvProgramme);
    }
    private void Record(TvStation station,TvProgramme? selection,Form? owner=null)
    {
        if(selection is {ConflictCount:>0,ConflictResolved:false})
        {
            if(!ChooseGuideVariant(station.SourceId,station.Id,selection.Start,owner??this))return;
            selection=TvLibrary.Programme(station.SourceId,station.Id).FirstOrDefault(item=>item.Start==selection.Start);
            if(selection==null||selection is {ConflictCount:>0,ConflictResolved:false})return;
        }
        var routeId=station.LocalTuner?TunerConfig.Route:Route();
        var now=DateTimeOffset.Now;
        if(selection!=null && selection.End<=now)throw new FormatException(I18n.Get("The selected program is already over.", "5743db189ddb"));
        using var form=new Form();
        ServicesWindow.Style(form,(I18n.Get("Recording ·", "774ca2c38755") + " ")+station.Name,new Size(755,625));
        var grid=ServicesWindow.Grid(form,10);
        grid.RowStyles[4].Height=156;
        grid.RowStyles[5].Height=54;
        var choices=new CheckedListBox{AccessibleName=I18n.Get("Languages and channels of recording", "7f584a0692d0"),CheckOnClick=true,Dock=DockStyle.Fill,
            HorizontalScrollbar=true};
        var possible=Feeds(station,selection);
        TvVersion[] RecordChoices(Feed[] feeds)
        {
            if(station.LocalTuner)feeds=feeds.Where(feed=>feed.Station.Id==station.Id).ToArray();
            var standard=Best(feeds,false).Where(version=>version.Show is not {ConflictCount:>0,ConflictResolved:false}).ToArray();
            var transport=Best(feeds,false,playback:true,allProgrammes:selection==null)
                .Where(version=>version.EmbeddedAudio&&version.SourcePid!=null&&
                    Measured(version.Station)?.Programmes is {Length:>0}&&version.Show is not {ConflictCount:>0,ConflictResolved:false}).ToArray();
            if(!station.LocalTuner)return [..transport,..standard.Where(version=>!transport.Any(item=>item.Station.Id==version.Station.Id))];
            if(standard.Length==0)return [];
            var whole=standard[0] with{Track=null,Language="",TrackName=null,TrackLabel=null,
                EmbeddedAudio=false,Program=null,SourcePid=null,VideoPid=null};
            if(transport.Length>0)return [whole,..transport.Where(version=>version.Station.Id==station.Id)];
            var known=(selection?.Language??station.Language).Split([',',';','/','|'],StringSplitOptions.RemoveEmptyEntries)
                .Select(TvLibrary.Code).Where(code=>code!="").Distinct(StringComparer.Ordinal).ToArray();
            return [whole,..known.Select(code=>whole with{Track=code,Language=code})];
        }
        var versions=RecordChoices(possible);
        if(versions.Length==0)throw new FormatException(I18n.Get("No direct source of intake is available.", "298630e197d2"));
        foreach(var v in versions)choices.Items.Add(station.LocalTuner && v.Track==null&&!v.EmbeddedAudio?
            v.Station.Name+(" " + I18n.Get("· All soundtracks (transport stream)", "7d1d9b6519d4")):v.Station.Name+" · "+v.Info,choices.Items.Count==0 &&
            (station.LocalTuner || !TvLibrary.Fiction(selection) || policy.Languages.Contains(v.Language)));
        ServicesWindow.Row(grid,I18n.Get("Tone · Multiple choice", "2119d1d6c2cf"),choices,4);
        var title=SearchBox(I18n.Get("Optional title", "b48e06cfe89c"),320);title.Text=selection?.Caption??"";
        var start=ServicesWindow.StartTime(selection?.Start>now?selection.Start:now);
        var end=ServicesWindow.StartTime(selection?.End??now.AddMinutes(60));
        start.ShowCheckBox=end.ShowCheckBox=false;end.AccessibleName=I18n.Get("End of recording", "d41aa1700621");
        ServicesWindow.Row(grid,I18n.Get("Title", "abcafc82daaf"),title,0);
        ServicesWindow.Row(grid,"Start",start,1);ServicesWindow.Row(grid,I18n.Get("End", "2ddcd606c872"),end,2);
        ServicesWindow.Row(grid,I18n.Get("Connection", "036781f17340"),new Label{Text=station.LocalTuner?I18n.Get("Home tuner", "3089b354e94b"):route.Text,Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false},3);
        var estimate=new Label{Dock=DockStyle.Fill,UseMnemonic=false,AccessibleName=I18n.Get("Estimated storage requirements", "b676b2ec5dd4")};
        ServicesWindow.Row(grid,I18n.Get("Storage requirements", "ae9b2a9d4c43"),estimate,5);
        var subtitles=new CheckBox{Text=I18n.Get("Adopt subtitles, if available", "e51ca6cbf316"),AutoSize=true,Checked=false};
        var subtitleLanguage=SearchBox(I18n.Get("Language · empty = preferred", "101cc1968b0c"),210);
        subtitleLanguage.Enabled=false;
        subtitles.CheckedChanged+=(_,_)=>subtitleLanguage.Enabled=subtitles.Checked;
        var captionOptions=Bar();
        captionOptions.Controls.AddRange([subtitles,subtitleLanguage]);
        ServicesWindow.Row(grid,I18n.Get("Subtitles", "7618f19c5dfa"),captionOptions,6);
        var accessibility=Bar();
        var audioDescription=new CheckBox{Text=I18n.Get("Audio description required", "9216c5956164"),AutoSize=true};
        var hearingSupport=new CheckBox{Text=I18n.Get("Hearing impaired frame required", "c50946e634ab"),AutoSize=true};
        accessibility.Controls.AddRange([audioDescription,hearingSupport]);
        ServicesWindow.Row(grid,"Bedienhilfen",accessibility,7);
        var resumeInterrupted=new CheckBox{Text=I18n.Get("Continue as a further receiving part after interruption", "34aa3ef443af"),AutoSize=true};
        ServicesWindow.Row(grid,I18n.Get("Continuation", "b32de9077b15"),resumeInterrupted,8);
        void UpdateEstimate(int? changed=null,bool checkedNow=false)
        {
            var indices=choices.CheckedIndices.Cast<int>().ToHashSet();
            if(changed is int index)
            {
                if(checkedNow)indices.Add(index);else indices.Remove(index);
            }
            double seconds=Math.Max(0,(end.Value-start.Value).TotalSeconds);
            var picked=indices.Select(index=>versions[index]).ToArray();
            if(station.LocalTuner)picked=picked.Take(1).ToArray();
            double bytes=picked.Where(v=>v.Rate>0).Sum(v=>v.Rate/8d*seconds);
            int unknown=picked.Count(v=>v.Rate<=0);
            estimate.Text=picked.Length==0?I18n.Get("No recording selected.", "89676b187ef3"):bytes>0?
                "Ca. "+Measure((long)Math.Min(bytes,long.MaxValue))+(unknown==0?"":$" + {unknown} without bit rate indication"):
                $"{I18n.Get("For", "6dd86f1d7a22")} {unknown} {I18n.Get("the selected version(s) is missing a bit rate specification.", "aed912de9e35")}";
        }
        start.ValueChanged+=(_,_)=>UpdateEstimate();end.ValueChanged+=(_,_)=>UpdateEstimate();
        var submit=MainWindow.Button(I18n.Get("Planning for reception", "83625fe09c0a"),true);submit.DialogResult=DialogResult.OK;
        var actions=Bar();
        actions.Controls.Add(submit);
        using var probeLifetime=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        form.FormClosed+=(_,_)=>probeLifetime.Cancel();
        if(!station.LocalTuner)AsyncButton(actions,I18n.Get("Check soundtracks", "909e346ca94e"),async ()=>{
            var token=probeLifetime.Token;
            submit.Enabled=false;choices.Enabled=false;
            try
            {
                var failed=await InspectGroup(possible,routeId,HeightLimit,token,true);
                if(token.IsCancellationRequested || form.IsDisposed)return;
                var picked=choices.CheckedIndices.Cast<int>().Select(i=>VersionKey(versions[i])).ToHashSet();
                var update=RecordChoices(possible.Where(f=>!failed.Contains(f.Station.Id)).ToArray());
                if(update.Length==0){MessageBox.Show(form,I18n.Get("No soundtrack reachable. The transmitter data are retained.", "05316eabff7f"));return;}
                choices.Items.Clear();versions=update;
                foreach(var version in versions)
                    choices.Items.Add(version.Station.Name+" · "+version.Info,picked.Contains(VersionKey(version)));
                UpdateEstimate();
            }
            finally
            {
                if(!form.IsDisposed){choices.Enabled=true;submit.Enabled=choices.CheckedItems.Count>0;}
            }
        });
        grid.Controls.Add(actions,1,9);form.AcceptButton=submit;
        submit.Click+=(_,_)=>{
            if(station.LocalTuner&&choices.CheckedIndices.Cast<int>().Select(i=>versions[i].Program).OfType<int>().Distinct().Count()>1)
            {
                form.DialogResult=DialogResult.None;
                MessageBox.Show(form,I18n.Get("Please select soundtracks from the same DVB program.", "b6178714891c"));
                return;
            }
            if(audioDescription.Checked && choices.CheckedIndices.Cast<int>().Any(i=>versions[i].TrackName!=null && !versions[i].AudioDescription))
            {
                form.DialogResult=DialogResult.None;
                MessageBox.Show(form,I18n.Get("A selected audio track does not report an audio description.", "d35f2e2067a8"));
            }
        };
        submit.Enabled=choices.CheckedItems.Count>0;
        choices.ItemCheck+=(_,a)=>{
            submit.Enabled=choices.CheckedItems.Count+(a.NewValue==CheckState.Checked?1:-1)>0;
            if(station.LocalTuner && a.NewValue==CheckState.Checked)
            {
                if(a.Index==0)
                {
                    for(int i=1;i<choices.Items.Count;i++)
                        if(choices.GetItemChecked(i))choices.SetItemChecked(i,false);
                }
                else if(choices.GetItemChecked(0))choices.SetItemChecked(0,false);
                submit.Enabled=true;
            }
            UpdateEstimate(a.Index,a.NewValue==CheckState.Checked);
        };
        UpdateEstimate();
        if(form.ShowDialog(owner??this)!=DialogResult.OK)return;
        start.Checked=end.Checked=true;
        var begin=ServicesWindow.ReadStartTime(start)??now;
        var until=ServicesWindow.ReadStartTime(end)??throw new FormatException(I18n.Get("Please indicate an ending.", "8ee5814cc25f"));
        if(station.LocalTuner)
        {
            var picked=choices.CheckedIndices.Cast<int>().Select(index=>versions[index]).ToArray();
            var languages=picked.Select(version=>version.EmbeddedAudio?version.Language:version.Track)
                .Where(track=>!string.IsNullOrEmpty(track)).ToArray();
            string? selected=languages.Length==0?null:string.Join("+",languages);
            var embedded=picked.Where(version=>version.EmbeddedAudio).ToArray();
            TvEmbeddedRecordingSelection? streams=embedded.Length==0?null:new(embedded[0].Program,
                station.Radio?null:embedded[0].VideoPid,embedded.Select(version=>version.ReceiverMixed?version.MixMainPid:version.SourcePid).OfType<int>().Distinct().ToArray(),
                DescriptionPids:embedded.Any(version=>version.ReceiverMixed)?embedded.Where(version=>version.ReceiverMixed).Select(version=>version.SourcePid).OfType<int>().Distinct().ToArray():null);
            engine.RecordBroadcast(station.SourceId,station.Id,routeId,begin<now?now:begin,until,
                TvLibrary.Title(title.Text,80),selected,selection,subtitles.Checked,subtitles.Checked?subtitleLanguage.Text:null,
                requireAudioDescription:audioDescription.Checked||picked.Any(version=>version.AudioDescription),requireHearingImpaired:hearingSupport.Checked,
                continueAfterInterruption:resumeInterrupted.Checked,streamSelection:streams);
            MessageBox.Show(owner??this,I18n.Get("The recording was scheduled in downloads. MultiTunnelDL left open.", "eb7c7027887d"));
            return;
        }
        int added=0;
        var errors=new List<string>();
        foreach(int i in choices.CheckedIndices)
        {
            var version=versions[i];var source=version.Station;
            try
            {
                var shift=selection!=null && version.Show!=null?version.Show.Start-selection.Start:TimeSpan.Zero;
                var finish=selection!=null && version.Show!=null?version.Show.End-selection.End:TimeSpan.Zero;
                var from=begin+shift;
                if(from<now)from=now;
                var label=TvLibrary.Title(title.Text,80)+(version.Language==""?"":" ["+version.Language.ToUpperInvariant()+"]");
                if(version.TrackLabel is {Length:>0})label+=" · "+TvLibrary.Title(version.TrackLabel,40);
                TvEmbeddedRecordingSelection? streams=version.EmbeddedAudio?new(version.Program,
                    source.Radio?null:version.VideoPid,(version.ReceiverMixed?version.MixMainPid:version.SourcePid) is int pid?[pid]:null,
                    DescriptionPids:version.ReceiverMixed&&version.SourcePid is int descriptionPid?[descriptionPid]:null):null;
                var verifiedProgramme=streams?.Programme is int programme&&Measured(source)?.SelectedProgramme!=programme?null:version.Show;
                engine.RecordBroadcast(source.SourceId,source.Id,routeId,from,until+finish,label,
                    version.EmbeddedAudio?version.Language:version.Track,verifiedProgramme,
                    subtitles.Checked,subtitles.Checked?subtitleLanguage.Text:null,version.EmbeddedAudio?null:version.TrackName,
                    version.AudioDescription || audioDescription.Checked,
                    version.EnhancedSpeech || hearingSupport.Checked,resumeInterrupted.Checked,streams);
                added++;
            }
            catch(Exception ex) when(ex is not OutOfMemoryException){errors.Add(source.Name+" · "+version.Info);}
        }
        var message=$"{added} Record(s) scheduled in downloads. leave MultiTunnelDL open.";
        if(errors.Count>0)MessageBox.Show(owner??this,message+("\n" + I18n.Get("Not scheduled", "b23db086780c") + "\n")+string.Join("\n",errors),I18n.Get("Recordings", "e80dd0e998f2"));
        Tell(message);
    }
    private bool ChooseGuideVariant(string source,string station,DateTimeOffset start,Form owner)
    {
        using var window=new TvGuideConflictWindow(source,station,start,lifetime.Token);
        return window.ShowDialog(owner)==DialogResult.OK;
    }
    private void FitGuideContext()
    {
        if(!timeGrid.Visible)return;
        int room=television.ClientSize.Height-tvTools.Height-transport.Height-nowPlaying.Height;
        tvPicture.Height=Math.Clamp(room/3,Math.Min(110,Math.Max(1,room/2)),201);
        guideContext.Width=Math.Clamp(television.ClientSize.Width-tvPicture.Height*16/9,1,
            Math.Max(1,television.ClientSize.Width-174));
        guideContext.Visible=guideContext.Width>=330;
    }
    private void SwitchGrid(bool show)
    {
        if(fullTv)FullTv();
        if(miniTv)ToggleMiniTv();
        television.SuspendLayout();
        try
        {
            timeGrid.Visible=show;
            tvPicture.Dock=show?DockStyle.Top:DockStyle.Fill;
            guideContext.Visible=show;
            tvDetails.Visible=channelList.Visible=!show;
            if(show)
            {
                FitGuideContext();
                if(visibleChannels.Length==0){focusedAiring=null;guideHeadline.Text=I18n.Get("No station selected", "ffca0db30a73");guideBody.Clear();}
                timeGrid.Bind(visibleChannels,schedules,Chosen?.Id);
                timeGrid.Focus();
            }
            toggleGuide.Text=show?I18n.Get("To the picture", "b2e90435fa30"):I18n.Get("Schedule", "e1ad30dfb0f5");
        }
        finally{television.ResumeLayout(true);}
    }
    // Only explicit player modes leave the workspace. Keep the same playback session.
    private Control? dockHost;
    private void PopOut()
    {
        if(TopLevel || Parent==null || TopLevelControl is not Form owner)return;
        dockHost=Parent;
        var origin=PointToScreen(Point.Empty);
        Hide();Parent=null;Dock=DockStyle.None;
        TopLevel=true;StartPosition=FormStartPosition.Manual;Location=origin;
        Show(owner);
    }
    private void DockPlayer()
    {
        if(dockHost is not {IsDisposed:false} host)return;
        Hide();Owner=null;TopLevel=false;FormBorderStyle=FormBorderStyle.None;
        host.Controls.Add(this);Dock=DockStyle.Fill;Show();
        dockHost=null;
        if(!host.Visible){ClosePictureInPicture();StopLive();}
    }
    private void FullTv()
    {
        if(miniTv)ToggleMiniTv();
        if(fullTv)
        {
            fullTv=false;
            foreach(var control in concealed)control.Visible=true;
            concealed.Clear();FormBorderStyle=FormBorderStyle.Sizable;
            Bounds=tvBounds;WindowState=beforeFull;zoomTv.Text=I18n.Get("Full screen", "8dc5f1f92eb5");
            DockPlayer();
        }
        else
        {
            if(timeGrid.Visible)SwitchGrid(false);
            PopOut();
            beforeFull=WindowState;
            var display=Screen.FromControl(this).Bounds;
            WindowState=FormWindowState.Normal;
            tvBounds=Bounds;FormBorderStyle=FormBorderStyle.None;
            foreach(var control in Controls.Cast<Control>().Where(x=>x!=stage).Concat(new Control[]{channelList,tvTools,tvDetails,nowPlaying}).ToArray())
                if(control.Visible){concealed.Add(control);control.Visible=false;}
            fullTv=true;Bounds=display;
            zoomTv.Text=I18n.Get("Back", "548611ce58f7");
        }
    }
    private void ToggleMiniTv()
    {
        if(fullTv)FullTv();
        SuspendLayout();
        try
        {
            if(miniTv)
            {
                miniTv=false;FormBorderStyle=FormBorderStyle.Sizable;
                MinimumSize=tvMinimum;Padding=tvPadding;TopMost=tvTopMost;
                foreach(var control in concealed)control.Visible=true;
                concealed.Clear();Bounds=tvBounds;WindowState=beforeFull;
                miniTvButton.Text="Miniplayer";
                DockPlayer();
                return;
            }
            if(timeGrid.Visible)SwitchGrid(false);
            PopOut();
            beforeFull=WindowState;WindowState=FormWindowState.Normal;tvBounds=Bounds;
            tvMinimum=MinimumSize;tvPadding=Padding;tvTopMost=TopMost;
            var display=Screen.FromControl(this).WorkingArea;
            foreach(var control in Controls.Cast<Control>().Where(c=>c!=stage)
                .Concat(new Control[]{channelList,tvTools,tvDetails,nowPlaying})
                .Concat(transport.Controls.Cast<Control>().Where(c=>!compactTransport.Contains(c))).ToArray())
                if(control.Visible){concealed.Add(control);control.Visible=false;}
            miniTv=true;FormBorderStyle=FormBorderStyle.SizableToolWindow;TopMost=true;
            Padding=new Padding(3);MinimumSize=new Size(310,210);
            int width=Math.Min(Math.Max(1,display.Width-16),Math.Max(380,DeviceDpi*440/96));
            int height=Math.Min(Math.Max(1,display.Height-16),Math.Max(250,DeviceDpi*300/96));
            Bounds=new Rectangle(display.Right-width-8,display.Bottom-height-8,width,height);
            miniTvButton.Text="Normal";miniTvButton.Focus();
        }
        finally{ResumeLayout(true);}
    }
    internal bool ControllerActivate(Control? focus)
    {
        if(!television.Visible)return false;
        try
        {
            if(ReferenceEquals(focus,channelList) && Chosen!=null){StartLive();return true;}
            if(ReferenceEquals(focus,schedule) && schedule.SelectedItems.Count>0){Record();return true;}
        }
        catch(Exception e) when(e is not OutOfMemoryException){Problem(e);return true;}
        return false;
    }
    internal bool ControllerBack()
    {
        if(fullTv){FullTv();return true;}
        if(miniTv){ToggleMiniTv();return true;}
        if(!library.Visible){ShowPage(library);return true;}
        Close();return true;
    }
    private void StopLive()
    {
        windowsMedia?.Disable();
        var current=liveSession;liveSession=null;
        current?.Cancel();
        playingVersion=null;pendingAudio=pendingText=0;mutedBeforeChange=false;
        channelPlayer?.Dispose();channelPlayer=null;playingStation=null;
        tvWand?.Bind(null);
        if(!IsDisposed && pause!=null)
        {
            paused=false;pause.Text="Pause";mute.Text=I18n.Get("Clay of clay", "53b5658e3ccd");
            pause.Enabled=mute.Enabled=false;
            instruction.Visible=true;instruction.Text=I18n.Get("Select the station and start with “Live”.", "9002a4b85caa");
            nowPlaying.Text="";channelList.Invalidate();
        }
    }
    private void Pulse()
    {
        if(IsDisposed)return;
        if(library.Visible && !LocalSessionGuard.Covered)
        {
            long tick=DateTimeOffset.UtcNow.ToUnixTimeSeconds()/60;
            if(tick!=lastMinute && !grouping && Enabled)
            {
                lastMinute=tick;
                try{IndexSchedule();LoadShelf();}
                catch(Exception e) when(e is not OutOfMemoryException){Problem(e);}
            }
            return;
        }
        if(!television.Visible)return;
        try
        {
            if(LocalSessionGuard.Covered){if(liveSession!=null)StopLive();return;}
            long minute=DateTimeOffset.UtcNow.ToUnixTimeSeconds()/60;
            if(lastMinute!=minute)
            {
                lastMinute=minute;
                var now=DateTimeOffset.Now;
                for(int i=0;i<stations.Length;i++)
                {
                    var s=stations[i];
                    if(!schedules.TryGetValue(s.Id,out var entries))continue;
                    stations[i]=s with{Now=entries.FirstOrDefault(p=>p.Start<=now && p.End>now),
                        Next=entries.FirstOrDefault(p=>p.Start>now)};
                }
                if(stations.Length>0 && !grouping)
                {
                    var previous=schedule.SelectedItems.Count==0?null:schedule.SelectedItems[0].Tag as TvProgramme;
                    var top=channelList.TopIndex;
                    FilterStations();
                    if(top>=0 && top<channelList.Items.Count)channelList.TopIndex=top;
                    if(previous!=null && previous.End>now)
                        foreach(ListViewItem row in schedule.Items)if(previous.Equals(row.Tag)){row.Selected=true;break;}
                }
                timeGrid.Invalidate();
            }
            if(channelPlayer is not {} player)return;
            player.Pump();
            if(!player.Ready)return;
            tvWand.RefreshFrame();
            var entry=stations.FirstOrDefault(s=>s.Id==playingStation);
            var (w,h)=player.Resolution;
            instruction.Visible=w==0;
            if(w==0)instruction.Text=(entry?.Name??"Radio")+"\n"+entry?.Now?.Title;
            nowPlaying.Text=string.Join("   ·   ",new[]{paused?"Pause":"LIVE",entry?.Name,entry?.Now?.Title,
                w>0?$"{w} × {h}":"Audio",playingVersion?.Info,route.Text}.Where(x=>!string.IsNullOrWhiteSpace(x)));
        }
        catch(Exception e) when(e is not OutOfMemoryException){StopLive();Problem(e);}
    }
}
