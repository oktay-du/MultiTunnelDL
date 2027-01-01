using MultiTunnelDL.Core;

internal sealed class SlimLibraryQueueWindow:Form
{
    private readonly Engine engine;
    private readonly string library;
    private readonly ListView catalog=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=true,HideSelection=false,AccessibleName=I18n.Get("Shared Squeezebox Music", "07d7e1422d72")};
    private readonly ListView queue=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,HideSelection=false,AccessibleName=I18n.Get("Squeezebox queue", "b9ef896dd351")};
    private readonly Label status=new(){Dock=DockStyle.Fill,AutoEllipsis=true,AccessibleName=I18n.Get("Status of the Squeezebox player", "b8661aaff946")};
    private readonly NumericUpDown volume=new(){Width=65,Minimum=0,Maximum=100,AccessibleName=I18n.Get("Volume in %", "1df917a7f14a")};
    private readonly NumericUpDown seek=new(){Width=80,Minimum=0,Maximum=86400,AccessibleName=I18n.Get("Replay position in seconds", "57deaf3ddeb4")};
    private readonly NumericUpDown sleep=new(){Width=65,Minimum=0,Maximum=1440,AccessibleName=I18n.Get("Sleep timers in minutes", "34b2f8255597")};
    private readonly Button add=MainWindow.Button(I18n.Get("Single row", "2aa15464e69e")),insert=MainWindow.Button(I18n.Get("Next up", "7d75c06611d6")),replace=MainWindow.Button(I18n.Get("Selection of Play", "877575f60aa7")),
        remove=MainWindow.Button(I18n.Get("Remove", "3828375a2d45")),up=MainWindow.Button(I18n.Get("Up", "ed16527abbf5")),down=MainWindow.Button(I18n.Get("Downwards", "54245735eed0")),clear=MainWindow.Button(I18n.Get("Empty", "9de63c78485e")),
        play=MainWindow.Button(I18n.Get("Playback", "033e8fc05dca"),true),pause=MainWindow.Button("Pause"),stop=MainWindow.Button(I18n.Get("Stop", "268829685bf7")),
        previous=MainWindow.Button(I18n.Get("Back", "548611ce58f7")),next=MainWindow.Button(I18n.Get("Next", "1e14bdf34c3b")),setVolume=MainWindow.Button(I18n.Get("Setting the volume", "10080eb2e891")),
        setSeek=MainWindow.Button(I18n.Get("Jumping", "4fc62f8d0f77")),mute=MainWindow.Button(I18n.Get("Silent", "d9b25d566f67")),repeat=MainWindow.Button(I18n.Get("Retry", "e0ef009b5456")),
        shuffle=MainWindow.Button(I18n.Get("Random", "2aaf3b70b742")),power=MainWindow.Button(I18n.Get("On/off", "fdb2f9e7fcfd")),setSleep=MainWindow.Button(I18n.Get("Setting sleep timers", "fde7fa0c0469"));
    private readonly System.Windows.Forms.Timer timer=new(){Interval=400};
    private readonly CancellationTokenSource work=new();
    private SlimLibraryQueue? latest;
    private uint lastCatalog;
    private int lastQueue=-1;
    private bool refreshing,busy;

    internal SlimLibraryQueueWindow(Engine engine,string library)
    {
        this.engine=engine;this.library=library;
        ServicesWindow.Style(this,I18n.Get("Squeezebox music control", "c43d4f404928"),new Size(1100,610));
        MinimumSize=new Size(700,450);FormBorderStyle=FormBorderStyle.Sizable;
        catalog.Columns.Add(I18n.Get("Title", "abcafc82daaf"),205);catalog.Columns.Add("Interpret",145);catalog.Columns.Add("Album",145);
        queue.Columns.Add("Position",68);queue.Columns.Add(I18n.Get("Title", "abcafc82daaf"),200);queue.Columns.Add("Interpret",140);queue.Columns.Add("Status",90);
        var split=new SplitContainer{Dock=DockStyle.Fill,Orientation=Orientation.Vertical,Size=new(1060,370),
            Panel1MinSize=235,Panel2MinSize=235,SplitterDistance=510};
        split.Panel1.Controls.Add(catalog);split.Panel1.Controls.Add(Bar(DockStyle.Bottom,add,insert,replace));
        split.Panel2.Controls.Add(queue);split.Panel2.Controls.Add(Bar(DockStyle.Bottom,up,down,remove,clear));
        var controls=Bar(DockStyle.Top,previous,play,pause,stop,next,seek,setSeek,volume,setVolume);
        var options=Bar(DockStyle.Top,power,mute,repeat,shuffle,sleep,setSleep);
        var footer=new Panel{Dock=DockStyle.Bottom,Height=42,Padding=new Padding(8)};footer.Controls.Add(status);
        Controls.AddRange([split,footer,options,controls]);
        add.Click+=async(_,_)=>await Change("add",tracks:SelectedTracks());
        insert.Click+=async(_,_)=>await Change("insert",tracks:SelectedTracks());
        replace.Click+=async(_,_)=>await Change("replace",tracks:SelectedTracks());
        remove.Click+=async(_,_)=>await Change("remove",index:SelectedSong()?.Index);
        up.Click+=async(_,_)=>await MoveQueueEntry(-1);down.Click+=async(_,_)=>await MoveQueueEntry(1);
        clear.Click+=async(_,_)=>await Change("clear");
        play.Click+=async(_,_)=>await Change("play",index:SelectedSong()?.Index);
        pause.Click+=async(_,_)=>await Change(latest?.Status.State=="paused"?"resume":"pause");
        stop.Click+=async(_,_)=>await Change("stop");previous.Click+=async(_,_)=>await Change("previous");next.Click+=async(_,_)=>await Change("next");
        setVolume.Click+=async(_,_)=>await Change("volume",level:(int)volume.Value);
        setSeek.Click+=async(_,_)=>await Change("seek",seconds:(int)seek.Value);
        mute.Click+=async(_,_)=>await Change("mute",enabled:latest?.Status.Muted!=true);
        power.Click+=async(_,_)=>await Change("power",enabled:latest?.Status.Powered!=true);
        repeat.Click+=async(_,_)=>await Change("repeat",mode:((latest?.Status.Repeat??0)+1)%3);
        shuffle.Click+=async(_,_)=>await Change("shuffle",mode:((latest?.Status.Shuffle??0)+1)%3);
        setSleep.Click+=async(_,_)=>await Change("sleep",seconds:(int)sleep.Value*60);
        catalog.DoubleClick+=(_,_)=>add.PerformClick();
        queue.DoubleClick+=(_,_)=>play.PerformClick();
        catalog.SelectedIndexChanged+=(_,_)=>Buttons();queue.SelectedIndexChanged+=(_,_)=>Buttons();
        timer.Tick+=(_,_)=>RefreshView();
        FormClosing+=(_,_)=>work.Cancel();FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();work.Dispose();};
        RefreshView();timer.Start();
    }
    private static FlowLayoutPanel Bar(DockStyle dock,params Control[] items)
    {
        var bar=new FlowLayoutPanel{AutoSize=true,Dock=dock,WrapContents=true,Padding=new Padding(5)};
        bar.Controls.AddRange(items);return bar;
    }
    private uint[] SelectedTracks()=>catalog.SelectedItems.Cast<ListViewItem>().Select(item=>item.Tag).OfType<DaapLibraryTrack>().Select(item=>item.Id).ToArray();
    private SlimLibraryQueueRow? SelectedSong()=>queue.SelectedItems.Count==1?queue.SelectedItems[0].Tag as SlimLibraryQueueRow:null;
    private async Task MoveQueueEntry(int offset)
    {
        if(SelectedSong() is {} song&&latest!=null&&song.Index+offset>=0&&song.Index+offset<latest.Tracks.Length)
            await Change("move",index:song.Index,target:song.Index+offset);
    }
    private async Task Change(string action,uint[]? tracks=null,int? index=null,int? target=null,int? seconds=null,int? level=null,int? mode=null,bool? enabled=null)
    {
        if(busy||latest==null||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        var request=new SlimLibraryAction(library,latest.Revision,action,tracks,index,target,seconds,level,mode,enabled,true);
        if((action is "replace" or "clear")&&MessageBox.Show(this,action=="clear"?I18n.Get("Emptying the queue?", "015906918ccf"):I18n.Get("Replace and play the queue with the selected titles?", "aff37d286ec7"),
            "Squeezebox",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        busy=true;Buttons();
        try{await engine.ApplySlimLibraryAction(request,work.Token);}
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            if(!IsDisposed&&error is not OperationCanceledException)MessageBox.Show(this,I18n.Display(error.Message),"Squeezebox",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
        finally{busy=false;if(!IsDisposed)RefreshView();}
    }
    private void RefreshView()
    {
        if(IsDisposed||busy||refreshing||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        refreshing=true;
        try
        {
            var files=engine.DaapLibraryCatalogCurrent();var current=engine.SlimLibraryQueueCurrent();
            latest=current.Id==library?current:null;
            if(latest==null)
            {catalog.Items.Clear();queue.Items.Clear();status.Text=I18n.Get("The music release has been terminated.", "95cd0c157c22");return;}
            if(lastCatalog!=files.Revision)
            {
                var selected=SelectedTracks().ToHashSet();catalog.BeginUpdate();
                try
                {
                    catalog.Items.Clear();
                    foreach(var track in files.Tracks)
                    {
                        var row=new ListViewItem([track.Title,track.Artist??"",track.Album??""]){Tag=track};
                        catalog.Items.Add(row);row.Selected=selected.Contains(track.Id);
                    }
                }
                finally{catalog.EndUpdate();}
                lastCatalog=files.Revision;
            }
            if(lastQueue!=current.Revision)
            {
                int? selected=SelectedSong()?.SongId;queue.BeginUpdate();
                try
                {
                    queue.Items.Clear();
                    foreach(var song in current.Tracks)
                    {
                        var item=new ListViewItem([(song.Index+1).ToString(),song.Title,song.Artist??"",""]){Tag=song};
                        queue.Items.Add(item);item.Selected=song.SongId==selected;
                    }
                }
                finally{queue.EndUpdate();}
                lastQueue=current.Revision;
            }
            var state=current.Status;
            string stateName=state.State switch{"waiting-player"=>I18n.Get("Waiting for players", "9736541374ea"),"playing"=>I18n.Get("Playback", "033e8fc05dca"),"buffering"=>"Puffert",
                "paused"=>"Paused","ready"=>"Ready","failed"=>"Wiedergabefehler","closed"=>"Ended",_=>"Stopped"};
            foreach(ListViewItem item in queue.Items)
                item.SubItems[3].Text=item.Tag is SlimLibraryQueueRow row?(state.Index==row.Index?stateName:state.PreparedSongId==row.SongId?I18n.Get("Prepared", "e7d6b0b3d0c1"):""):"";
            if(!volume.ContainsFocus)volume.Value=state.Volume;
            if(!seek.ContainsFocus)seek.Value=Math.Clamp(state.PositionMs/1000,(long)seek.Minimum,(long)seek.Maximum);
            if(!sleep.ContainsFocus)sleep.Value=Math.Min(sleep.Maximum,(state.SleepSeconds+59)/60);
            pause.Text=state.State=="paused"?I18n.Get("Resume", "76f6db6d9811"):"Pause";
            mute.Text=state.Muted?"Ton an":I18n.Get("Silent", "d9b25d566f67");power.Text=state.Powered?"Standby":I18n.Get("Switch on", "a64f4d09eac1");
            repeat.Text=(I18n.Get("Retry", "e0ef009b5456") + " ")+(state.Repeat switch{1=>I18n.Get("Title", "abcafc82daaf"),2=>I18n.Get("All", "3801a35c5182"),_=>I18n.Get("Off", "f0ce94502ed9")});
            shuffle.Text=(I18n.Get("Random", "2aaf3b70b742") + " ")+(state.Shuffle switch{1=>I18n.Get("Title", "abcafc82daaf"),2=>"Album",_=>I18n.Get("Off", "f0ce94502ed9")});
            status.Text=$"{state.PlayerName??state.PlayerId??"Squeezebox"} · {stateName} · {state.QueueLength} {I18n.Get("Title ·", "3df9021a0408")} {TimeSpan.FromMilliseconds(state.PositionMs):g}"+
                (state.Format==null?"":" · "+state.Format)+$" · {state.PreparedTransitions} {I18n.Get("Prepared transitions", "c5b58ac05c3e")}"+(state.Issue==null?"":" · "+state.Issue);
        }
        catch(Exception error)when(error is not OutOfMemoryException){latest=null;status.Text=I18n.Display(error.Message);}
        finally{refreshing=false;Buttons();}
    }
    private void Buttons()
    {
        if(refreshing)return;
        bool active=!busy&&latest!=null,connected=active&&latest!.Status.State is not ("waiting-player" or "closed");
        bool playing=connected&&latest!.Status.Powered,hasTracks=active&&latest!.Tracks.Length>0;
        add.Enabled=insert.Enabled=active&&SelectedTracks().Length>0;replace.Enabled=playing&&SelectedTracks().Length>0;
        remove.Enabled=active&&SelectedSong()!=null;up.Enabled=active&&SelectedSong() is {Index:>0};
        down.Enabled=active&&SelectedSong() is {} song&&song.Index<latest!.Tracks.Length-1;
        clear.Enabled=hasTracks;play.Enabled=next.Enabled=previous.Enabled=playing&&hasTracks;
        pause.Enabled=stop.Enabled=playing&&latest!.Status.State is ("playing" or "paused" or "buffering");
        setSeek.Enabled=playing&&latest!.Status.TrackId.HasValue;
        mute.Enabled=power.Enabled=setVolume.Enabled=repeat.Enabled=shuffle.Enabled=setSleep.Enabled=active;
    }
}
