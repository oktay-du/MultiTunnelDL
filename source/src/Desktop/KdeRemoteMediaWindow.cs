using MultiTunnelDL.Core;

internal sealed class KdeRemoteMediaWindow:Form
{
    private readonly Engine engine;
    private readonly string session;
    private readonly ComboBox players=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=320,AccessibleName=I18n.Get("Removed media players", "9a81d640a66d")};
    private readonly Label detail=new(){Dock=DockStyle.Fill,UseMnemonic=false,AccessibleName=I18n.Get("Removed media title", "c8d013a61dd9")};
    private readonly Label position=new(){AutoSize=true,AccessibleName=I18n.Get("Removal position", "b18c93e44c0d")};
    private readonly NumericUpDown seek=new(){Minimum=0,Maximum=604800,Width=100,AccessibleName=I18n.Get("Replay position in seconds", "57deaf3ddeb4")};
    private readonly NumericUpDown volume=new(){Minimum=0,Maximum=100,Width=75,AccessibleName=I18n.Get("Volume in %", "1df917a7f14a")};
    private readonly Button play=MainWindow.Button("Start/Pause",true),next=MainWindow.Button(I18n.Get("Next", "1e14bdf34c3b")),previous=MainWindow.Button(I18n.Get("Back", "548611ce58f7")),
        stop=MainWindow.Button(I18n.Get("Stop", "268829685bf7")),setPosition=MainWindow.Button(I18n.Get("Setting the position", "2f181074221c")),setVolume=MainWindow.Button(I18n.Get("Setting the volume", "10080eb2e891"));
    private readonly CancellationTokenSource lifetime=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=350};
    private bool busy,updating;
    private string[] known=[];
    private sealed record Choice(KdeMediaPlayer Player){public override string ToString()=>Player.Id;}
    internal KdeRemoteMediaWindow(Engine engine,string session)
    {
        this.engine=engine;this.session=session;ServicesWindow.Style(this,"KDE Connect · Medienplayer",new Size(700,400));
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,Padding=new Padding(10)};
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var list=MainWindow.Button(I18n.Get("Players request", "905b91ebe522"));list.Click+=async(_,_)=>await Run("list");
        var refresh=MainWindow.Button(I18n.Get("Status queries", "0350466000ef"));refresh.Click+=async(_,_)=>await Run("status");
        root.Controls.Add(Bar(players,list,refresh),0,0);root.Controls.Add(detail,0,1);
        root.Controls.Add(Bar(previous,play,next,stop),0,2);root.Controls.Add(Bar(position,seek,setPosition),0,3);
        root.Controls.Add(Bar(new Label{Text=I18n.Get("Volume", "3d1236b60cb9"),AutoSize=true},volume,setVolume),0,4);
        Controls.Add(root);
        players.SelectedIndexChanged+=async(_,_)=>{if(!updating)await Run("status");};
        play.Click+=async(_,_)=>await Run("toggle");stop.Click+=async(_,_)=>await Run("stop");
        next.Click+=async(_,_)=>await Run("next");previous.Click+=async(_,_)=>await Run("previous");
        setPosition.Click+=async(_,_)=>await Run("position",(long)seek.Value*1000);
        setVolume.Click+=async(_,_)=>await Run("volume",(long)volume.Value);
        timer.Tick+=(_,_)=>RefreshPlayers();timer.Start();RefreshPlayers();
        Shown+=async(_,_)=>await Run("list");
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Cancel();lifetime.Dispose();};
    }
    private static FlowLayoutPanel Bar(params Control[] controls)
    {var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};panel.Controls.AddRange(controls);return panel;}
    private KdeMediaPlayer? Selected(KdeConnectStatus status)=>players.SelectedItem is Choice selected?
        status.Players?.FirstOrDefault(player=>player.Id==selected.Player.Id):null;
    private void RefreshPlayers()
    {
        if(IsDisposed)return;
        try
        {
            var status=engine.KdeCurrent();bool active=status.Id==session&&status.Paired&&status.State=="connected";
            var available=active?status.Players??[]:[];
            string[] ids=available.Select(player=>player.Id).ToArray();
            if(!ids.SequenceEqual(known))
            {
                string? selected=(players.SelectedItem as Choice)?.Player.Id;
                updating=true;players.Items.Clear();foreach(var player in available)players.Items.Add(new Choice(player));
                int index=Array.IndexOf(ids,selected);if(ids.Length>0)players.SelectedIndex=index>=0?index:0;
                updating=false;known=ids;
            }
            var current=Selected(status);
            detail.Text=current==null?I18n.Get("No media player selected.", "14616313e440"):
                string.Join("\r\n",new[]{current.Title,current.Artist,current.Album,current.Playing?I18n.Get("Playback", "033e8fc05dca"):I18n.Get("Stopped", "f25f044d3fbb")}.Where(value=>!string.IsNullOrEmpty(value)));
            position.Text=current==null?"":TimeSpan.FromMilliseconds(current.Position??0).ToString("g")+" / "+
                TimeSpan.FromMilliseconds(current.Duration??0).ToString("g");
            if(current?.Duration is >0&&seek.Maximum!=Math.Max(1,current.Duration.Value/1000))
            {seek.Maximum=Math.Max(1,current.Duration.Value/1000);seek.Value=Math.Clamp((decimal)(current.Position??0)/1000,seek.Minimum,seek.Maximum);}
            play.Enabled=active&&!busy&&(current is {CanPlay:true} or {CanPause:true});
            previous.Enabled=active&&!busy&&current?.CanPrevious==true;next.Enabled=active&&!busy&&current?.CanNext==true;
            stop.Enabled=active&&!busy&&current!=null;setPosition.Enabled=seek.Enabled=active&&!busy&&current?.CanSeek==true;
            setVolume.Enabled=volume.Enabled=active&&!busy&&current?.Volume.HasValue==true;
        }
        catch(Exception error)when(error is not OutOfMemoryException){detail.Text=I18n.Display(error.Message);}
    }
    private async Task Run(string action,long? value=null)
    {
        if(busy||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        var current=Selected(engine.KdeCurrent());
        if(action!="list"&&current==null)return;
        if(action is not ("list" or "status")&&MessageBox.Show(this,(I18n.Get("Action on:", "515bf8a35d85") + " ")+current!.Id+(" " + I18n.Get("Executed?", "acef24316c97")),
            "KDE Connect",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return;
        busy=true;RefreshPlayers();
        try{await engine.ControlKdeMedia(new(session,action,current?.Id,value,true),lifetime.Token);}
        catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)MessageBox.Show(this,I18n.Display(error.Message),"KDE Connect");}
        finally{busy=false;if(!IsDisposed)RefreshPlayers();}
    }
}
