using MultiTunnelDL.Core;

internal sealed class DeviceSharingWindow:Form
{
    private readonly Engine engine;
    private readonly string[] selected;
    private readonly Label localSend=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName="LocalSend-Status"};
    private readonly Label quickShare=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName="Quick-Share-Status"};
    private readonly Label huaweiShare=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName="Huawei-Share-Status"};
    private readonly Label xiaomiShare=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName="Xiaomi-ShareMe-Status"};
    private readonly Label mtaShare=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("MTA device release", "eba966bad581")};
    private readonly Label airDrop=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName="AirDrop-Status"};
    private readonly Label dlna=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName="DLNA-Status"};
    private readonly Label theater=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("Media Device Status", "3f8016e3f778")};
    private readonly Label miracast=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName="Miracast-Status"};
    private readonly Label wifiDirect=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName="Wi-Fi-Direct-Status"};
    private readonly Label bluetooth=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName="Bluetooth-Status"};
    private readonly Label airPlayReceive=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("AirPlay Received Status", "21f9240257e9")};
    private readonly Label windowsNearby=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("Windows near-range status", "09a378300ffe")};
    private readonly Label kde=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName="KDE Connect-Status"};
    private readonly Label webDav=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName="WebDAV-Status"};
    private readonly Label smb=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName="SMB-Status"};
    private readonly Label sshFiles=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("SFTP and SCP status", "797662274f45")};
    private readonly Label ftpShare=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("FTP Release Status", "6e45271ff25f")};
    private readonly Label nfs=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName="NFS-Status"};
    private readonly Label syncthing=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName="Syncthing-Status"};
    private readonly Label webRtc=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName="WebRTC-Status"};
    private readonly Label privateMedia=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("Local media equipment", "3506d9024733")};
    private readonly Label carlink=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("USB projection status", "c4a1035c5ab6")};
    private readonly Label androidAuto=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("Android Auto projection status", "cf74833ea7ad")};
    private readonly System.Windows.Forms.Timer timer=new(){Interval=500};
    internal DeviceSharingWindow(Engine engine,string[]? ids=null)
    {
        this.engine=engine;selected=ids??[];
        ServicesWindow.Style(this,I18n.Get("Devices & Releases", "7b403c9a4f05"),new Size(920,730));
        MinimumSize=new Size(615,420);FormBorderStyle=FormBorderStyle.Sizable;
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=3,RowCount=28,Padding=new Padding(12),AutoScroll=true};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,155));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,55));grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,45));
        // Keep every row large enough for its actions as the list grows.
        for(int i=0;i<28;i++)grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        void Row(int index,string title,Label info,params (string Text,Func<Task> Open)[] operations)
        {
            var heading=MainWindow.MakeLabel(title,DesktopAppearance.Current.Text);heading.Anchor=AnchorStyles.Left;
            grid.Controls.Add(heading,0,index);
            var actions=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true,Padding=new Padding(5)};
            foreach(var operation in operations)
            {
                var button=MainWindow.Button(operation.Text);
                button.Click+=async(_,_)=>await OpenDevice(operation.Open);actions.Controls.Add(button);
            }
            grid.Controls.Add(actions,1,index);grid.Controls.Add(info,2,index);
        }
        Row(0,"LocalSend",localSend,(I18n.Get("Send …", "fcc2a19a906f"),async ()=>{using var window=new LocalSendWindow(engine,selected);await SettingsNavigator.Edit(this,window);}),
            (I18n.Get("Receive …", "a0a272660300"),async ()=>{using var window=new LocalSendReceiveWindow(engine);await SettingsNavigator.Edit(this,window);}));
        Row(1,"Quick Share",quickShare,(I18n.Get("Send & receive …", "b3de730b1c42"),async ()=>{using var window=new QuickShareWindow(engine,selected);await SettingsNavigator.Edit(this,window);}));
        Row(2,"AirDrop",airDrop,(I18n.Get("Send & receive …", "b3de730b1c42"),async ()=>{using var window=new AirDropWindow(engine,selected);await SettingsNavigator.Edit(this,window);}));
        Row(3,I18n.Get("Windows Sharing", "6b842d10c8b8"),new Label{Dock=DockStyle.Fill,UseMnemonic=false,Text=I18n.Get("Select the release destination over Windows.", "21da221a439c")},
            (I18n.Get("Share files …", "b9cc90fe3e98"),()=>{WindowsShareWindow.Select(this,engine,selected);return Task.CompletedTask;}),(I18n.Get("Text or link …", "5cf47ebf39fb"),()=>{WindowsShareWindow.SelectText(this,engine);return Task.CompletedTask;}));
        Row(4,"DLNA",dlna,(I18n.Get("Release the media …", "d485b63b4424"),async ()=>{using var window=new DlnaLibraryWindow(engine,selected);await SettingsNavigator.Edit(this,window);}),
            (I18n.Get("Receiving media …", "fe69210d80fd"),async ()=>{using var window=new DlnaReceiverWindow(engine);await SettingsNavigator.Edit(this,window);}),
            (I18n.Get("Searching the library …", "7df01bf3b839"),async ()=>{using var window=new DlnaClientWindow(engine);await SettingsNavigator.Edit(this,window);}));
        Row(5,I18n.Get("Playback devices", "13804fcf3664"),theater,(I18n.Get("AirPlay, Cast and Services …", "c2866ff9e9e2"),async ()=>{if(MainWindow.OpenSection(this,I18n.Get("Playback devices", "13804fcf3664")))return;using var window=new TheaterServicesWindow(engine);await SettingsNavigator.Edit(this,window);}));
        Row(6,"Miracast",miracast,(I18n.Get("Received screen …", "630e36a3f382"),async ()=>{using var window=new MiracastWindow(engine);await SettingsNavigator.Edit(this,window);}),
            (I18n.Get("Media broadcast …", "7d979779bc23"),async ()=>{using var window=new WindowsCastWindow(engine,selected);await SettingsNavigator.Edit(this,window);}));
        Row(7,"Wi-Fi Direct",wifiDirect,(I18n.Get("Direct connection …", "67db5439fe0c"),async ()=>{using var window=new WifiDirectWindow(engine,selected);await SettingsNavigator.Edit(this,window);}));
        Row(8,"Bluetooth",bluetooth,(I18n.Get("Close range …", "789f838befa1"),async ()=>{using var window=new BluetoothNearbyWindow(engine,selected);await SettingsNavigator.Edit(this,window);}),
            (I18n.Get("Files (OBEX) …", "8cb8e45a8a95"),async ()=>{using var window=new ObexWindow(engine,selected);await SettingsNavigator.Edit(this,window);}),
            ("Bluetooth-Dateiserver …",async ()=>{using var window=new ObexFtpWindow(engine);await SettingsNavigator.Edit(this,window);}));
        Row(9,I18n.Get("AirPlay reception", "4032024fe400"),airPlayReceive,(I18n.Get("Receiving media …", "fe69210d80fd"),async ()=>{using var window=new AirPlayReceiverWindow(engine);await SettingsNavigator.Edit(this,window);}));
        Row(10,"Nearby Sharing",windowsNearby,(I18n.Get("Send & receive …", "b3de730b1c42"),async ()=>{using var window=new CdpWindow(engine,selected);await SettingsNavigator.Edit(this,window);}));
        Row(11,"KDE Connect",kde,(I18n.Get("Connecting equipment …", "a70dbe1e1163"),async ()=>{using var window=new KdeConnectWindow(engine,selected);await SettingsNavigator.Edit(this,window);}));
        Row(12,"WebDAV",webDav,(I18n.Get("Files & Release …", "9ede12376910"),async ()=>{using var window=new WebDavWindow(engine,selected);await SettingsNavigator.Edit(this,window);}));
        Row(13,"SMB",smb,("Netzwerkfreigaben …",async ()=>{using var window=new SmbWindow(engine,selected);await SettingsNavigator.Edit(this,window);}));
        Row(14,"SFTP / SCP",sshFiles,(I18n.Get("SSH files …", "333242d70d48"),async ()=>{using var window=new SshFileWindow(engine,selected);await SettingsNavigator.Edit(this,window);}),
            (I18n.Get("Own release …", "b266b99f3e3e"),async ()=>{using var window=new SshShareWindow(engine,selected);await SettingsNavigator.Edit(this,window);}));
        Row(15,"FTP / FTPS",ftpShare,(I18n.Get("Connecting servers …", "2eebf53700b2"),async ()=>{using var window=new PrivateFtpWindow(engine,selected);await SettingsNavigator.Edit(this,window);}),
            (I18n.Get("Release files …", "016125e50d06"),async ()=>{using var window=new FtpShareWindow(engine,selected);await SettingsNavigator.Edit(this,window);}));
        Row(16,"NFS",nfs,("Netzwerkdateien …",async ()=>{using var window=new NfsWindow(engine,selected);await SettingsNavigator.Edit(this,window);}));
        Row(17,"Syncthing",syncthing,(I18n.Get("Reconciling files …", "9b74d7ffb50f"),async ()=>{using var window=new SyncthingWindow(engine,selected);await SettingsNavigator.Edit(this,window);}));
        Row(18,"WebRTC",webRtc,(I18n.Get("Exchange files directly …", "caecff41e1a7"),async ()=>{using var window=new WebRtcWindow(engine,selected);await SettingsNavigator.Edit(this,window);}));
        Row(19,I18n.Get("Media protocols", "d729d6568e31"),privateMedia,("Snapcast …",async ()=>{using var window=new PrivateMediaWindow(engine,"snapcast");await SettingsNavigator.Edit(this,window);}),
            ("DAAP / DACP …",async ()=>{using var window=new PrivateMediaWindow(engine,"daap");await SettingsNavigator.Edit(this,window);}),
            ("MPD …",async ()=>{using var window=new PrivateMediaWindow(engine,"mpd");await SettingsNavigator.Edit(this,window);}),
            ("Roku ECP …",async ()=>{using var window=new PrivateMediaWindow(engine,"roku");await SettingsNavigator.Edit(this,window);}),
            ("SoundBridge …",async ()=>{using var window=new PrivateMediaWindow(engine,"soundbridge");await SettingsNavigator.Edit(this,window);}),
            ("Sonos …",async ()=>{using var window=new PrivateMediaWindow(engine,"sonos");await SettingsNavigator.Edit(this,window);}),
            ("Lyrion / Squeezebox …",async ()=>{using var window=new PrivateMediaWindow(engine,"lms");await SettingsNavigator.Edit(this,window);}),
            (I18n.Get("Local LMS player …", "183d9d397fc8"),async ()=>{using var window=new SlimProtoWindow(engine);await SettingsNavigator.Edit(this,window);}));
        Row(20,I18n.Get("Recognising equipment", "03192cf48f8c"),new Label{Dock=DockStyle.Fill,Text=I18n.Get("Share file, media and close-up services.", "bed726ea0d87")},
            (I18n.Get("All devices …", "1f9e84f57716"),async ()=>{using var window=new DeviceDiscoveryWindow(engine,selected);await SettingsNavigator.Edit(this,window);}),
            (I18n.Get("File services …", "edab3e0e244b"),async ()=>{using var window=new PrivateFileDiscoveryWindow(engine,selected);await SettingsNavigator.Edit(this,window);}));
        Row(21,I18n.Get("Apple App Packages", "ea8e26e321aa"),new Label{Dock=DockStyle.Fill,Text=I18n.Get("Check, download and share IPA files.", "d54f49a2775a")},
            (I18n.Get("App packages …", "3a9acda66a4c"),async ()=>{using var window=new IpaPackageWindow(engine,selected);await SettingsNavigator.Edit(this,window);}),
            (I18n.Get("USB equipment …", "7db2a1d43447"),async ()=>{using var window=new AppleUsbWindow(engine);await SettingsNavigator.Edit(this,window);}));
        Row(22,I18n.Get("USB projection", "cdadf7ac8274"),carlink,("CarPlay / Android Auto …",async ()=>{using var window=new CarlinkWindow(engine);await SettingsNavigator.Edit(this,window);}));
        Row(23,"Android Auto",androidAuto,(I18n.Get("USB or TCP projection …", "41f8b50a47c3"),async ()=>{using var window=new AndroidAutoWindow(engine);await SettingsNavigator.Edit(this,window);}));
        Row(24,"Huawei Share",huaweiShare,(I18n.Get("Send files …", "c1a4f33f4ca3"),async ()=>{using var window=new HuaweiShareWindow(engine,selected);await SettingsNavigator.Edit(this,window);}),
            (I18n.Get("Receive …", "a0a272660300"),async ()=>{using var window=new HuaweiReceiveWindow(engine);await SettingsNavigator.Edit(this,window);}));
        Row(25,"Xiaomi Share",xiaomiShare,("HyperConnect …",async ()=>{using var window=new XiaomiLyraWindow(engine,selected);await SettingsNavigator.Edit(this,window);}),
            (I18n.Get("QR reception …", "1dfcca47d92f"),async ()=>{using var window=new XiaomiQrWindow(engine);await SettingsNavigator.Edit(this,window);}),
            (I18n.Get("QR transmitters …", "0a2277a9800b"),async ()=>{using var window=new XiaomiQrSendWindow(engine,selected);await SettingsNavigator.Edit(this,window);}),
            (I18n.Get("Screen and Apps …", "8ce08db062f2"),async ()=>{using var window=new XiaomiMirrorWindow(engine);await SettingsNavigator.Edit(this,window);}),
            (I18n.Get("Clipboard …", "3ba0a82e2cba"),async ()=>{using var window=new XiaomiClipboardWindow(engine);await SettingsNavigator.Edit(this,window);}),
            ("Telefonkamera …",async ()=>{using var window=new XiaomiCameraWindow(engine);await SettingsNavigator.Edit(this,window);}));
        Row(26,I18n.Get("MTA device release", "eba966bad581"),mtaShare,(I18n.Get("Send & receive …", "b3de730b1c42"),async ()=>{using var window=new MtaShareWindow(engine,selected);await SettingsNavigator.Edit(this,window);}));
        Row(27,"Diagnose",new Label{Dock=DockStyle.Fill,Text=I18n.Get("Connection states, releases and transport changes", "d0ec1a7e2d21")},
            ("Verbindungsdiagnose …",async ()=>{using var window=new DeviceShareDiagnosticsWindow(engine);await SettingsNavigator.Edit(this,window); }));
        Controls.Add(grid);
        timer.Tick+=(_,_)=>RefreshStatus();VisibleChanged+=(_,_)=>timer.Enabled=Visible;
        Disposed+=(_,_)=>timer.Dispose();
        RefreshStatus();
    }
    private async Task OpenDevice(Func<Task> action)
    {
        if(LocalSessionGuard.Covered || LocalUsers.Locked)return;
        try{await action();}
        catch(Exception error)when(error is not OutOfMemoryException)
        {MessageBox.Show(this,I18n.Display(error.Message),I18n.Get("Devices & Releases", "7b403c9a4f05"),MessageBoxButtons.OK,MessageBoxIcon.Information);}
        if(!IsDisposed)RefreshStatus();
    }
    internal static string? AskText(Form owner,string title)
    {
        using var dialog=new Form();
        ServicesWindow.Style(dialog,title,new Size(650,360));
        var message=new TextBox{Dock=DockStyle.Fill,Multiline=true,ScrollBars=ScrollBars.Vertical,MaxLength=16384,
            AcceptsReturn=true,AccessibleName=I18n.Get("Message or link", "8c23e5cead52")};
        var actions=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,Padding=new Padding(8)};
        var apply=MainWindow.Button(I18n.Get("Next …", "66cd1676d07c"),true);apply.DialogResult=DialogResult.OK;apply.Enabled=false;
        message.TextChanged+=(_,_)=>apply.Enabled=!string.IsNullOrWhiteSpace(message.Text) &&
            System.Text.Encoding.UTF8.GetByteCount(message.Text)<=LocalSendProtocol.MessageLimit;
        var cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));cancel.DialogResult=DialogResult.Cancel;
        actions.Controls.AddRange([apply,cancel]);dialog.Controls.AddRange([message,actions]);dialog.CancelButton=cancel;
        if(dialog.ShowDialog(owner)!=DialogResult.OK || LocalSessionGuard.Covered || LocalUsers.Locked)return null;
        string text=message.Text;message.Clear();return text;
    }
    private void RefreshStatus()
    {
        if(IsDisposed || LocalSessionGuard.Covered || LocalUsers.Locked)return;
        try
        {
            var sent=engine.NearbyStatus();var received=engine.NearbyReceiveStatus();
            localSend.Text=sent.State is "checking" or "checking-route" or "reconnecting" or "awaiting-receiver" or "sending"?(I18n.Get("Send ·", "8f8ea99afda6") + " ")+sent.Finished+"/"+sent.Total:
                received.State is not ("idle" or "closed")?(I18n.Get("Reception ·", "7adcd953f186") + " ")+received.CompletedFiles+(" " + I18n.Get("Files", "09cce161bf4c")):"Ready";
            var quick=engine.QuickShareCurrent();var incoming=engine.QuickReceiveCurrent();
            quickShare.Text=quick.State is "preparing" or "connecting" or "awaiting-code" or "awaiting-receiver" or "sending" or "awaiting-acknowledgement" or "reconnecting"?
                (I18n.Get("Send ·", "8f8ea99afda6") + " ")+quick.Completed+"/"+quick.Total:incoming.State is not ("idle" or "closed")?(I18n.Get("Reception ·", "7adcd953f186") + " ")+incoming.Completed+(" " + I18n.Get("Files", "09cce161bf4c")):"Ready";
            var huawei=engine.HuaweiShareCurrent();
            var huaweiIncoming=engine.HuaweiReceiveCurrent();
            huaweiShare.Text=HuaweiShareWindow.Active(huawei.State)?HuaweiShareWindow.Describe(huawei):
                HuaweiReceiveWindow.Active(huaweiIncoming.State)?HuaweiReceiveWindow.Describe(huaweiIncoming):
                HuaweiShareWindow.Describe(huawei);
            var lyra=engine.XiaomiLyraCurrent();
            var mirror=engine.XiaomiMirrorCurrent();
            var clipboard=engine.XiaomiClipboardCurrent();
            var camera=engine.XiaomiCameraCurrent();
            xiaomiShare.Text=mirror.State is "connecting" or "negotiating" or "negotiating-video" or "receiving" or "closing"?
                XiaomiMirrorWindow.Describe(mirror):camera.State is "connecting" or "discovering" or "binding" or "waiting-video" or "playing" or "closing"?
                XiaomiCameraWindow.Describe(camera):XiaomiClipboardWindow.Active(clipboard.State)?XiaomiClipboardWindow.Describe(clipboard):
                XiaomiLyraWindow.Active(lyra.State)?XiaomiLyraWindow.Describe(lyra):XiaomiQrSendWindow.Active(engine.XiaomiQrSendCurrent().State)?
                XiaomiQrSendWindow.Describe(engine.XiaomiQrSendCurrent()):XiaomiQrWindow.Describe(engine.XiaomiQrCurrent());
            mtaShare.Text=MtaShareWindow.Describe(engine.MtaShareCurrent());
            var apple=engine.AirDropCurrent();var appleIncoming=engine.AirDropReceiveCurrent();
            airDrop.Text=apple.State is "checking" or "connecting" or "sending" or "awaiting-receiver" or "awaiting-receipt"?
                (I18n.Get("Send ·", "8f8ea99afda6") + " ")+apple.Completed+"/"+apple.Total:appleIncoming.State is not ("idle" or "closed")?(I18n.Get("Reception ·", "7adcd953f186") + " ")+appleIncoming.Completed+(" " + I18n.Get("Files", "09cce161bf4c")):I18n.Get("Selecting adapters", "c499d387b28a");
            var shared=engine.DlnaLibraryState();
            dlna.Text=shared.State=="active"?shared.Files+(" " + I18n.Get("Media Released", "8463b0399645")):I18n.Get("No active library", "6824705038bc");
            var dlnaIncoming=engine.DlnaReceiveCurrent();
            if(dlnaIncoming.Id!=null && dlnaIncoming.State!="closed")dlna.Text=DlnaReceiverWindow.Describe(dlnaIncoming);
            int active=engine.TheaterRelays().Count(item=>item.Active);
            theater.Text=active==0?I18n.Get("Select devices and services.", "6fb519f05937"):active+(" " + I18n.Get("Active media releases", "ab2ec67a2b08"));
            miracast.Text=MiracastWindow.Describe(engine.MiracastCurrent());
            var cast=engine.WindowsCastCurrent();if(cast.State is "connecting" or "connected" or "rendering")
                miracast.Text=(I18n.Get("Media transmission ·", "10d6bdb3637c") + " ")+cast.Device;
            var direct=engine.WindowsDirectCurrent();
            wifiDirect.Text=direct.State switch
            {"connected"=>(I18n.Get("Connected ·", "abd2d0ddaef1") + " ")+direct.Name,"listening"=>I18n.Get("Wait on request", "e304f08e6cae"),"pairing" or "awaiting-pair-confirmation"=>I18n.Get("Coupling", "ad531354d43b"),
                "opening-window" or "connecting" or "awaiting-address"=>I18n.Get("Connection …", "d763d79afe32"),_=>direct.Issue??I18n.Get("Selecting the device", "ebb648498b2d")};
            bluetooth.Text=engine.BluetoothWakeStatus() switch
            {{State:"published"} value=>(I18n.Get("Last signal:", "a99e709f527a") + " ")+value.Protocol,{State:"partial"}=>I18n.Get("Last Signal partially published", "e673c349e390"),
                _=>I18n.Get("Searching for devices and detecting release signals", "0b186a70db5f")};
            var obex=engine.ObexCurrent();var obexIncoming=engine.ObexReceiveCurrent();
            if(obex.State is "connecting" or "awaiting-receiver" or "sending")bluetooth.Text=ObexWindow.Describe(obex);
            else if(obexIncoming.State is "listening" or "connecting" or "approval" or "receiving")bluetooth.Text=ObexWindow.Describe(obexIncoming);
            airPlayReceive.Text=AirPlayReceiverWindow.Describe(engine.AirPlayReceiveCurrent());
            var cdp=engine.CdpCurrent();var cdpIncoming=engine.CdpReceiveCurrent();
            windowsNearby.Text=cdp.State is "preparing" or "connecting" or "awaiting-fingerprint" or "awaiting-receiver" or "switching-transport" or "sending" or "reconnecting"?
                CdpWindow.Describe(cdp):CdpWindow.Describe(cdpIncoming);
            kde.Text=KdeConnectWindow.Describe(engine.KdeCurrent());
            webDav.Text=WebDavWindow.Describe(engine.WebDavCurrent(),engine.WebDavFileCurrent());
            var smbShare=engine.SmbShareCurrent();
            smb.Text=smbShare.State=="active"?PrivateShareWindow.Describe(smbShare):SmbWindow.Describe(engine.SmbCurrent());
            var sshShare=engine.SshShareCurrent();
            sshFiles.Text=sshShare.State=="active"?SshShareWindow.Describe(sshShare):SshFileWindow.Describe(engine.SshFileCurrent());
            var ftpClient=engine.PrivateFtpCurrent();
            ftpShare.Text=ftpClient.State is ("connecting" or "receiving" or "sending")?(I18n.Get("FTP file transfer ·", "cdd69177053b") + " ")+ftpClient.Name:
                FtpShareWindow.Describe(engine.FtpShareCurrent());
            var nfsShare=engine.NfsShareCurrent();
            nfs.Text=nfsShare.State=="active"?PrivateShareWindow.Describe(nfsShare):NfsWindow.Describe(engine.NfsCurrent());
            var syncSessions=engine.SyncthingSessions().Where(item=>item.State!="closed").ToArray();
            syncthing.Text=syncSessions.Length>1?syncSessions.Length+(" " + I18n.Get("Syncthing connections ·", "65215bbfc06a") + " ")+syncSessions.Sum(item=>item.ReceivedFiles)+(" " + I18n.Get("Received files", "16c6b0b8a677")):
                SyncthingWindow.Describe(syncSessions.FirstOrDefault()??engine.SyncthingCurrent());
            var webRtcMedia=engine.WebRtcMediaCurrent();
            webRtc.Text=webRtcMedia.State is "preparing-offer" or "awaiting-offer" or "awaiting-answer" or "connecting" or "awaiting-player" or "sending" or "receiving"?
                WebRtcMediaWindow.Describe(webRtcMedia):WebRtcWindow.Describe(engine.WebRtcCurrent());
            privateMedia.Text=engine.PrivateMediaProfiles().Length+(" " + I18n.Get("stored devices · Library, sound and remote control", "8529b127899a"));
            var lms=engine.SlimProtoCurrent();if(lms.Id!=null&&lms.State is not ("stopped" or "failed"))privateMedia.Text+=" · LMS: "+lms.State;
            carlink.Text=CarlinkWindow.Describe(engine.CarlinkCurrent());
            androidAuto.Text=AndroidAutoWindow.Describe(engine.AndroidAutoCurrent());
        }
        catch(Exception error)when(error is not OutOfMemoryException){}
    }
}
