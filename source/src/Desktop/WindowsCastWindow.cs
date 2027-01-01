using MultiTunnelDL.Core;

internal sealed class WindowsCastWindow:Form
{
    private readonly Engine engine;
    private readonly string profile=Storage.Root;
    private readonly ComboBox kind=new(){DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Medienart"};
    private readonly TextBox file=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Local media file", "a89643c99d93")};
    private readonly ListView devices=WindowsDeviceList.Create(I18n.Get("Windows Playback Devices", "f7551441fc5c"));
    private readonly CheckBox windowsRoute=new(){Text=I18n.Get("Use Windows Device Connection for this local transfer", "09b8f25e7dcf"),AutoSize=true};
    private readonly Label status=new(){Dock=DockStyle.Fill,UseMnemonic=false,AccessibleName=I18n.Get("Connection status", "ba9ccd4194a9")};
    private readonly Label time=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Playback time", "dff47b122295")};
    private readonly TrackBar timeline=new(){Dock=DockStyle.Fill,Minimum=0,Maximum=1000,TickStyle=TickStyle.None,Enabled=false,AccessibleName="Wiedergabeposition"};
    private readonly TrackBar volume=new(){Minimum=0,Maximum=100,Value=100,Width=110,TickStyle=TickStyle.None,Enabled=false,AccessibleName=I18n.Get("Volume", "3d1236b60cb9")};
    private readonly Button search=MainWindow.Button(I18n.Get("Searching for equipment …", "f5b1259f1c4f")),start=MainWindow.Button(I18n.Get("Transferred …", "021f3d9ced52"),true),
        pause=MainWindow.Button("Pause"),stop=MainWindow.Button(I18n.Get("Disconnect", "6a5ca09ccfe0"));
    private readonly System.Windows.Forms.Timer timer=new(){Interval=250};
    private readonly CancellationTokenSource lifetime=new();
    private WindowsCastSession? session;
    private FileStream? opened;
    private string? activeId,item,path;
    private long deadline;
    private bool busy,updating,paused;
    private WindowsCastLaunch? pending;
    internal WindowsCastWindow(Engine engine,string[]? selected=null,WindowsCastLaunch? launch=null,WindowsNearbyDevice? discovered=null)
    {
        this.engine=engine;pending=launch;
        ServicesWindow.Style(this,I18n.Get("Transfer media to Windows device", "50001cf6cae5"),new Size(870,580));MinimumSize=new Size(640,460);
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=7,Padding=new Padding(12)};
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent,100));grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute,45));grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute,45));
        kind.Items.AddRange(["Video","Audio"]);kind.SelectedIndex=0;
        var top=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true};
        top.Controls.AddRange([kind,search,windowsRoute]);grid.Controls.Add(top,0,0);
        var selection=new TableLayoutPanel{ColumnCount=2,Dock=DockStyle.Fill,AutoSize=true};
        selection.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));selection.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var choose=MainWindow.Button(I18n.Get("Select the file …", "b1897ca551d8"));
        selection.Controls.Add(file,0,0);selection.Controls.Add(choose,1,0);grid.Controls.Add(selection,0,1);
        grid.Controls.Add(devices,0,2);grid.Controls.Add(time,0,3);grid.Controls.Add(timeline,0,4);
        var actions=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.DialogResult=DialogResult.Cancel;
        actions.Controls.AddRange([start,pause,new Label{Text="Ton",AutoSize=true,Padding=new Padding(6,8,0,0)},volume,stop,close]);
        grid.Controls.Add(actions,0,5);grid.Controls.Add(status,0,6);Controls.Add(grid);CancelButton=close;
        if(selected is [var only]){item=only;file.Text=I18n.Get("Selected file from the library", "3ec3b32b0a6a");}
        choose.Click+=(_,_)=>{
            using var picker=new OpenFileDialog{CheckFileExists=true,Title=I18n.Get("Select local audio or video file", "8c686f7b79b3")};
            if(picker.ShowDialog(this)==DialogResult.OK){item=null;path=picker.FileName;file.Text=path;}
        };
        search.Click+=async (_,_)=>await Discover();
        kind.SelectedIndexChanged+=(_,_)=>devices.Items.Clear();
        start.Click+=(_,_)=>BeginSelected();
        pause.Click+=(_,_)=>Apply(paused?"play":"pause",0);
        volume.Scroll+=(_,_)=>{if(!updating)Apply("volume",volume.Value);};
        timeline.Scroll+=(_,_)=>{
            if(session!=null && timeline.Tag is long duration)Apply("seek",duration*timeline.Value/timeline.Maximum);
        };
        stop.Click+=(_,_)=>End();
        timer.Tick+=(_,_)=>Tick();
        FormClosed+=(_,_)=>{lifetime.Cancel();End();timer.Dispose();};
        Shown+=(_,_)=>{
            if(pending is {} intent)
            {
                pending=null;windowsRoute.Checked=intent.Request.WindowsRoute;
                kind.SelectedIndex=intent.Request.Kind=="cast-audio"?1:0;Begin(intent);
            }
        };
        if(discovered is {Kind:"cast-video" or "cast-audio"})
        {
            kind.SelectedIndex=discovered.Kind=="cast-audio"?1:0;WindowsDeviceList.Fill(devices,[discovered]);
            if(devices.Items.Count!=0)devices.Items[0].Selected=true;
        }
        RefreshControls();status.Text=I18n.Get("Search device, confirm media file and Windows device connection.", "3bb955f7a4d5");
    }
    private string Kind=>kind.SelectedIndex==1?"cast-audio":"cast-video";
    private async Task Discover()
    {
        if(busy || session!=null || LocalSessionGuard.Covered || LocalUsers.Locked)return;
        if(MessageBox.Show(this,"Eight seconds to search for available Windows playback devices?",
            "Equipment",MessageBoxButtons.OKCancel,MessageBoxIcon.Question)!=DialogResult.OK)return;
        busy=true;RefreshControls();status.Text=I18n.Get("Playback equipment is sought …", "3767f0129619");
        try
        {
            var result=await engine.DiscoverWindowsDevices(new(Kind,Confirm:true),lifetime.Token);
            if(IsDisposed)return;
            WindowsDeviceList.Fill(devices,result);status.Text=result.Length+(" " + I18n.Get("Devices found.", "c60fcc48e64a"));
        }
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=error is OperationCanceledException?I18n.Get("Search ended.", "6a0c02f9c95a"):error.Message;}
        finally{busy=false;if(!IsDisposed)RefreshControls();}
    }
    private void BeginSelected()
    {
        try
        {
            var selected=WindowsDeviceList.Selected(devices)??throw new FormatException(I18n.Get("Select a playback device.", "234c8da386cc"));
            if(!windowsRoute.Checked)throw new FormatException(I18n.Get("Select the Windows device connection explicitly.", "56e76d049001"));
            var request=new WindowsCastRequest(selected.Id,Kind,item,path,WindowsRoute:true);
            var review=engine.PreviewWindowsCast(request);
            if(MessageBox.Show(this,$"{review.File.Name} an {review.Device.Name} Transfer over the Windows device connection?",
                "Media transmission",MessageBoxButtons.OKCancel,MessageBoxIcon.Question)!=DialogResult.OK)return;
            Begin(new(profile,request with{Revision=review.Revision,Confirm=true}));
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    private void Begin(WindowsCastLaunch launch)
    {
        if(session!=null || busy || LocalSessionGuard.Covered || LocalUsers.Locked || Storage.Root!=profile)return;
        try
        {
            var reviewed=engine.OpenReviewedWindowsCast(launch);
            activeId=reviewed.Id;opened=reviewed.File;file.Text=reviewed.Review.File.Name;
            session=new(Handle,reviewed.Review.Device.Id,opened.Name);
            deadline=Environment.TickCount64+45000;timer.Start();
            status.Text=(I18n.Get("Transfer to", "e65cec1ef6c7") + " ")+reviewed.Review.Device.Name+(" " + I18n.Get("is being built up.", "470ba7e77cd2"));
        }
        catch(Exception error)when(error is not OutOfMemoryException){End(error.Message);}
        RefreshControls();
    }
    private void Apply(string action,long value)
    {
        try{if(session!=null)session.Apply(action,value);}
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Get("Media action is not available at the moment.", "0df120fbe1cc");}
    }
    private void Tick()
    {
        if(session==null || activeId==null)return;
        if(LocalSessionGuard.Covered || !engine.WindowsDeviceAllowed(profile,true)){End();return;}
        try
        {
            foreach(var command in engine.TakeWindowsCastCommands(activeId))
            {
                if(command.Action=="stop"){End();return;}
                Apply(command.Action,command.Value);
            }
            var current=session.Current();paused=current.Paused;pause.Text=paused?I18n.Get("Next", "1e14bdf34c3b"):"Pause";
            string? issue=current.Failure<0?$"Windows-Medienfehler 0x{current.Failure:X8}":
                current.Error!=0?I18n.Get("Playback device has rejected media transmission (", "407e081d6edd")+current.Error+").":null;
            engine.SetWindowsCastState(activeId,current,issue);
            if(issue!=null){End(issue);return;}
            if(current.State==0){End();return;}
            if(current.State==4 && Environment.TickCount64>deadline){End("Time limit when establishing the connection.");return;}
            status.Text=current.Ended?I18n.Get("Replay ready.", "6555a517eaf3"):current.State switch
            {1=>I18n.Get("Related", "0338189c985e"),2=>paused?I18n.Get("Reproduction paused", "7fc98b02300c"):I18n.Get("Playback on the selected device", "04e8d88f95b3"),3=>I18n.Get("Is separated …", "a15489aafac3"),_=>I18n.Get("Connection is established …", "402a95217f0e")};
            updating=true;
            try
            {
                timeline.Enabled=current.Seekable && current.Duration>0;timeline.Tag=current.Duration;
                timeline.Value=current.Duration>0?(int)Math.Clamp(current.Position*timeline.Maximum/current.Duration,0,timeline.Maximum):0;
                volume.Value=Math.Clamp(current.Volume,0,100);
                time.Text=TimeSpan.FromMilliseconds(Math.Clamp(current.Position,0,604800000)).ToString(@"hh\:mm\:ss")+" / "+
                    TimeSpan.FromMilliseconds(Math.Clamp(current.Duration,0,604800000)).ToString(@"hh\:mm\:ss");
            }
            finally{updating=false;}
        }
        catch(Exception error)when(error is not OutOfMemoryException){End(error.Message);}
    }
    private void RefreshControls()
    {
        search.Enabled=kind.Enabled=start.Enabled=devices.Enabled=windowsRoute.Enabled=!busy && session==null;
        pause.Enabled=stop.Enabled=volume.Enabled=session!=null;
        if(session==null)timeline.Enabled=false;
    }
    private void End(string? issue=null)
    {
        timer.Stop();
        var closing=session;session=null;
        try{closing?.Dispose();}catch(Exception error)when(error is not OutOfMemoryException){}
        opened?.Dispose();opened=null;
        if(activeId is {} id)engine.SetWindowsCastState(id,null,issue,finish:true);
        activeId=null;
        if(!IsDisposed){status.Text=issue??I18n.Get("Transfer ended.", "0df8dd425c07");RefreshControls();}
    }
}
