using MultiTunnelDL.Core;
using System.Net;
using System.Net.Sockets;

internal sealed class DaapLibraryWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Adapter)
    {public override string ToString()=>Adapter.Name+" · "+Adapter.Address;}
    private sealed record Selection(string? Id,string? Path,string Name,long Bytes);
    private sealed record TrackChoice(DaapLibraryTrack Track)
    {public override string ToString()=>Track.Title+(string.IsNullOrWhiteSpace(Track.Artist)?"":" · "+Track.Artist);}
    private readonly Engine engine;
    private readonly List<Selection> selected=[];
    private readonly ComboBox adapters=new(){Width=330,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="DAAP-Heimnetzadapter"};
    private readonly TextBox name=new(){Width=290,Text=I18n.Get("MultiTunnelDL Music Library", "acd7c1f2be71"),MaxLength=180,AccessibleName=I18n.Get("Library name", "7668833f2595")};
    private readonly TextBox peer=new(){Width=190,PlaceholderText=I18n.Get("Private Recipient IP", "cbd5a405a5cc"),AccessibleName=I18n.Get("DAAP receiver", "2bc2f6b41e4c")};
    private readonly NumericUpDown port=new(){Width=80,Minimum=0,Maximum=65535,Value=3689,AccessibleName=I18n.Get("DAAP port (0 automatic)", "71c4d84e1378")};
    private readonly NumericUpDown minutes=new(){Width=65,Minimum=1,Maximum=240,Value=60,AccessibleName=I18n.Get("Release time in minutes", "6833d37ca975")};
    private readonly CheckBox plaintext=new(){Text=I18n.Get("Allow unencrypted private connection", "139bdb817e8f"),AutoSize=true};
    private readonly CheckBox password=new(){Text=I18n.Get("Temporary password", "9e59d241bb4f"),Checked=true,AutoSize=true};
    private readonly CheckBox discovery=new(){Text=I18n.Get("Make DNS SD visible", "e30a172d5af6"),AutoSize=true};
    private readonly CheckBox metadata=new(){Text=I18n.Get("Stored media library data", "05e1c64d0b06"),Checked=true,AutoSize=true};
    private readonly CheckBox embedded=new(){Text=I18n.Get("Embedded Music Tags", "46754cb180a2"),AutoSize=true};
    private readonly CheckBox artwork=new(){Text=I18n.Get("Embedded covers", "79746c95bd0c"),AutoSize=true};
    private readonly CheckBox albums=new(){Text=I18n.Get("Album playlists", "80580ce454f3"),Checked=true,AutoSize=true};
    private readonly CheckBox artists=new(){Text=I18n.Get("Interpreter playlists", "e0f32776f565"),AutoSize=true};
    private readonly CheckBox roku=new(){Text="Roku SoundBridge (RSP)",AutoSize=true};
    private readonly CheckBox daap=new(){Text="DAAP",Checked=true,AutoSize=true};
    private readonly CheckBox mpd=new(){Text=I18n.Get("MPD music control", "3c3fb5393701"),AutoSize=true};
    private readonly CheckBox subsonic=new(){Text="Subsonic",AutoSize=true};
    private readonly CheckBox subsonicChanges=new(){Text=I18n.Get("Subsonic: Edit Lists, Favorites and Playback", "a1d35ee4a6d3"),AutoSize=true};
    private readonly CheckBox subsonicTranscode=new(){Text=I18n.Get("Subsonic: MP3/WAV and Time Position Offer", "fb940384fb28"),AutoSize=true};
    private readonly CheckBox subsonicLyrics=new(){Text=I18n.Get("Offering Embedded Lyrics", "9b220a9b296a"),AutoSize=true};
    private readonly CheckBox slimProto=new(){Text="Squeezebox (SlimProto/LMS)",AutoSize=true};
    private readonly CheckBox slimConvert=new(){Text=I18n.Get("SlimProto: MP3 and time position", "59224842cb94"),AutoSize=true};
    private readonly CheckBox lmsControl=new(){Text=I18n.Get("Allow LMS remote control", "5dadb7b31e17"),AutoSize=true};
    private readonly NumericUpDown slimPort=new(){Width=80,Minimum=0,Maximum=65535,Value=3483,AccessibleName="SlimProto-TCP-Port"};
    private readonly NumericUpDown mpdPort=new(){Width=80,Minimum=0,Maximum=65535,Value=6600,AccessibleName=I18n.Get("Separate MPD port (0 automatically)", "853ed1348e77")};
    private readonly ComboBox rokuAudio=new(){Width=180,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("RSP audio format", "1d6f8a7c17d8")};
    private readonly NumericUpDown rokuCache=new(){Width=76,Minimum=16,Maximum=512,Value=128,Increment=16,AccessibleName=I18n.Get("Common audio buffer in MiB", "1b0a2f263242")};
    private readonly TextBox address=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("DAAP server address", "25b9fdb4d266")};
    private readonly ListView tracks=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=true,HideSelection=false,AccessibleName=I18n.Get("Released music titles", "a6602506f654")};
    private readonly ListView lists=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("DAAP playlists", "2d6d7f0c7d5e")};
    private readonly Label status=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("DAAP library status", "adb5dbfd1784")};
    private readonly Button addFiles=MainWindow.Button(I18n.Get("Audio files …", "d20a696dacb8")),addJobs=MainWindow.Button(I18n.Get("From download history …", "2d5c6a747ac5")),
        remove=MainWindow.Button(I18n.Get("Remove selected", "6cf3c2bfc54c")),start=MainWindow.Button(I18n.Get("Release …", "91564992256f"),true),stop=MainWindow.Button(I18n.Get("End of release", "5fe2681d3307")),
        credentials=MainWindow.Button(I18n.Get("Access data …", "4195844a6497"));
    private readonly Button newPlaylist=MainWindow.Button(I18n.Get("New list …", "5e6aebeab0a0")),editPlaylist=MainWindow.Button(I18n.Get("Edit …", "92b34c61f484")),
        removePlaylist=MainWindow.Button(I18n.Get("Remove", "3828375a2d45"));
    private readonly Button mpdQueue=MainWindow.Button(I18n.Get("MPD queue …", "c784d1687441"));
    private readonly Button slimQueue=MainWindow.Button(I18n.Get("Squeezebox queue …", "2c92c0a33149"));
    private readonly System.Windows.Forms.Timer timer=new(){Interval=500};
    private readonly CancellationTokenSource work=new();
    private string? active;
    private uint lastRevision;
    private bool busy;

    internal DaapLibraryWindow(Engine engine,WindowsDirectEndpoint? endpoint=null)
    {
        this.engine=engine;
        ServicesWindow.Style(this,I18n.Get("Release Music Library", "bc2486cbc95a"),new Size(1030,670));
        MinimumSize=new Size(680,470);FormBorderStyle=FormBorderStyle.Sizable;
        var top=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=2,RowCount=8,Padding=new Padding(8)};
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,145));top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        ServicesWindow.Row(top,I18n.Get("Library", "70862cdee3da"),name,0);
        foreach(var adapter in Engine.DeviceLinkAdapters().Where(item=>IPAddress.TryParse(item.Address,out var ip)&&ip.AddressFamily==AddressFamily.InterNetwork))
            adapters.Items.Add(new AdapterChoice(adapter));
        if(adapters.Items.Count>0)adapters.SelectedIndex=0;
        if(endpoint!=null)
        {
            peer.Text=endpoint.Peer;
            var match=adapters.Items.Cast<AdapterChoice>().FirstOrDefault(item=>item.Adapter.Id==endpoint.AdapterId&&item.Adapter.Address==endpoint.Adapter);
            if(match!=null)adapters.SelectedItem=match;
        }
        ServicesWindow.Row(top,I18n.Get("Private recipient", "8123bf02ea4b"),Bar(adapters,peer,port,new Label{Text="Port",AutoSize=true}),1);
        ServicesWindow.Row(top,I18n.Get("Share", "3c540fe0d6fe"),Bar(minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true},plaintext,password,discovery),2);
        ServicesWindow.Row(top,I18n.Get("Music data", "fe0d90f099a9"),Bar(metadata,embedded,artwork,albums,artists,subsonicLyrics),3);
        ServicesWindow.Row(top,I18n.Get("Protocols", "b4026e97bc84"),Bar(daap,roku,mpd,mpdPort,new Label{Text="MPD-Port",AutoSize=true},subsonic,subsonicChanges),4);
        rokuAudio.Items.AddRange(["Originalaudio",I18n.Get("Automatically compatible", "7fe1abfd0942"),"WAV (PCM 44,1 kHz)","MP3 (192 kbit/s)"]);
        rokuAudio.SelectedIndex=0;
        ServicesWindow.Row(top,I18n.Get("Audio conversion", "0bf078c13966"),Bar(rokuAudio,subsonicTranscode,rokuCache,new Label{Text=I18n.Get("MiB intermediate storage", "8b363f650b47"),AutoSize=true}),5);
        ServicesWindow.Row(top,"Squeezebox",Bar(slimProto,slimPort,new Label{Text="SlimProto-Port",AutoSize=true},slimConvert,lmsControl),6);
        ServicesWindow.Row(top,I18n.Get("Server address", "b155d50fef74"),address,7);
        var actions=Bar(addFiles,addJobs,remove,start,stop,credentials,mpdQueue,slimQueue);actions.Dock=DockStyle.Top;actions.Padding=new Padding(8);
        tracks.Columns.Add(I18n.Get("Title", "abcafc82daaf"),260);tracks.Columns.Add("Interpret",150);tracks.Columns.Add("Album",150);
        tracks.Columns.Add("Format",85);tracks.Columns.Add(I18n.Get("Size", "aedc3f80989a"),95);
        lists.Columns.Add("Wiedergabeliste",180);lists.Columns.Add(I18n.Get("Title", "abcafc82daaf"),60);lists.Columns.Add("Art",95);
        var split=new SplitContainer{Dock=DockStyle.Fill,Orientation=Orientation.Vertical,Size=new Size(990,430),
            Panel1MinSize=340,Panel2MinSize=150,SplitterDistance=690};
        split.Panel1.Controls.Add(tracks);
        var playlistActions=Bar(newPlaylist,editPlaylist,removePlaylist);playlistActions.Dock=DockStyle.Bottom;
        split.Panel2.Controls.AddRange([lists,playlistActions]);
        var bottom=new Panel{Dock=DockStyle.Bottom,Height=44,Padding=new Padding(8)};bottom.Controls.Add(status);
        Controls.AddRange([split,bottom,actions,top]);
        addFiles.Click+=async(_,_)=>await Run(async ()=>await Add(ChooseFiles()).ConfigureAwait(true));
        addJobs.Click+=async(_,_)=>await Run(async ()=>await Add(ChooseJobs()).ConfigureAwait(true));
        remove.Click+=async(_,_)=>await Run(Remove);
        start.Click+=async(_,_)=>await Run(Start);stop.Click+=async(_,_)=>await Run(Stop);
        credentials.Click+=(_,_)=>ShowPassword();
        mpdQueue.Click+=(_,_)=>{if(active!=null)new MpdQueueWindow(engine,active).Show(this);};
        slimQueue.Click+=(_,_)=>{if(active!=null)new SlimLibraryQueueWindow(engine,active).Show(this);};
        newPlaylist.Click+=async(_,_)=>await Run(()=>EditPlaylist(false));
        editPlaylist.Click+=async(_,_)=>await Run(()=>EditPlaylist(true));
        removePlaylist.Click+=async(_,_)=>await Run(RemovePlaylist);
        lists.SelectedIndexChanged+=(_,_)=>PlaylistButtons();
        plaintext.CheckedChanged+=(_,_)=>RefreshStatus();
        mpd.CheckedChanged+=(_,_)=>RefreshStatus();
        daap.CheckedChanged+=(_,_)=>RefreshStatus();
        roku.CheckedChanged+=(_,_)=>RefreshStatus();
        subsonic.CheckedChanged+=(_,_)=>{if(!subsonic.Checked)subsonicChanges.Checked=subsonicTranscode.Checked=subsonicLyrics.Checked=false;RefreshStatus();};
        subsonicTranscode.CheckedChanged+=(_,_)=>RefreshStatus();
        slimProto.CheckedChanged+=(_,_)=>{
            if(!slimProto.Checked)slimConvert.Checked=lmsControl.Checked=false;
            else if(port.Value==3689)port.Value=9000;
            RefreshStatus();
        };
        slimConvert.CheckedChanged+=(_,_)=>RefreshStatus();
        timer.Tick+=(_,_)=>RefreshStatus();timer.Start();
        FormClosing+=(_,_)=>work.Cancel();FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();work.Dispose();};
        RenderSelection();RefreshStatus();
    }
    private static FlowLayoutPanel Bar(params Control[] controls)
    {
        var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        panel.Controls.AddRange(controls);return panel;
    }
    private static bool Audio(string path)=>TheaterMediaFiles.Supported(path)&&TheaterMediaFiles.Mime(path).StartsWith("audio/",StringComparison.Ordinal);
    private Selection[] ChooseFiles()
    {
        using var dialog=new OpenFileDialog{Title=I18n.Get("Select audio files", "2fb2be0078e2"),Multiselect=true,CheckFileExists=true,RestoreDirectory=true,
            Filter="Audio files|*.mp3;*.aac;*.m4a;*.m4b;*.flac;*.ogg;*.opus;*.wav;*.aif;*.aiff;*.wma"};
        if(dialog.ShowDialog(this)!=DialogResult.OK)return [];
        return dialog.FileNames.Take(32).Select(path=>
        {
            using var file=LocalShareFiles.Open(path,true);
            if(!Audio(file.Name))throw new FormatException(I18n.Get("Select only audio files.", "264424f66ba5"));
            return new Selection(null,file.Name,Path.GetFileName(file.Name),file.Length);
        }).ToArray();
    }
    private Selection[] ChooseJobs()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Select finished audio downloads", "74cb9462e216"),new Size(700,460));
        var list=new ListView{Dock=DockStyle.Fill,CheckBoxes=true,View=View.Details,AccessibleName=I18n.Get("Ready audio downloads", "ff171d058fe9")};
        list.Columns.Add(I18n.Get("File", "e9028a569297"),470);list.Columns.Add(I18n.Get("Size", "aedc3f80989a"),130);
        foreach(var job in engine.Snapshot().Jobs.Where(item=>item.Status=="Finished"&&File.Exists(item.File)&&Audio(item.File)).Take(2000))
            list.Items.Add(new ListViewItem([Path.GetFileName(job.File),TheaterMediaOptionsWindow.Bytes(job.Bytes)])
            {Tag=new Selection(job.Id,null,Path.GetFileName(job.File),job.Bytes)});
        var ok=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);ok.Dock=DockStyle.Bottom;ok.DialogResult=DialogResult.OK;
        dialog.Controls.AddRange([list,ok]);dialog.AcceptButton=ok;
        return dialog.ShowDialog(this)==DialogResult.OK?list.CheckedItems.Cast<ListViewItem>().Select(item=>(Selection)item.Tag!).Take(32).ToArray():[];
    }
    private async Task Add(Selection[] additions)
    {
        if(additions.Length==0)return;
        if(active!=null)
        {
            await Change(new(active,additions.Select(item=>item.Id).OfType<string>().ToArray(),
                additions.Select(item=>item.Path).OfType<string>().ToArray())).ConfigureAwait(true);
            return;
        }
        foreach(var item in additions)
            if(selected.Count<32&&!selected.Any(old=>item.Id!=null?old.Id==item.Id:
                string.Equals(old.Path,item.Path,StringComparison.OrdinalIgnoreCase)))selected.Add(item);
        RenderSelection();
    }
    private async Task Remove()
    {
        if(active!=null)
        {
            var ids=tracks.SelectedItems.Cast<ListViewItem>().Select(item=>item.Tag).OfType<DaapLibraryTrack>().Select(item=>item.Id).ToArray();
            if(ids.Length>0)await Change(new(active,RemoveIds:ids)).ConfigureAwait(true);
            return;
        }
        foreach(var item in tracks.SelectedItems.Cast<ListViewItem>().ToArray())
            if(item.Tag is Selection selection)selected.Remove(selection);
        RenderSelection();
    }
    private async Task Change(DaapLibraryChangeRequest request)
    {
        var review=engine.PreviewDaapLibraryChange(request);
        string additions=string.Join("\n",review.Add.Select(item=>item.Title));
        var current=engine.DaapLibraryCatalogCurrent();
        string removals=string.Join("\n",current.Tracks.Where(item=>review.Remove.Contains(item.Id)).Select(item=>item.Title));
        if(MessageBox.Show(this,(additions.Length==0?"":(I18n.Get("Add:", "fb2f69b6229b") + "\n")+additions+"\n\n")+
            (removals.Length==0?"":(I18n.Get("Withdraw release:", "011f9cb05fa8") + "\n")+removals+"\n\n")+(I18n.Get("Amendment for", "5cf1475a5eb9") + " ")+review.Result.Length+(" " + I18n.Get("Take title?", "d6de25663db3")),
            "DAAP Music Library",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        var result=await engine.ApplyDaapLibraryChange(request with{Revision=review.Revision,Confirm=true},work.Token).ConfigureAwait(true);
        if(!IsDisposed)RenderCatalog(result);
    }
    private async Task Start()
    {
        if(adapters.SelectedItem is not AdapterChoice choice)throw new FormatException(I18n.Get("Select a private IPv4 adapter.", "493c3eb4e94c"));
        var request=new DaapLibraryRequest(name.Text,choice.Adapter.Address,peer.Text.Trim(),selected.Select(item=>item.Id).OfType<string>().ToArray(),
            selected.Select(item=>item.Path).OfType<string>().ToArray(),(int)port.Value,(int)minutes.Value,discovery.Checked,password.Checked,
            plaintext.Checked,metadata.Checked,embedded.Checked,artwork.Checked,albums.Checked,artists.Checked,choice.Adapter.Id,
            RokuLibrary:roku.Checked,DaapEnabled:daap.Checked,MpdEnabled:mpd.Checked,MpdPort:(int)mpdPort.Value,
            RokuAudioProfile:rokuAudio.SelectedIndex switch{1=>"auto",2=>"wav",3=>"mp3",_=>"original"},RokuCacheMiB:(int)rokuCache.Value,
            SubsonicEnabled:subsonic.Checked,SubsonicChanges:subsonic.Checked&&subsonicChanges.Checked,
            SubsonicTranscode:subsonic.Checked&&subsonicTranscode.Checked,SlimProtoEnabled:slimProto.Checked,
            SlimProtoPort:(int)slimPort.Value,SlimProtoTranscode:slimProto.Checked&&slimConvert.Checked,LmsControl:slimProto.Checked&&lmsControl.Checked,
            SubsonicLyrics:subsonic.Checked&&subsonicLyrics.Checked);
        var review=engine.PreviewDaapLibrary(request);
        string text=$"{review.Tracks.Length} Title for {review.Receiver} To release?\n"+
            (review.RequirePassword?(I18n.Get("A temporary password protects the login.", "64a8364fe25b") + " "):(I18n.Get("The registration does not require a password.", "ca813b064793") + " "))+(I18n.Get("The selected protocols use an unencrypted private connection.", "77e5286f860d") + "\n\n")+
            string.Join("\n",review.Tracks.Select(item=>item.Title))+
            (review.IncludeEmbeddedTags?("\n\n" + I18n.Get("Before release start, supported embedded music tags are read locally.", "a4267e6cb98d")):"")+
            (review.RokuLibrary?("\n\n" + I18n.Get("Roku SoundBridge (RSP) is activated.", "c035b712e32a"))+
                (review.RokuAudioProfile!="original"?$" Local audio conversion is used up to {review.RokuCacheMiB} MiB temporary storage.":""):"")+
            (review.MpdEnabled?("\n\n" + I18n.Get("The selected recipient may place the shared tracks in the local MPD queue and control their playback and volume.", "e93b5b8cf5c9")):"")+
            (review.SubsonicEnabled?("\n\n" + I18n.Get("Subsonic is accessible with the username mtdl.", "6a4cb5d82cd2"))+
                (review.SubsonicChanges?(" " + I18n.Get("The recipient may change the temporary lists, favorites, reviews, bookmarks and playback status.", "f14d4d452993")):"")+
                (review.SubsonicTranscode?$" For MP3 / WAV conversion and time positions, up to {review.RokuCacheMiB} MiB common buffer memory is available.":"")+
                (review.SubsonicLyrics?(" " + I18n.Get("The embedded lyrics of the selected files can also be read.", "52d6b7bc317f")):""):"")+
            (review.SlimProtoEnabled?("\n\n" + I18n.Get("Squeezebox: A player on the selected private IP is allowed to connect, and the first player's device identifier remains bound for this release.", "8d6bf29fe382"))+
                (review.LmsControl?(" " + I18n.Get("The receiver may also control the playback and queue via LMS.", "4d3cb130688a")):"")+
                (review.SlimProtoTranscode?$" MP3 conversion uses the common buffer until {review.RokuCacheMiB} MiB.":""):"");
        if(MessageBox.Show(this,text,"Music Library",MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        var result=await engine.StartDaapLibrary(request with{Revision=review.Revision,Confirm=true},work.Token).ConfigureAwait(true);
        active=result.Id;lastRevision=0;
    }
    private async Task Stop()
    {
        if(active==null||MessageBox.Show(this,"Ending the music release and its ongoing connections?",
            "DAAP Music Library",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        await engine.StopDaapLibrary(new(active,true),work.Token).ConfigureAwait(true);
        active=null;lastRevision=0;RenderSelection();
    }
    private void PlaylistButtons()
    {
        bool running=active!=null&&!busy;
        newPlaylist.Enabled=running;
        editPlaylist.Enabled=removePlaylist.Enabled=running&&lists.SelectedItems.Count==1&&
            lists.SelectedItems[0].Tag is DaapLibraryPlaylist {Manual:true};
    }
    private async Task EditPlaylist(bool existing)
    {
        if(active==null)return;
        var library=engine.DaapLibraryCatalogCurrent();
        DaapLibraryPlaylist? playlist=existing&&lists.SelectedItems.Count==1?lists.SelectedItems[0].Tag as DaapLibraryPlaylist:null;
        if(existing&&playlist is not {Manual:true})return;
        uint[] initial=playlist?.Tracks??tracks.SelectedItems.Cast<ListViewItem>().Select(item=>item.Tag).OfType<DaapLibraryTrack>().Select(item=>item.Id).ToArray();
        using var dialog=new Form();ServicesWindow.Style(dialog,existing?I18n.Get("Processing the playlist", "a0f2d4c69545"):I18n.Get("New playlist", "aae31e2e51c1"),new Size(720,480));
        var label=new TextBox{Dock=DockStyle.Top,PlaceholderText=I18n.Get("Name of the reproduction list", "1701fed454ce"),MaxLength=180,Text=playlist?.Name??"",
            AccessibleName=I18n.Get("Name of the reproduction list", "1701fed454ce")};
        var available=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=380,AccessibleName=I18n.Get("Selecting Shared Titles", "fe0b73f2c5b9")};
        foreach(var item in library.Tracks)available.Items.Add(new TrackChoice(item));
        if(available.Items.Count>0)available.SelectedIndex=0;
        var ordered=new ListBox{Dock=DockStyle.Fill,AccessibleName=I18n.Get("Title order of the reproduction list", "31c98e4f00b7")};
        foreach(uint id in initial)
            if(library.Tracks.FirstOrDefault(item=>item.Id==id) is {} track)ordered.Items.Add(new TrackChoice(track));
        var add=MainWindow.Button(I18n.Get("Add", "cbb95cf02b7d"));var remove=MainWindow.Button(I18n.Get("Remove", "3828375a2d45"));var up=MainWindow.Button(I18n.Get("Up", "ed16527abbf5"));var down=MainWindow.Button(I18n.Get("Downwards", "54245735eed0"));
        var accept=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);accept.DialogResult=DialogResult.OK;accept.Enabled=label.Text.Trim().Length>0;
        var cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));cancel.DialogResult=DialogResult.Cancel;
        label.TextChanged+=(_,_)=>accept.Enabled=label.Text.Trim().Length>0;
        add.Click+=(_,_)=>{
            if(available.SelectedItem is TrackChoice item&&!ordered.Items.Cast<TrackChoice>().Any(track=>track.Track.Id==item.Track.Id))
            {ordered.Items.Add(item);ordered.SelectedIndex=ordered.Items.Count-1;}
        };
        remove.Click+=(_,_)=>{if(ordered.SelectedIndex>=0)ordered.Items.RemoveAt(ordered.SelectedIndex);};
        void Move(int offset)
        {
            int current=ordered.SelectedIndex,next=current+offset;
            if(current<0||next<0||next>=ordered.Items.Count)return;
            var item=ordered.Items[current];ordered.Items.RemoveAt(current);ordered.Items.Insert(next,item);ordered.SelectedIndex=next;
        }
        up.Click+=(_,_)=>Move(-1);down.Click+=(_,_)=>Move(1);
        var buttons=Bar(remove,up,down,accept,cancel);buttons.Dock=DockStyle.Bottom;
        var selection=Bar(available,add);selection.Dock=DockStyle.Top;
        dialog.Controls.AddRange([ordered,buttons,selection,label]);dialog.AcceptButton=accept;dialog.CancelButton=cancel;
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        var request=new DaapPlaylistRequest(active,label.Text.Trim(),ordered.Items.Cast<TrackChoice>().Select(item=>item.Track.Id).ToArray(),playlist?.Id);
        await ApplyPlaylist(request).ConfigureAwait(true);
    }
    private async Task RemovePlaylist()
    {
        if(active==null||lists.SelectedItems.Count!=1||lists.SelectedItems[0].Tag is not DaapLibraryPlaylist{Manual:true} playlist)return;
        await ApplyPlaylist(new(active,PlaylistId:playlist.Id,Remove:true)).ConfigureAwait(true);
    }
    private async Task ApplyPlaylist(DaapPlaylistRequest request)
    {
        var review=engine.PreviewDaapPlaylist(request);var library=engine.DaapLibraryCatalogCurrent();
        string titles=string.Join("\n",review.Tracks.Select(id=>library.Tracks.FirstOrDefault(item=>item.Id==id)?.Title??id.ToString()));
        string question=review.Remove?I18n.Get("The reproduction list ‘", "24c1dae0d365")+review.Name+I18n.Get("‘Remove?’", "33d13a5c66d8"):
            "Wiedergabeliste „"+review.Name+(I18n.Get("‘ with", "c1e47c5b10ea") + " ")+review.Tracks.Length+(" " + I18n.Get("Release titles?", "c3257b643473") + "\n\n")+titles;
        if(MessageBox.Show(this,question,"DAAP-Wiedergabeliste",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        var result=await engine.ApplyDaapPlaylist(request with{Revision=review.Revision,Confirm=true},work.Token).ConfigureAwait(true);
        if(!IsDisposed)RenderCatalog(result);
    }
    private void ShowPassword()
    {
        if(busy||active==null||LocalSessionGuard.Covered||LocalUsers.Locked)return;
        try
        {
            var value=engine.DaapLibraryCredentials(new(active,true));
            using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Temporary library access data", "29fe899689d9"),new Size(640,236));
            var rows=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,AutoSize=true,Padding=new Padding(12)};
            rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));rows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var fields=new List<TextBox>();
            void AddCredential(string name,string? secret)
            {
                if(secret==null)return;
                int row=rows.RowCount;rows.RowCount+=2;
                rows.Controls.Add(new Label{Text=name,AutoSize=true},0,row);
                var input=new TextBox{ReadOnly=true,Dock=DockStyle.Fill,Text=secret,AccessibleName=name};
                fields.Add(input);rows.Controls.Add(input,0,row+1);
                var copy=MainWindow.Button(I18n.Get("Copy", "472050b730a6"));copy.AccessibleName=name+" kopieren";
                copy.Click+=(_,_)=>{if(!LocalSessionGuard.Covered&&!LocalUsers.Locked&&input.Text.Length>0)Clipboard.SetText(input.Text);};
                rows.Controls.Add(copy,1,row+1);
            }
            AddCredential(I18n.Get("Library password (Subsonic/LMS: user mtdl)", "7a3f28359a58"),value.Password);
            AddCredential(I18n.Get("Subsonic API Keys", "04b3730f7598"),value.SubsonicApiKey);
            rows.Controls.Add(new Label{Text=I18n.Get("The access data shall be valid until the end of this release.", "8c683dccfea9"),AutoSize=true},0,rows.RowCount++);
            dialog.Controls.Add(rows);
            using var poll=new System.Windows.Forms.Timer{Interval=250};
            poll.Tick+=(_,_)=>{
                try
                {
                    if(!LocalSessionGuard.Covered&&!LocalUsers.Locked&&engine.DaapLibraryCurrent() is {State:"active"} current&&current.Id==value.Id)return;
                }
                catch(Exception error)when(error is not OutOfMemoryException){}
                foreach(var input in fields)input.Clear();dialog.Close();
            };
            poll.Start();dialog.ShowDialog(this);poll.Stop();foreach(var input in fields)input.Clear();
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    private void RenderSelection()
    {
        tracks.Items.Clear();lists.Items.Clear();
        foreach(var item in selected)tracks.Items.Add(new ListViewItem([item.Name,"","",Path.GetExtension(item.Name).TrimStart('.'),
            TheaterMediaOptionsWindow.Bytes(item.Bytes)]){Tag=item});
    }
    private void RenderCatalog(DaapLibraryCatalog catalog)
    {
        tracks.Items.Clear();lists.Items.Clear();
        foreach(var item in catalog.Tracks)tracks.Items.Add(new ListViewItem([item.Title,item.Artist??"",item.Album??"",item.Format,
            TheaterMediaOptionsWindow.Bytes(item.Bytes)]){Tag=item});
        foreach(var list in catalog.Playlists)lists.Items.Add(new ListViewItem([list.Name,list.Tracks.Length.ToString(),
            list.Manual?I18n.Get("Own list", "ec4807ee10bb"):I18n.Get("Automatic", "4c2a3993c15d")]){Tag=list});
        lastRevision=catalog.Revision;
    }
    private async Task Run(Func<Task> action)
    {
        if(busy||LocalSessionGuard.Covered||LocalUsers.Locked)return;
        busy=true;start.Enabled=stop.Enabled=remove.Enabled=addFiles.Enabled=addJobs.Enabled=credentials.Enabled=false;PlaylistButtons();
        try{await action();}
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            if(!IsDisposed&&error is not OperationCanceledException)
                MessageBox.Show(this,I18n.Display(error.Message),I18n.Get("DAAP Music Library", "ac96d5325c5f"),MessageBoxButtons.OK,MessageBoxIcon.Information);
        }
        finally{busy=false;if(!IsDisposed)RefreshStatus();}
    }
    private void RefreshStatus()
    {
        if(IsDisposed||busy||LocalSessionGuard.Covered||LocalUsers.Locked)return;
        try
        {
            var current=engine.DaapLibraryCurrent();string? previous=active;
            active=current.State=="active"?current.Id:null;
            bool running=active!=null;
            start.Enabled=!running&&plaintext.Checked&&(daap.Checked||roku.Checked||mpd.Checked||subsonic.Checked||slimProto.Checked);stop.Enabled=running;credentials.Enabled=running&&current.PasswordRequired;
            mpdQueue.Enabled=running&&current.MpdAddress!=null;
            slimQueue.Enabled=running&&current.SlimProto!=null;
            addFiles.Enabled=addJobs.Enabled=remove.Enabled=true;
            name.Enabled=adapters.Enabled=peer.Enabled=port.Enabled=minutes.Enabled=plaintext.Enabled=password.Enabled=discovery.Enabled=
                metadata.Enabled=embedded.Enabled=artwork.Enabled=albums.Enabled=artists.Enabled=roku.Enabled=daap.Enabled=mpd.Enabled=subsonic.Enabled=slimProto.Enabled=!running;
            subsonicChanges.Enabled=subsonicTranscode.Enabled=subsonicLyrics.Enabled=!running&&subsonic.Checked;
            slimConvert.Enabled=lmsControl.Enabled=slimPort.Enabled=!running&&slimProto.Checked;
            port.Enabled=!running&&(daap.Checked||roku.Checked||subsonic.Checked||slimProto.Checked);mpdPort.Enabled=!running&&mpd.Checked;
            rokuAudio.Enabled=!running&&roku.Checked;rokuCache.Enabled=!running&&(roku.Checked||subsonic.Checked&&subsonicTranscode.Checked||slimProto.Checked&&slimConvert.Checked);
            address.Text=string.Join("  ·  ",new[]{current.Url,current.MpdAddress==null?null:"MPD "+current.MpdAddress,
                current.SubsonicEnabled?I18n.Get("Subsonic user mtdl", "dd1e1d47dd2c"):null,current.SlimProto is {} slim?$"SlimProto TCP {slim.Port}":null}.OfType<string>());
            if(running&&(previous!=active||lastRevision!=current.Revision))RenderCatalog(engine.DaapLibraryCatalogCurrent());
            else if(!running&&previous!=null){lastRevision=0;RenderSelection();}
            PlaylistButtons();
            if(running)status.Text=string.Join(" + ",new[]{current.DaapEnabled?"DAAP":null,current.RokuLibrary?"RSP":null,current.Mpd!=null?"MPD":null,
                current.SubsonicEnabled?"Subsonic":null,current.SlimProto!=null?"Squeezebox":null}.OfType<string>())+
                $" · {current.Tracks} Title · {current.Playlists} Listen · {current.Sessions} Meetings · "+
                TheaterMediaOptionsWindow.Bytes(current.Transferred)+(" " + I18n.Get("Transferred ·", "e341aa3c0308") + " ")+(current.Discovery switch
                {"announced"=>I18n.Get("Visible in the home network", "c8b115ee8498"),"unavailable"=>I18n.Get("Device detection not available", "21e87fc52afb"),"starting"=>I18n.Get("Device detection starts", "00889c6b0b7b"),_=>I18n.Get("Private release", "0f0d51e3b925")})+
                (current.RokuLibrary?$" · {current.RokuStreams} RSP-Streams · {current.RokuRequests} RSP requests"+
                    (current.RokuAudioProfile!="original"?$" · {current.RokuConversions} Konvertierungen · {TheaterMediaOptionsWindow.Bytes(current.RokuCachedBytes)} Puffer"+
                    (current.RokuConversionFailures>0?$" · {current.RokuConversionFailures} {I18n.Get("Failed", "3004002a782a")}":""):""):"")+
                (current.SubsonicEnabled?$" · {current.SubsonicStreams} Subsonic-Streams · {current.SubsonicRequests} Requests"+
                    (current.SubsonicTranscode?$" · {current.SubsonicConversions} Konvertierungen"+
                        (current.SubsonicConversionFailures>0?$" · {current.SubsonicConversionFailures} {I18n.Get("Failed", "3004002a782a")}":""):"")+
                    (current.SubsonicLyrics?$" · {current.SubsonicLyricsTracks} Title with lyrics":""):"")+
                (current.EmbeddedTagsRequested?$" · Music tags {current.EmbeddedFilesInspected}/{current.Tracks} gelesen":"")+
                (current.Mpd is {} music?$" · MPD {music.QueueLength} in queue · {music.State switch {"play"=>I18n.Get("Playback", "033e8fc05dca"),"pause"=>"Pause","stop"=>"Stopped",_=>"Ended"}} · {music.PositionMs/1000} s": "")+
                (current.SlimProto is {} player?$" · {player.PlayerName??I18n.Get("Waiting for Squeezebox", "0f232f8be464")} · {player.QueueLength} Title": "");
            else status.Text=previous!=null?I18n.Get("Release ended", "f9d1f6a6dbcd"):I18n.Get("Ready", "8d4d4830b4da");
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
}
