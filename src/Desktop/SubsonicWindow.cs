using MultiTunnelDL.Core;

internal sealed class SubsonicWindow:Form
{
    private sealed record Mode(string Id,string Caption){public override string ToString()=>Caption;}
    private readonly Engine engine;
    private readonly string name;
    private readonly string? route;
    private readonly CancellationTokenSource lifetime=new();
    private readonly Stack<SubsonicBrowseRequest> history=new();
    private readonly ListView list=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,HideSelection=false,MultiSelect=true,
        AccessibleName=I18n.Get("Music server library", "9e84d87391c0")};
    private readonly ComboBox mode=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=170,AccessibleName=I18n.Get("Music server area", "692da6b910c8")};
    private readonly TextBox query=new(){Width=240,PlaceholderText=I18n.Get("Title, artist or album", "3590d924e4f9"),AccessibleName="Musiksuche"};
    private readonly Label status=new(){Dock=DockStyle.Bottom,AutoSize=true,UseMnemonic=false,AccessibleName="Musikserver-Status"};
    private readonly Label transfer=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Music Download Progress", "c1fb67c95eb2")};
    private readonly System.Windows.Forms.Timer timer=new(){Interval=300};
    private readonly Button back=MainWindow.Button(I18n.Get("Back", "548611ce58f7")),previous=MainWindow.Button(I18n.Get("Previous page", "6e8604c3ddf0")),next=MainWindow.Button(I18n.Get("Next page", "85cd976e06fc")),
        open=MainWindow.Button(I18n.Get("Open", "bc385a30b537")),play=MainWindow.Button(I18n.Get("Reproduction", "fe71cf7b64a0")),download=MainWindow.Button(I18n.Get("Download", "b3025b16bfa6")),
        cover=MainWindow.Button("Cover"),star=MainWindow.Button(I18n.Get("Favorite", "e2325be783c5")),unstar=MainWindow.Button(I18n.Get("Remove favorites", "634fa3a6ce05")),
        rate=MainWindow.Button(I18n.Get("Evaluating", "db000f40e3f8")),queue=MainWindow.Button(I18n.Get("Save as a queue", "3e7251c15bd5")),
        create=MainWindow.Button(I18n.Get("New playlist", "aae31e2e51c1")),append=MainWindow.Button(I18n.Get("Add to the playlist", "231e42078e26")),
        remove=MainWindow.Button(I18n.Get("Remove from list", "c86c7c08c3f1")),stop=MainWindow.Button(I18n.Get("Stop downloading", "3736c9483fb1")),
        podcastFetch=MainWindow.Button(I18n.Get("Loading to servers", "f17b3dd12b7d")),podcastRefresh=MainWindow.Button(I18n.Get("Updating Podcasts", "4dbc605a07d3")),
        details=MainWindow.Button("Details"),bookmark=MainWindow.Button(I18n.Get("Bookmarkings", "1e4b82294590")),deleteBookmark=MainWindow.Button(I18n.Get("Delete bookmarks", "4d406f33e746")),
        resume=MainWindow.Button(I18n.Get("From stored position", "b02073763c04")),lyrics=MainWindow.Button(I18n.Get("Lyrics", "13e5930410eb")),capabilities=MainWindow.Button("Serverfunktionen"),
        playLyrics=MainWindow.Button(I18n.Get("Playing with lyrics", "da9638edb5b6"));
    private readonly CheckBox reportPlayback=new(){Text=I18n.Get("Report playback status to music servers", "3de1dd99fed5"),AutoSize=true,Checked=false};
    private sealed record AudioQuality(string Label,string Format,int Bitrate){public override string ToString()=>Label;}
    private readonly ComboBox audioQuality=new(){Width=190,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Music server playback quality", "72f464753fa6")};
    private readonly NumericUpDown rating=new(){Minimum=0,Maximum=5,Value=5,Width=50,AccessibleName=I18n.Get("Stars (0 to 5)", "8746f21936ea")};
    private SubsonicBrowseRequest request;
    private SubsonicPage? page;
    private bool busy,rendering;
    internal SubsonicWindow(Engine engine,ServiceView service,string? route)
    {
        this.engine=engine;name=service.Name;this.route=route;request=new(name,route,Confirm:true);
        ServicesWindow.Style(this,"Musikserver · "+name,new Size(1050,675));MinimumSize=new Size(650,460);
        var toolbar=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=true};
        mode.Items.AddRange(new object[]{new Mode("recent",I18n.Get("New albums", "bf49efb9722e")),new Mode("albums",I18n.Get("All albums", "8007c3288bb6")),new Mode("artists",I18n.Get("Interpreters", "ab60f3d0700b")),
            new Mode("favorites",I18n.Get("Favorites", "b4f83e2e6b86")),new Mode("playlists",I18n.Get("Playback lists", "ef960e5ffcef")),new Mode("queue",I18n.Get("Stored queue", "f05fdac725a7")),
            new Mode("genres","Genres"),new Mode("random","Zufallstitel"),new Mode("podcasts","Podcasts"),
            new Mode("bookmarks",I18n.Get("Bookmarks", "d8e6102b81ef")),new Mode("now-playing",I18n.Get("Current reproductions", "d756577a2b56"))});
        mode.SelectedIndex=0;
        var reload=MainWindow.Button("Laden");var search=MainWindow.Button(I18n.Get("Search", "dd097e77dd73"),true);
        audioQuality.Items.AddRange(new object[]{new AudioQuality("Originalaudio","raw",0),new AudioQuality("MP3 · 96 kbit/s","mp3",96),
            new AudioQuality("MP3 · 128 kbit/s","mp3",128),new AudioQuality("MP3 · 192 kbit/s","mp3",192),
            new AudioQuality("MP3 · 256 kbit/s","mp3",256),new AudioQuality("MP3 · 320 kbit/s","mp3",320),
            new AudioQuality("WAV · PCM","wav",0)});audioQuality.SelectedIndex=0;
        toolbar.Controls.AddRange([back,mode,reload,query,search,previous,next,capabilities,audioQuality,reportPlayback]);
        foreach(var (title,width) in new[]{(I18n.Get("Title", "abcafc82daaf"),310),("Art",105),("Interpret",165),("Album",165),(I18n.Get("Duration", "668cbe316167"),75),(I18n.Get("Size", "aedc3f80989a"),95),("Format",80),(I18n.Get("Assessment", "5c98ce9258f8"),86)})
            list.Columns.Add(title,width);
        var actions=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,WrapContents=true};
        actions.Controls.AddRange([open,details,play,resume,playLyrics,lyrics,download,cover,star,unstar,rating,rate,queue,create,append,remove,
            bookmark,deleteBookmark,podcastFetch,podcastRefresh]);
        var downloads=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,WrapContents=true};downloads.Controls.AddRange([stop,transfer]);
        Controls.AddRange([list,actions,downloads,status,toolbar]);
        reload.Click+=async(_,_)=>await Run(()=>LoadPage(request with{Offset=request.Offset},false));
        mode.SelectedIndexChanged+=async(_,_)=>{if(!rendering&&mode.SelectedItem is Mode selected)await Run(()=>LoadPage(new(name,route,selected.Id,Confirm:true),true));};
        search.Click+=async(_,_)=>await Run(Search);
        query.KeyDown+=async(_,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;await Run(Search);}};
        back.Click+=async(_,_)=>{if(history.Count>0)await Run(Back);};
        previous.Click+=async(_,_)=>await Run(()=>LoadPage(request with{Offset=Math.Max(0,request.Offset-request.Limit)},false));
        next.Click+=async(_,_)=>{if(page?.NextOffset is int offset)await Run(()=>LoadPage(request with{Offset=offset},false));};
        list.SelectedIndexChanged+=(_,_)=>Buttons();
        list.DoubleClick+=async(_,_)=>await Run(Open);
        open.Click+=async(_,_)=>await Run(Open);play.Click+=async(_,_)=>await Run(Play);
        download.Click+=async(_,_)=>await Run(Download);cover.Click+=async(_,_)=>await Run(ShowCover);
        star.Click+=async(_,_)=>await Run(()=>Apply("star"));unstar.Click+=async(_,_)=>await Run(()=>Apply("unstar"));
        rate.Click+=async(_,_)=>await Run(()=>Apply("rate",value:(int)rating.Value));
        queue.Click+=async(_,_)=>await Run(SaveQueue);
        create.Click+=async(_,_)=>await Run(CreatePlaylist);append.Click+=async(_,_)=>await Run(AppendPlaylist);
        remove.Click+=async(_,_)=>await Run(()=>Apply("playlist-remove",confirmation:I18n.Get("Remove the selected tracks from this playlist?", "537765e0df39")));
        podcastFetch.Click+=async(_,_)=>await Run(()=>Apply("podcast-fetch",confirmation:I18n.Get("Download this podcast from the music server?", "d47b26c350a9")));
        podcastRefresh.Click+=async(_,_)=>await Run(RefreshPodcasts);
        details.Click+=(_,_)=>Details();
        bookmark.Click+=async(_,_)=>await Run(SaveBookmark);
        deleteBookmark.Click+=async(_,_)=>await Run(()=>Apply("bookmark-delete",confirmation:I18n.Get("Delete the selected bookmark?", "c753f6a0fb75")));
        resume.Click+=async(_,_)=>await Run(Resume);
        lyrics.Click+=async(_,_)=>await Run(ShowLyrics);
        playLyrics.Click+=async(_,_)=>await Run(PlayWithLyrics);
        capabilities.Click+=(_,_)=>ShowCapabilities();
        stop.Click+=(_,_)=>StopDownload();
        timer.Tick+=(_,_)=>RefreshDownload();timer.Start();
        Shown+=async(_,_)=>await Run(()=>LoadPage(request,false));
        FormClosing+=(_,_)=>lifetime.Cancel();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Dispose();};
        Buttons();
    }
    private SubsonicRow[] Selected()=>list.SelectedItems.Cast<ListViewItem>().OrderBy(item=>item.Index).Select(item=>(SubsonicRow)item.Tag!).ToArray();
    private SubsonicRow? SingleSelected()=>list.SelectedItems.Count==1?list.SelectedItems[0].Tag as SubsonicRow:null;
    private bool Confirm(string message)=>MessageBox.Show(this,message,"Musikserver",MessageBoxButtons.YesNo,MessageBoxIcon.Question,
        MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    private bool Unlocked()=>!LocalUsers.Locked&&!LocalSessionGuard.Covered;
    private async Task Run(Func<Task> operation)
    {
        if(busy||IsDisposed||!Unlocked())return;
        busy=true;Buttons();
        try{await operation();}
        catch(OperationCanceledException){if(!IsDisposed)status.Text=I18n.Get("The process is terminated.", "5b1c073d8742");}
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            if(!IsDisposed)status.Text=error is IOException or FormatException&&!error.Message.Contains("://",StringComparison.Ordinal)?
                error.Message:I18n.Get("Music server operation failed.", "0b0d4ed67b6a");
        }
        finally{busy=false;if(!IsDisposed)Buttons();}
    }
    private Task Search()=>LoadPage(new(name,route,"search",Query:query.Text,Confirm:true),true);
    private async Task Back()
    {
        var target=history.Peek();await LoadPage(target,false);history.Pop();
    }
    private async Task LoadPage(SubsonicBrowseRequest target,bool remember)
    {
        status.Text=I18n.Get("Music server is loaded …", "1f78dee2fba3");
        var result=await engine.BrowseSubsonic(target,lifetime.Token);
        if(IsDisposed||!Unlocked())return;
        if(remember&&page!=null&&request!=target)history.Push(request);
        request=target;Render(result);
    }
    private void Render(SubsonicPage result)
    {
        if(IsDisposed)return;page=result;rendering=true;
        try
        {
            list.BeginUpdate();list.Items.Clear();
            foreach(var row in result.Rows)
            {
                string duration=row.DurationSeconds is long seconds?TimeSpan.FromSeconds(Math.Min(seconds,315360000)).ToString(@"hh\:mm\:ss"):"";
                string size=row.Bytes is long bytes?(bytes/1048576d).ToString("N1")+" MiB":"";
                string label=row.Kind switch{"audio"=>I18n.Get("Music", "8ff931605795"),"artist"=>"Interpret","album"=>"Album","playlist"=>I18n.Get("List of lists", "7343841e724e"),"genre"=>"Genre","podcast"=>"Podcast","episode"=>"Episode",_=>row.Kind};
                bool current=result.CurrentIndex is int currentIndex?currentIndex==row.Ordinal:result.Current==row.Id;
                string title=(current?"▶ ":"")+(row.Starred?"★ ":"")+row.Title;
                if(row.BookmarkMs is long mark)duration+=" · "+TimeSpan.FromMilliseconds(Math.Min(mark,604800000)).ToString("g");
                list.Items.Add(new ListViewItem([title,label+(row.State==null?"":" · "+row.State),row.Artist??"",row.Album??"",duration,size,row.Format??"",
                    row.Rating is int score?score.ToString():""]){Tag=row});
            }
            int index=mode.Items.Cast<Mode>().ToList().FindIndex(item=>item.Id==result.View);
            if(index>=0)mode.SelectedIndex=index;
            query.Text=result.Query??"";
            status.Text=result.Rows.Length+(" " + I18n.Get("Entries ·", "b942623a60c6") + " ")+(result.Offset+1)+" · "+result.Connection+(result.Version==null?"":" · "+result.Version)+
                (result.PositionMs is long position&&result.View=="queue"?(" " + I18n.Get("· Saved at", "de952fa1d671") + " ")+TimeSpan.FromMilliseconds(Math.Min(position,604800000)).ToString("g"):"");
        }
        finally{list.EndUpdate();rendering=false;}
    }
    private void Buttons()
    {
        if(IsDisposed)return;
        var selected=Selected();bool ready=!busy&&page!=null&&Unlocked(),one=ready&&selected.Length==1,tracks=ready&&selected.Length>0&&selected.All(row=>row.Kind=="audio");
        back.Enabled=!busy&&history.Count>0;previous.Enabled=ready&&request.Offset>0;next.Enabled=ready&&page?.NextOffset!=null;
        mode.Enabled=query.Enabled=audioQuality.Enabled=!busy;
        bool playable=one&&(selected[0].Kind=="audio"||selected[0].Kind=="episode"&&selected[0].StreamId!=null);
        open.Enabled=one&&(playable||selected[0].Kind is "album" or "artist" or "playlist" or "genre" or "podcast");
        details.Enabled=one;play.Enabled=download.Enabled=playable;cover.Enabled=one&&selected[0].HasCover;
        star.Enabled=unstar.Enabled=ready&&selected.Length>0&&selected.All(row=>row.Kind is "audio" or "artist" or "album");
        rating.Enabled=rate.Enabled=one&&tracks;
        queue.Enabled=create.Enabled=append.Enabled=tracks;remove.Enabled=tracks&&page?.View=="playlist";
        bookmark.Enabled=lyrics.Enabled=playLyrics.Enabled=one&&tracks;
        deleteBookmark.Enabled=one&&tracks&&page?.View=="bookmarks"&&selected[0].BookmarkMs.HasValue;
        resume.Enabled=one&&playable&&SavedPosition(selected[0])>0;
        capabilities.Enabled=ready;
        reportPlayback.Enabled=ready&&page?.Extensions?.Any(item=>item.Name=="playbackReport"&&item.Versions.Contains(1))==true;
        podcastFetch.Visible=page?.View=="podcast";podcastFetch.Enabled=one&&selected[0].Kind=="episode"&&selected[0].StreamId==null;
        podcastRefresh.Visible=page?.View is "podcast" or "podcasts";podcastRefresh.Enabled=ready;
    }
    private Task Open()
    {
        if(SingleSelected() is not {} row)return Task.CompletedTask;
        if(row.Kind=="audio"||row.Kind=="episode"&&row.StreamId!=null)return Play();
        if(row.Kind is not ("album" or "artist" or "playlist" or "genre" or "podcast"))return Task.CompletedTask;
        return LoadPage(new(name,route,row.Kind,row.Id,Confirm:true),true);
    }
    private long SavedPosition(SubsonicRow row)
    {
        if(row.BookmarkMs is long mark)return mark;
        if(page?.View=="queue"&&(page.CurrentIndex is int current?current==row.Ordinal:page.Current==row.Id))
            return page.PositionMs??0;
        return 0;
    }
    private Task Resume()=>SingleSelected() is {} row?PlayAt((int)Math.Min(604800000,SavedPosition(row))):Task.CompletedTask;
    private Task Play()=>PlayAt(0);
    private Task PlayAt(int position,SubsonicLyricsTrack[]? text=null)
    {
        if(page==null||SingleSelected() is not {} row||row.Kind!="audio"&&row.StreamId==null)return Task.CompletedTask;
        var quality=row.Kind=="audio"?audioQuality.SelectedItem as AudioQuality:null;
        var selection=new TheaterLibraryPlayRequest(name,row.StreamId??row.Id,page.Revision,route,
            StartPositionMs:position,ReportPlayback:row.Kind=="audio"&&reportPlayback.Checked&&
                page.Extensions?.Any(item=>item.Name=="playbackReport"&&item.Versions.Contains(1))==true,
            AudioFormat:quality?.Format??"raw",AudioBitrateKbps:quality?.Bitrate??0);
        var review=engine.PreviewTheaterLibraryPlay(selection);
        if(!Confirm("„"+review.Title+I18n.Get("“Replayed in the internal player?”", "0c030875c1d0")+
            (position>0?("\n" + I18n.Get("Stored position:", "ea1ec273c1c0") + " ")+TimeSpan.FromMilliseconds(position).ToString("g"):"")+
            (quality is {Format:not "raw"}?("\n" + I18n.Get("Desired audio quality:", "571c3ed1f7ed") + " ")+quality.Label:"")+
            (review.ReportPlayback?("\n" + I18n.Get("Send playback status to the selected music server.", "6b9dcac9d655")):"")))return Task.CompletedTask;
        using var player=new TheaterPlayerPreview(review.Title,(sink,token)=>
            engine.PlayReviewedTheaterLibrary(selection with{Revision=review.Revision,Confirm=true},sink,token),initialPositionMs:position,lyrics:text);
        player.ShowDialog(this);return Task.CompletedTask;
    }
    private async Task ShowCover()
    {
        if(page==null||SingleSelected() is not {HasCover:true} row)return;
        if(!Confirm(I18n.Get("The cover of “", "c1bfb972e94d")+row.Title+"“ laden?"))return;
        var result=await engine.ReadSubsonicArtwork(new(name,page.Revision,row.Key,route,Confirm:true),lifetime.Token);
        if(IsDisposed||!Unlocked())return;
        using var data=new MemoryStream(result.Data,false);using var image=Image.FromStream(data,false,true);
        using var viewer=new ArtworkViewer(Artwork.Fit(image,4096,4096),result.Title,true);viewer.ShowDialog(this);
    }
    private Task Download()
    {
        if(page==null||SingleSelected() is not {} row||row.Kind!="audio"&&row.StreamId==null)return Task.CompletedTask;
        using var chooser=new FolderBrowserDialog{SelectedPath=Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)};
        if(chooser.ShowDialog(this)!=DialogResult.OK||!Confirm("„"+row.Title+I18n.Get("“Download as original file?”", "43a50e9be22e")))return Task.CompletedTask;
        engine.StartSubsonicDownload(new(name,page.Revision,row.Key,chooser.SelectedPath,route,Confirm:true));
        RefreshDownload();return Task.CompletedTask;
    }
    private async Task Apply(string action,string? title=null,string? target=null,int? value=null,string? confirmation=null,
        int? currentIndex=null,long? position=null)
    {
        if(page==null)return;
        var rows=Selected();if(rows.Length==0||!Confirm(confirmation??(I18n.Get("Action for:", "9fcf5bc2f12f") + " ")+rows.Length+(" " + I18n.Get("Execute selected entries?", "be131bd88619"))))return;
        var result=await engine.ControlSubsonic(new(name,page.Revision,action,route,rows.Select(row=>row.Key).ToArray(),target,title,value,true,
            CurrentIndex:currentIndex,PositionMs:position),lifetime.Token);
        if(IsDisposed||!Unlocked())return;
        if(result.Page!=null)Render(result.Page);else{page=null;status.Text=result.Issue??I18n.Get("Reload Music Server View.", "6c114add8c81");}
    }
    private void Details()
    {
        if(SingleSelected() is not {} row)return;
        using var dialog=new Form();ServicesWindow.Style(dialog,row.Title,new Size(580,420));
        var text=new RichTextBox{Dock=DockStyle.Fill,ReadOnly=true,AccessibleName="Eintragsinformationen",DetectUrls=false,
            Text=string.Join(Environment.NewLine,new[]{row.Title,row.Artist,row.Album,row.Genre,row.Year?.ToString(),row.Format,row.State,row.Description,
                row.BookmarkMs is long mark?(I18n.Get("Bookmarks", "d8e6102b81ef") + " ")+TimeSpan.FromMilliseconds(Math.Min(mark,604800000)).ToString("g"):null,row.BookmarkComment}.Where(value=>!string.IsNullOrWhiteSpace(value)))};
        dialog.Controls.Add(text);dialog.ShowDialog(this);
    }
    private async Task RefreshPodcasts()
    {
        if(page==null||!Confirm(I18n.Get("Let the music server search for new podcast episodes?", "17d615aa3b81")))return;
        var result=await engine.ControlSubsonic(new(name,page.Revision,"podcast-refresh",route,[],Confirm:true),lifetime.Token);
        if(!IsDisposed&&result.Page!=null)Render(result.Page);
        else if(!IsDisposed){page=null;status.Text=result.Issue??I18n.Get("Reload Music Server View.", "6c114add8c81");}
    }
    private async Task CreatePlaylist()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Create a playlist", "525bd2ea7604"),new Size(440,145));
        var title=new TextBox{Dock=DockStyle.Top,MaxLength=120,AccessibleName=I18n.Get("Name of the reproduction list", "1701fed454ce")};
        var ok=MainWindow.Button(I18n.Get("Create", "5ca419548155"));ok.DialogResult=DialogResult.OK;
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true};buttons.Controls.Add(ok);
        dialog.Controls.AddRange([title,buttons]);dialog.AcceptButton=ok;
        if(dialog.ShowDialog(this)==DialogResult.OK)await Apply("create-playlist",title:title.Text);
    }
    private async Task SaveBookmark()
    {
        if(SingleSelected() is not {} row)return;
        using var dialog=new Form();ServicesWindow.Style(dialog,(I18n.Get("Bookmarks ·", "c4e65a4e590f") + " ")+row.Title,new Size(520,220));
        var position=new NumericUpDown{Minimum=0,Maximum=Math.Min(604800,row.DurationSeconds??604800),Width=120,
            AccessibleName=I18n.Get("Bookmark position in seconds", "3897dfa8cf11")};
        position.Value=Math.Min(position.Maximum,(decimal)SavedPosition(row)/1000);
        var comment=new TextBox{Dock=DockStyle.Fill,MaxLength=256,Text=row.BookmarkComment??"",AccessibleName="Lesezeichenkommentar"};
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=3,Padding=new Padding(10)};
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,150));layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        ServicesWindow.Row(layout,I18n.Get("Position (seconds)", "9d9c4e15f871"),position,0);ServicesWindow.Row(layout,I18n.Get("Comments", "7284227d681d"),comment,1);
        var ok=MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"),true);ok.DialogResult=DialogResult.OK;
        layout.Controls.Add(ok,1,2);dialog.Controls.Add(layout);dialog.AcceptButton=ok;
        if(dialog.ShowDialog(this)==DialogResult.OK)await Apply("bookmark-save",title:comment.Text,
            position:(long)(position.Value*1000),confirmation:I18n.Get("Save the bookmark on the music server?", "0668b2f52b2e"));
    }
    private async Task SaveQueue()
    {
        var selected=Selected();if(selected.Length==0)return;
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Save queues", "6dc2d9022f74"),new Size(530,290));
        var tracks=new ListBox{Dock=DockStyle.Fill,DisplayMember=nameof(SubsonicRow.Title),AccessibleName=I18n.Get("Select the current title of the new queue", "93575ad673c5")};
        tracks.Items.AddRange(selected.Cast<object>().ToArray());tracks.SelectedIndex=0;
        var time=new NumericUpDown{Width=120,Minimum=0,Maximum=604800,AccessibleName=I18n.Get("Replay position in seconds", "57deaf3ddeb4")};
        void UpdateTime()
        {
            if(tracks.SelectedItem is not SubsonicRow row)return;
            time.Maximum=Math.Min(604800,row.DurationSeconds??604800);
            time.Value=Math.Min(time.Maximum,(decimal)SavedPosition(row)/1000);
        }
        tracks.SelectedIndexChanged+=(_,_)=>UpdateTime();UpdateTime();
        var ok=MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"),true);ok.DialogResult=DialogResult.OK;
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true};buttons.Controls.AddRange([new Label{Text="Position (s)",AutoSize=true},time,ok]);
        dialog.Controls.AddRange([tracks,buttons,new Label{Text=I18n.Get("Select current titles", "80de4b035f8e"),Dock=DockStyle.Top,AutoSize=true}]);dialog.AcceptButton=ok;
        if(dialog.ShowDialog(this)==DialogResult.OK&&tracks.SelectedIndex>=0)
            await Apply("save-queue",currentIndex:tracks.SelectedIndex,position:(long)(time.Value*1000),
                confirmation:I18n.Get("Replace the stored queue with the selected titles?", "850bfb6729a5"));
    }
    private void ShowCapabilities()
    {
        if(page==null)return;
        var known=page.Extensions??[];
        string description=known.Length==0?I18n.Get("The server reports the classic subsonic interface.", "777d1c5da93b"):
            string.Join(Environment.NewLine,known.Select(item=>item.Name+" · "+string.Join(", ",item.Versions)));
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Supported Music Server functions", "6c78b00bfd52"),new Size(570,400));
        dialog.Controls.Add(new RichTextBox{Dock=DockStyle.Fill,ReadOnly=true,DetectUrls=false,Text=description,AccessibleName=I18n.Get("Music Server Extensions", "b0ad944c7b89")});
        dialog.ShowDialog(this);
    }
    private async Task<SubsonicLyricsResult?> LoadLyrics()
    {
        if(page==null||SingleSelected() is not {} row||!Confirm(I18n.Get("The lyrics to “", "bfd511c417f7")+row.Title+I18n.Get("“Load from the music server?”", "d042f601181a")))return null;
        var result=await engine.ReadSubsonicLyrics(new(name,page.Revision,row.Key,route,true),lifetime.Token);
        if(IsDisposed||!Unlocked())return null;
        if(result.Tracks.Length==0){status.Text=I18n.Get("The music server does not provide lyrics.", "99c20861c2d3");return null;}
        return result;
    }
    private async Task PlayWithLyrics()
    {
        if(await LoadLyrics() is {} result)await PlayAt(0,result.Tracks);
    }
    private async Task ShowLyrics()
    {
        if(await LoadLyrics() is not {} result)return;
        using var dialog=new Form();ServicesWindow.Style(dialog,(I18n.Get("Lyrics ·", "98f7bdc9e567") + " ")+result.Title,new Size(650,500));
        var language=new ComboBox{Dock=DockStyle.Top,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Liedtextsprache"};
        foreach(var track in result.Tracks)language.Items.Add(track.Language+(track.Synchronized?(" " + I18n.Get("· synchronous", "503f3e972c94")):" · Text"));
        var text=new RichTextBox{Dock=DockStyle.Fill,ReadOnly=true,DetectUrls=false,AccessibleName=I18n.Get("Lyrics", "13e5930410eb")};
        language.SelectedIndexChanged+=(_,_)=>{
            if(language.SelectedIndex<0)return;
            var track=result.Tracks[language.SelectedIndex];
            text.Text=string.Join(Environment.NewLine,track.Lines.Select(line=>(line.StartMs is long time?
                "["+TimeSpan.FromMilliseconds(Math.Max(0,time+track.OffsetMs)).ToString(@"mm\:ss\.fff")+"] ":"")+line.Text));
        };
        dialog.Controls.AddRange([text,language]);language.SelectedIndex=0;dialog.ShowDialog(this);
    }
    private async Task AppendPlaylist()
    {
        if(page==null)return;
        // The target comes from the same selected server, separate from the
        // current song review. No user-supplied URLs or remote paths.
        var targets=await engine.BrowseSubsonic(new(name,route,"playlists",Limit:200,Confirm:true),lifetime.Token);
        if(IsDisposed||!Unlocked())return;
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Select the playlist", "88b80fcf349a"),new Size(470,420));
        var options=new ListBox{Dock=DockStyle.Fill,DisplayMember=nameof(SubsonicRow.Title),AccessibleName=I18n.Get("Destination rendering list", "e341a201af9d")};
        options.Items.AddRange(targets.Rows.Cast<object>().ToArray());
        var ok=MainWindow.Button(I18n.Get("Add", "cbb95cf02b7d"));ok.DialogResult=DialogResult.OK;
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true};buttons.Controls.Add(ok);
        dialog.Controls.AddRange([options,buttons]);dialog.AcceptButton=ok;
        if(dialog.ShowDialog(this)==DialogResult.OK&&options.SelectedItem is SubsonicRow target)
            await Apply("playlist-add",target:target.Id,confirmation:I18n.Get("Selection for ‘", "4bd988bafecc")+target.Title+I18n.Get("“Add it?”", "493f27c8a4b3"));
    }
    private void RefreshDownload()
    {
        if(IsDisposed||!Unlocked())return;
        var state=engine.SubsonicDownloadCurrent();
        transfer.Text=state.Id==null?"":(state.Name??"")+" · "+state.State+" · "+(state.Bytes/1048576d).ToString("N1")+" MiB"+
            (state.Total is long total?" / "+(total/1048576d).ToString("N1")+" MiB":"")+(state.Issue==null?"":" · "+state.Issue);
        stop.Enabled=state.State is "connecting" or "downloading";
        stop.Tag=state.Id;
    }
    private void StopDownload()
    {
        if(stop.Tag is string id&&Confirm(I18n.Get("Stop the music server download?", "171bb4020ca2")))engine.StopSubsonicDownload(new(id,true));
        RefreshDownload();
    }
}
