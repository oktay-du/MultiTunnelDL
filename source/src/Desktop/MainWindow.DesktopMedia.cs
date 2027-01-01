using MultiTunnelDL.Core;

internal sealed partial class MainWindow
{
    private void BindDesktopMediaCommands()
    {
        engine.DesktopMediaRequested+=ShowReviewedDesktopMedia;
        engine.ServerMediaRequested+=ShowReviewedServerMedia;
        engine.DesktopBroadcastRequested+=ShowReviewedDesktopBroadcast;
        engine.WindowsShareRequested+=ShowReviewedWindowsShare;
        engine.MiracastRequested+=ShowReviewedMiracast;
        engine.AirPlayReceiveRequested+=ShowReviewedAirPlayReceive;
        engine.DlnaReceiveRequested+=ShowReviewedDlnaReceive;
        engine.WindowsCastRequested+=ShowReviewedWindowsCast;
        engine.WindowsDirectRequested+=ShowReviewedWindowsDirect;
        engine.PrivateMediaPlayRequested+=ShowReviewedPrivateMedia;
        engine.DlnaClientPlayRequested+=ShowReviewedDlnaClientMedia;
        engine.AppleMirrorRequested+=ShowReviewedAppleMirror;
        engine.XiaomiMirrorRequested+=ShowReviewedXiaomiMirror;
        engine.XiaomiCameraRequested+=ShowReviewedXiaomiCamera;
        engine.CarlinkRequested+=ShowReviewedCarlink;
        engine.AndroidAutoRequested+=ShowReviewedAndroidAuto;
        engine.WebRtcMediaWatchRequested+=ShowReviewedWebRtcMedia;
        engine.WebRtcCaptureRequested+=ConfirmWebRtcCapture;
        engine.AirPlayMirrorCaptureRequested+=ConfirmAirPlayMirrorCapture;
        engine.MiracastCaptureRequested+=ConfirmMiracastCapture;
        engine.MiracastCertificateRequested+=ConfirmMiracastCertificate;
        engine.MiracastPinRequested+=ConfirmMiracastPin;
        FormClosed+=(_,_)=>{
            engine.DesktopMediaRequested-=ShowReviewedDesktopMedia;
            engine.ServerMediaRequested-=ShowReviewedServerMedia;
            engine.DesktopBroadcastRequested-=ShowReviewedDesktopBroadcast;
            engine.WindowsShareRequested-=ShowReviewedWindowsShare;
            engine.MiracastRequested-=ShowReviewedMiracast;
            engine.AirPlayReceiveRequested-=ShowReviewedAirPlayReceive;
            engine.DlnaReceiveRequested-=ShowReviewedDlnaReceive;
            engine.WindowsCastRequested-=ShowReviewedWindowsCast;
            engine.WindowsDirectRequested-=ShowReviewedWindowsDirect;
            engine.PrivateMediaPlayRequested-=ShowReviewedPrivateMedia;
            engine.DlnaClientPlayRequested-=ShowReviewedDlnaClientMedia;
            engine.AppleMirrorRequested-=ShowReviewedAppleMirror;
            engine.XiaomiMirrorRequested-=ShowReviewedXiaomiMirror;
            engine.XiaomiCameraRequested-=ShowReviewedXiaomiCamera;
            engine.CarlinkRequested-=ShowReviewedCarlink;
            engine.AndroidAutoRequested-=ShowReviewedAndroidAuto;
            engine.WebRtcMediaWatchRequested-=ShowReviewedWebRtcMedia;
            engine.WebRtcCaptureRequested-=ConfirmWebRtcCapture;
            engine.AirPlayMirrorCaptureRequested-=ConfirmAirPlayMirrorCapture;
            engine.MiracastCaptureRequested-=ConfirmMiracastCapture;
            engine.MiracastCertificateRequested-=ConfirmMiracastCertificate;
            engine.MiracastPinRequested-=ConfirmMiracastPin;
        };
    }
    private Task<WebRtcCaptureLease?> ConfirmWebRtcCapture(WebRtcMediaReview review,CancellationToken token)=>
        ConfirmLiveCapture("WebRTC",review.Source??"",review.Peer,review.Minutes,()=>engine.WebRtcMediaCurrent().State=="sending",token);
    private Task<WebRtcCaptureLease?> ConfirmAirPlayMirrorCapture(AirPlayMirrorSendReview review,CancellationToken token)=>
        ConfirmLiveCapture("AirPlay",review.Source,review.Receiver,review.Minutes,()=>engine.AirPlayMirrorSendCurrent().State=="sending",token);
    private Task<WebRtcCaptureLease?> ConfirmMiracastCapture(MiracastSendReview review,CancellationToken token)=>
        ConfirmLiveCapture("Miracast",review.Source,review.Receiver,review.Minutes,()=>engine.MiracastSendCurrent().State=="sending",token);
    private async Task<bool> ConfirmMiracastCertificate(MiracastPeerCertificate review,CancellationToken token)
    {
        if(IsDisposed||!IsHandleCreated)return false;
        return await InvokeAsync<bool>(()=>
        {
            if(LocalUsers.Locked||LocalSessionGuard.Covered||token.IsCancellationRequested)return false;
            using var dialog=ServicesWindow.Dialog(I18n.Get("Miracast · Device identity", "f12aa8d16875"),new Size(570,245));
            var text=new Label{Dock=DockStyle.Fill,UseMnemonic=false,Text=(I18n.Get("Confirm the received device certificate for this session?", "f8fe4ca3ca40") + "\n\n")+
                review.Receiver+"\n"+review.Subject+"\nSHA-256: "+review.Fingerprint};
            var actions=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,Padding=new Padding(8)};
            var accept=Button(I18n.Get("Confirmation", "15b63b4de303"),true);accept.DialogResult=DialogResult.Yes;
            var cancel=Button(I18n.Get("Disposal of the product", "594ca889c442"));cancel.DialogResult=DialogResult.No;actions.Controls.AddRange([accept,cancel]);
            dialog.Controls.AddRange([text,actions]);dialog.AcceptButton=cancel;dialog.CancelButton=cancel;
            using var timer=new System.Windows.Forms.Timer{Interval=300};
            timer.Tick+=(_,_)=>{if(token.IsCancellationRequested||LocalUsers.Locked||LocalSessionGuard.Covered)dialog.Close();};timer.Start();
            return dialog.ShowDialog(this)==DialogResult.Yes&&!token.IsCancellationRequested;
        },token);
    }
    private async Task<string?> ConfirmMiracastPin(string receiver,CancellationToken token)
    {
        if(IsDisposed||!IsHandleCreated)return null;
        return await InvokeAsync<string?>(()=>
        {
            if(LocalUsers.Locked||LocalSessionGuard.Covered||token.IsCancellationRequested)return null;
            using var dialog=ServicesWindow.Dialog(I18n.Get("Miracast · Receiver PIN", "dfc14ca2166e"),new Size(450,220));
            var text=new Label{Dock=DockStyle.Top,Height=56,Text=(I18n.Get("Enter the eight-digit PIN that is on", "6784a4ac7a41") + " ")+receiver+(" " + I18n.Get("is displayed.", "bb3475110ed0")),UseMnemonic=false};
            var pin=new TextBox{Dock=DockStyle.Top,MaxLength=8,UseSystemPasswordChar=true,AccessibleName=I18n.Get("Miracast receiver PIN", "d9389948a6d4")};
            var actions=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,Padding=new Padding(8)};
            var accept=Button(I18n.Get("Confirmation", "15b63b4de303"),true);accept.DialogResult=DialogResult.OK;
            var cancel=Button(I18n.Get("Cancel", "f7ff1178af20"));cancel.DialogResult=DialogResult.Cancel;actions.Controls.AddRange([accept,cancel]);
            dialog.Controls.AddRange([pin,text,actions]);dialog.AcceptButton=accept;dialog.CancelButton=cancel;
            pin.TextChanged+=(_,_)=>accept.Enabled=pin.Text.Length==8&&pin.Text.All(char.IsAsciiDigit);accept.Enabled=false;
            using var timer=new System.Windows.Forms.Timer{Interval=300};
            timer.Tick+=(_,_)=>{if(token.IsCancellationRequested||LocalUsers.Locked||LocalSessionGuard.Covered)dialog.Close();};timer.Start();
            return dialog.ShowDialog(this)==DialogResult.OK&&!token.IsCancellationRequested?pin.Text:null;
        },token);
    }
    private async Task<WebRtcCaptureLease?> ConfirmLiveCapture(string protocol,string source,string peer,int minutes,Func<bool> sending,CancellationToken token)
    {
        if(IsDisposed||!IsHandleCreated)return null;
        string profile=Storage.Root;
        return await InvokeAsync<WebRtcCaptureLease?>(()=>{
            if(IsDisposed||LocalSessionGuard.Covered||LocalUsers.Locked||Storage.Root!=profile)return null;
            if(!Visible)Show();
            if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
            Activate();
            if(MessageBox.Show(this,$"{protocol}{I18n.Get("-Live media", "0f205ab0c590")} {peer} To release?\n\n{source}\n\nMaximum duration {minutes} {I18n.Get("Minutes.", "fcac470be21b")}",
                "Sharing screen, camera and sound",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes||
                token.IsCancellationRequested||LocalUsers.Locked||LocalSessionGuard.Covered||Storage.Root!=profile)return null;
            var lease=new WebRtcCaptureLease();
            var indicator=new Form{Text=protocol+" · Live-Medienfreigabe",ShowInTaskbar=true,TopMost=true,
                MinimizeBox=false,MaximizeBox=false,FormBorderStyle=FormBorderStyle.FixedToolWindow,StartPosition=FormStartPosition.CenterScreen,
                ClientSize=new Size(460,155),AccessibleName=I18n.Get("Active screen, camera or sound release", "9ccaa6d20a51")};
            var content=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new Padding(12)};
            content.RowStyles.Add(new RowStyle(SizeType.Percent,65));content.RowStyles.Add(new RowStyle(SizeType.AutoSize));content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var message=new Label{Text=source+("\n" + I18n.Get("Peer:", "367b2cec834e") + " ")+peer,Dock=DockStyle.Fill,AccessibleName=I18n.Get("Shared live media source", "7c0210978e74")};
            var status=new Label{Text=I18n.Get("Connection is prepared", "9cbf73b7bd24"),AutoSize=true,AccessibleName=I18n.Get("Status of live media release", "dd70ed480b41")};
            var stop=Button(I18n.Get("End of release", "5fe2681d3307"),true);stop.Dock=DockStyle.Fill;stop.Click+=(_,_)=>indicator.Close();
            content.Controls.Add(message,0,0);content.Controls.Add(status,0,1);content.Controls.Add(stop,0,2);indicator.Controls.Add(content);
            var timer=new System.Windows.Forms.Timer{Interval=300};
            timer.Tick+=(_,_)=>{
                if(!lease.Active||LocalUsers.Locked||LocalSessionGuard.Covered||Storage.Root!=profile||!indicator.Visible)
                {indicator.Close();return;}
                try{status.Text=sending()?I18n.Get("Live broadcasting is underway", "adb8df1d59ff"):I18n.Get("Connection is prepared", "9cbf73b7bd24");}
                catch(Exception error)when(error is IOException or InvalidOperationException or FormatException){indicator.Close();}
            };
            indicator.FormClosed+=(_,_)=>{lease.Dispose();timer.Stop();timer.Dispose();};
            try{indicator.Show();timer.Start();return lease;}
            catch{lease.Dispose();indicator.Dispose();timer.Dispose();throw;}
        },token);
    }
    private void ShowReviewedWebRtcMedia(WebRtcMediaWatchLaunch launch)
    {
        if(IsDisposed||!IsHandleCreated)throw new FormatException(I18n.Get("The desktop interface is not open.", "4a59ceb897d2"));
        BeginInvoke(()=>
        {
            if(IsDisposed||LocalSessionGuard.Covered||LocalUsers.Locked||Storage.Root!=launch.Profile)return;
            try
            {
                var view=engine.WebRtcMediaCurrent();
                if(view.Id!=launch.Id||view.Send||view.PlayerAttached)return;
                if(!Visible)Show();
                if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
                Activate();
                using var preview=new TheaterPlayerPreview("WebRTC · "+view.Peer,(sink,token)=>engine.PlayWebRtcMedia(launch,sink,token),
                    telemetry:()=>WebRtcMediaWindow.Describe(engine.WebRtcMediaCurrent()),startupSeconds:45);
                preview.ShowDialog(this);
            }
            catch(Exception error)when(error is not OutOfMemoryException)
            {MessageBox.Show(this,I18n.Display(error.Message),I18n.Get("WebRTC media", "142e4257ace7"));}
        });
    }
    private void ShowReviewedXiaomiCamera(XiaomiCameraLaunch launch)
    {
        if(IsDisposed||!IsHandleCreated)throw new FormatException(I18n.Get("The desktop interface is not open.", "4a59ceb897d2"));
        BeginInvoke(()=>
        {
            if(IsDisposed||!Enabled||LocalSessionGuard.Covered||LocalUsers.Locked||Storage.Root!=launch.Profile)return;
            try
            {
                if(!Visible)Show();if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;Activate();
                if(MessageBox.Show(this,(I18n.Get("Phone camera of the selected Xiaomi device", "6024190de954") + " ")+launch.Request.Peer+(" " + I18n.Get("Opening?", "c9e832413e9d"))+
                    (launch.Request.RecordingPath==null?"":("\n" + I18n.Get("Recording:", "844328bb700b") + " ")+launch.Request.RecordingPath),"Xiaomi-Telefonkamera",
                    MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                XiaomiCameraWindow.ShowReviewed(this,engine,launch);
            }
            catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(this,I18n.Display(error.Message),"Xiaomi-Telefonkamera");}
        });
    }
    private void ShowReviewedXiaomiMirror(XiaomiMirrorLaunch launch)
    {
        if(IsDisposed||!IsHandleCreated)throw new FormatException(I18n.Get("The desktop interface is not open.", "4a59ceb897d2"));
        BeginInvoke(()=>
        {
            if(IsDisposed||!Enabled||LocalSessionGuard.Covered||LocalUsers.Locked||Storage.Root!=launch.Profile)return;
            try
            {
                if(!Visible)Show();if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;Activate();
                if(MessageBox.Show(this,(I18n.Get("Open screen and sound of the selected Xiaomi device?", "604ca180f8af") + "\n")+launch.Request.Peer+
                    (launch.Request.Package==null?"":" · "+launch.Request.Package)+
                    (launch.Request.Input?("\n" + I18n.Get("control back can be activated.", "3a03366352a1")):"")+
                    (launch.Request.RecordingPath==null?"":("\n" + I18n.Get("Recording:", "844328bb700b") + " ")+launch.Request.RecordingPath),
                    "Xiaomi HyperConnect",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                XiaomiMirrorWindow.ShowReviewed(this,engine,launch);
            }
            catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(this,I18n.Display(error.Message),"Xiaomi HyperConnect");}
        });
    }
    private void ShowReviewedAppleMirror(AppleMirrorLaunch launch)
    {
        if(IsDisposed||!IsHandleCreated)throw new FormatException(I18n.Get("The desktop interface is not open.", "4a59ceb897d2"));
        BeginInvoke(()=>
        {
            if(IsDisposed||!Enabled||LocalSessionGuard.Covered||LocalUsers.Locked||Storage.Root!=launch.Root)return;
            try
            {
                if(!Visible)Show();if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;Activate();
                if(MessageBox.Show(this,I18n.Get("Display screen and sound of the chosen Apple USB device?", "d057df2cd9b0")+
                    (launch.Request.EnableDeviceConfiguration?("\n" + I18n.Get("The USB configuration of this device may be temporarily changed.", "2e1b2d157b9e")):""),
                    "Apple USB mirroring",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                using var preview=new TheaterPlayerPreview(I18n.Get("Apple USB mirroring", "69979b239b5c"),(sink,token)=>engine.PlayAppleMirror(launch,sink,token),
                    telemetry:()=>AppleUsbWindow.DescribeMirror(engine.AppleMirrorCurrent()),startupSeconds:90);
                preview.ShowDialog(this);
            }
            catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(this,I18n.Display(error.Message),I18n.Get("Apple USB mirroring", "69979b239b5c"));}
        });
    }
    private void ShowReviewedCarlink(CarlinkLaunch launch)
    {
        if(IsDisposed||!IsHandleCreated)throw new FormatException(I18n.Get("The desktop interface is not open.", "4a59ceb897d2"));
        BeginInvoke(()=>
        {
            if(IsDisposed||!Enabled||LocalSessionGuard.Covered||LocalUsers.Locked||Storage.Root!=launch.Root)return;
            try
            {
                if(!Visible)Show();if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;Activate();
                if(MessageBox.Show(this,I18n.Get("Open the projection via the selected USB adapter?", "9b9edd3be573")+
                    (launch.Request.Input?("\n" + I18n.Get("Allow touch and media control.", "d8697fa63e7c")):""),
                    "USB projection",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                CarlinkWindow.ShowReviewed(this,engine,launch);
            }
            catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(this,I18n.Display(error.Message),I18n.Get("USB projection", "cdadf7ac8274"));}
        });
    }
    private void ShowReviewedAndroidAuto(AndroidAutoLaunch launch)
    {
        if(IsDisposed||!IsHandleCreated)throw new FormatException(I18n.Get("The desktop interface is not open.", "4a59ceb897d2"));
        BeginInvoke(()=>
        {
            if(IsDisposed||!Enabled||LocalSessionGuard.Covered||LocalUsers.Locked||Storage.Root!=launch.Root)return;
            try
            {
                if(!Visible)Show();if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;Activate();
                AndroidAutoWindow.ShowReviewed(this,engine,launch);
            }
            catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(this,I18n.Display(error.Message),"Android Auto");}
        });
    }
    private void ShowReviewedPrivateMedia(PrivateMediaPlayLaunch launch)
    {
        if(IsDisposed||!IsHandleCreated)throw new FormatException(I18n.Get("The desktop interface is not open.", "4a59ceb897d2"));
        BeginInvoke(()=>
        {
            if(IsDisposed||!Enabled||LocalSessionGuard.Covered||LocalUsers.Locked||Storage.Root!=launch.Root)return;
            try
            {
                if(!Visible)Show();
                if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
                Activate();
                using var preview=new TheaterPlayerPreview(launch.Title,(sink,token)=>engine.PlayReviewedPrivateMedia(launch,sink,token));
                preview.ShowDialog(this);
            }
            catch(Exception error)when(error is not OutOfMemoryException)
            {MessageBox.Show(this,I18n.Get("The music playback could not be opened.", "5c0c40af269b"),I18n.Get("Media library", "dce3b3b58f33"));}
        });
    }
    private void ShowReviewedDlnaReceive(DlnaReceiveLaunch launch)
    {
        if(IsDisposed || !IsHandleCreated)throw new FormatException(I18n.Get("The desktop interface is not open.", "4a59ceb897d2"));
        BeginInvoke(()=>
        {
            if(IsDisposed || !Enabled || LocalSessionGuard.Covered || LocalUsers.Locked || Storage.Root!=launch.Profile)return;
            try
            {
                if(!Visible)Show();
                if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
                Activate();using var dialog=new DlnaReceiverWindow(engine,launch);dialog.ShowDialog(this);
            }
            catch(Exception error)when(error is not OutOfMemoryException)
            {MessageBox.Show(this,I18n.Get("The DLNA media receiver could not be opened.", "17c7b06918b7"),"DLNA");}
        });
    }
    private void ShowReviewedDlnaClientMedia(DlnaClientPlayLaunch launch)
    {
        if(IsDisposed||!IsHandleCreated)throw new FormatException(I18n.Get("The desktop interface is not open.", "4a59ceb897d2"));
        BeginInvoke(async()=>
        {
            if(IsDisposed||!Enabled||LocalSessionGuard.Covered||LocalUsers.Locked||Storage.Root!=launch.Root)return;
            try
            {
                if(!Visible)Show();
                if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
                Activate();
                if(launch.Image)
                {
                    byte[] bytes=await engine.ReadReviewedDlnaImage(launch,CancellationToken.None);
                    if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered||Storage.Root!=launch.Root)return;
                    using var input=new MemoryStream(bytes,false);using var image=Image.FromStream(input,false,true);
                    using var viewer=new ArtworkViewer(Artwork.Fit(image,4096,4096),launch.Title,true);
                    viewer.ShowDialog(this);
                }
                else
                {
                    using var preview=new TheaterPlayerPreview(launch.Title,(sink,token)=>engine.PlayReviewedDlnaClient(launch,sink,token));
                    preview.ShowDialog(this);
                }
            }
            catch(Exception error)when(error is not OutOfMemoryException)
            {MessageBox.Show(this,I18n.Display(error.Message),I18n.Get("DLNA · Reproduction", "1b6a7b2e82c5"));}
        });
    }
    private void ShowReviewedAirPlayReceive(AirPlayReceiveLaunch launch)
    {
        if(IsDisposed || !IsHandleCreated)throw new FormatException(I18n.Get("The desktop interface is not open.", "4a59ceb897d2"));
        BeginInvoke(()=>
        {
            if(IsDisposed || !Enabled || LocalSessionGuard.Covered || LocalUsers.Locked || Storage.Root!=launch.Profile)return;
            try
            {
                if(!Visible)Show();
                if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
                Activate();using var dialog=new AirPlayReceiverWindow(engine,launch);dialog.ShowDialog(this);
            }
            catch(Exception failure)when(failure is not OutOfMemoryException)
            {MessageBox.Show(this,I18n.Get("The AirPlay receiver could not be opened.", "33643e7346e2"),"AirPlay");}
        });
    }
    private void ShowReviewedWindowsCast(WindowsCastLaunch launch)
    {
        if(IsDisposed || !IsHandleCreated)throw new FormatException(I18n.Get("The desktop interface is not open.", "4a59ceb897d2"));
        BeginInvoke(()=>
        {
            if(IsDisposed || !Enabled || LocalSessionGuard.Covered || LocalUsers.Locked || Storage.Root!=launch.Profile)return;
            try
            {
                if(!Visible)Show();
                if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
                Activate();using var dialog=new WindowsCastWindow(engine,launch:launch);dialog.ShowDialog(this);
            }
            catch(Exception failure)when(failure is not OutOfMemoryException)
            {MessageBox.Show(this,I18n.Get("Windows media transfer could not be opened.", "dcc8a7406612"),I18n.Get("Playback devices", "13804fcf3664"));}
        });
    }
    private void ShowReviewedWindowsDirect(WindowsDirectLaunch launch)
    {
        if(IsDisposed || !IsHandleCreated)throw new FormatException(I18n.Get("The desktop interface is not open.", "4a59ceb897d2"));
        BeginInvoke(()=>
        {
            if(IsDisposed || !Enabled || LocalSessionGuard.Covered || LocalUsers.Locked || Storage.Root!=launch.Profile)
            {engine.FailWindowsDirectLaunch(launch,I18n.Get("The desktop app is not available for this Wi-Fi Direct request.", "d5cc0eb29bf4"));return;}
            try
            {
                if(!Visible)Show();
                if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
                Activate();using var dialog=new WifiDirectWindow(engine,launch:launch);dialog.ShowDialog(this);
            }
            catch(Exception failure)when(failure is not OutOfMemoryException)
            {
                engine.FailWindowsDirectLaunch(launch,I18n.Get("The Wi-Fi Direct connection could not be opened.", "e5f454aedf6b"));
                MessageBox.Show(this,I18n.Get("The Wi-Fi Direct connection could not be opened.", "e5f454aedf6b"),"Wi-Fi Direct");
            }
        });
    }
    private void ShowReviewedMiracast(MiracastLaunch launch)
    {
        if(IsDisposed || !IsHandleCreated)throw new FormatException(I18n.Get("The desktop interface is not open.", "4a59ceb897d2"));
        BeginInvoke(()=>
        {
            if(IsDisposed || !Enabled || LocalSessionGuard.Covered || LocalUsers.Locked || Storage.Root!=launch.Profile)return;
            try
            {
                if(!Visible)Show();
                if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
                Activate();MiracastWindow.ShowReviewed(this,engine,launch);
            }
            catch(Exception failure)when(failure is not OutOfMemoryException)
            {MessageBox.Show(this,I18n.Get("The Miracast receiver could not be opened.", "542c75e5f2fa"),"Miracast");}
        });
    }
    private void ShowReviewedWindowsShare(WindowsShareLaunch launch)
    {
        if(IsDisposed || !IsHandleCreated)throw new FormatException(I18n.Get("The desktop interface is not open.", "4a59ceb897d2"));
        BeginInvoke(()=>
        {
            if(IsDisposed || !Enabled || LocalSessionGuard.Covered || LocalUsers.Locked || Storage.Root!=launch.Profile)return;
            try
            {
                if(!Visible)Show();
                if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
                Activate();
                using var dialog=new WindowsShareWindow(engine,launch);
                dialog.ShowDialog(this);
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                MessageBox.Show(this,I18n.Get("Windows Sharing could not be opened.", "7623ec1ca180"),I18n.Get("Share", "3c540fe0d6fe"),
                    MessageBoxButtons.OK,MessageBoxIcon.Information);
            }
        });
    }
    private void ShowReviewedDesktopBroadcast(DesktopBroadcastLaunch launch)
    {
        if(IsDisposed || !IsHandleCreated)throw new FormatException(I18n.Get("The desktop interface is not open.", "4a59ceb897d2"));
        BeginInvoke(()=>
        {
            if(IsDisposed || !Enabled || LocalSessionGuard.Covered || Storage.Root!=launch.Profile)return;
            try
            {
                var review=engine.ResolveDesktopBroadcast(launch);
                if(!Visible)Show();
                if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
                Activate();
                Task Play(DesktopBroadcastSlot slot,BroadcastSink output,CancellationToken token)=>
                    engine.PlayBroadcast(slot.Source,slot.Station,slot.Route,output,review.Height,token,slot.Track,
                        slot.HlsSubtitles,slot.HlsSubtitleLanguage,slot.AudioName,slot.RequireAudioDescription);
                if(review.Slots is [var only])
                {
                    using var player=new TheaterPlayerPreview(only.Title,(sink,token)=>Play(only,sink,token));
                    player.ShowDialog(this);
                }
                else if(review.Slots is [var first,var second])
                {
                    using var player=new TheaterMultiViewWindow(first.Title,second.Title,(sink,token)=>Play(first,sink,token),
                        (sink,token)=>Play(second,sink,token));
                    player.ShowDialog(this);
                }
            }
            catch(Exception failure) when(failure is not OutOfMemoryException)
            {
                MessageBox.Show(this,failure is FormatException or IOException && !failure.Message.Contains("://")?
                    failure.Message:I18n.Get("Live playback could not be opened.", "6144635c6e15"),"Live-TV",MessageBoxButtons.OK,MessageBoxIcon.Information);
            }
        });
    }
    private void ShowReviewedDesktopMedia(DesktopMediaLaunch launch)
    {
        if(IsDisposed || !IsHandleCreated)throw new FormatException(I18n.Get("The desktop interface is not open.", "4a59ceb897d2"));
        BeginInvoke(()=>
        {
            if(IsDisposed || LocalSessionGuard.Covered)return;
            try
            {
                var items=engine.ResolveDesktopMedia(launch);
                var item=items[0];
                if(!Visible)Show();
                if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
                Activate();
                string title=TheaterCatalog.Snapshot().Cards.GetValueOrDefault(item.Id)?.Title??"";
                if(title.Length==0)title=Engine.TaskName(item);
                switch(launch.Request.Action)
                {
                    case "play":
                    case "playlist":
                        using(var player=new MediaPlayerWindow(engine,item,items))
                        {player.StartSelected();player.ShowDialog(this);}
                        break;
                    case "read":
                        bool manga=item.ContentCategory is ContentCategories.Manga or ContentCategories.Hentai or ContentCategories.BoysLove;
                        using(var reader=new LibraryReaderWindow(engine,item.Id,title,manga,launch.Request.Page))reader.ShowDialog(this);
                        break;
                    case "read-media":
                        using(var book=engine.OpenLibraryReader(item.Id,CancellationToken.None))
                        {
                            var resource=book.LayoutMedia(launch.Request.Page!.Value,launch.Request.Resource!);
                            ReaderLayoutPlayback.Show(this,book,launch.Request.Page.Value,resource,CancellationToken.None);
                        }
                        break;
                    case "view":
                        using(var viewer=new ArtworkViewer(item.File))viewer.ShowDialog(this);
                        break;
                }
            }
            catch(Exception error) when(error is not OutOfMemoryException)
            {
                MessageBox.Show(this,error is FormatException or IOException && !error.Message.Contains("://")?
                    error.Message:I18n.Get("The media action could not be opened.", "c8f2006458c3"),I18n.Get("Media library", "dce3b3b58f33"),MessageBoxButtons.OK,MessageBoxIcon.Information);
            }
        });
    }
    private void ShowReviewedServerMedia(TheaterServerLaunch launch)
    {
        if(IsDisposed || !IsHandleCreated)throw new FormatException(I18n.Get("The desktop interface is not open.", "4a59ceb897d2"));
        BeginInvoke(()=>
        {
            if(IsDisposed || LocalSessionGuard.Covered || Storage.Root!=launch.Profile)return;
            try
            {
                if(!Visible)Show();
                if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
                Activate();
                using var preview=new TheaterPlayerPreview(launch.Title,(sink,token)=>
                    engine.PlayReviewedTheaterLibrary(launch.Request,sink,token),initialPositionMs:launch.Request.StartPositionMs);
                preview.ShowDialog(this);
            }
            catch(Exception failure) when(failure is not OutOfMemoryException)
            {MessageBox.Show(this,I18n.Get("Server playback could not be opened.", "926cdce38a28"),I18n.Get("Media library", "dce3b3b58f33"));}
        });
    }
}
