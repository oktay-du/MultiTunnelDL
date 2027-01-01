using MultiTunnelDL.Core;

internal sealed class MiracastWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Adapter)
    {
        public override string ToString()=>Adapter.Name+" · "+Adapter.Address;
    }
    private readonly Engine engine;
    private readonly ComboBox adapter=new(){DropDownStyle=ComboBoxStyle.DropDownList,Dock=DockStyle.Fill,AccessibleName=I18n.Get("Local reception adapter", "ece79d55c961")};
    private readonly TextBox source=new(){Dock=DockStyle.Fill,MaxLength=96,AccessibleName=I18n.Get("IP address of the sending device", "fd683756d817")};
    private readonly NumericUpDown port=new(){Minimum=1,Maximum=65535,Value=7236,AccessibleName="Miracast-Steuerport"};
    private readonly ComboBox height=new(){DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Maximum resolution", "ecdb7723718d")};
    private readonly CheckBox infrastructure=new(){Text=I18n.Get("Infrastructure (MS-MICE), waiting for selected source", "dba88b750ef0"),AutoSize=true};
    private readonly CheckBox discovery=new(){Text=I18n.Get("Respond visibly to requests from this source", "35f9dec07bb3"),AutoSize=true,Enabled=false};
    private readonly CheckBox inputBackChannel=new(){Text=I18n.Get("Send mouse, keyboard and touch to source (UIBC)", "304d5c571cda"),AutoSize=true};
    private readonly ComboBox security=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=275,AccessibleName=I18n.Get("Security level of the Miracast infrastructure", "c42c2cab879a"),
        Enabled=false};
    private readonly CheckBox record=new(){Text=I18n.Get("Recording image and sound locally", "1f22558e3528"),AutoSize=true};
    private readonly NumericUpDown recordingLimit=new(){Minimum=1,Maximum=1048576,Value=4096,Width=100,AccessibleName="Aufnahmelimit in MiB",Enabled=false};
    private readonly Label status=new(){Dock=DockStyle.Fill,UseMnemonic=false,AccessibleName=I18n.Get("Miracast Connection Status", "3dbe08f82eb8")};
    internal MiracastWindow(Engine engine,WindowsDirectEndpoint? endpoint=null,int sourcePort=7236)
    {
        this.engine=engine;ServicesWindow.Style(this,I18n.Get("Received screen", "a4cc61e4fc7d"),new Size(760,510));
        MinimumSize=new Size(560,450);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=10,Padding=new Padding(14)};
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,170));layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=0;i<4;i++)layout.RowStyles.Add(new RowStyle(SizeType.Absolute,38));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,62));layout.RowStyles.Add(new RowStyle(SizeType.Absolute,36));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,38));layout.RowStyles.Add(new RowStyle(SizeType.Absolute,38));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,68));layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        void Row(int row,string caption,Control control)
        {
            layout.Controls.Add(new Label{Text=caption,AutoSize=true,Anchor=AnchorStyles.Left,UseMnemonic=false},0,row);
            layout.Controls.Add(control,1,row);
        }
        height.Items.AddRange(["720p","1080p"]);height.SelectedIndex=1;
        security.Items.AddRange([I18n.Get("Automatic", "4c2a3993c15d"),I18n.Get("DTLS required", "eef037e928c3"),I18n.Get("DTLS with PIN required", "dfe0e0ab5ec9"),I18n.Get("Without DTLS", "7f65afb6e1d1")]);security.SelectedIndex=0;
        Row(0,"Adapter",adapter);Row(1,I18n.Get("Source (IP address)", "087cc6671bbb"),source);Row(2,"RTSP-Port",port);Row(3,I18n.Get("Dissolution", "fbe3690d7b90"),height);
        var modes=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false};
        modes.Controls.AddRange([infrastructure,discovery]);Row(4,I18n.Get("Connection", "036781f17340"),modes);
        Row(5,I18n.Get("Security", "4474c7526089"),security);
        var recording=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true};
        recording.Controls.AddRange([record,new Label{Text="Max. MiB",AutoSize=true},recordingLimit]);Row(6,I18n.Get("Recording", "57b7a97b5795"),recording);
        Row(7,I18n.Get("Backward control", "241ef01fd190"),inputBackChannel);
        record.CheckedChanged+=(_,_)=>recordingLimit.Enabled=record.Checked;
        infrastructure.CheckedChanged+=(_,_)=>{discovery.Enabled=security.Enabled=infrastructure.Checked;if(!infrastructure.Checked)discovery.Checked=false;};
        status.Text=I18n.Get("Choose an already connected Wi-Fi Direct device or a Miracast source on the same home network.", "5191e835933b");
        layout.Controls.Add(status,0,8);layout.SetColumnSpan(status,2);
        var actions=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        var update=MainWindow.Button(I18n.Get("Update the adapter", "fab154cbfe29"));var play=MainWindow.Button(I18n.Get("Receive …", "a0a272660300"),true);
        var direct=MainWindow.Button("Wi-Fi Direct …");direct.Click+=(_,_)=>{using var dialog=new WifiDirectWindow(engine,initialPurpose:"miracast-sink");dialog.ShowDialog(this);RefreshAdapters();};
        var diagnostics=MainWindow.Button(I18n.Get("Radio status …", "9e0bc17110de"));diagnostics.Click+=(_,_)=>{using var dialog=new MiracastDiagnosticsWindow();dialog.ShowDialog(this);};
        var send=MainWindow.Button(I18n.Get("Send …", "fcc2a19a906f"));send.Click+=(_,_)=>{using var dialog=new MiracastSendWindow(engine,endpoint);dialog.ShowDialog(this);};
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.DialogResult=DialogResult.Cancel;
        update.Click+=(_,_)=>RefreshAdapters();play.Click+=(_,_)=>Play();
        actions.Controls.AddRange([update,direct,diagnostics,send,play,close]);layout.Controls.Add(actions,0,9);layout.SetColumnSpan(actions,2);
        Controls.Add(layout);CancelButton=close;RefreshAdapters();
        if(endpoint!=null)
        {
            int index=adapter.Items.Cast<AdapterChoice>().ToList().FindIndex(item=>item.Adapter.Id==endpoint.AdapterId &&
                item.Adapter.Address==endpoint.Adapter);
            if(index>=0)adapter.SelectedIndex=index;
            source.Text=endpoint.Peer;port.Value=Math.Clamp(sourcePort,1,65535);
        }
    }
    private void RefreshAdapters()
    {
        var previous=(adapter.SelectedItem as AdapterChoice)?.Adapter;
        adapter.Items.Clear();
        foreach(var item in Engine.DeviceLinkAdapters().OrderByDescending(item=>item.WirelessDirect))
            adapter.Items.Add(new AdapterChoice(item));
        int index=previous==null?-1:adapter.Items.Cast<AdapterChoice>().ToList().FindIndex(item=>item.Adapter==previous);
        if(adapter.Items.Count>0)adapter.SelectedIndex=Math.Max(0,index);
    }
    private void Play()
    {
        if(LocalSessionGuard.Covered || LocalUsers.Locked)return;
        try
        {
            if(adapter.SelectedItem is not AdapterChoice selected)throw new FormatException(I18n.Get("Select an active adapter.", "4fa508fb442b"));
            string? recordingPath=null;
            if(record.Checked)
            {
                using var save=new SaveFileDialog{Title=I18n.Get("Save Miracast recording", "9853bbb9bbc3"),Filter="MPEG-Transportstrom|*.ts",
                    FileName="Miracast-"+DateTime.Now.ToString("yyyy-MM-dd-HH-mm")+".ts",DefaultExt="ts",AddExtension=true,OverwritePrompt=false};
                if(save.ShowDialog(this)!=DialogResult.OK)return;
                recordingPath=save.FileName;
            }
            var request=new MiracastReceiveRequest(selected.Adapter.Address,source.Text.Trim(),(int)port.Value,
                selected.Adapter.Id,height.SelectedIndex==0?720:1080,Infrastructure:infrastructure.Checked,Discovery:discovery.Checked,
                Security:infrastructure.Checked?security.SelectedIndex switch{1=>"dtls",2=>"pin",3=>"none",_=>"auto"}:"none",
                RecordingPath:recordingPath,MaximumRecordingBytes:(long)recordingLimit.Value*1024*1024,InputBackChannel:inputBackChannel.Checked);
            var review=engine.PreviewMiracast(request);
            string action=review.Infrastructure?I18n.Get("Waiting for this infrastructure source and receiving its projection?", "f52886b5e294"):
                I18n.Get("Received screen and sound from this source?", "47d78dd3305c");
            if(MessageBox.Show(this,$"{action}\n{review.Source}:{review.Port} · {selected.Adapter.Name}"+
                (review.Infrastructure?("\n" + I18n.Get("Security:", "b053560fa59b") + " ")+security.Text:"")+(recordingPath==null?"":("\n" + I18n.Get("Inclusion in", "7ba100365741") + " ")+recordingPath+(" " + I18n.Get("· Maximum", "0376f3c8bfee") + " ")+recordingLimit.Value+" MiB.")+
                (review.InputBackChannel?("\n" + I18n.Get("Allow reversal of this source. Inputs can control the sending device.", "d0977a1482e6")):""),
                "Miracast",MessageBoxButtons.OKCancel,MessageBoxIcon.Question)!=DialogResult.OK)return;
            ShowReviewed(this,engine,new(Storage.Root,request with{Revision=review.Revision,Confirm=true}));
            status.Text=Describe(engine.MiracastCurrent());
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    internal static string Describe(MiracastReceiveStatus current)
    {
        string text=current.Issue??(current.State switch
        {
            "connecting"=>I18n.Get("Connection is established …", "402a95217f0e"),"waiting-source"=>I18n.Get("Wait for the confirmed Miracast source …", "e7bc21ecce7a"),
            "securing"=>I18n.Get("Miracast-DTLS is set up …", "73babf920810"),
            "waiting-pin"=>current.Pin==null?I18n.Get("Wait for the Miracast PIN …", "3e0484d9a1f7"):"Miracast-PIN "+current.Pin+(" " + I18n.Get("enter on the sending device.", "cf6ff918d141")),
            "negotiating"=>I18n.Get("Picture and sound format are agreed …", "95a259f0a100"),
            "receiving"=>$"{current.Packets:N0} Packages · {current.Lost:N0} Lost · {current.Duplicates:N0} doubled · {current.DecoderGaps:N0} Buffer gaps"+
                (current.Security is "dtls" or "pin"?" · DTLS"+(current.Security=="pin"?" + PIN":""):""),
            "stopped"=>I18n.Get("Reception ended.", "73108a4f19f6"),"finished"=>I18n.Get("Source has terminated the transmission.", "d44253c3a4ea"),_=>I18n.Get("Ready.", "3fd371040d28")
        });
        if(current.Recording is {} capture)text+=" · "+DescribeRecording(capture);
        if(current.Input is {} input)text+=" · UIBC "+(input.State=="ready"?"bereit":input.State=="waiting"?I18n.Get("Waiting for Source", "db61116c1e7a"):input.State)
            +(input.Issue==null?"":" · "+input.Issue);
        return text;
    }
    internal static string DescribeRecording(MirrorRecordingStatus capture)
    {
        string state=capture.State switch
        {"recording"=>I18n.Get("is running", "870fa7cc6152"),"partial"=>"begrenzt","saved"=>"gespeichert","partial-saved"=>I18n.Get("partially stored", "d7d6bedc3b4b"),
            "saved-unindexed"=>I18n.Get("File stored", "45617926b4e4"),"failed"=>I18n.Get("Failed", "3004002a782a"),_=>I18n.Get("Ended", "8643f7167d3b")};
        return (I18n.Get("Recording", "57b7a97b5795") + " ")+state+" · "+(capture.Bytes/1048576d).ToString("N1")+" MiB"+
            (capture.Issue==null?"":" · "+capture.Issue)+((capture.State is "saved" or "partial-saved" or "saved-unindexed")&&capture.Path!=null?" · "+capture.Path:"");
    }
    internal static void ShowReviewed(Form owner,Engine engine,MiracastLaunch launch)
    {
        if(LocalSessionGuard.Covered || LocalUsers.Locked || Storage.Root!=launch.Profile)return;
        using var player=new TheaterPlayerPreview("Miracast · "+launch.Request.Source,
            (sink,token)=>engine.PlayReviewedMiracast(launch,sink,token),lowLatency:true,
            telemetry:()=>Describe(engine.MiracastCurrent()),startupSeconds:launch.Request.Infrastructure?185:40);
        MiracastInputWindow? remote=null;
        if(launch.Request.InputBackChannel)player.AddToolButton(I18n.Get("Backward control", "241ef01fd190"),I18n.Get("Miracast Mouse and Keyboard Open", "53a0fa477cfe"),()=>
        {
            if(remote is {IsDisposed:false}){remote.Activate();return;}
            var active=engine.MiracastCurrent();
            if(active.Id==null||active.State!="receiving"||active.Input?.State!="ready")
            {
                MessageBox.Show(player,I18n.Get("The source has not yet released any back control.", "47eca7292221"), "Miracast");
                return;
            }
            remote=new MiracastInputWindow(engine,active.Id);remote.Show(player);
        });
        player.ShowDialog(owner);
        remote?.Dispose();
    }
}
