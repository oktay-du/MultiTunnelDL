using MultiTunnelDL.Core;

internal sealed partial class TheaterWindow : Form
{
    private readonly Engine engine;
    private readonly CancellationTokenSource lifetime=new();
    private readonly Panel stage=new(){Dock=DockStyle.Fill};
    private readonly Label status=new(){Dock=DockStyle.Bottom,Height=34,TextAlign=ContentAlignment.MiddleLeft,UseMnemonic=false,AutoEllipsis=true};
    private readonly ComboBox route=Picker(I18n.Get("Protected tunnel", "09d06a9f4a96"),260);
    private readonly Panel library=new(){Dock=DockStyle.Fill}, television=new(){Dock=DockStyle.Fill}, sources=new(){Dock=DockStyle.Fill};
    private readonly List<(Button Action,Control Page)> navigation=[];
    private readonly System.Windows.Forms.Timer ticker=new(){Interval=250};
    private Color ink=>DesktopAppearance.Current.Text;
    private Color muted=>DesktopAppearance.Current.Muted;
    private Color accent=>DesktopAppearance.Current.Accent;
    private Color card=>DesktopAppearance.Current.Surface;
    private Color canvas=>DesktopAppearance.Current.Canvas;
    private sealed record Choice(string Id,string Caption){public override string ToString()=>Caption;}
    private static ComboBox Picker(string label,int width,params string[] options)
    {
        var input=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=width,AccessibleName=label,DropDownWidth=Math.Max(300,width),
            Margin=new Padding(3,6,6,3)};
        if(options.Length!=0){input.Items.AddRange(options);input.SelectedIndex=0;}
        return input;
    }
    private static TextBox SearchBox(string label,int width)=>new(){Width=width,AccessibleName=label,PlaceholderText=label,Margin=new Padding(3,6,6,3)};
    private FlowLayoutPanel Bar(DockStyle dock=DockStyle.Top)=>new(){AutoSize=true,Dock=dock,WrapContents=true,Margin=Padding.Empty,Padding=new Padding(3)};
    private ListView Table(string name,params (string Head,int Size)[] columns)
    {
        var list=new ListView{Dock=DockStyle.Fill,AccessibleName=name,View=View.Details,FullRowSelect=true,MultiSelect=false,
            HideSelection=false,ShowItemToolTips=true,BackColor=card,ForeColor=ink,BorderStyle=BorderStyle.None};
        foreach(var c in columns)list.Columns.Add(c.Head,c.Size);
        return list;
    }
    private void Tell(string text){if(!IsDisposed && !lifetime.IsCancellationRequested)status.Text=text;}
    private void Problem(Exception e)
    {
        Tell(e switch
        {
            OperationCanceledException=>I18n.Get("Completed the process or time limit reached.", "697da5db1448"),
            FormatException or IOException when !e.Message.Contains("://") && !e.Message.Contains(@":\")=>e.Message,
            UnauthorizedAccessException=>I18n.Get("Access to the selected file is denied.", "0801029f2007"),
            _=>I18n.Get("Please check source and selected tunnels.", "f09b69f74dc1")
        });
    }
    private Button ActionButton(Control parent,string label,Action action,bool primary=false)
    {
        var button=MainWindow.Button(label,primary);
        button.Click+=(_,_)=>{try{action();}catch(Exception e) when(e is not OutOfMemoryException){Problem(e);}};
        parent.Controls.Add(button);return button;
    }
    private Button AsyncButton(Control parent,string label,Func<Task> run,bool primary=false)
    {
        var button=MainWindow.Button(label,primary);
        button.Click+=async (_,_)=>{
            button.Enabled=false;
            try{await run();}
            catch(Exception e) when(e is not OutOfMemoryException){Problem(e);}
            finally{if(!button.IsDisposed)button.Enabled=true;}
        };
        parent.Controls.Add(button);return button;
    }
    private string Route()=>route.SelectedItem is Choice {Id.Length:>0} c?c.Id:
        throw new FormatException(I18n.Get("First, choose a protected tunnel.", "5d6e7d2a5d7a"));
    internal TheaterWindow(Engine engine,bool remindersOnOpen=false)
    {
        this.engine=engine;
        ServicesWindow.Style(this,I18n.Get("Home cinema · MultiTunnelDL", "0ab8d785d2c8"),new Size(1210,775));
        FormBorderStyle=FormBorderStyle.Sizable;MaximizeBox=true;MinimumSize=new Size(680,520);
        KeyPreview=true;BackColor=canvas;ForeColor=ink;Padding=new Padding(14,10,14,6);
        DesktopAccess.Status(status,"theaterStatus",I18n.Get("Notes on Home Cinema", "52ef262de87c"));
        var nav=Bar();
        Controls.AddRange([stage,status,nav]);
        void Page(string caption,Control panel)
        {
            stage.Controls.Add(panel);panel.Visible=false;
            navigation.Add((ActionButton(nav,caption,()=>ShowPage(panel)),panel));
        }
        Page(I18n.Get("Media library", "dce3b3b58f33"),library);Page(I18n.Get("Live TV & radio", "3ef81af6189c"),television);Page(I18n.Get("Sources & EPG", "62b3b0e65efe"),sources);
        ActionButton(nav,I18n.Get("Services …", "a205cbd2eac0"),()=>{if(MainWindow.OpenSection(this,I18n.Get("Playback devices", "13804fcf3664")))return;using var view=new TheaterServicesWindow(engine);view.ShowDialog(this);});
        ActionButton(nav,I18n.Get("Windows media controls …", "f7f98f76d77d"),()=>WindowsMediaSession.Configure(this));
        route.Items.Add(new Choice("",I18n.Get("Select the tunnel …", "d1a884315e25")));
        foreach(var p in engine.Snapshot().Profiles.Where(x=>x.Enabled && !x.TorrentOnly && x.Type!="tor" && x.Id!="direct"))
            route.Items.Add(new Choice(p.Id,p.Name));
        route.SelectedIndex=0;nav.Controls.Add(route);
        route.SelectedIndexChanged+=(_,_)=>{signals.Clear();ClosePictureInPicture();if(liveSession!=null){StopLive();Tell(I18n.Get("Tunnel changed. Station restarted.", "462192c20a17"));}};
        BuildShelf();
        BuildSources();
        BuildTv();
        Shown+=(_,_)=>{
            ShowPage(remindersOnOpen?television:library);
            if(remindersOnOpen)BeginInvoke(new Action(()=>{
                if(IsDisposed || LocalSessionGuard.Covered)return;
                try{ManageReminders();}
                catch(Exception e) when(e is not OutOfMemoryException){Problem(e);}
            }));
        };
        VisibleChanged+=(_,_)=>{
            if(!Visible && !TopLevel && dockHost==null && !Disposing && !lifetime.IsCancellationRequested){
                ClosePictureInPicture();
                StopLive();
            }
        };
        ticker.Tick+=(_,_)=>Pulse();
        ticker.Start();
        windowsMedia=new(this,WindowsLiveState,WindowsLiveCommand,engine);
        KeyDown+=(_,e)=>{
            if(e.KeyCode==Keys.Escape && (fullTv || miniTv)){ControllerBack();e.SuppressKeyPress=true;}
            else if(television.Visible && tvWand.HandleKey(e))return;
            else if(KeyboardCommands.Resolve("theater",e.KeyData,KeyboardCommands.Editing(this)) is {} action)
            {
                if(action=="help"){KeyboardCommands.Help(this,"theater");e.SuppressKeyPress=true;return;}
                if(action=="filter")
                {
                    if(miniTv || fullTv)ControllerBack();
                    (library.Visible?titleSearch:television.Visible?stationSearch:sourceSearch).Select();
                    e.SuppressKeyPress=true;return;
                }
                if(!television.Visible)return;
                if(e.KeyData==Keys.Space && DesktopAccess.Descendants(this).Any(c=>c is ButtonBase && c.Focused))return;
                try
                {
                    switch(action)
                    {
                        case "full":FullTv();break;
                        case "mini":ToggleMiniTv();break;
                        case "pip":OpenPictureInPicture();break;
                        case "multi-view":OpenMultiView();break;
                        case "play":if(channelPlayer!=null)pause.PerformClick();else StartLive();break;
                        case "stop":StopLive();break;
                        case "record":Record();break;
                        case "reminder":RemindProgramme();break;
                        default:return;
                    }
                }
                catch(Exception error) when(error is not OutOfMemoryException){Problem(error);}
                e.SuppressKeyPress=true;
            }
            else if(e.Control && e.KeyCode is >=Keys.D1 and <=Keys.D3)
            {
                ShowPage(navigation[e.KeyCode-Keys.D1].Page);
                e.SuppressKeyPress=true;
            }
        };
    }
    private void ShowPage(Control page)
    {
        if(fullTv)FullTv();
        if(miniTv)ToggleMiniTv();
        if(page!=television)StopLive();
        status.Text="";
        foreach(var pair in navigation)
        {
            bool chosen=page==pair.Page;
            pair.Page.Visible=chosen;
            pair.Action.BackColor=chosen?DesktopAppearance.Current.Selected:card;
            pair.Action.ForeColor=chosen?accent:ink;
            if(pair.Action is AccentButton action)action.SelectedPage=chosen;
            pair.Action.FlatAppearance.BorderColor=chosen?accent:card;
            pair.Action.AccessibleDescription=chosen?I18n.Get("Selected", "569bbd50b0bf"):I18n.Get("Open area", "fc79f1046973");
        }
        page.BringToFront();
        try
        {
            if(page==sources)PopulateSources();
            if(page==television)_=LoadStations();
            if(page==library){LoadShelf();_=LoadStations();}
        }
        catch(Exception e) when(e is not OutOfMemoryException){Problem(e);}
    }

    protected override void Dispose(bool disposing)
    {
        if(disposing && !lifetime.IsCancellationRequested)
        {
            ticker.Stop();ticker.Dispose();mediaIndex.Dispose();
            lifetime.Cancel();refresh?.Cancel();artWork?.Cancel();ClosePictureInPicture();StopLive();
            windowsMedia?.Dispose();windowsMedia=null;
            stationDelay.Dispose();sourceDelay.Dispose();titleDelay.Dispose();
            ClearPosters();SetLogo(null);
        }
        base.Dispose(disposing);
    }
}
