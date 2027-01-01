using MultiTunnelDL.Core;

internal sealed class WebRtcMediaWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Adapter)
    {public override string ToString()=>Adapter.Name+" · "+Adapter.Address;}
    private readonly Engine engine;
    private readonly PrivateMediaDiscovered? discovered;
    private readonly ComboBox adapters=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=300,AccessibleName="WebRTC-Medienadapter"};
    private readonly TextBox peer=new(){Width=160,PlaceholderText=I18n.Get("Device IP", "2f7a6e8e721c"),AccessibleName="Mediengegenstelle"};
    private readonly CheckBox answer=new(){Text=I18n.Get("Reply to the offer of the opposite office", "41b8cb06fdde"),AutoSize=true};
    private readonly CheckBox send=new(){Text=I18n.Get("Send local media", "5a7f862cb5dd"),AutoSize=true};
    private readonly CheckBox video=new(){Text=I18n.Get("Picture", "375e84034b8f"),AutoSize=true,Checked=true};
    private readonly CheckBox audio=new(){Text="Ton",AutoSize=true,Checked=true};
    private readonly ComboBox height=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=80,AccessibleName=I18n.Get("Maximum video resolution", "e0bda7a98f57")};
    private readonly NumericUpDown bitrate=new(){Minimum=300,Maximum=8000,Increment=100,Value=1800,Width=90,AccessibleName=I18n.Get("Video data rate in kbit/s", "8dd9db0ec2b5")};
    private readonly NumericUpDown minutes=new(){Minimum=1,Maximum=120,Value=30,Width=65,AccessibleName=I18n.Get("Media duration in minutes", "033b7a5189b4")};
    private readonly TextBox file=new(){Width=270,ReadOnly=true,AccessibleName=I18n.Get("Local media file", "a89643c99d93")};
    private readonly TextBox local=new(){Multiline=true,Dock=DockStyle.Fill,ReadOnly=true,WordWrap=false,ScrollBars=ScrollBars.Both,
        AccessibleName=I18n.Get("Own WebRTC media description", "57132de914b8")};
    private readonly TextBox remote=new(){Multiline=true,Dock=DockStyle.Fill,WordWrap=false,ScrollBars=ScrollBars.Both,MaxLength=65536,
        AccessibleName=I18n.Get("WebRTC media description of the counterpart", "0f3ca3cbdf88")};
    private readonly TextBox fingerprint=new(){Width=400,MaxLength=95,PlaceholderText=I18n.Get("Confirmed SHA-256 fingerprint of the counterpart", "6f5c8c3d4bf8"),
        AccessibleName=I18n.Get("Confirmed media fingerprint", "f893e69071be")};
    private readonly Label status=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("WebRTC Media Status", "8c7f4fc80baf")};
    private readonly Button start=MainWindow.Button(I18n.Get("Prepare connection …", "07a5c1f54483"),true),stop=MainWindow.Button(I18n.Get("Disconnect", "6a5ca09ccfe0")),
        show=MainWindow.Button(I18n.Get("Show your own description …", "cdc390d1c9c0")),apply=MainWindow.Button(I18n.Get("Connecting the opposite …", "de5dfd6820fd")),watch=MainWindow.Button(I18n.Get("Reproduction", "fe71cf7b64a0"),true);
    private readonly Button watchRecord=MainWindow.Button(I18n.Get("Replay & Record …", "c97bb69c5b9b"));
    private readonly NumericUpDown recordingLimit=new(){Minimum=1,Maximum=1048576,Value=4096,Width=100,AccessibleName="WebRTC-Aufnahmelimit in MiB"};
    private readonly System.Windows.Forms.Timer timer=new(){Interval=350};
    private readonly CancellationTokenSource lifetime=new();
    private readonly Control[] fields;
    private string? sourceItem,sourcePath,descriptionSession;
    private WebRtcCaptureChoice? sourceCapture;
    private Form? player;
    private bool busy;
    internal WebRtcMediaWindow(Engine engine,IEnumerable<string>? selected=null,WindowsDirectEndpoint? endpoint=null,PrivateMediaDiscovered? discovered=null)
    {
        this.engine=engine;this.discovered=discovered;ServicesWindow.Style(this,I18n.Get("WebRTC · Image and Sound", "6d1648c5adbb"),new Size(1035,690));MinimumSize=new Size(680,490);
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=7,Padding=new Padding(10)};
        for(int i=0;i<7;i++)grid.RowStyles.Add(new RowStyle(i==3?SizeType.Percent:SizeType.AutoSize,i==3?100:0));
        Button refresh=Button(I18n.Get("Update the adapter", "fab154cbfe29"),Adapters),choose=Button(I18n.Get("Media file …", "5fb33c86541f"),Choose);
        var live=MainWindow.Button(I18n.Get("Live source …", "5f9af8b84286"));live.Click+=async(_,_)=>await Run(ChooseCapture);
        grid.Controls.Add(Bar(adapters,refresh,peer,start,stop),0,0);
        grid.Controls.Add(Bar(answer,send,video,audio,minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true}),0,1);
        height.Items.AddRange(["480p","720p","1080p"]);height.SelectedIndex=1;
        grid.Controls.Add(Bar(file,choose,live,new Label{Text=I18n.Get("Dissolution", "fbe3690d7b90"),AutoSize=true},height,new Label{Text="kbit/s",AutoSize=true},bitrate),0,2);
        var halves=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1};
        halves.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));halves.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
        var left=new GroupBox{Text=I18n.Get("Own description", "eb0156e21d0a"),Dock=DockStyle.Fill};left.Controls.Add(local);
        var leftActions=Bar(show,Button(I18n.Get("Copy", "472050b730a6"),()=>{if(local.TextLength>0)Clipboard.SetText(local.Text);}));leftActions.Dock=DockStyle.Bottom;left.Controls.Add(leftActions);
        var right=new GroupBox{Text=I18n.Get("Description of the counterpart", "7fce1c78a388"),Dock=DockStyle.Fill};right.Controls.Add(remote);
        var rightActions=Bar(Button(I18n.Get("Paste", "96a07506f7d1"),()=>{if(Clipboard.ContainsText())remote.Text=Clipboard.GetText();}));rightActions.Dock=DockStyle.Bottom;right.Controls.Add(rightActions);
        halves.Controls.Add(left,0,0);halves.Controls.Add(right,1,0);grid.Controls.Add(halves,0,3);
        grid.Controls.Add(Bar(fingerprint,apply,watch,watchRecord,new Label{Text="Max. MiB",AutoSize=true},recordingLimit,Button(I18n.Get("Direct coupling …", "12611fe14574"),Signal)),0,4);
        grid.Controls.Add(Bar(status,Button(I18n.Get("History …", "5fb2f7b7bbf3"),History)),0,5);
        grid.Controls.Add(new Label{Text=I18n.Get("H.264 / Opus · Direct encrypted device connection", "3b19a2d4186b"),AutoSize=true},0,6);
        Controls.Add(grid);fields=[adapters,refresh,peer,answer,send,video,audio,minutes,file,choose,live,height,bitrate];
        if(selected?.FirstOrDefault() is string item)
        {
            var job=engine.Snapshot().Jobs.FirstOrDefault(value=>value.Id==item);
            if(job!=null&&TheaterMediaFiles.Supported(job.File)){sourceItem=item;file.Text=Path.GetFileName(job.File);send.Checked=true;}
        }
        Adapters();
        if(endpoint!=null)
        {
            for(int i=0;i<adapters.Items.Count;i++)if(adapters.Items[i] is AdapterChoice selectedAdapter&&
                selectedAdapter.Adapter.Id==endpoint.AdapterId&&selectedAdapter.Adapter.Address==endpoint.Adapter)
            {adapters.SelectedIndex=i;break;}
            peer.Text=endpoint.Peer;
        }
        if(discovered?.Mode=="media"){answer.Checked=true;send.Checked=false;}
        send.CheckedChanged+=(_,_)=>{
            if(send.Checked&&sourceCapture!=null)
            {video.Checked=sourceCapture.Screen!=null||sourceCapture.Camera!=null;audio.Checked=sourceCapture.Audio!=null;}
            RefreshView();
        };
        video.CheckedChanged+=(_,_)=>RefreshView();audio.CheckedChanged+=(_,_)=>RefreshView();
        start.Click+=async(_,_)=>await Run(Start);stop.Click+=async(_,_)=>await Run(Stop);
        show.Click+=(_,_)=>Safe(Description);apply.Click+=async(_,_)=>await Run(Apply);watch.Click+=(_,_)=>Safe(()=>Watch());
        watchRecord.Click+=(_,_)=>Safe(()=>Watch(true));
        timer.Tick+=(_,_)=>RefreshView();timer.Start();RefreshView();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();player?.Close();lifetime.Cancel();lifetime.Dispose();};
    }
    private static FlowLayoutPanel Bar(params Control[] controls)
    {var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};panel.Controls.AddRange(controls);return panel;}
    private Button Button(string caption,Action action)
    {var button=MainWindow.Button(caption);button.Click+=(_,_)=>Safe(action);return button;}
    private bool Confirm(string question)=>!LocalUsers.Locked&&!LocalSessionGuard.Covered&&
        MessageBox.Show(this,question,"WebRTC media",MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes;
    private void Safe(Action action)
    {
        if(busy||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try{action();}catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(this,I18n.Display(error.Message),I18n.Get("WebRTC media", "142e4257ace7"));}
    }
    private async Task Run(Func<Task> action)
    {
        if(busy||LocalUsers.Locked||LocalSessionGuard.Covered)return;busy=true;RefreshView();
        try{await action();}catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)MessageBox.Show(this,I18n.Display(error.Message),I18n.Get("WebRTC media", "142e4257ace7"));}
        finally{busy=false;if(!IsDisposed)RefreshView();}
    }
    private void Adapters()
    {
        var old=(adapters.SelectedItem as AdapterChoice)?.Adapter;adapters.Items.Clear();
        foreach(var adapter in Engine.DeviceLinkAdapters())adapters.Items.Add(new AdapterChoice(adapter));
        if(adapters.Items.Count>0)adapters.SelectedIndex=0;
        if(old!=null)for(int i=0;i<adapters.Items.Count;i++)if(adapters.Items[i] is AdapterChoice item&&item.Adapter.Id==old.Id&&item.Adapter.Address==old.Address)
        {adapters.SelectedIndex=i;break;}
    }
    private void Choose()
    {
        using var dialog=new OpenFileDialog{Filter="Media|*.mp4;*.mkv;*.mov;*.webm;*.avi;*.ts;*.mp3;*.m4a;*.flac;*.ogg;*.wav|All files|*.*"};
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        sourceCapture=null;sourceItem=null;sourcePath=dialog.FileName;file.Text=sourcePath;send.Checked=true;
    }
    private async Task ChooseCapture()
    {
        var devices=await engine.ReadWebRtcCaptureDevices(lifetime.Token);
        using var dialog=new WebRtcCaptureDialog(devices,sourceCapture);
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        sourceCapture=dialog.Choice;sourceItem=sourcePath=null;file.Text=dialog.SourceName;
        video.Checked=sourceCapture.Screen!=null||sourceCapture.Camera!=null;audio.Checked=sourceCapture.Audio!=null;send.Checked=true;
    }
    private async Task Start()
    {
        var adapter=(adapters.SelectedItem as AdapterChoice)?.Adapter??throw new FormatException(I18n.Get("Select network adapters.", "7b56ccb249a6"));
        int resolution=height.SelectedIndex switch{0=>480,2=>1080,_=>720};
        var request=new WebRtcMediaRequest(adapter.Address,peer.Text,!answer.Checked,send.Checked,video.Checked,audio.Checked,
            send.Checked?sourceItem:null,send.Checked?sourcePath:null,resolution,(int)bitrate.Value,(int)minutes.Value,adapter.Id,
            Capture:send.Checked?sourceCapture:null);
        var review=engine.PreviewWebRtcMedia(request);
        if(review.Capture!=null||Confirm(review.Send?$"{review.Source} an {review.Peer} {I18n.Get("Transferred?", "58d6048ceef0")}":$"{I18n.Get("WebRTC media from", "02abed465bde")} {review.Peer} {I18n.Get("Received?", "950a6780798c")}"))
        {
            local.Clear();remote.Clear();fingerprint.Clear();descriptionSession=null;
            await engine.StartWebRtcMedia(request with{Revision=review.Revision,Confirm=true},lifetime.Token);
        }
    }
    private void Description()
    {
        var view=engine.WebRtcMediaCurrent();
        if(view.Id==null||!Confirm(I18n.Get("Show your own private media description for handover to the opposite office?", "19aebe34fc92")))return;
        var description=engine.WebRtcMediaDescription(new(view.Id,true));local.Text=description.Sdp;
        descriptionSession=view.Id;RefreshView();
    }
    private async Task Apply()
    {
        var view=engine.WebRtcMediaCurrent();if(view.Id==null)return;
        if(Confirm(I18n.Get("Build the media connection with this description and the separately confirmed fingerprint?", "1f1f1d704b22")))
            await engine.WebRtcMediaRemote(new(view.Id,remote.Text,fingerprint.Text,true),lifetime.Token);
    }
    private async Task Stop()
    {
        var view=engine.WebRtcMediaCurrent();
        if(view.Id!=null&&Confirm(I18n.Get("End WebRTC media connection?", "63b7f00986df")))
        {player?.Close();await engine.StopWebRtcMedia(new(view.Id,true),lifetime.Token);local.Clear();remote.Clear();descriptionSession=null;}
    }
    private void Signal()
    {
        var view=engine.WebRtcMediaCurrent();
        if(view.Id==null||view.Peer==null||view.RemoteFingerprint!=null||
            view.State is not ("awaiting-offer" or "awaiting-answer"))throw new FormatException(I18n.Get("First, prepare the WebRTC media connection.", "df46580d3018"));
        int? suggestedPort=discovered!=null&&discovered.Peer==view.Peer&&adapters.SelectedItem is AdapterChoice choice&&
            discovered.AdapterId==choice.Adapter.Id&&discovered.Adapter==choice.Adapter.Address?discovered.Port:null;
        using var dialog=new WebRtcSignalDialog(engine,view.Id,view.Peer,true,view.Offer,suggestedPort);dialog.ShowDialog(this);
        RefreshView();
    }
    private void Watch(bool record=false)
    {
        var view=engine.WebRtcMediaCurrent();
        if(view.Id==null||view.Send||view.PlayerAttached||player!=null||!Confirm(I18n.Get("Open received image and sound in the internal player?", "f2a09cf6d8be")))return;
        string? path=null;
        if(record)
        {
            using var save=new SaveFileDialog{Title=I18n.Get("Save WebRTC recording", "2d706121a67c"),Filter="Matroska|*.mkv",
                FileName="WebRTC-"+DateTime.Now.ToString("yyyy-MM-dd-HH-mm")+".mkv",DefaultExt="mkv",AddExtension=true,OverwritePrompt=false};
            if(save.ShowDialog(this)!=DialogResult.OK)return;
            path=save.FileName;
        }
        var launch=engine.ReviewWebRtcMediaWatch(new(view.Id,true,path,(long)recordingLimit.Value*1024*1024));
        var preview=new TheaterPlayerPreview("WebRTC · "+view.Peer,(sink,token)=>engine.PlayWebRtcMedia(launch,sink,token),
            telemetry:()=>Describe(engine.WebRtcMediaCurrent()),startupSeconds:45);
        player=preview;preview.FormClosed+=(_,_)=>{if(player==preview)player=null;};preview.Show(this);
    }
    private void History()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("WebRTC media history", "b63f75d3a7b3"),new Size(790,385));
        var list=new ListView{View=View.Details,Dock=DockStyle.Fill,FullRowSelect=true,AccessibleName=I18n.Get("WebRTC media history", "b63f75d3a7b3")};
        list.Columns.Add(I18n.Get("Time", "74f24931f4dc"),145);list.Columns.Add(I18n.Get("Peer", "6d1e0765218a"),145);list.Columns.Add(I18n.Get("Direction", "73ea47c950ba"),90);list.Columns.Add(I18n.Get("File", "e9028a569297"),180);list.Columns.Add(I18n.Get("Image/Audience", "0b23e9e90040"),130);list.Columns.Add("Status",100);
        foreach(var entry in engine.WebRtcMediaHistory())list.Items.Add(new ListViewItem([entry.Finished.ToLocalTime().ToString("g"),entry.Peer,
            entry.Send?I18n.Get("Send", "079bef4e232f"):I18n.Get("Receiving", "8e6e9ad4d24a"),entry.Source??"",entry.Media.VideoFrames+" / "+entry.Media.AudioPackets,entry.State]));
        dialog.Controls.Add(list);dialog.ShowDialog(this);
    }
    internal static string Describe(WebRtcMediaStatus view)
    {
        string state=view.State switch
        {
            "preparing-offer"=>I18n.Get("Local offer is prepared …", "a92dc739d567"),"awaiting-offer"=>I18n.Get("Wait for the offer of the opposite office", "302013cef570"),
            "awaiting-answer"=>I18n.Get("Wait for the reply of the opposite office", "9f168c96dd95"),"connecting"=>I18n.Get("Connection …", "d763d79afe32"),"awaiting-player"=>I18n.Get("Media connection ready", "8853604fc87c"),
            "sending"=>I18n.Get("Send media", "9a5181b27d7b"),"receiving"=>I18n.Get("Received media", "b0d80cbb13ff"),"finished"=>I18n.Get("Reproduction ended", "91788e496420"),"closed"=>I18n.Get("Connection ended", "f64257810268"),_=>"Ready"
        };
        var media=view.Media;
        string text=view.Issue??state+(media!=null&&media.Bytes>0?$" · {media.Width}×{media.Height} · {media.VideoFrames:N0} Images · {media.AudioPackets:N0} Tonpakete · {media.Gaps:N0} Gaps":
            "")+(media?.Synchronization=="rtcp"?(" " + I18n.Get("· Image/Sound synchronized via RTCP", "69d6f581567a")):media?.Synchronization=="arrival"?(" " + I18n.Get("· Provisional time reconciliation", "8bceddc022bc")):"");
        return text+(view.Recording==null?"":" · "+MiracastWindow.DescribeRecording(view.Recording));
    }
    private void RefreshView()
    {
        if(IsDisposed)return;
        if(LocalUsers.Locked||LocalSessionGuard.Covered){local.Clear();remote.Clear();return;}
        try
        {
            var view=engine.WebRtcMediaCurrent();
            bool active=view.State is "preparing-offer" or "awaiting-offer" or "awaiting-answer" or "connecting" or "awaiting-player" or "sending" or "receiving";
            foreach(var field in fields)field.Enabled=!active&&!busy;
            video.Enabled=audio.Enabled=!active&&!busy&&(!send.Checked||sourceCapture==null);
            file.Enabled=send.Checked&&!active&&!busy;height.Enabled=bitrate.Enabled=send.Checked&&video.Checked&&!active&&!busy;
            start.Enabled=!active&&!busy&&(video.Checked||audio.Checked);
            stop.Enabled=active&&!busy;show.Enabled=active&&!busy&&view.LocalFingerprint!=null;
            apply.Enabled=active&&!busy&&view.RemoteFingerprint==null&&view.State is "awaiting-offer" or "awaiting-answer";
            watch.Enabled=active&&!view.Send&&!view.PlayerAttached&&!busy&&view.State=="awaiting-player";
            watchRecord.Enabled=recordingLimit.Enabled=watch.Enabled;
            if(descriptionSession!=view.Id){local.Clear();descriptionSession=null;}
            status.Text=Describe(view)+(view.LocalFingerprint!=null?(" " + I18n.Get("· Own SHA-256", "80a55e7cf58d") + " ")+view.LocalFingerprint:"");
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
}
