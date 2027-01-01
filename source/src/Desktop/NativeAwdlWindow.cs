using MultiTunnelDL.Core;
using System.Globalization;

internal sealed class NativeAwdlWindow:Form
{
    private sealed record CardChoice(NativeAwdlCard Card)
    {
        public override string ToString()=>Card.Name+" · "+Card.HardwareId+
            (Card.Helper.Length==0?(" " + I18n.Get("· Backend is missing", "43a9566b7abe")):Card.Problem==null?"":" · Code "+Card.Problem);
    }
    private sealed record MonitorChoice(AwdlMonitorCard Card)
    {public override string ToString()=>Card.Name+(" " + I18n.Get("· Channel", "5ee65e3472ed") + " ")+Card.Channel+" · "+Card.Mac;}
    private readonly Engine engine;
    private readonly TextBox radio=new(){Dock=DockStyle.Fill,AccessibleName="Rohfunkprogramm"},wintun=new(){Dock=DockStyle.Fill,AccessibleName="Wintun DLL"},
        firmware=new(){Dock=DockStyle.Fill,AccessibleName=I18n.Get("Firmware folders", "f73d26dac05e")},name=new(){Text="MultiTunnelDL",Dock=DockStyle.Fill,AccessibleName=I18n.Get("Local device name", "bc827fd0e9f9")},
        country=new(){MaxLength=2,Width=65,AccessibleName=I18n.Get("Country code", "da4fbb0fb000")};
    private readonly ComboBox cards=new(){DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Fill,AccessibleName=I18n.Get("Dedicated AWDL radio card", "a1aa40b24363")};
    private readonly ComboBox monitorCards=new(){DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Fill,AccessibleName=I18n.Get("Existing Npcap monitor radio card", "df752e982bc0")};
    private readonly NumericUpDown pid=new(){Minimum=1,Maximum=int.MaxValue,Width=135,AccessibleName=I18n.Get("Process ID of the raw radio program", "d27b874ccfce")},
        minutes=new(){Minimum=1,Maximum=120,Value=15,Width=80,AccessibleName=I18n.Get("Maturity in minutes", "043151dc4e49")};
    private readonly CheckBox attach=new(){Text=I18n.Get("Use existing dedicated raw radio process", "79868ffae9b8"),AutoSize=true},
        monitor=new(){Text=I18n.Get("Use existing Npcap monitor mode (fixed channel)", "978a58008384"),AutoSize=true},
        channel6=new(){Text="6 (2,4 GHz)",Checked=true,AutoSize=true},channel44=new(){Text="44 (5 GHz)",Checked=true,AutoSize=true},
        channel149=new(){Text=I18n.Get("149 (5 GHz, USA/Canada)", "3c86aac3d316"),AutoSize=true};
    private readonly Label status=new(){Dock=DockStyle.Bottom,Height=86,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("Native AWDL status", "e32e28ee5011")};
    private readonly ListView peers=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("Visible AWDL radio equipment", "d59980742e3e")};
    private readonly Button start=MainWindow.Button(I18n.Get("Check and start …", "1475726570de"),true),stop=MainWindow.Button(I18n.Get("End of radio link", "f5407567beeb")),choose=MainWindow.Button(I18n.Get("Adapt adapters", "691151ed4639")),
        refresh=MainWindow.Button(I18n.Get("Radio cards update", "d541b2a1aa6b"));
    private readonly CancellationTokenSource lifetime=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=1000};
    private bool busy;
    private string? previousRadio;
    internal LocalLinkAdapter? SelectedAdapter{get;private set;}
    internal NativeAwdlWindow(Engine engine)
    {
        this.engine=engine;
        ServicesWindow.Style(this,I18n.Get("AirDrop · Own AWDL radio link", "1df848abc5ea"),new Size(1050,730));MinimumSize=new Size(720,480);
        try{country.Text=RegionInfo.CurrentRegion.TwoLetterISORegionName;}catch(ArgumentException){country.Text="";}
        var form=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=3,Padding=new Padding(10),GrowStyle=TableLayoutPanelGrowStyle.AddRows};
        form.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,195));form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        form.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        void Row(string label,Control input,Control? action=null)
        {
            int row=form.RowCount++;form.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            form.Controls.Add(new Label{Text=label,AutoSize=true,Anchor=AnchorStyles.Left,UseMnemonic=false},0,row);
            form.Controls.Add(input,1,row);
            if(action!=null)form.Controls.Add(action,2,row);
        }
        Button Browse(TextBox target,string filter)
        {
            var button=MainWindow.Button(I18n.Get("Select …", "bdf6776cc67c"));
            button.Click+=(_,_)=>{using var dialog=new OpenFileDialog{Filter=filter,CheckFileExists=true,Multiselect=false};
                if(dialog.ShowDialog(this)==DialogResult.OK)target.Text=dialog.FileName;};
            return button;
        }
        var hint=new Label{Text=(I18n.Get("For your own AWDL link, an already set up, separate radio card or a dedicated", "8621c707d2c2") + " ")+
            I18n.Get("When it is launched, a temporary IPv6 adapter for local AirDrop transmissions is created.", "6b6c7b2aaadf"),
            AutoSize=true,MaximumSize=new Size(800,0),UseMnemonic=false};
        Row("Funklink",hint);
        Row("Npcap-Monitor",monitor);
        Row("Monitor-Funkkarte",monitorCards);
        Row("Funkkarte",cards,refresh);
        Row("Rohfunkprogramm",radio,Browse(radio,"Funkprogramm (*.exe)|*.exe"));
        Row(I18n.Get("Virtual IP adapter", "1af30abed71d"),wintun,Browse(wintun,"Wintun (wintun.dll)|wintun.dll"));
        var folder=MainWindow.Button(I18n.Get("Select …", "bdf6776cc67c"));
        folder.Click+=(_,_)=>{using var dialog=new FolderBrowserDialog{Description=I18n.Get("Select firmware folder of the radio module", "a783e4b587f0"),ShowNewFolderButton=false};
            if(dialog.ShowDialog(this)==DialogResult.OK)firmware.Text=dialog.SelectedPath;};
        Row(I18n.Get("Firmware folders", "f73d26dac05e"),firmware,folder);
        Row(I18n.Get("Existing process", "2bb42054c61f"),attach);
        Row(I18n.Get("Process ID", "287a804268f6"),pid);
        Row(I18n.Get("Device name", "a3865c570e51"),name);
        var channelPanel=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,WrapContents=true};
        channelPanel.Controls.AddRange([channel6,channel44,channel149]);Row(I18n.Get("Allowed radio channels", "ad2c3fb368db"),channelPanel);
        var options=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill};
        options.Controls.AddRange([country,new Label{Text=I18n.Get("Duration (minutes)", "239b620fd67a"),AutoSize=true,Margin=new Padding(16,6,4,0)},minutes]);
        Row(I18n.Get("Actual location", "305ef0b5dab5"),options);
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,Padding=new Padding(8)};
        buttons.Controls.AddRange([start,stop,choose]);
        peers.Columns.Add(I18n.Get("Device", "b32db78620d9"),210);peers.Columns.Add(I18n.Get("IPv6 adapter address", "7a374b7f01a0"),300);peers.Columns.Add("MAC",180);peers.Columns.Add(I18n.Get("Channel", "fe59abe12ce9"),80);
        Controls.AddRange([peers,status,buttons,form]);
        attach.CheckedChanged+=(_,_)=>{if(attach.Checked)monitor.Checked=false;Buttons();};
        monitor.CheckedChanged+=(_,_)=>{
            if(monitor.Checked)
            {
                attach.Checked=false;previousRadio=radio.Text;radio.Text=AwdlMonitorInventory.LibraryPath;SelectMonitorChannel();
            }
            else if(previousRadio!=null){radio.Text=previousRadio;previousRadio=null;}
            Buttons();
        };
        monitorCards.SelectedIndexChanged+=(_,_)=>{if(monitor.Checked)SelectMonitorChannel();Buttons();};
        country.TextChanged+=(_,_)=>Buttons();
        refresh.Click+=async(_,_)=>await Run(LoadCards);
        start.Click+=async(_,_)=>await Run(StartRadio);
        stop.Click+=async(_,_)=>await Run(StopRadio);
        choose.Click+=(_,_)=>Choose();
        timer.Tick+=(_,_)=>RenderStatus();
        Shown+=async(_,_)=>{await Run(LoadCards);if(!IsDisposed){RenderStatus();timer.Start();}};
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Cancel();lifetime.Dispose();};
        Buttons();
    }
    private bool Unlocked=>!LocalUsers.Locked&&!LocalSessionGuard.Covered;
    private void Buttons()
    {
        if(IsDisposed)return;
        if(!Unlocked){start.Enabled=stop.Enabled=choose.Enabled=refresh.Enabled=false;return;}
        var state=engine.NativeAwdlCurrent();
        bool active=state.State is "starting" or "ready";
        start.Enabled=!busy&&!active;stop.Enabled=!busy&&active;choose.Enabled=!busy&&state.State=="ready";
        refresh.Enabled=!busy&&!active;
        cards.Enabled=firmware.Enabled=!busy&&!active&&!attach.Checked&&!monitor.Checked;
        monitorCards.Enabled=!busy&&!active&&monitor.Checked;
        pid.Enabled=!busy&&!active&&attach.Checked;
        attach.Enabled=monitor.Enabled=wintun.Enabled=name.Enabled=country.Enabled=minutes.Enabled=!busy&&!active;
        radio.Enabled=channel6.Enabled=channel44.Enabled=!busy&&!active&&!monitor.Checked;
        channel149.Enabled=!busy&&!active&&!monitor.Checked&&(country.Text.Equals("US",StringComparison.OrdinalIgnoreCase)||
            country.Text.Equals("CA",StringComparison.OrdinalIgnoreCase));
        if(!channel149.Enabled&&!active&&!monitor.Checked)channel149.Checked=false;
    }
    private async Task LoadCards()
    {
        var result=await Task.Run(Engine.NativeAwdlCards,lifetime.Token);
        var existing=await Task.Run(Engine.NativeAwdlMonitorCards,lifetime.Token);
        if(IsDisposed)return;
        var previous=(cards.SelectedItem as CardChoice)?.Card.InstanceId;
        cards.Items.Clear();foreach(var card in result)cards.Items.Add(new CardChoice(card));
        cards.SelectedItem=cards.Items.Cast<CardChoice>().FirstOrDefault(item=>item.Card.InstanceId==previous)??
            cards.Items.Cast<CardChoice>().FirstOrDefault();
        string? priorMonitor=(monitorCards.SelectedItem as MonitorChoice)?.Card.InterfaceId;
        monitorCards.Items.Clear();foreach(var card in existing)monitorCards.Items.Add(new MonitorChoice(card));
        monitorCards.SelectedItem=monitorCards.Items.Cast<MonitorChoice>().FirstOrDefault(item=>item.Card.InterfaceId==priorMonitor)??
            monitorCards.Items.Cast<MonitorChoice>().FirstOrDefault();
        if(result.Length==0&&existing.Length==0)status.Text=I18n.Get("No dedicated AWDL or already set up monitor radio card available.", "430265ad1c92");
    }
    private void SelectMonitorChannel()
    {
        if(monitorCards.SelectedItem is not MonitorChoice selected)return;
        channel6.Checked=selected.Card.Channel==6;channel44.Checked=selected.Card.Channel==44;channel149.Checked=selected.Card.Channel==149;
    }
    private async Task StartRadio()
    {
        int[] channels=new[]{channel6.Checked?6:0,channel44.Checked?44:0,channel149.Checked?149:0}.Where(x=>x>0).ToArray();
        var selectedMonitor=monitor.Checked?monitorCards.SelectedItem as MonitorChoice??throw new FormatException(I18n.Get("Select a prepared monitor radio card.", "fe9f8644db2a")):null;
        if(selectedMonitor!=null)channels=[selectedMonitor.Card.Channel];
        var request=new NativeAwdlRequest(radio.Text,wintun.Text,name.Text,country.Text,channels,(int)minutes.Value,
            attach.Checked||monitor.Checked?null:(cards.SelectedItem as CardChoice)?.Card.InstanceId,
            attach.Checked||monitor.Checked?null:firmware.Text,attach.Checked?(int)pid.Value:null,MonitorInterface:selectedMonitor?.Card.InterfaceId);
        var preview=await Task.Run(()=>engine.PreviewNativeAwdl(request),lifetime.Token);
        if(IsDisposed||!Unlocked)return;
        string text=(preview.Monitor?.Name??preview.Card?.Name??(I18n.Get("Existing radio process", "fec8c9941d38") + " ")+preview.ProcessId)+Environment.NewLine+
            (I18n.Get("Channels", "d459d5e6a2b8") + " ")+string.Join(", ",preview.Channels)+" · "+preview.Country+" · "+preview.Minutes+(" " + I18n.Get("Minutes", "135cc4d303fb"))+Environment.NewLine+
            "Funkprogramm: "+preview.RadioPath+Environment.NewLine+"SHA-256 "+preview.RadioSha256+Environment.NewLine+
            "Wintun: "+preview.WintunPath+Environment.NewLine+"SHA-256 "+preview.WintunSha256+Environment.NewLine+Environment.NewLine+
            (I18n.Get("Activate this dedicated radio link now and create a temporary virtual adapter?", "edd13c242adb") + " ")+
            I18n.Get("Windows can set up the Wintun driver.", "df1ff13a0f0b");
        if(MessageBox.Show(this,text,Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        if(!Unlocked||IsDisposed)return;
        await Task.Run(()=>engine.StartNativeAwdl(request with{Revision=preview.Revision,Confirm=true},lifetime.Token),lifetime.Token);
        RenderStatus();
    }
    private async Task StopRadio()
    {
        var state=engine.NativeAwdlCurrent();
        if(state.Id==null)return;
        if(MessageBox.Show(this,"End this AWDL radio link and its local broadcasts?",Text,MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes&&Unlocked)
            await engine.StopNativeAwdl(new(state.Id,true),lifetime.Token);
        RenderStatus();
    }
    private void Choose()
    {
        if(!Unlocked)return;
        var state=engine.NativeAwdlCurrent();
        if(state.State!="ready")return;
        SelectedAdapter=Engine.DeviceLinkAdapters().FirstOrDefault(item=>item.Name==state.Adapter&&item.Address==state.Address&&item.NativeAwdl);
        if(SelectedAdapter!=null)DialogResult=DialogResult.OK;
        else status.Text=I18n.Get("The selected AWDL adapter is currently not available.", "71fe1383cd87");
    }
    private void RenderStatus()
    {
        if(IsDisposed||!Unlocked||busy)return;
        try
        {
            var current=engine.NativeAwdlCurrent();
            status.Text=(current.State switch{"starting"=>I18n.Get("AWDL radio link starts …", "9b75ca705980"),"ready"=>I18n.Get("AWDL radio link ready", "2b42a8b7604e"),
                "failed"=>I18n.Get("AWDL radio link could not be started", "1c4b40604594"),"stopped"=>I18n.Get("AWDL radio link terminated", "08a471622cb6"),_=>current.State})+
                (current.Address==null?"":" · "+current.Address+(" " + I18n.Get("· Channel", "5ee65e3472ed") + " ")+current.Channel)+
                " · "+current.Received+(" " + I18n.Get("Receive bytes ·", "3f09a2001e9d") + " ")+current.Sent+(" " + I18n.Get("Bytes sent", "d9d4d4c86de5"))+
                (current.Master==null?"":Environment.NewLine+"Timer "+current.Master+" · windows "+(current.Window+1)+
                (" " + I18n.Get("· Deviation", "80f40ba9e4b1") + " ")+current.JitterMicroseconds+" µs · "+current.ActionFrames+(" " + I18n.Get("Radio announcements ·", "870a7d686e7f") + " ")+current.ChannelChanges+" Kanalwechsel")+
                (current.Aggregates==0&&current.WaitingConnections==0&&current.RecoveredConnections==0&&current.ExpiredConnections==0?"":
                    Environment.NewLine+current.Aggregates+" bundled radio frames · "+current.WaitingConnections+" waiting connections · "+
                    current.RecoveredConnections+(" " + I18n.Get("adopted ·", "85bbc8e8650f") + " ")+current.ExpiredConnections+" verfallen")+
                (current.Issue==null?"":Environment.NewLine+current.Issue);
            peers.BeginUpdate();peers.Items.Clear();
            foreach(var peer in current.Peers??[])peers.Items.Add(new ListViewItem([peer.Name,peer.Address,peer.Mac,peer.Synchronized?peer.Channel.ToString():I18n.Get("Synchronisation …", "4cd0d0e86d73")]));
            peers.EndUpdate();Buttons();
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    private async Task Run(Func<Task> action)
    {
        if(busy||!Unlocked)return;
        busy=true;Buttons();
        try{await action();}
        catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
        finally{busy=false;if(!IsDisposed)Buttons();}
    }
}
