using MultiTunnelDL.Core;

internal sealed class AirPlayReceiverWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Adapter)
    {public override string ToString()=>Adapter.Name+" · "+Adapter.Address;}
    private readonly Engine engine;
    private readonly ComboBox adapter=new(){Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="AirPlay-Empfangsadapter"};
    private readonly TextBox sender=new(){Dock=DockStyle.Fill,MaxLength=96,AccessibleName=I18n.Get("IP address of the AirPlay transmitter", "c645111b4432")};
    private readonly TextBox name=new(){Width=180,MaxLength=48,Text="MultiTunnelDL",AccessibleName=I18n.Get("AirPlay device name", "b5cc468085fb")};
    private readonly NumericUpDown port=new(){Minimum=0,Maximum=65535,Value=7000,Width=85,AccessibleName=I18n.Get("AirPlay port (0 automatic)", "32d2401fcbd9")};
    private readonly NumericUpDown minutes=new(){Minimum=1,Maximum=120,Value=30,Width=65,AccessibleName=I18n.Get("Reception time in minutes", "0c101cd69665")};
    private readonly CheckBox discovery=new(){Text=I18n.Get("Visible for selected transmitters", "44de6db4989a"),AutoSize=true,Checked=true};
    private readonly CheckBox pairing=new(){Text=I18n.Get("New coupling via PIN", "f6558788f553"),AutoSize=true,Checked=true};
    private readonly CheckBox transient=new(){Text=I18n.Get("Allow temporary coupling", "2d7b75c02f61"),AutoSize=true};
    private readonly CheckBox directMirror=new(){Text=I18n.Get("Native H.264 mirroring", "4b15d151efd7"),AutoSize=true,AccessibleDescription=I18n.Get("For transmitters with a direct session key or separately set up FairPlay component.", "1a301111074b")};
    private readonly Button fairPlay=MainWindow.Button(I18n.Get("Fairplay component …", "9dab9217135b"));
    private string? fairPlayHelper;
    private readonly CheckBox compatibilityMirror=new(){Text=I18n.Get("Apple screen mirroring", "c1c213c793b3"),AutoSize=true,AccessibleDescription=I18n.Get("Received screen and sound from compatible Apple devices. PIN pairing.", "af6a8d8ba407")};
    private readonly CheckBox preferHevc=new(){Text=I18n.Get("HEVC / offer up to 4K", "3cc532e4a163"),AutoSize=true,AccessibleDescription=I18n.Get("Allow HEVC mirroring for compatible transmitter and decoder.", "003987d652f8")};
    private readonly CheckBox ptp=new(){Text="AirPlay 2 · PTP-Zeitabgleich",AutoSize=true,Checked=true,
        AccessibleDescription=I18n.Get("Use time information of the selected AirPlay device on the private interface for synchronized audio playback.", "4bc25d96cca7")};
    private readonly Label pin=new(){Dock=DockStyle.Fill,UseMnemonic=false,AutoEllipsis=true,AccessibleName=I18n.Get("Local AirPlay Coupling PIN", "debcd1836799")};
    private readonly Label status=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("AirPlay Received Status", "21f9240257e9")};
    private readonly TextBox offer=new(){Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,AccessibleName=I18n.Get("AirPlay Media Offering", "227a88567689")};
    private readonly Button start=MainWindow.Button(I18n.Get("Open reception …", "246ac4938912"),true),stop=MainWindow.Button(I18n.Get("End of reception", "d272240e9dbb")),
        accept=MainWindow.Button(I18n.Get("Acceptance", "3d9ac3f1c8e7"),true),decline=MainWindow.Button(I18n.Get("Decline", "7be75ced7162")),pairs=MainWindow.Button(I18n.Get("Coupled equipment …", "fb8f4b08b807"));
    private readonly Button relay=MainWindow.Button(I18n.Get("Redirect audio …", "6d9d124b7bc0")),snapRelay=MainWindow.Button("Snapcast …"),stopRelay=MainWindow.Button(I18n.Get("End of transfer", "9f0f9ff08ad6"));
    private readonly Button recordOffer=MainWindow.Button(I18n.Get("Accept & Record …", "dc566be0cbf9")),artwork=MainWindow.Button(I18n.Get("Title picture …", "5047cf9b553e"));
    private readonly NumericUpDown recordLimit=new(){Minimum=1,Maximum=1048576,Value=4096,Width=100,AccessibleName="AirPlay-Aufnahmelimit in MiB"};
    private readonly System.Windows.Forms.Timer timer=new(){Interval=220};
    private readonly CancellationTokenSource lifetime=new();
    private readonly Control[] fields;
    private readonly AirPlayReceiveLaunch? launch;
    private string? id,openedOffer;
    private Form? player;
    private bool working,closing,allowClose;
    internal AirPlayReceiverWindow(Engine engine,AirPlayReceiveLaunch? launch=null)
    {
        this.engine=engine;this.launch=launch;
        ServicesWindow.Style(this,I18n.Get("AirPlay Received", "f5814f4370a3"),new Size(795,515));
        MinimumSize=new Size(620,460);FormBorderStyle=FormBorderStyle.Sizable;
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=9,Padding=new Padding(12)};
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,145));layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int row=0;row<9;row++)layout.RowStyles.Add(new RowStyle(row==7?SizeType.Percent:SizeType.AutoSize,row==7?100:0));
        void Row(int row,string title,Control control)
        {
            layout.Controls.Add(new Label{Text=title,AutoSize=true,UseMnemonic=false,Anchor=AnchorStyles.Left,
                Padding=new Padding(0,5,0,5)},0,row);layout.Controls.Add(control,1,row);
        }
        FlowLayoutPanel Bar(params Control[] controls)
        {
            var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};bar.Controls.AddRange(controls);return bar;
        }
        var refresh=MainWindow.Button(I18n.Get("Update the adapter", "fab154cbfe29"));
        var options=Bar(adapter,refresh);adapter.Width=360;adapter.Dock=DockStyle.None;
        Row(0,"Adapter",options);Row(1,I18n.Get("Transmitter (IP address)", "3209f4c4cb70"),sender);
        Row(2,I18n.Get("Device and port", "55287a03498e"),Bar(name,port));Row(3,I18n.Get("Duration", "668cbe316167"),Bar(minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true}));
        Row(4,I18n.Get("Coupling", "ad531354d43b"),Bar(discovery,pairing,transient,directMirror,fairPlay,compatibilityMirror,preferHevc,ptp));Row(5,"PIN",pin);
        Row(6,"Status",status);Row(7,I18n.Get("Offer", "ca46dae1a47a"),offer);
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        var actions=Bar(start,stop,accept,recordOffer,new Label{Text="Max. MiB",AutoSize=true},recordLimit,decline,relay,snapRelay,stopRelay,artwork,pairs,close);
        layout.Controls.Add(actions,0,8);layout.SetColumnSpan(actions,2);
        Controls.Add(layout);CancelButton=close;
        fields=[adapter,refresh,sender,name,port,minutes,discovery,pairing,transient,directMirror,fairPlay,compatibilityMirror,preferHevc,ptp];
        refresh.Click+=(_,_)=>Adapters();
        pairing.CheckedChanged+=(_,_)=>{if(!pairing.Checked)transient.Checked=false;RefreshState();};
        directMirror.CheckedChanged+=(_,_)=>RefreshState();
        transient.CheckedChanged+=(_,_)=>RefreshState();
        fairPlay.Click+=(_,_)=>{
            if(fairPlayHelper!=null&&MessageBox.Show(this,"Remove the selected FairPlay component?",
                "FairPlay",MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes)
            {fairPlayHelper=null;fairPlay.Text=I18n.Get("Fairplay component …", "9dab9217135b");return;}
            using var file=new OpenFileDialog{Filter="FairPlay receiver|MultiTunnelDL.FairPlayReceive.exe",CheckFileExists=true};
            if(file.ShowDialog(this)==DialogResult.OK){fairPlayHelper=file.FileName;fairPlay.Text=I18n.Get("FairPlay selected …", "a3743dbba6ab");transient.Checked=false;}
        };
        compatibilityMirror.CheckedChanged+=(_,_)=>{
            if(compatibilityMirror.Checked){pairing.Checked=true;transient.Checked=false;directMirror.Checked=false;}
            else preferHevc.Checked=false;
            RefreshState();
        };
        start.Click+=async (_,_)=>await Start();stop.Click+=async (_,_)=>await Stop();close.Click+=(_,_)=>Close();
        accept.Click+=(_,_)=>Decide(true);decline.Click+=(_,_)=>Decide(false);pairs.Click+=(_,_)=>Pairs();
        recordOffer.Click+=(_,_)=>Decide(true,true);artwork.Click+=(_,_)=>ShowArtwork();
        relay.Click+=(_,_)=>Relay();snapRelay.Click+=(_,_)=>RelaySnapcast();stopRelay.Click+=(_,_)=>StopRelay();
        timer.Tick+=(_,_)=>RefreshState();
        Adapters();RefreshState();
        Shown+=async (_,_)=>{timer.Start();if(this.launch!=null)await Start(this.launch.Request);};
        FormClosing+=async (_,e)=>
        {
            if(allowClose)return;e.Cancel=true;if(closing)return;closing=true;timer.Stop();
            player?.Close();lifetime.Cancel();
            await Stop();allowClose=true;if(!IsDisposed)Close();
        };
        FormClosed+=(_,_)=>{timer.Dispose();lifetime.Dispose();};
    }
    private void Adapters()
    {
        var previous=(adapter.SelectedItem as AdapterChoice)?.Adapter;
        adapter.Items.Clear();
        foreach(var item in Engine.DeviceLinkAdapters())adapter.Items.Add(new AdapterChoice(item));
        int index=previous==null?-1:adapter.Items.Cast<AdapterChoice>().ToList().FindIndex(choice=>choice.Adapter==previous);
        if(launch!=null)
        {
            index=adapter.Items.Cast<AdapterChoice>().ToList().FindIndex(choice=>choice.Adapter.Id==launch.Request.AdapterId &&
                choice.Adapter.Address==launch.Request.Adapter);
            sender.Text=launch.Request.Sender;name.Text=launch.Request.Name;port.Value=launch.Request.Port;
            minutes.Value=launch.Request.Minutes;discovery.Checked=launch.Request.Discovery;pairing.Checked=launch.Request.Pairing;
            transient.Checked=launch.Request.Transient;directMirror.Checked=launch.Request.DirectMirror;
            fairPlayHelper=launch.Request.FairPlayHelper;fairPlay.Text=fairPlayHelper==null?I18n.Get("Fairplay component …", "9dab9217135b"):I18n.Get("FairPlay selected …", "a3743dbba6ab");
            compatibilityMirror.Checked=launch.Request.CompatibilityMirror;
            preferHevc.Checked=launch.Request.PreferHevc;
            ptp.Checked=launch.Request.Ptp;
        }
        if(adapter.Items.Count>0)adapter.SelectedIndex=Math.Max(0,index);
    }
    private async Task Start(AirPlayReceiveRequest? submitted=null)
    {
        if(working || LocalSessionGuard.Covered || LocalUsers.Locked)return;
        try
        {
            AirPlayReceiveRequest request;
            if(submitted!=null)
            {
                if(Storage.Root!=launch?.Profile)return;request=submitted;
            }
            else
            {
                if(adapter.SelectedItem is not AdapterChoice selected)throw new FormatException(I18n.Get("Select an active local adapter.", "e206aec2c50e"));
                request=new(selected.Adapter.Address,sender.Text.Trim(),(int)port.Value,selected.Adapter.Id,name.Text,(int)minutes.Value,
                    discovery.Checked,pairing.Checked,transient.Checked,DirectMirror:directMirror.Checked,
                    CompatibilityMirror:compatibilityMirror.Checked,Ptp:ptp.Checked,
                    PreferHevc:compatibilityMirror.Checked&&preferHevc.Checked,
                    FairPlayHelper:directMirror.Checked&&!transient.Checked?fairPlayHelper:null);
                var review=engine.PreviewAirPlayReceive(request);
                if(MessageBox.Show(this,$"{I18n.Get("AirPlay reception for", "070f1fdaa4c7")} {review.Sender} auf {selected.Adapter.Name} {I18n.Get("For", "cd23c4c603b3")} {review.Minutes} Opening minutes?\n"+
                    (I18n.Get("Each media offer is displayed individually.", "f3d319c04e35") + " ")+(review.Transient?I18n.Get("The transmitter may use a temporary coupling.", "79993b4e2e4e"):I18n.Get("New devices need the displayed PIN.", "be20e6f72466"))+
                    (review.FairPlay==null?"":("\n" + I18n.Get("Local FairPlay receiver component:", "a1848b99ef29") + " ")+review.FairPlay.Executable),
                    "AirPlay",MessageBoxButtons.OKCancel,MessageBoxIcon.Question)!=DialogResult.OK)return;
                request=request with{Confirm=true,Revision=review.Revision};
            }
            working=true;start.Enabled=false;var result=await engine.OpenAirPlayReceive(request,lifetime.Token);id=result.Id;
        }
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
        finally{working=false;if(!IsDisposed && !closing)RefreshState();}
    }
    private async Task Stop()
    {
        if(working && id==null)
        {
            // An opening operation observes the cancellation token before it
            // registers the receiver; closing never leaves an owned listener.
            while(working)await Task.Delay(50);
        }
        if(id is not {} active)return;
        try
        {
            player?.Close();StopRelay();working=true;
            await engine.StopAirPlayReceive(new(active,true),CancellationToken.None);
        }
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
        finally{id=null;openedOffer=null;working=false;if(!IsDisposed && !closing)RefreshState();}
    }
    private void Decide(bool allowed,bool record=false)
    {
        if(LocalSessionGuard.Covered || LocalUsers.Locked)return;
        try
        {
            var view=engine.AirPlayReceiveCurrent();
            if(view.Id!=id || view.Offer is not {State:"offered"} incoming)return;
            string? path=null;
            if(record)
            {
                if(incoming.Kind is not ("mirror" or "audio"))return;
                using var save=new SaveFileDialog{Title=I18n.Get("Save AirPlay recording", "cfa0a2b9ad7e"),Filter="Matroska|*.mkv",
                    FileName="AirPlay-"+DateTime.Now.ToString("yyyy-MM-dd-HH-mm")+".mkv",DefaultExt="mkv",AddExtension=true,OverwritePrompt=false};
                if(save.ShowDialog(this)!=DialogResult.OK)return;
                path=save.FileName;
            }
            if(!engine.ApproveAirPlayReceive(new(view.Id!,incoming.Id,incoming.Revision,allowed,true,path,(long)recordLimit.Value*1024*1024)))
                status.Text=I18n.Get("The offer has now expired.", "563553c4d5a7");
            else RefreshState();
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    private void Relay()
    {
        if(LocalSessionGuard.Covered||LocalUsers.Locked)return;
        try
        {
            var value=engine.AirPlayReceiveCurrent();
            if(value.Id!=id||value.Offer is not {Kind:"audio",State:"offered"} incoming)return;
            using var dialog=new AirPlayRelayDialog(engine,value,incoming);
            if(dialog.ShowDialog(this)==DialogResult.OK)openedOffer=incoming.Id;
            RefreshState();
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    private void StopRelay()
    {
        if(LocalUsers.Locked||LocalSessionGuard.Covered)return;
        var value=engine.AirPlayRelayCurrent();
        if(value.Session==id&&value.Id!=null&&value.State is "connecting" or "playing")engine.StopAirPlayRelay(new(value.Id,true));
        var snap=engine.SnapcastBroadcastCurrent();
        if(snap.SourceKind=="airplay"&&snap.Session==id&&snap.Id!=null&&snap.State is "opening" or "waiting" or "streaming" or "paused" or "draining")
            engine.StopSnapcastBroadcast(new(snap.Id,true));
    }
    private void RelaySnapcast()
    {
        if(LocalSessionGuard.Covered||LocalUsers.Locked)return;
        try
        {
            var value=engine.AirPlayReceiveCurrent();
            if(value.Id!=id||value.Offer is not {Kind:"audio",State:"offered"} incoming)return;
            using var dialog=new SnapcastBroadcastWindow(engine,value,incoming);
            dialog.ShowDialog(this);
            RefreshState();
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    internal static string Describe(AirPlayReceiveStatus view)=>view.Issue??(view.State switch
    {
        "listening"=>(I18n.Get("Wait for the broadcaster ·", "574a1e4f1597") + " ")+view.Sender+":"+view.Port,
        "approval"=>I18n.Get("Media offer awaits release", "0c7e74888b49"),
        "preparing"=>I18n.Get("The reproduction is being prepared …", "8cd6a3ce6b23"),
        "playing" when view.Offer?.Kind=="mirror"=>
            $"{view.VideoPackets:N0} Bildpakete · {view.AudioPackets:N0} Tonpakete · {view.Lost:N0} Lost · {view.Invalid:N0} Invalidity",
        "playing"=>view.Packets>0?$"{view.Packets:N0} Audiopakete · {view.Lost:N0} Lost · {view.Invalid:N0} Invalidity":
            (I18n.Get("Reproduction ·", "b61faa48e044") + " ")+(view.Title??view.Offer?.Title??"AirPlay"),
        "photo"=>I18n.Get("Photo received", "daca7d118d67"),"stopped"=>I18n.Get("Reception ended", "57eaa9f1c8b6"),_=>"Ready"
    });
    private void RefreshState()
    {
        if(IsDisposed || closing)return;
        if(LocalSessionGuard.Covered || LocalUsers.Locked){Close();return;}
        try
        {
            var view=engine.AirPlayReceiveCurrent();
            bool own=view.Id==id && id!=null,active=own && view.State is not ("idle" or "stopped" or "failed");
            foreach(var field in fields)field.Enabled=!working && !active;
            bool editable=!working && !active;
            compatibilityMirror.Enabled=editable && Engine.AirPlayCompatibilityAvailable();
            compatibilityMirror.AccessibleDescription=compatibilityMirror.Enabled?
                I18n.Get("Received screen and sound from compatible Apple devices. PIN pairing.", "af6a8d8ba407"):
                I18n.Get("Apple compatibility recipient is not available right now.", "48460ee062ea");
            pairing.Enabled=editable && !compatibilityMirror.Checked;
            directMirror.Enabled=editable && !compatibilityMirror.Checked;
            fairPlay.Enabled=directMirror.Enabled&&directMirror.Checked&&!transient.Checked;
            ptp.Enabled=editable&&!compatibilityMirror.Checked;
            preferHevc.Enabled=compatibilityMirror.Enabled&&compatibilityMirror.Checked;
            transient.Enabled=editable && !compatibilityMirror.Checked && pairing.Checked;
            start.Enabled=!working && !active;stop.Enabled=!working && active;pairs.Enabled=!working && !active;
            status.Text=Describe(view)+(view.VideoCodec==null?"":" · "+view.VideoCodec)+(view.FairPlayAuthenticated?(" " + I18n.Get("· FairPlay coupled", "d89a92614bb9")):"")+(active && view.Discovery=="unavailable"?(" " + I18n.Get("· Visibility not available", "2d345df37e75")):"")+
                (view.Clock?.Protocol=="PTP"?(view.Clock.State=="synchronized"?
                    $" · PTP {view.Clock.Samples:N0} Measurements · Variation {view.Clock.JitterMs.GetValueOrDefault():F2} ms":(" " + I18n.Get("· PTP time matching is ongoing", "7c76dffdc659"))):"");
            pin.Text=active?engine.AirPlayReceivePin()??I18n.Get("No new coupling possible", "352d000efd5f"):"";
            var current=own?view.Offer:null;
            accept.Enabled=decline.Enabled=current?.State=="offered";
            artwork.Enabled=active&&current!=null&&view.ArtworkBytes>0;
            recordOffer.Enabled=recordLimit.Enabled=current is {State:"offered",Kind:"audio" or "mirror"};
            relay.Enabled=snapRelay.Enabled=current is {Kind:"audio",State:"offered"};
            var forwarding=engine.AirPlayRelayCurrent();
            if(view.Recording is {} capture)status.Text+=" · "+MiracastWindow.DescribeRecording(capture);
            stopRelay.Enabled=forwarding.Session==id&&id!=null&&forwarding.State is "connecting" or "playing";
            var snap=engine.SnapcastBroadcastCurrent();
            if(snap.SourceKind=="airplay"&&snap.Session==id&&id!=null&&snap.Offer==current?.Id)
            {
                openedOffer=snap.Offer;
                stopRelay.Enabled|=snap.State is "opening" or "waiting" or "streaming" or "paused" or "draining";
                status.Text+=" · Snapcast · "+(snap.Targets??[]).Count(target=>target.State=="playing")+(" " + I18n.Get("Recipient", "2f3ce594bc51"))+
                    (snap.Issue==null?"":" · "+snap.Issue);
            }
            if(forwarding.Session==id&&id!=null&&forwarding.Offer==current?.Id)
            {
                openedOffer=forwarding.Offer;
                status.Text+=(" " + I18n.Get("· Audio sharing ·", "1bacd3829b6d") + " ")+string.Join(" · ",(forwarding.Targets??[]).Select(x=>x.Service+" "+(x.State switch
                {"playing"=>I18n.Get("Playback", "033e8fc05dca"),"waiting"=>"Waiting","ready"=>"Ready","failed"=>I18n.Get("Error", "f6cc01cb7edb"),"ended"=>"Ended",_=>x.State})+
                    (x.Issue==null?"":" "+x.Issue)));
            }
            offer.Text=current==null?"":$"{current.Title}\r\n{current.Kind} · {current.Format}"+
                (current.Bytes is long bytes?$" · {bytes:N0} Bytes":"")+$"\r\n{current.Sender}\r\n"+
                (current.State=="offered"?(I18n.Get("Still", "98faffe1dc65") + " ")+Math.Max(0,(int)(current.Deadline-DateTimeOffset.UtcNow).TotalSeconds)+(" " + I18n.Get("s for release", "197dfc64cdaa")):
                    string.Join(" · ",new[]{view.Title,view.Artist,view.Album}.Where(text=>!string.IsNullOrEmpty(text))) );
            if(current!=null&&view.SourcePositionMs is long sourcePosition&&view.SourceDurationMs is long sourceDuration)
                offer.AppendText($"\r\nSenderposition {TimeSpan.FromMilliseconds(sourcePosition):c} / {TimeSpan.FromMilliseconds(sourceDuration):c}");
            if(!active || current==null){player?.Close();openedOffer=null;return;}
            if(current.State is "accepted" or "photo" && current.Id!=openedOffer && player==null)
            {
                if(current.Kind=="photo" && current.State!="photo")return;
                OpenPlayer(view.Id!,current);
            }
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    private void ShowArtwork()
    {
        if(LocalSessionGuard.Covered||LocalUsers.Locked)return;
        try
        {
            var view=engine.AirPlayReceiveCurrent();
            if(view.Id!=id||view.Offer is not {} current||view.ArtworkSha256==null)return;
            var image=engine.AirPlayReceiveArtwork(view.Id!,current.Id);
            if(image==null)return;
            using var buffer=new MemoryStream(image.Bytes,false);
            using var original=Image.FromStream(buffer,false,true);
            using var bitmap=Artwork.Fit(original,2048,2048);
            using var dialog=new Form();
            ServicesWindow.Style(dialog,view.Title??I18n.Get("AirPlay cover image", "79d4fb46fc01"),new Size(640,510));
            var picture=new PictureBox{Dock=DockStyle.Fill,SizeMode=PictureBoxSizeMode.Zoom,Image=bitmap,AccessibleName=I18n.Get("Received cover image", "46bcaf3c869e")};
            var bar=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,FlowDirection=FlowDirection.RightToLeft};
            var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.DialogResult=DialogResult.Cancel;
            var save=MainWindow.Button(I18n.Get("Save …", "59cc60f17ac7"),true);
            save.Click+=(_,_)=>{
                if(LocalSessionGuard.Covered||LocalUsers.Locked)return;
                using var picker=new SaveFileDialog{Filter=image.Mime=="image/png"?"PNG|*.png":"JPEG|*.jpg;*.jpeg",
                    DefaultExt=image.Mime=="image/png"?"png":"jpg",AddExtension=true,OverwritePrompt=false,RestoreDirectory=true};
                if(picker.ShowDialog(dialog)!=DialogResult.OK)return;
                try{engine.ExportAirPlayArtwork(new(view.Id!,current.Id,view.ArtworkSha256,picker.FileName,true));save.Text=I18n.Get("Saved", "5e2338e21142");}
                catch(Exception error)when(error is IOException or FormatException or UnauthorizedAccessException){MessageBox.Show(dialog,error.Message,I18n.Get("Title image", "d9f5152ca61a"));}
            };
            bar.Controls.AddRange([close,save]);dialog.Controls.Add(picture);dialog.Controls.Add(bar);dialog.CancelButton=close;
            dialog.ShowDialog(this);picture.Image=null;
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    private void OpenPlayer(string session,AirPlayReceiveOffer incoming)
    {
        openedOffer=incoming.Id;
        Form window;
        if(incoming.Kind=="photo")
        {
            var bytes=engine.AirPlayReceivePhoto(session,incoming.Id);
            if(bytes==null)return;
            try
            {
                using var buffer=new MemoryStream(bytes,false);using var original=Image.FromStream(buffer,true,true);
                if(original.Width>8192 || original.Height>8192 || (long)original.Width*original.Height>32000000)
                    throw new IOException(I18n.Get("The received photo exceeds the image size.", "44d76ee62fa1"));
                var picture=new PictureBox{Dock=DockStyle.Fill,SizeMode=PictureBoxSizeMode.Zoom,Image=new Bitmap(original),
                    AccessibleName=I18n.Get("Received AirPlay photo", "459e3ba054f7")};
                window=new Form();ServicesWindow.Style(window,I18n.Get("AirPlay photo", "e63505fe7ccf"),new Size(780,530));window.Controls.Add(picture);
                window.FormClosed+=(_,_)=>picture.Image?.Dispose();
            }
            catch(Exception error)when(error is not OutOfMemoryException)
            {engine.CloseAirPlayOffer(session,incoming.Id);status.Text=I18n.Get("The received photo is not displayable.", "e24ae42eeeef");return;}
        }
        else
        {
            window=new TheaterPlayerPreview(incoming.Title,(sink,token)=>engine.PlayAirPlayReceive(session,incoming.Id,sink,token),
                telemetry:()=>
                {
                    var current=engine.AirPlayReceiveCurrent();
                    return Describe(current)+(current.Recording==null?"":" · "+MiracastWindow.DescribeRecording(current.Recording));
                },startupSeconds:55,
                remoteCommands:()=>engine.AirPlayReceiveCommands(session,incoming.Id),
                remoteFeedback:feedback=>engine.AirPlayReceiveFeedback(session,incoming.Id,feedback));
        }
        player=window;
        window.FormClosed+=(_,_)=>{engine.CloseAirPlayOffer(session,incoming.Id);if(player==window)player=null;};
        window.Show(this);
    }
    private void Pairs()
    {
        try
        {
            using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Coupled AirPlay devices", "8806a05ae46c"),new Size(800,390));
            var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("Coupled AirPlay devices", "8806a05ae46c")};
            list.Columns.Add(I18n.Get("Device ID", "bbf2892ac55e"),205);list.Columns.Add(I18n.Get("Key fingerprint", "d3bf482cb21d"),340);list.Columns.Add(I18n.Get("Coupled", "7a2daeb8ef2c"),175);
            void Render()
            {
                list.Items.Clear();foreach(var item in engine.AirPlayReceiverPairs())
                    list.Items.Add(new ListViewItem([item.Id,item.Fingerprint,item.Paired.ToLocalTime().ToString("g")]){Tag=item});
            }
            var forget=MainWindow.Button(I18n.Get("Remove coupling …", "3fdb267b413a"));var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.DialogResult=DialogResult.Cancel;
            forget.Click+=(_,_)=>{try{if(list.SelectedItems.Count==1 && list.SelectedItems[0].Tag is AirPlayReceiverPair item &&
                MessageBox.Show(dialog,"Remove this saved AirPlay coupling?","AirPlay",MessageBoxButtons.OKCancel,MessageBoxIcon.Question)==DialogResult.OK)
                {engine.ForgetAirPlayReceiverPair(new(item.Id,item.Fingerprint,true));Render();}}
                catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(dialog,error.Message,"AirPlay");}};
            var footer=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true};footer.Controls.AddRange([forget,close]);
            dialog.Controls.AddRange([list,footer]);dialog.CancelButton=close;Render();dialog.ShowDialog(this);
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
}
