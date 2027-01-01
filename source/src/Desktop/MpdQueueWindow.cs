using MultiTunnelDL.Core;

internal sealed class MpdQueueWindow:Form
{
    private readonly Engine engine;
    private readonly string library;
    private readonly ListView catalog=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,HideSelection=false,
        AccessibleName=I18n.Get("Released music titles", "a6602506f654"),MultiSelect=false};
    private readonly ListView queue=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,HideSelection=false,
        AccessibleName=I18n.Get("MPD queue", "addd2756890c"),MultiSelect=false};
    private readonly Label status=new(){Dock=DockStyle.Fill,AutoEllipsis=true,AccessibleName=I18n.Get("MPD playback status", "18ff671d8f7b")};
    private readonly NumericUpDown volume=new(){Width=60,Minimum=0,Maximum=100,Value=100,AccessibleName=I18n.Get("MPD volume in percent", "6b73c11b740b")};
    private readonly NumericUpDown seek=new(){Width=85,Minimum=0,Maximum=2592000,AccessibleName=I18n.Get("Position in seconds", "d6a2f3b37c9a")};
    private readonly Button add=MainWindow.Button(I18n.Get("Single row", "2aa15464e69e")),remove=MainWindow.Button(I18n.Get("Remove", "3828375a2d45")),up=MainWindow.Button(I18n.Get("Up", "ed16527abbf5")),
        down=MainWindow.Button(I18n.Get("Downwards", "54245735eed0")),play=MainWindow.Button(I18n.Get("Playback", "033e8fc05dca"),true),pause=MainWindow.Button("Pause"),
        stop=MainWindow.Button(I18n.Get("Stop", "268829685bf7")),previous=MainWindow.Button(I18n.Get("Back", "548611ce58f7")),next=MainWindow.Button(I18n.Get("Next", "1e14bdf34c3b")),
        clear=MainWindow.Button(I18n.Get("Empty", "9de63c78485e")),shuffle=MainWindow.Button(I18n.Get("Mixing", "9e53a7db6db7")),setVolume=MainWindow.Button(I18n.Get("Setting the volume", "10080eb2e891")),
        setSeek=MainWindow.Button(I18n.Get("Jumping", "4fc62f8d0f77")),repeat=MainWindow.Button(I18n.Get("Retry", "e0ef009b5456")),random=MainWindow.Button(I18n.Get("Random", "2aaf3b70b742")),
        single=MainWindow.Button(I18n.Get("Individual titles", "0137e24cd4d5")),consume=MainWindow.Button(I18n.Get("Remove played", "01375a8b6351")),output=MainWindow.Button("Audioausgabe");
    private readonly System.Windows.Forms.Timer timer=new(){Interval=400};
    private int lastQueue=-1;
    private uint lastCatalog;
    private MpdLibraryQueue? latest;
    private bool updating;
    internal MpdQueueWindow(Engine engine,string library)
    {
        this.engine=engine;this.library=library;
        ServicesWindow.Style(this,I18n.Get("MPD music playback", "6955bd3b3d6b"),new Size(1030,570));
        MinimumSize=new Size(670,440);FormBorderStyle=FormBorderStyle.Sizable;
        catalog.Columns.Add(I18n.Get("Title", "abcafc82daaf"),210);catalog.Columns.Add("Interpret",130);catalog.Columns.Add("Album",130);
        queue.Columns.Add("Position",80);queue.Columns.Add(I18n.Get("Title", "abcafc82daaf"),210);queue.Columns.Add(I18n.Get("Length", "071f8e682b67"),76);queue.Columns.Add("Status",85);
        var split=new SplitContainer{Dock=DockStyle.Fill,Orientation=Orientation.Vertical,Size=new(1000,360),
            Panel1MinSize=235,Panel2MinSize=235,SplitterDistance=465};
        split.Panel1.Controls.Add(catalog);
        var left=Bar(add);left.Dock=DockStyle.Bottom;split.Panel1.Controls.Add(left);
        split.Panel2.Controls.Add(queue);
        var right=Bar(up,down,remove,clear,shuffle);right.Dock=DockStyle.Bottom;split.Panel2.Controls.Add(right);
        var player=Bar(previous,play,pause,stop,next,seek,setSeek,volume,setVolume);player.Dock=DockStyle.Top;
        var options=Bar(repeat,random,single,consume,output);options.Dock=DockStyle.Top;
        var footer=new Panel{Dock=DockStyle.Bottom,Height=34,Padding=new Padding(7)};footer.Controls.Add(status);
        Controls.AddRange([split,footer,options,player]);
        add.Click+=(_,_)=>{if(SelectedTrack() is {} track)Apply(new(library,"add",TrackId:track.Id));};
        catalog.DoubleClick+=(_,_)=>add.PerformClick();
        remove.Click+=(_,_)=>{if(SelectedSong() is {} song)Apply(new(library,"remove",SongId:song.SongId));};
        up.Click+=(_,_)=>MoveQueueEntry(-1);down.Click+=(_,_)=>MoveQueueEntry(1);
        play.Click+=(_,_)=>Apply(SelectedSong() is {} song?new(library,"play-id",SongId:song.SongId):new(library,"play"));
        queue.DoubleClick+=(_,_)=>play.PerformClick();
        pause.Click+=(_,_)=>Apply(new(library,latest?.Status.State=="pause"?"resume":"pause"));
        stop.Click+=(_,_)=>Apply(new(library,"stop"));previous.Click+=(_,_)=>Apply(new(library,"previous"));next.Click+=(_,_)=>Apply(new(library,"next"));
        clear.Click+=(_,_)=>{if(MessageBox.Show(this,"Emptying the MPD queue?","Music playback",MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes)Apply(new(library,"clear"));};
        shuffle.Click+=(_,_)=>Apply(new(library,"shuffle"));
        setVolume.Click+=(_,_)=>Apply(new(library,"volume",Value:(int)volume.Value));
        setSeek.Click+=(_,_)=>Apply(new(library,"seek",Value:(int)seek.Value));
        repeat.Click+=(_,_)=>Apply(new(library,"repeat",Enabled:latest?.Repeat!=true));
        random.Click+=(_,_)=>Apply(new(library,"random",Enabled:latest?.Random!=true));
        single.Click+=(_,_)=>Apply(new(library,"single",Enabled:latest?.Single!=true));
        consume.Click+=(_,_)=>Apply(new(library,"consume",Enabled:latest?.Consume!=true));
        output.Click+=(_,_)=>Apply(new(library,"output",Enabled:latest?.OutputEnabled!=true));
        queue.SelectedIndexChanged+=(_,_)=>Buttons();catalog.SelectedIndexChanged+=(_,_)=>Buttons();
        timer.Tick+=(_,_)=>RefreshView();FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();};
        RefreshView();timer.Start();
    }
    private static FlowLayoutPanel Bar(params Control[] items)
    {
        var panel=new FlowLayoutPanel{AutoSize=true,WrapContents=true,Padding=new Padding(5)};
        panel.Controls.AddRange(items);return panel;
    }
    private DaapLibraryTrack? SelectedTrack()=>catalog.SelectedItems.Count==1?catalog.SelectedItems[0].Tag as DaapLibraryTrack:null;
    private MpdQueueTrack? SelectedSong()=>queue.SelectedItems.Count==1?queue.SelectedItems[0].Tag as MpdQueueTrack:null;
    private void MoveQueueEntry(int delta)
    {
        if(SelectedSong() is {} song&&latest!=null&&song.Position+delta>=0&&song.Position+delta<latest.Tracks.Length)
            Apply(new(library,"move",SongId:song.SongId,Position:song.Position+delta));
    }
    private void Apply(MpdQueueAction request)
    {
        if(updating||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try
        {
            var review=engine.PreviewMpdQueueAction(request);
            engine.ApplyMpdQueueAction(request with{Revision=review.Revision,Confirm=true});
            RefreshView();
        }
        catch(Exception error)when(error is IOException or FormatException or InvalidOperationException)
        {MessageBox.Show(this,I18n.Display(error.Message),I18n.Get("MPD music playback", "6955bd3b3d6b"),MessageBoxButtons.OK,MessageBoxIcon.Warning);RefreshView();}
    }
    private void RefreshView()
    {
        if(IsDisposed||updating||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        updating=true;
        try
        {
            var files=engine.DaapLibraryCatalogCurrent();var current=engine.MpdLibraryQueueCurrent();
            latest=current.Id==library?current:null;
            if(latest==null)
            {
                catalog.Items.Clear();queue.Items.Clear();status.Text=I18n.Get("The music release has been terminated.", "95cd0c157c22");return;
            }
            if(files.Revision!=lastCatalog)
            {
                uint? chosen=SelectedTrack()?.Id;catalog.BeginUpdate();
                try
                {
                    catalog.Items.Clear();
                    foreach(var track in files.Tracks)
                    {
                        var row=new ListViewItem([track.Title,track.Artist??"",track.Album??""]){Tag=track};
                        catalog.Items.Add(row);row.Selected=track.Id==chosen;
                    }
                }
                finally{catalog.EndUpdate();}
                lastCatalog=files.Revision;
            }
            if(current.Revision!=lastQueue)
            {
                int? chosen=SelectedSong()?.SongId;queue.BeginUpdate();
                try
                {
                    queue.Items.Clear();
                    foreach(var song in current.Tracks)
                    {
                        var row=new ListViewItem([(song.Position+1).ToString(),song.Title,
                            song.DurationMs is int ms?TimeSpan.FromMilliseconds(ms).ToString("g"):"",""]){Tag=song};
                        queue.Items.Add(row);row.Selected=song.SongId==chosen;
                    }
                }
                finally{queue.EndUpdate();}
                lastQueue=current.Revision;
            }
            foreach(ListViewItem item in queue.Items)
                item.SubItems[3].Text=item.Tag is MpdQueueTrack song&&song.SongId==current.Status.SongId?
                    current.Status.State switch{"play"=>I18n.Get("Playing", "0263798e6a92"),"pause"=>"Pause",_=>I18n.Get("Selected", "569bbd50b0bf")}:"";
            if(!volume.ContainsFocus)volume.Value=current.Status.Volume;
            if(!seek.ContainsFocus)seek.Value=Math.Clamp(current.Status.PositionMs/1000,(long)seek.Minimum,(long)seek.Maximum);
            pause.Text=current.Status.State=="pause"?I18n.Get("Resume", "76f6db6d9811"):"Pause";
            repeat.Text=(I18n.Get("Retry", "e0ef009b5456") + " ")+(current.Repeat?"an":"aus");random.Text=(I18n.Get("Random", "2aaf3b70b742") + " ")+(current.Random?"an":"aus");
            single.Text=(I18n.Get("Individual titles", "0137e24cd4d5") + " ")+(current.Single?"an":"aus");consume.Text=(I18n.Get("Remove played", "01375a8b6351") + " ")+(current.Consume?"an":"aus");
            output.Text="Audioausgabe "+(current.OutputEnabled?"an":"aus");
            status.Text=$"{current.Tracks.Length} {I18n.Get("Title ·", "3df9021a0408")} {TimeSpan.FromMilliseconds(current.Status.PositionMs):g} · "+
                (current.Status.State switch{"play"=>I18n.Get("Playback", "033e8fc05dca"),"pause"=>"Paused",_=>"Stopped"})+
                (current.Status.Issue==null?"":(" " + I18n.Get("· Audio playback failed", "e1cdca428d40")));
        }
        catch(Exception error)when(error is IOException or FormatException or InvalidOperationException)
        {latest=null;status.Text=I18n.Display(error.Message);}
        finally{updating=false;Buttons();}
    }
    private void Buttons()
    {
        if(updating)return;
        bool active=latest!=null,hasTracks=active&&latest!.Tracks.Length>0,hasSong=SelectedSong()!=null;
        add.Enabled=active&&SelectedTrack()!=null;
        remove.Enabled=active&&hasSong;
        up.Enabled=active&&SelectedSong() is {Position:>0};
        down.Enabled=active&&SelectedSong() is {} song&&song.Position<latest!.Tracks.Length-1;
        clear.Enabled=shuffle.Enabled=hasTracks;
        play.Enabled=previous.Enabled=next.Enabled=hasTracks&&latest!.OutputEnabled;
        pause.Enabled=stop.Enabled=active&&latest!.Status.State is "play" or "pause";
        setSeek.Enabled=active&&latest!.Status.SongId.HasValue&&latest.OutputEnabled;
        setVolume.Enabled=repeat.Enabled=random.Enabled=single.Enabled=consume.Enabled=output.Enabled=active;
    }
}
