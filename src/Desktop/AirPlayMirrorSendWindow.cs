using MultiTunnelDL.Core;

internal sealed class AirPlayMirrorSendWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Value){public override string ToString()=>Value.Name+" · "+Value.Address;}
    private sealed record CaptureChoice(WebRtcCaptureDevice? Device,string Caption){public override string ToString()=>Caption;}
    private sealed record ModeChoice(string Id,string Caption){public override string ToString()=>Caption;}
    private readonly Engine engine;
    private readonly ServiceView service;
    private readonly ComboBox adapter=new(){Width=330,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Private AirPlay network adapter", "07c15e4d5c4e")};
    private readonly ComboBox video=new(){Width=340,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Screen or camera", "87cef7df08bc")};
    private readonly ComboBox audio=new(){Width=340,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Optional sound source", "fd284fd4d48b")};
    private readonly ComboBox height=new(){Width=85,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Maximum image height", "2766540d9af0")};
    private readonly ComboBox fps=new(){Width=65,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Maximum frame rate", "e609b2865186")};
    private readonly ComboBox mode=new(){Width=350,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("AirPlay transmission type", "e04f71f71dcf")};
    private readonly NumericUpDown bitrate=new(){Width=100,Minimum=300,Maximum=12000,Increment=100,Value=4000,AccessibleName="Videodatenrate in kbit/s"};
    private readonly NumericUpDown minutes=new(){Width=75,Minimum=1,Maximum=120,Value=60,AccessibleName=I18n.Get("Release time in minutes", "6833d37ca975")};
    private readonly CheckBox cursor=new(){Text=I18n.Get("Show mouse cursors", "d805eb827cc6"),Checked=true,AutoSize=true};
    private readonly Button load=MainWindow.Button(I18n.Get("Loading recording equipment …", "bd4d0e30bfff")),start=MainWindow.Button(I18n.Get("Sharing the screen …", "6381eca7ee99"),true),
        stop=MainWindow.Button(I18n.Get("End of release", "5fe2681d3307"));
    private readonly Label status=new(){Dock=DockStyle.Fill,UseMnemonic=false,AccessibleName="AirPlay-Bildschirmfreigabe-Status"};
    private readonly System.Windows.Forms.Timer timer=new(){Interval=350};
    private readonly CancellationTokenSource work=new();
    private bool busy;
    internal AirPlayMirrorSendWindow(Engine engine,ServiceView service)
    {
        this.engine=engine;this.service=service;
        ServicesWindow.Style(this,"AirPlay-Bildschirmfreigabe · "+service.Name,new Size(740,480));
        MinimumSize=new Size(560,390);
        var table=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=9,Padding=new Padding(12),AutoScroll=true};
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,150));table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=0;i<8;i++)table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        ServicesWindow.Row(table,I18n.Get("Recipient", "2f3ce594bc51"),new Label{Text=service.Name+" · "+service.Url,AutoSize=true,UseMnemonic=false},0);
        foreach(var item in Engine.DeviceLinkAdapters())adapter.Items.Add(new AdapterChoice(item));
        if(service.TheaterBinding is {} binding)
        {
            var chosen=adapter.Items.Cast<AdapterChoice>().FirstOrDefault(item=>item.Value.Address==binding.Adapter&&item.Value.Id==binding.AdapterId);
            if(chosen!=null)adapter.SelectedItem=chosen;adapter.Enabled=false;
        }
        else if(adapter.Items.Count>0)adapter.SelectedIndex=0;
        ServicesWindow.Row(table,"Adapter",adapter,1);
        if(service.AirPlayPaired&&service.AirPlaySapWrapping)mode.Items.Add(new ModeChoice("fairplay-direct",I18n.Get("Direct mirroring · FairPlay", "a7c15a1e128f")));
        if(service.AirPlayPaired)mode.Items.Add(new ModeChoice("direct",I18n.Get("Direct mirroring · MultiTunnelDL receiver", "3b3502945feb")));
        if(service.AirPlayPaired||!service.AirPlaySapEnabled)mode.Items.Add(new ModeChoice("hls",service.AirPlayPaired?I18n.Get("Live-HLS · Coupled control", "3a3dbd343127"):I18n.Get("Live-HLS · classic AirPlay", "4ab9224d78b8")));
        if(!service.AirPlayPaired)mode.Items.Add(new ModeChoice("hls-transient",I18n.Get("Live-HLS · Temporary AirPlay Coupling", "59e616813aaa")));
        mode.SelectedIndex=0;ServicesWindow.Row(table,I18n.Get("Transmission type", "430214ba294c"),mode,2);
        ServicesWindow.Row(table,I18n.Get("Image source", "f2d20d83f8c5"),Bar(video,load,cursor),3);
        audio.Items.Add(new CaptureChoice(null,I18n.Get("Without clay", "1dd2b0d058d4")));audio.SelectedIndex=0;
        ServicesWindow.Row(table,"Tonquelle",audio,4);
        height.Items.AddRange([480,720,1080]);height.SelectedIndex=1;
        fps.Items.AddRange([15,24,30,60]);fps.SelectedIndex=2;
        ServicesWindow.Row(table,I18n.Get("Quality", "eb718207ad94"),Bar(height,new Label{Text="p",AutoSize=true},fps,new Label{Text="fps",AutoSize=true},bitrate,
            new Label{Text="kbit/s",AutoSize=true}),5);
        ServicesWindow.Row(table,I18n.Get("Duration", "668cbe316167"),Bar(minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true}),6);
        ServicesWindow.Row(table,I18n.Get("Share", "3c540fe0d6fe"),Bar(start,stop),7);
        table.Controls.Add(status,0,8);table.SetColumnSpan(status,2);
        Controls.Add(table);
        load.Click+=async(_,_)=>await Run(LoadDevices);
        start.Click+=async(_,_)=>await Run(Start);
        stop.Click+=(_,_)=>{var current=engine.AirPlayMirrorSendCurrent();if(current.Id!=null&&MessageBox.Show(this,
            (I18n.Get("The current AirPlay screen sharing", "4217c5e53ff6") + " ")+current.Receiver+(" " + I18n.Get("Finish?", "5410b8045a36")),"AirPlay",MessageBoxButtons.YesNo,MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2)==DialogResult.Yes)engine.StopAirPlayMirrorSend(new(current.Id,true));RefreshStatus();};
        video.SelectedIndexChanged+=(_,_)=>RefreshStatus();
        mode.SelectedIndexChanged+=(_,_)=>RefreshStatus();
        adapter.SelectedIndexChanged+=(_,_)=>RefreshStatus();
        timer.Tick+=(_,_)=>RefreshStatus();timer.Start();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();work.Cancel();work.Dispose();};
        RefreshStatus();
    }
    private static FlowLayoutPanel Bar(params Control[] controls)
    {
        var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};bar.Controls.AddRange(controls);return bar;
    }
    private async Task LoadDevices()
    {
        var devices=await engine.ReadWebRtcCaptureDevices(work.Token);
        if(IsDisposed)return;
        video.Items.Clear();audio.Items.Clear();audio.Items.Add(new CaptureChoice(null,I18n.Get("Without clay", "1dd2b0d058d4")));
        foreach(var item in devices)
        {
            var choice=new CaptureChoice(item,item.Name);
            if(item.Kind is "screen" or "camera")video.Items.Add(choice);
            else if(item.Kind=="audio")audio.Items.Add(choice);
        }
        if(video.Items.Count>0)video.SelectedIndex=0;audio.SelectedIndex=0;
    }
    private async Task Start()
    {
        if(adapter.SelectedItem is not AdapterChoice selection||video.SelectedItem is not CaptureChoice {Device:{} source}||mode.SelectedItem is not ModeChoice transport)
            throw new FormatException(I18n.Get("Select a private adapter and image source.", "f3023319e689"));
        var sound=(audio.SelectedItem as CaptureChoice)?.Device;
        var request=new AirPlayMirrorSendRequest(service.Name,selection.Value.Address,new(
            Screen:source.Kind=="screen"?source.Id:null,Camera:source.Kind=="camera"?source.Id:null,Audio:sound?.Id,Cursor:cursor.Checked),
            selection.Value.Id,(int)height.SelectedItem!,(int)fps.SelectedItem!,(int)bitrate.Value,(int)minutes.Value,Mode:transport.Id);
        var review=engine.PreviewAirPlayMirrorSend(request);
        if(MessageBox.Show(this,(I18n.Get("The following source per", "92be52ae2361") + " ")+transport.Caption+(" " + I18n.Get("Showing?", "143029bfe2e6") + "\n\n")+
            review.Source+"\n"+review.Receiver+"\n"+review.Height+(I18n.Get("p · up to", "8999f29057d9") + " ")+review.Fps+" fps · "+review.Minutes+(" " + I18n.Get("Minutes", "135cc4d303fb")),
            "AirPlay-Bildschirmfreigabe",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        _=await engine.StartAirPlayMirrorSend(request with{Revision=review.Revision,Confirm=true},work.Token);
    }
    private async Task Run(Func<Task> action)
    {
        if(busy||LocalUsers.Locked||LocalSessionGuard.Covered)return;busy=true;RefreshStatus();
        try{await action();}
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            if(!IsDisposed&&error is not OperationCanceledException)MessageBox.Show(this,I18n.Display(error.Message),"AirPlay",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
        finally{busy=false;if(!IsDisposed)RefreshStatus();}
    }
    private void RefreshStatus()
    {
        if(IsDisposed||LocalSessionGuard.Covered||LocalUsers.Locked)return;
        var current=engine.AirPlayMirrorSendCurrent();
        bool running=current.State is "connecting" or "negotiating" or "capturing" or "sending";
        string selected=(mode.SelectedItem as ModeChoice)?.Id??"";
        bool usable=adapter.SelectedItem is AdapterChoice item&&((selected is "direct" or "fairplay-direct")||!System.Net.IPAddress.Parse(item.Value.Address).IsIPv6LinkLocal);
        start.Enabled=!busy&&!running&&video.SelectedItem!=null&&usable;
        stop.Enabled=!busy&&running;load.Enabled=video.Enabled=audio.Enabled=height.Enabled=fps.Enabled=bitrate.Enabled=minutes.Enabled=cursor.Enabled=mode.Enabled=!busy&&!running;
        adapter.Enabled=!busy&&!running&&service.TheaterBinding==null;
        status.Text=current.Id==null?(selected is "direct" or "fairplay-direct"?I18n.Get("The receiver must offer the selected direct encrypted mirroring.", "a390a08e1d66"):
            I18n.Get("Load recording equipment. Live-HLS uses a local media buffer with several seconds delay.", "0f01de7293a8")) :
            (current.State switch{"connecting"=>I18n.Get("Connecting devices", "27930156a93c"),"negotiating"=>I18n.Get("Compatible image and sound", "43d5ed1aaae0"),"capturing"=>I18n.Get("Recording starts", "62fbc999405a"),
                "sending"=>I18n.Get("Live release", "ebcb79a6b8bf"),"failed"=>I18n.Get("Error", "f6cc01cb7edb"),"stopped"=>"Ended",_=>"Ready"})+
            (current.Encrypted?((current.Transport is "direct" or "fairplay-direct")?(" " + I18n.Get("· Encrypted", "f2c26a812edd")):(" " + I18n.Get("· Control channel encrypted", "580a2aa82a4e"))):"")+(current.FairPlayAuthenticated?(" " + I18n.Get("· FairPlay confirmed", "760bb420d3c3")):"")+" · "+current.Receiver+" · "+
            ((current.Transport is "direct" or "fairplay-direct")?current.Width+" × "+current.Height+" · "+current.VideoFrames.ToString("N0")+(" " + I18n.Get("Images ·", "92913c4f0b23") + " ")+current.AudioPackets.ToString("N0")+" Tonpakete":
                current.Segments.ToString("N0")+(" " + I18n.Get("Segments ·", "1a9228011e84") + " ")+current.BufferedSeconds.ToString("0.0")+" s Puffer")+
            " · "+TheaterMediaOptionsWindow.Bytes(current.Bytes)+
            (current.Retransmissions>0?" · "+current.Retransmissions+(" " + I18n.Get("Repetitions", "b93838e6408f")):"")+(current.Issue==null?"":"\n"+current.Issue);
    }
}
