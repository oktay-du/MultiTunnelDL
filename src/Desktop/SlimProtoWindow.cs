using MultiTunnelDL.Core;

internal sealed class SlimProtoWindow:Form
{
    private sealed record ProfileChoice(PrivateMediaProfileView Value)
    {public override string ToString()=>Value.Name+" · "+Value.Peer+":"+Value.Port;}
    private sealed record OutputChoice(SnapcastAudioDevice Value){public override string ToString()=>Value.Name;}
    private readonly Engine engine;
    private readonly ComboBox profiles=new(){Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Lyrion-Musikserver"},
        outputs=new(){Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Windows-Audioausgabe"};
    private readonly TextBox name=new(){Dock=DockStyle.Fill,Text="MultiTunnelDL",MaxLength=64,AccessibleName="Squeezebox-Spielername"};
    private readonly NumericUpDown port=new(){Minimum=1,Maximum=65535,Value=3483,Width=100,AccessibleName="SlimProto-Steuerport"},
        minutes=new(){Minimum=1,Maximum=240,Value=120,Width=90,AccessibleName=I18n.Get("Session time in minutes", "419ea01693a4")},
        buffer=new(){Minimum=50,Maximum=2000,Increment=50,Value=200,Width=90,AccessibleName=I18n.Get("Audio buffer in milliseconds", "c2b418ca6296")},
        volume=new(){Minimum=0,Maximum=100,Value=75,Width=75,AccessibleName=I18n.Get("Local volume in percentage", "dc5ede6810fb")};
    private readonly CheckBox mute=new(){Text=I18n.Get("Silent", "d9b25d566f67"),AutoSize=true,AccessibleName=I18n.Get("Mute local audio output", "14bced8f09f1")};
    private readonly Label state=new(){Dock=DockStyle.Fill,UseMnemonic=false,AccessibleName=I18n.Get("LMS player status", "9d16873e580b")};
    private readonly Button start=MainWindow.Button(I18n.Get("Connecting players …", "387df8c8d3ef"),true),stop=MainWindow.Button(I18n.Get("Players separately", "0a13dca9dff4"));
    private readonly System.Windows.Forms.Timer timer=new(){Interval=400};
    private bool refreshing;
    internal SlimProtoWindow(Engine engine,string? profile=null)
    {
        this.engine=engine;ServicesWindow.Style(this,I18n.Get("Lyrion · Local squeezebox player", "0d7f9403b05f"),new Size(680,420));MinimumSize=new Size(540,360);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=7,AutoScroll=true,Padding=new Padding(14)};
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,180));layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=0;i<6;i++)layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        void Row(int index,string caption,Control control)
        {layout.Controls.Add(new Label{Text=caption,AutoSize=true,Anchor=AnchorStyles.Left},0,index);layout.Controls.Add(control,1,index);}
        FlowLayoutPanel Bar(params Control[] items)
        {var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};panel.Controls.AddRange(items);return panel;}
        var edit=MainWindow.Button("LMS-Profile …");edit.Click+=(_,_)=>Run(()=>
        {using var window=new PrivateMediaWindow(engine,"lms");window.ShowDialog(this);LoadProfiles();});
        var refresh=MainWindow.Button(I18n.Get("Update audio equipment", "f75cfb71ab33"));refresh.Click+=(_,_)=>Run(LoadOutputs);
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.DialogResult=DialogResult.Cancel;
        Row(0,"Musikserver",profiles);Row(1,"Spielername",name);Row(2,I18n.Get("Audio equipment", "9a6ecb69d0c3"),outputs);
        Row(3,I18n.Get("Meeting", "8573223f76fc"),Bar(port,new Label{Text="Port",AutoSize=true},minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true},buffer,new Label{Text="ms Puffer",AutoSize=true}));
        Row(4,I18n.Get("Local volume", "e4f171057138"),Bar(volume,new Label{Text="%",AutoSize=true},mute));
        Row(5,"",Bar(start,stop,edit,refresh,close));layout.Controls.Add(state,0,6);layout.SetColumnSpan(state,2);
        Controls.Add(layout);CancelButton=close;LoadProfiles(profile);LoadOutputs();
        start.Click+=(_,_)=>Run(Start);stop.Click+=(_,_)=>Run(()=>
        {
            var view=engine.SlimProtoCurrent();
            if(view.Id!=null&&MessageBox.Show(this,"Separate the running LMS player?","Lyrion",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return;
            if(view.Id!=null)engine.ControlSlimProto(new(view.Id,"stop",Confirm:true));
        });
        volume.ValueChanged+=(_,_)=>Local("volume");mute.CheckedChanged+=(_,_)=>Local("mute");
        timer.Tick+=(_,_)=>RefreshStatus();timer.Start();FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();};
        RefreshStatus();
    }
    private void Run(Action action)
    {
        if(LocalSessionGuard.Covered||LocalUsers.Locked)return;
        try{action();RefreshStatus();}
        catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(this,I18n.Display(error.Message),"Lyrion");}
    }
    private void LoadProfiles(string? id=null)
    {
        id??=(profiles.SelectedItem as ProfileChoice)?.Value.Id;
        profiles.Items.Clear();foreach(var item in engine.PrivateMediaProfiles().Where(item=>item.Kind=="lms"))profiles.Items.Add(new ProfileChoice(item));
        if(profiles.Items.Count>0)profiles.SelectedIndex=Math.Max(0,profiles.Items.Cast<ProfileChoice>().ToList().FindIndex(item=>item.Value.Id==id));
    }
    private void LoadOutputs()
    {
        int? id=(outputs.SelectedItem as OutputChoice)?.Value.Id;
        outputs.Items.Clear();foreach(var item in engine.SnapcastCapabilities().Devices)outputs.Items.Add(new OutputChoice(item));
        if(outputs.Items.Count>0)outputs.SelectedIndex=Math.Max(0,outputs.Items.Cast<OutputChoice>().ToList().FindIndex(item=>item.Value.Id==id));
    }
    private void Start()
    {
        if(profiles.SelectedItem is not ProfileChoice profile||outputs.SelectedItem is not OutputChoice output)
            throw new FormatException(I18n.Get("Select Music Server and Windows Audio Device.", "8fd14f1564b5"));
        if(MessageBox.Show(this,$"{I18n.Get("The local player", "0bc6dcc59c00")}{name.Text}{I18n.Get("‘ with", "c1e47c5b10ea")} {profile.Value.Name} Connecting?\n"+
            $"Steuerport {port.Value}, Datenport {profile.Value.Port} · {output.Value.Name}\nThe selected music server can control playback.",
            "LMS players",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        var view=engine.StartSlimProto(new(profile.Value.Id,name.Text,(int)port.Value,(int)minutes.Value,output.Value.Id,output.Value.Name,
            (int)buffer.Value,(int)volume.Value,true));
        if(view.Id!=null&&mute.Checked)engine.ControlSlimProto(new(view.Id,"mute",Enabled:true,Confirm:true));
    }
    private void Local(string action)
    {
        if(refreshing||LocalSessionGuard.Covered||LocalUsers.Locked)return;
        var view=engine.SlimProtoCurrent();
        if(view.Id==null||view.State is "idle" or "stopped" or "failed")return;
        Run(()=>engine.ControlSlimProto(new(view.Id,action,Volume:action=="volume"?(int)volume.Value:null,
            Enabled:action=="mute"?mute.Checked:null,Confirm:true)));
    }
    internal static string Describe(SlimProtoPlayerStatus current)
    {
        string message=current.Issue??(current.State switch
        {
            "connecting"=>I18n.Get("LMS connection is established …", "493820f7cf06"),"ready"=>I18n.Get("Connected · Waiting for playback", "4cae827a00dc"),
            "buffering"=>I18n.Get("Audio is buffered …", "7aae5956c135"),"buffered"=>I18n.Get("Audio is ready", "f2bbe4b8b6c5"),"paused"=>"Pause",
            "playing"=>I18n.Get("Playback is ongoing", "f538d5293757"),"stopped"=>I18n.Get("Players separately.", "c7bf623243f9"),_=>I18n.Get("Ready.", "3fd371040d28")
        });
        if(current.Id!=null)
        {
            message+=" · "+current.Name+" · "+current.PlayerId;
            if(!string.IsNullOrEmpty(current.Title))message+="\n"+current.Title;
            message+=$"\n{TimeSpan.FromMilliseconds(Math.Max(0,current.PositionMs)):g} · {current.BufferedMs} ms Puffer · {current.ReceivedBytes:N0} Bytes · {current.Underruns:N0} {I18n.Get("Misfire ·", "cd27d4dc511e")} {current.PreparedTracks} {I18n.Get("Prepared titles ·", "578aabdd9b94")} {current.ContinuousTransitions:N0} {I18n.Get("Continuously buffered transitions", "03500276ba61")}";
        }
        return message;
    }
    private void RefreshStatus()
    {
        if(IsDisposed||LocalSessionGuard.Covered||LocalUsers.Locked)return;
        try
        {
            var view=engine.SlimProtoCurrent();
            bool active=view.Id!=null&&view.State is not ("idle" or "stopped" or "failed");
            profiles.Enabled=outputs.Enabled=name.Enabled=port.Enabled=minutes.Enabled=buffer.Enabled=!active;
            start.Enabled=!active&&profiles.SelectedItem!=null&&outputs.SelectedItem!=null;stop.Enabled=active;
            state.Text=Describe(view);
            if(active){refreshing=true;try{volume.Value=view.Volume;mute.Checked=view.Muted;}finally{refreshing=false;}}
        }
        catch(Exception error)when(error is IOException or InvalidOperationException){state.Text=I18n.Display(error.Message);}
    }
}
