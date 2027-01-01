using MultiTunnelDL.Core;

internal sealed class MiracastSendWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Value){public override string ToString()=>Value.Name+" · "+Value.Address;}
    private sealed record CaptureChoice(WebRtcCaptureDevice? Device,string Text){public override string ToString()=>Text;}
    private sealed record ConnectionChoice(string Id,string Text){public override string ToString()=>Text;}
    private readonly Engine engine;
    private readonly ComboBox adapter=new(){Width=350,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Miracast-Sendeadapter"},
        video=new(){Width=330,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Screen or camera", "87cef7df08bc")},
        audio=new(){Width=330,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Tonquelle"},
        connection=new(){Width=350,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Miracast-Verbindungsart"},
        security=new(){Width=220,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Miracast-Infrastruktursicherheit"},
        height=new(){Width=80,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Maximum image height", "2766540d9af0")},
        fps=new(){Width=75,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Maximum frame rate", "e609b2865186")};
    private readonly TextBox receiver=new(){Dock=DockStyle.Fill,MaxLength=96,AccessibleName=I18n.Get("Private IP address of the Miracast receiver", "2d8a00df93f9")};
    private readonly TextBox fingerprint=new(){Dock=DockStyle.Fill,MaxLength=128,PlaceholderText=I18n.Get("Optional SHA-256 fingerprint", "360bfb740925"),
        AccessibleName=I18n.Get("Miracast recipient's certificate fingerprint", "a85d9c8f6a11")};
    private readonly NumericUpDown port=new(){Minimum=1024,Maximum=65535,Value=7236,Width=95,AccessibleName="Miracast-Quellenport"},
        bitrate=new(){Minimum=300,Maximum=12000,Increment=100,Value=4000,Width=100,AccessibleName="Videodatenrate in kbit/s"},
        minutes=new(){Minimum=1,Maximum=120,Value=30,Width=80,AccessibleName=I18n.Get("Release time in minutes", "6833d37ca975")};
    private readonly CheckBox cursor=new(){Text=I18n.Get("Show mouse cursors", "d805eb827cc6"),Checked=true,AutoSize=true};
    private readonly Label status=new(){Dock=DockStyle.Fill,UseMnemonic=false,AccessibleName=I18n.Get("Miracast broadcast status", "faab120d156f")};
    private readonly Button load=MainWindow.Button(I18n.Get("Loading recording equipment …", "bd4d0e30bfff")),start=MainWindow.Button(I18n.Get("Release …", "91564992256f"),true),
        stop=MainWindow.Button(I18n.Get("End of release", "5fe2681d3307"));
    private readonly CancellationTokenSource lifetime=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=400};
    private readonly WindowsDirectEndpoint? exactEndpoint;
    private bool busy;
    internal MiracastSendWindow(Engine engine,WindowsDirectEndpoint? endpoint=null)
    {
        this.engine=engine;exactEndpoint=endpoint;
        ServicesWindow.Style(this,I18n.Get("Miracast · Send screen", "a2fcf531e4c3"),new Size(760,560));MinimumSize=new Size(580,440);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=11,Padding=new Padding(12),AutoScroll=true};
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,160));layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=0;i<10;i++)layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        foreach(var item in Engine.DeviceLinkAdapters().Where(item=>!item.NativeAwdl).OrderByDescending(item=>item.WirelessDirect))
            adapter.Items.Add(new AdapterChoice(item));
        if(adapter.Items.Count>0)adapter.SelectedIndex=0;
        connection.Items.AddRange([new ConnectionChoice("direct",I18n.Get("Connected Wi-Fi Direct receiver", "0e8de0f0faab")),
            new ConnectionChoice("mice",I18n.Get("Infrastructure (MS-MICE) · Direct local stream", "7c4b0ef3fa47"))]);
        connection.SelectedIndex=0;
        security.Items.AddRange([new ConnectionChoice("dtls",I18n.Get("DTLS · Confirm device identity", "51ca6d609160")),new ConnectionChoice("pin",I18n.Get("DTLS + Receiver PIN", "80d6a89591b4")),
            new ConnectionChoice("none",I18n.Get("Without DTLS", "7f65afb6e1d1"))]);security.SelectedIndex=0;
        if(endpoint!=null)
        {
            adapter.SelectedItem=adapter.Items.Cast<AdapterChoice>().FirstOrDefault(item=>item.Value.Id==endpoint.AdapterId&&item.Value.Address==endpoint.Adapter);
            receiver.Text=endpoint.Peer;
        }
        height.Items.AddRange([480,720,1080]);height.SelectedIndex=2;
        fps.Items.AddRange([24,25,30,50,60]);fps.SelectedIndex=2;
        audio.Items.Add(new CaptureChoice(null,I18n.Get("Without clay", "1dd2b0d058d4")));audio.SelectedIndex=0;
        ServicesWindow.Row(layout,I18n.Get("Connection", "036781f17340"),connection,0);ServicesWindow.Row(layout,"Adapter",adapter,1);
        ServicesWindow.Row(layout,I18n.Get("Recipient", "2f3ce594bc51"),receiver,2);ServicesWindow.Row(layout,I18n.Get("Source (port)", "b70bea1958bc"),port,3);
        ServicesWindow.Row(layout,I18n.Get("Security", "4474c7526089"),security,4);ServicesWindow.Row(layout,I18n.Get("Certificate", "3f52607cd402"),fingerprint,5);
        ServicesWindow.Row(layout,I18n.Get("Image source", "f2d20d83f8c5"),Bar(video,load,cursor),6);ServicesWindow.Row(layout,"Tonquelle",audio,7);
        ServicesWindow.Row(layout,I18n.Get("Quality", "eb718207ad94"),Bar(height,new Label{Text="p",AutoSize=true},fps,new Label{Text="fps",AutoSize=true},
            bitrate,new Label{Text="kbit/s",AutoSize=true}),8);
        ServicesWindow.Row(layout,I18n.Get("Share", "3c540fe0d6fe"),Bar(minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true},start,stop),9);
        layout.Controls.Add(status,0,10);layout.SetColumnSpan(status,2);Controls.Add(layout);
        load.Click+=async(_,_)=>await Run(LoadDevices);
        start.Click+=async(_,_)=>await Run(Start);
        stop.Click+=(_,_)=>{var current=engine.MiracastSendCurrent();if(current.Id!=null&&MessageBox.Show(this,
            "End this Miracast release?",Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes)
                engine.StopMiracastSend(new(current.Id,true));Render();};
        video.SelectedIndexChanged+=(_,_)=>Render();connection.SelectedIndexChanged+=(_,_)=>Render();
        security.SelectedIndexChanged+=(_,_)=>Render();
        timer.Tick+=(_,_)=>Render();timer.Start();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Cancel();lifetime.Dispose();};
        Render();
    }
    private static FlowLayoutPanel Bar(params Control[] items)
    {
        var panel=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,WrapContents=true};panel.Controls.AddRange(items);return panel;
    }
    private async Task LoadDevices()
    {
        var devices=await engine.ReadWebRtcCaptureDevices(lifetime.Token);
        if(IsDisposed)return;
        video.Items.Clear();audio.Items.Clear();audio.Items.Add(new CaptureChoice(null,I18n.Get("Without clay", "1dd2b0d058d4")));
        foreach(var item in devices)
        {
            var option=new CaptureChoice(item,item.Name);
            if(item.Kind is "screen" or "camera")video.Items.Add(option);
            else if(item.Kind=="audio")audio.Items.Add(option);
        }
        if(video.Items.Count>0)video.SelectedIndex=0;audio.SelectedIndex=0;
    }
    private async Task Start()
    {
        if(adapter.SelectedItem is not AdapterChoice path||video.SelectedItem is not CaptureChoice {Device:{} source}||
            connection.SelectedItem is not ConnectionChoice selected)
            throw new FormatException(I18n.Get("Select an adapter, receiver and image source.", "00520cd9307c"));
        var sound=(audio.SelectedItem as CaptureChoice)?.Device;
        string protection=selected.Id=="direct"?"none":((ConnectionChoice)security.SelectedItem!).Id;
        var request=new MiracastSendRequest(path.Value.Address,receiver.Text.Trim(),new(
            Screen:source.Kind=="screen"?source.Id:null,Camera:source.Kind=="camera"?source.Id:null,Audio:sound?.Id,Cursor:cursor.Checked),
            path.Value.Id,(int)port.Value,(int)height.SelectedItem!,(int)fps.SelectedItem!,(int)bitrate.Value,(int)minutes.Value,selected.Id,
            Security:protection,CertificateFingerprint:protection=="none"?null:fingerprint.Text.Trim());
        var review=engine.PreviewMiracastSend(request);
        string description=review.Source+Environment.NewLine+review.Receiver+" · "+path.Value.Name+Environment.NewLine+
            selected.Text+" · "+review.Security+(" " + I18n.Get("· up to", "53ce79cba12a") + " ")+review.Height+"p / "+review.Fps+" fps · "+review.Minutes+(" " + I18n.Get("Minutes", "135cc4d303fb"));
        if(MessageBox.Show(this,(I18n.Get("Release this image source?", "09fde3a806d6") + "\n\n")+description,Text,MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        if(LocalUsers.Locked||LocalSessionGuard.Covered)return;
        await engine.StartMiracastSend(request with{Revision=review.Revision,Confirm=true},lifetime.Token);
    }
    private void Render()
    {
        if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        var current=engine.MiracastSendCurrent();
        bool running=current.State is "connecting" or "waiting-receiver" or "negotiating" or "sending" or "paused" or "securing" or "awaiting-certificate" or "waiting-pin";
        start.Enabled=!busy&&!running&&video.SelectedItem!=null&&adapter.SelectedItem!=null;
        stop.Enabled=!busy&&running;
        load.Enabled=video.Enabled=audio.Enabled=height.Enabled=fps.Enabled=bitrate.Enabled=minutes.Enabled=port.Enabled=cursor.Enabled=!busy&&!running;
        adapter.Enabled=receiver.Enabled=connection.Enabled=!busy&&!running&&exactEndpoint==null;
        security.Enabled=!busy&&!running&&connection.SelectedItem is ConnectionChoice {Id:"mice"};
        fingerprint.Enabled=security.Enabled&&security.SelectedItem is ConnectionChoice {Id:not "none"};
        status.Text=current.Id==null?I18n.Get("Choose a connected Wi-Fi Direct receiver or compatible infrastructure item.", "23542fc446f6"):
            (current.State switch{"waiting-receiver"=>I18n.Get("Wait for the selected location", "a0d3b8ac92de"),"connecting"=>I18n.Get("Connection is established", "fb36fcdfb2e0"),
                "negotiating"=>I18n.Get("Image and sound are negotiated", "638b631b8884"),"sending"=>I18n.Get("The screen is transferred", "d7c5d9ff4f86"),"paused"=>I18n.Get("Recipient paused", "cbd524e82152"),
                "securing"=>I18n.Get("DTLS connection is set up", "0f8b4c53a0d6"),"awaiting-certificate"=>I18n.Get("Confirming of the recipient’s certificate", "773a660fb2b8"),
                "waiting-pin"=>I18n.Get("Enter the Miracast receiver PIN", "2938e71d84dc"),
                "failed"=>I18n.Get("Connection failed", "9f5c81a587e0"),"stopped"=>I18n.Get("Release ended", "f9d1f6a6dbcd"),_=>current.State})+
            (current.Width>0?" · "+current.Width+" × "+current.Height+" · "+current.Fps+" fps":"")+
            (current.Audio==null?"":" · "+current.Audio)+" · "+current.Packets.ToString("N0")+(" " + I18n.Get("RTP packages ·", "8a4149ba65f2") + " ")+
            TheaterMediaOptionsWindow.Bytes(current.Bytes)+(current.Issue==null?"":"\n"+current.Issue);
    }
    private async Task Run(Func<Task> action)
    {
        if(busy||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        busy=true;Render();
        try{await action();}
        catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException)
        {if(!IsDisposed)MessageBox.Show(this,I18n.Display(error.Message),Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);}
        finally{busy=false;if(!IsDisposed)Render();}
    }
}
