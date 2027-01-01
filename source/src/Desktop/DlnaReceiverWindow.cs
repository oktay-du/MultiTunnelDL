using MultiTunnelDL.Core;

internal sealed class DlnaReceiverWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Adapter)
    {public override string ToString()=>Adapter.Name+" · "+Adapter.Address;}
    private readonly Engine engine;
    private readonly DlnaReceiveLaunch? launch;
    private readonly ComboBox adapter=new(){Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Local DLNA receiving adapter", "06ef196fb785")};
    private readonly TextBox controller=new(){Dock=DockStyle.Fill,MaxLength=96,AccessibleName=I18n.Get("Approved DLNA control unit", "dd218e48638f")};
    private readonly TextBox source=new(){Dock=DockStyle.Fill,MaxLength=96,PlaceholderText=I18n.Get("Empty = same device", "3a69e293c605"),AccessibleName="DLNA-Medienserver"};
    private readonly TextBox name=new(){Width=180,Text="MultiTunnelDL",MaxLength=60,AccessibleName=I18n.Get("DLNA consignee name", "4cd824ab1407")};
    private readonly NumericUpDown port=new(){Minimum=0,Maximum=65535,Width=80,AccessibleName=I18n.Get("Receiving port (0 automatically)", "af9d117c5a65")};
    private readonly NumericUpDown mediaPort=new(){Minimum=0,Maximum=65535,Width=80,AccessibleName=I18n.Get("Media Serverport (0 check in the offer)", "bf00eaf7c5a9")};
    private readonly NumericUpDown duration=new(){Minimum=1,Maximum=120,Value=30,Width=65,AccessibleName=I18n.Get("Reception time in minutes", "0c101cd69665")};
    private readonly CheckBox discover=new(){Text=I18n.Get("Visible for control unit (SSDP)", "752b288e423c"),AutoSize=true,Checked=true};
    private readonly TextBox address=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("DLNA equipment description", "fb24634af935")};
    private readonly Label status=new(){Dock=DockStyle.Fill,UseMnemonic=false,AutoEllipsis=true,AccessibleName=I18n.Get("DLNA receiving status", "1be0dfff8e5e")};
    private readonly ListView offers=new(){Dock=DockStyle.Fill,View=View.Details,MultiSelect=false,FullRowSelect=true,AccessibleName=I18n.Get("DLNA media offerings", "cc97cd98d209")};
    private readonly Button start=MainWindow.Button(I18n.Get("Open reception …", "246ac4938912"),true),stop=MainWindow.Button(I18n.Get("End of reception", "d272240e9dbb")),
        accept=MainWindow.Button(I18n.Get("Acceptance", "3d9ac3f1c8e7"),true),decline=MainWindow.Button(I18n.Get("Decline", "7be75ced7162")),play=MainWindow.Button("Play"),
        pause=MainWindow.Button("Pause"),end=MainWindow.Button(I18n.Get("Stop", "268829685bf7")),previous=MainWindow.Button(I18n.Get("Back", "548611ce58f7")),next=MainWindow.Button(I18n.Get("Next", "1e14bdf34c3b")),
        copy=MainWindow.Button(I18n.Get("Copying the media link", "0c5f4e78f3d9")),copyDevice=MainWindow.Button(I18n.Get("Copying device address", "610d1e717e0f"));
    private readonly System.Windows.Forms.Timer timer=new(){Interval=250};
    private readonly CancellationTokenSource lifetime=new();
    private readonly Control[] settings;
    private string? id,seen,openedPlayback;
    private Form? player;
    private bool openingMedia,busy,closing,allowClose;
    internal DlnaReceiverWindow(Engine engine,DlnaReceiveLaunch? launch=null)
    {
        this.engine=engine;this.launch=launch;
        ServicesWindow.Style(this,I18n.Get("DLNA media receivers", "3a009d53361c"),new Size(900,590));
        MinimumSize=new Size(650,480);FormBorderStyle=FormBorderStyle.Sizable;
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=9,Padding=new Padding(12)};
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,160));layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=0;i<9;i++)layout.RowStyles.Add(new RowStyle(i==6?SizeType.Percent:SizeType.AutoSize,i==6?100:0));
        FlowLayoutPanel Bar(params Control[] controls)
        {var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};panel.Controls.AddRange(controls);return panel;}
        void Row(int row,string title,Control field)
        {
            layout.Controls.Add(new Label{Text=title,UseMnemonic=false,AutoSize=true,Anchor=AnchorStyles.Left,Padding=new Padding(0,5,0,5)},0,row);
            layout.Controls.Add(field,1,row);
        }
        var refresh=MainWindow.Button(I18n.Get("Update the adapter", "fab154cbfe29"));adapter.Width=370;adapter.Dock=DockStyle.None;
        Row(0,"Adapter",Bar(adapter,refresh));Row(1,I18n.Get("Control unit (IP)", "528c4da2910f"),controller);Row(2,"Medienserver (IP)",source);
        Row(3,I18n.Get("Device and ports", "a03aea5aa3cf"),Bar(name,new Label{Text=I18n.Get("Receiving", "8e6e9ad4d24a"),AutoSize=true},port,new Label{Text=I18n.Get("Media", "0031e3624efb"),AutoSize=true},mediaPort));
        Row(4,I18n.Get("Receiving", "8e6e9ad4d24a"),Bar(duration,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true},discover));
        var deviceAddress=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2};
        deviceAddress.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));deviceAddress.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        deviceAddress.Controls.Add(address,0,0);deviceAddress.Controls.Add(copyDevice,1,0);Row(5,I18n.Get("Device address", "8e04f1351304"),deviceAddress);
        offers.Columns.Add("Position",95);offers.Columns.Add(I18n.Get("Title", "abcafc82daaf"),220);offers.Columns.Add(I18n.Get("Source", "0378894a522e"),310);offers.Columns.Add("Format",145);offers.Columns.Add("Status",110);
        layout.Controls.Add(offers,0,6);layout.SetColumnSpan(offers,2);
        layout.Controls.Add(status,0,7);layout.SetColumnSpan(status,2);
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        var actions=Bar(start,stop,accept,decline,previous,play,pause,end,next,copy,close);
        layout.Controls.Add(actions,0,8);layout.SetColumnSpan(actions,2);Controls.Add(layout);CancelButton=close;
        settings=[adapter,refresh,controller,source,name,port,mediaPort,duration,discover];
        refresh.Click+=(_,_)=>Adapters();start.Click+=async (_,_)=>await Start();stop.Click+=async (_,_)=>await Stop();
        close.Click+=(_,_)=>Close();accept.Click+=(_,_)=>Accept(true);decline.Click+=(_,_)=>Accept(false);
        play.Click+=(_,_)=>Control("play");pause.Click+=(_,_)=>Control("pause");end.Click+=(_,_)=>Control("stop");
        previous.Click+=(_,_)=>Control("previous");next.Click+=(_,_)=>Control("next");
        copyDevice.Click+=(_,_)=>{if(address.Text.Length>0)Clipboard.SetText(address.Text);};
        copy.Click+=(_,_)=>Safe(()=>
        {
            var view=engine.DlnaReceiveCurrent();
            if(view.Id==id && view.Current is {Approved:true} current &&
                engine.DlnaApprovedMediaAddress(id!,current.Id) is {} url)Clipboard.SetText(url);
        });
        offers.SelectedIndexChanged+=(_,_)=>UpdateSelection();
        timer.Tick+=async (_,_)=>await RefreshState();
        Adapters();Shown+=async (_,_)=>{timer.Start();if(this.launch!=null)await Start(this.launch.Request);else await RefreshState();};
        FormClosing+=async (_,e)=>
        {
            if(allowClose)return;e.Cancel=true;if(closing)return;closing=true;timer.Stop();player?.Close();lifetime.Cancel();
            while(busy || openingMedia)await Task.Delay(40);
            await Stop();allowClose=true;if(!IsDisposed)Close();
        };
        FormClosed+=(_,_)=>{timer.Dispose();lifetime.Dispose();};
    }
    private void Safe(Action action)
    {
        if(closing || LocalSessionGuard.Covered || LocalUsers.Locked)return;
        try{action();}
        catch(Exception error)when(error is not OutOfMemoryException)
        {MessageBox.Show(this,I18n.Display(error.Message),"DLNA",MessageBoxButtons.OK,MessageBoxIcon.Information);}
    }
    private void Adapters()
    {
        var prior=(adapter.SelectedItem as AdapterChoice)?.Adapter;adapter.Items.Clear();
        foreach(var item in Engine.DeviceLinkAdapters())adapter.Items.Add(new AdapterChoice(item));
        int index=prior==null?-1:adapter.Items.Cast<AdapterChoice>().ToList().FindIndex(item=>item.Adapter==prior);
        if(launch!=null)
        {
            var request=launch.Request;index=adapter.Items.Cast<AdapterChoice>().ToList().FindIndex(item=>
                item.Adapter.Address==request.Adapter && (request.AdapterId==null || item.Adapter.Id==request.AdapterId));
            controller.Text=request.Controller;source.Text=request.MediaServer??"";name.Text=request.Name;port.Value=request.Port;
            mediaPort.Value=request.MediaPort;duration.Value=request.Minutes;discover.Checked=request.Discovery;
        }
        if(adapter.Items.Count>0)adapter.SelectedIndex=Math.Max(0,index);
    }
    private async Task Start(DlnaReceiveRequest? submitted=null)
    {
        if(busy || closing || LocalSessionGuard.Covered || LocalUsers.Locked)return;
        try
        {
            DlnaReceiveRequest request;
            if(submitted!=null)
            {
                if(Storage.Root!=launch?.Profile)return;request=submitted;
            }
            else
            {
                if(adapter.SelectedItem is not AdapterChoice selected)throw new FormatException(I18n.Get("Select an active local adapter.", "e206aec2c50e"));
                request=new(selected.Adapter.Address,controller.Text.Trim(),source.Text.Trim(),selected.Adapter.Id,name.Text,
                    (int)port.Value,(int)mediaPort.Value,(int)duration.Value,discover.Checked);
                var view=engine.PreviewDlnaReceive(request);
                if(MessageBox.Show(this,$"{I18n.Get("DLNA reception for", "04b302772c05")} {view.Controller}?\nMedia server {view.MediaServer}\n"+
                    I18n.Get("Media are displayed individually before playback.", "2a4bb98b9e88"),"DLNA",MessageBoxButtons.OKCancel,MessageBoxIcon.Question)!=DialogResult.OK)return;
                request=request with{Revision=view.Revision,Confirm=true};
            }
            busy=true;start.Enabled=false;id=(await engine.OpenDlnaReceive(request,lifetime.Token)).Id;
        }
        catch(Exception error)when(error is not OutOfMemoryException)
        {if(!closing)MessageBox.Show(this,I18n.Display(error.Message),"DLNA",MessageBoxButtons.OK,MessageBoxIcon.Information);}
        finally{busy=false;if(!closing)await RefreshState();}
    }
    private async Task Stop()
    {
        if(id is not {} active)return;
        try{busy=true;player?.Close();await engine.StopDlnaReceive(new(active,true),CancellationToken.None);}
        catch(Exception error)when(error is not OutOfMemoryException){if(!closing)status.Text=I18n.Display(error.Message);}
        finally{id=null;openedPlayback=null;busy=false;if(!closing)await RefreshState();}
    }
    private void Accept(bool approved)=>Safe(()=>
    {
        var view=engine.DlnaReceiveCurrent();if(view.Id!=id || offers.SelectedItems.Count!=1 ||
            offers.SelectedItems[0].Tag is not DlnaMediaOffer item || item.Approved)return;
        engine.ApproveDlnaReceive(new(id!,item.Id,item.Revision,approved,true));
    });
    private void Control(string action)=>Safe(()=>{if(id!=null)engine.ControlDlnaReceive(new(id,action,Confirm:true));});
    private void UpdateSelection()
    {
        bool pending=offers.SelectedItems.Count==1 && offers.SelectedItems[0].Tag is DlnaMediaOffer{Approved:false};
        accept.Enabled=decline.Enabled=pending;
    }
    internal static string Describe(DlnaReceiveStatus current)=>current.Issue??(current.State switch
    {
        "idle"=>current.Id==null?"Ready":I18n.Get("Reception open", "4a0b5aa3189a"),
        "approval"=>I18n.Get("Media offer awaits release", "0c7e74888b49"),"stopped"=>I18n.Get("Medium selected · stopped", "326fc7dc4497"),
        "ready"=>I18n.Get("The reproduction is being prepared …", "8cd6a3ce6b23"),"playing"=>(I18n.Get("Reproduction ·", "b61faa48e044") + " ")+current.Current?.Title,
        "paused"=>(I18n.Get("Paused ·", "e9de86cbb8e8") + " ")+current.Current?.Title,"closed"=>I18n.Get("Reception ended", "57eaa9f1c8b6"),_=>"Ready"
    });
    private async Task RefreshState()
    {
        if(closing || IsDisposed || openingMedia)return;
        if(LocalSessionGuard.Covered || LocalUsers.Locked){Close();return;}
        try
        {
            var view=engine.DlnaReceiveCurrent();bool own=view.Id==id && id!=null,active=own && view.State!="closed";
            start.Enabled=!busy && !active;stop.Enabled=!busy && active;
            foreach(var field in settings)field.Enabled=!busy && !active;
            address.Text=active?view.Description??"":"";
            copyDevice.Enabled=active;copy.Enabled=active && view.Current?.Approved==true;
            status.Text=Describe(view)+(active && view.Discovery=="unavailable"?(" " + I18n.Get("· SSDP visibility not available", "a0f339819767")):"")+
                (active && view.DurationMs>0?" · "+DlnaReceiverDocuments.Time(view.PositionMs)+" / "+DlnaReceiverDocuments.Time(view.DurationMs):"");
            play.Enabled=active && view.Current?.Approved==true;
            pause.Enabled=active && view.State=="playing" && view.Current?.Photo==false;
            end.Enabled=active && view.Playback!=null;previous.Enabled=active && view.PreviousAvailable;next.Enabled=active && view.Next!=null;
            string fingerprint=own?string.Join("|",new[]{view.Current,view.Next}.Where(item=>item!=null).Select(item=>item!.Id+":"+item.Approved)):"";
            if(fingerprint!=seen)
            {
                seen=fingerprint;offers.Items.Clear();
                void Add(string place,DlnaMediaOffer? item)
                {
                    if(item!=null)offers.Items.Add(new ListViewItem([place,item.Title,item.Address,item.Mime,item.Approved?I18n.Get("Released", "ed04045dd2b0"):I18n.Get("Offer", "ca46dae1a47a")]){Tag=item});
                }
                if(own){Add(I18n.Get("Current", "f4d865ae1b77"),view.Current);Add(I18n.Get("After", "ca6104f4fd41"),view.Next);}
                if(offers.Items.Count>0)offers.Items[0].Selected=true;UpdateSelection();
            }
            if(!active || view.Playback==null || view.Playback!=openedPlayback)
            {
                player?.Close();if(view.Playback==null)openedPlayback=null;
            }
            if(active && view is {State:"ready",Playback:not null,Current:not null} && view.Playback!=openedPlayback && player==null)
                await OpenPlayer(view.Id!,view.Playback,view.Current);
        }
        catch(Exception error)when(error is not OutOfMemoryException){if(!closing)status.Text=I18n.Display(error.Message);}
    }
    private async Task OpenPlayer(string session,string playback,DlnaMediaOffer item)
    {
        openingMedia=true;openedPlayback=playback;
        try
        {
            Form window;
            if(item.Photo)
            {
                byte[] image=await engine.ReadDlnaReceivePhoto(session,playback,lifetime.Token);
                if(closing || engine.DlnaReceiveCurrent().Playback!=playback)return;
                using var buffer=new MemoryStream(image,false);using var original=Image.FromStream(buffer,true,true);
                if(original.Width>8192 || original.Height>8192 || (long)original.Width*original.Height>32000000)
                    throw new IOException(I18n.Get("The DLNA photo exceeds the image size.", "1b5d7c0c566d"));
                var picture=new PictureBox{Dock=DockStyle.Fill,SizeMode=PictureBoxSizeMode.Zoom,Image=new Bitmap(original),AccessibleName=I18n.Get("Received photo", "a4b4a4a2fabf")};
                window=new Form();ServicesWindow.Style(window,item.Title,new Size(800,560));window.Controls.Add(picture);
                window.FormClosed+=(_,_)=>picture.Image?.Dispose();
            }
            else window=new TheaterPlayerPreview(item.Title,(sink,token)=>engine.PlayDlnaReceive(session,playback,sink,token),
                telemetry:()=>Describe(engine.DlnaReceiveCurrent()),startupSeconds:55,
                remoteCommands:()=>engine.DlnaReceiveCommands(session,playback),
                remoteFeedback:feedback=>engine.DlnaReceiveFeedback(session,playback,feedback));
            player=window;
            window.FormClosed+=(_,_)=>{engine.CloseDlnaPlayback(session,playback,window is TheaterPlayerPreview {ReachedEnd:true});if(player==window)player=null;};
            window.Show(this);
        }
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            engine.CloseDlnaPlayback(session,playback,false);
            if(!closing)status.Text=I18n.Get("The released DLNA medium could not be displayed.", "6fe3b762f649");
        }
        finally{openingMedia=false;}
    }
}
