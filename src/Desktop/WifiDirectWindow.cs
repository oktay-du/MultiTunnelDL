using MultiTunnelDL.Core;

internal sealed class WifiDirectWindow:Form
{
    private sealed record ProfileOption(string Id,string Caption){public override string ToString()=>Caption;}
    private readonly Engine engine;
    private readonly string profile=Storage.Root;
    private readonly string[] items;
    private readonly ListView devices=WindowsDeviceList.Create(I18n.Get("Wi-Fi Direct devices", "4c25ae22d7a0"),wifi:true);
    private readonly ListView endpoints=new(){Dock=DockStyle.Fill,FullRowSelect=true,View=View.Details,MultiSelect=false,AccessibleName=I18n.Get("Connected Direct Addresses", "2998696ea583")};
    private readonly CheckBox pairing=new(){Text=I18n.Get("Allow Windows Coupling after Confirmation", "c69040c46aca"),AutoSize=true};
    private readonly ComboBox purpose=new(){Width=190,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Direct connection profile", "044ac851af65")},
        method=new(){Width=145,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Kopplungsmethode"},
        intent=new(){Width=120,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Preferred group ownership role", "8ea520c28a15")},
        procedure=new(){Width=150,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Verbindungsverfahren"};
    private readonly NumericUpDown minutes=new(){Minimum=1,Maximum=120,Value=5,Width=70,AccessibleName=I18n.Get("Session time in minutes", "419ea01693a4")};
    private readonly Button search=MainWindow.Button(I18n.Get("Searching for equipment …", "f5b1259f1c4f")),connect=MainWindow.Button(I18n.Get("Connect …", "9d91c6cb3193"),true),
        listen=MainWindow.Button(I18n.Get("Become visible …", "a2093364d666")),stop=MainWindow.Button(I18n.Get("Disconnect", "6a5ca09ccfe0"));
    private readonly Button accept=MainWindow.Button(I18n.Get("Assuming …", "4cf9a2578e11")),reject=MainWindow.Button(I18n.Get("Decline", "7be75ced7162")),
        confirmCode=MainWindow.Button(I18n.Get("Confirming coupling", "cbc80c7dca47")),rejectCode=MainWindow.Button(I18n.Get("Breaking off coupling", "4a39704fb7b3"));
    private readonly Button localSend=MainWindow.Button("LocalSend …"),quickShare=MainWindow.Button("Quick Share …"),
        miracast=MainWindow.Button(I18n.Get("Received screen …", "630e36a3f382")),cdp=MainWindow.Button("Nearby Sharing …"),kde=MainWindow.Button("KDE Connect …"),
        webDav=MainWindow.Button("WebDAV …"),smb=MainWindow.Button("SMB …"),sshFiles=MainWindow.Button("SFTP / SCP …"),ftp=MainWindow.Button("FTP / FTPS …"),
        nfs=MainWindow.Button("NFS …"),syncthing=MainWindow.Button("Syncthing …"),webRtc=MainWindow.Button("WebRTC …"),
        privateMedia=MainWindow.Button(I18n.Get("Media equipment …", "3907edf105b4"));
    private readonly Button miracastSend=MainWindow.Button(I18n.Get("Send screen …", "3a6b80c34619"));
    private readonly Button retain=MainWindow.Button(I18n.Get("Taking over direct connection", "c393c5e7e00c"),true);
    private readonly Label status=new(){Dock=DockStyle.Fill,UseMnemonic=false,AccessibleName="Wi-Fi-Direct-Status"};
    private readonly Label offerText=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Incoming Wi-Fi Direct Request", "3d84dd518d67")};
    private readonly Label codeText=new(){AutoSize=true,UseMnemonic=false,AccessibleName="Kopplungsanfrage"};
    private readonly TextBox pin=new(){Width=130,MaxLength=16,UseSystemPasswordChar=true,AccessibleName=I18n.Get("PIN of the counterpart", "67b6c3fb1abb"),PlaceholderText=I18n.Get("Enter the PIN", "7649860280e4")};
    private readonly FlowLayoutPanel offerPanel=new(){Dock=DockStyle.Fill,AutoSize=true,WrapContents=true,Visible=false};
    private readonly FlowLayoutPanel pairPanel=new(){Dock=DockStyle.Fill,AutoSize=true,WrapContents=true,Visible=false};
    private readonly System.Windows.Forms.Timer timer=new(){Interval=300};
    private readonly CancellationTokenSource lifetime=new();
    private WindowsDirectSession? session;
    private WindowsDirectState? current;
    private string? activeId;
    private WindowsDirectLaunch? pending;
    private WindowsNearbyDevice? peer;
    private long deadline;
    private bool busy;
    private uint shownPrompt;
    private string activePurpose="general";
    private bool autoMiracast;
    private WindowsDirectLease? lease;
    private readonly bool chooseForTransfer;
    internal WifiDirectWindow(Engine engine,string[]? selected=null,WindowsDirectLaunch? launch=null,bool chooseForTransfer=false,string initialPurpose="general",WindowsNearbyDevice? discovered=null)
    {
        this.engine=engine;items=selected??[];pending=launch;this.chooseForTransfer=chooseForTransfer;
        if(chooseForTransfer)minutes.Value=30;
        ServicesWindow.Style(this,"Wi-Fi Direct",new Size(960,660));MinimumSize=new Size(660,480);
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=7,Padding=new Padding(12)};
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));grid.RowStyles.Add(new RowStyle(SizeType.Percent,56));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent,44));grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));grid.RowStyles.Add(new RowStyle(SizeType.Absolute,48));
        var top=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        purpose.Items.Add(new ProfileOption("general",I18n.Get("Devices and files", "fd2a274bc281")));
        if(!chooseForTransfer)
        {
            purpose.Items.Add(new ProfileOption("miracast-sink",I18n.Get("Miracast received", "53c518b7cf4a")));
            purpose.Items.Add(new ProfileOption("miracast-source",I18n.Get("Send Miracast", "dd6a8b6cda6a")));
        }
        method.Items.AddRange([new ProfileOption("auto",I18n.Get("WPS automatically", "0ca1d026b552")),new ProfileOption("push-button",I18n.Get("Pressing of keys", "959814603f8a")),
            new ProfileOption("provide-pin",I18n.Get("Enter the PIN", "7649860280e4")),new ProfileOption("display-pin",I18n.Get("Showing the PIN", "c5d6a669eb8d"))]);
        intent.Items.Add(new ProfileOption("auto",I18n.Get("Role automatically", "b08c0b490790")));
        for(int i=0;i<=14;i++)intent.Items.Add(new ProfileOption(i.ToString(),"GO-Intent "+i));
        procedure.Items.AddRange([new ProfileOption("auto",I18n.Get("Procedures automatic", "91c5c17ef892")),new ProfileOption("negotiation",I18n.Get("GO negotiation", "6f89ed99a4e3")),
            new ProfileOption("invitation",I18n.Get("Invitation", "15e886c77b59"))]);
        void SelectOption(ComboBox box,string id)
        {box.SelectedItem=box.Items.Cast<ProfileOption>().FirstOrDefault(item=>item.Id==id)??box.Items[0];}
        SelectOption(purpose,launch?.Request.Purpose??initialPurpose);SelectOption(method,launch?.Request.PairingMethod??"auto");
        SelectOption(intent,launch?.Request.GroupOwnerIntent?.ToString()??"auto");SelectOption(procedure,launch?.Request.PairingProcedure??"auto");
        var diagnostics=MainWindow.Button(I18n.Get("Radio status …", "9e0bc17110de"));
        diagnostics.Click+=(_,_)=>{using var dialog=new MiracastDiagnosticsWindow();dialog.ShowDialog(this);};
        top.Controls.AddRange([search,connect,listen,pairing,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true,Padding=new Padding(4,8,0,0)},minutes,stop]);
        top.Controls.AddRange([purpose,method,intent,procedure,diagnostics]);
        grid.Controls.Add(top,0,0);grid.Controls.Add(devices,0,1);
        offerPanel.Controls.AddRange([offerText,accept,reject]);grid.Controls.Add(offerPanel,0,2);
        pairPanel.Controls.AddRange([codeText,pin,confirmCode,rejectCode]);grid.Controls.Add(pairPanel,0,3);
        endpoints.Columns.Add(I18n.Get("Local adapter", "f4ff1fed1e05"),220);endpoints.Columns.Add(I18n.Get("Peer", "6d1e0765218a"),220);endpoints.Columns.Add(I18n.Get("Interface", "a51effcbb7be"),335);
        grid.Controls.Add(endpoints,0,4);
        var actions=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.DialogResult=DialogResult.Cancel;
        if(chooseForTransfer)actions.Controls.AddRange([retain,close]);
        else actions.Controls.AddRange([localSend,quickShare,miracast,miracastSend,cdp,kde,webDav,smb,sshFiles,ftp,nfs,syncthing,webRtc,privateMedia,close]);
        grid.Controls.Add(actions,0,5);grid.Controls.Add(status,0,6);
        Controls.Add(grid);CancelButton=close;search.Click+=async (_,_)=>await Discover();
        connect.Click+=(_,_)=>BeginSelected(false);listen.Click+=(_,_)=>BeginSelected(true);stop.Click+=(_,_)=>End();
        accept.Click+=(_,_)=>AnswerOffer(true);reject.Click+=(_,_)=>AnswerOffer(false);
        confirmCode.Click+=(_,_)=>AnswerCode(true);rejectCode.Click+=(_,_)=>AnswerCode(false);
        endpoints.SelectedIndexChanged+=(_,_)=>RefreshActions();
        retain.Click+=(_,_)=>RetainConnection();
        localSend.Click+=(_,_)=>UseEndpoint("localsend");quickShare.Click+=(_,_)=>UseEndpoint("quick");miracast.Click+=(_,_)=>UseEndpoint("miracast");
        miracastSend.Click+=(_,_)=>UseEndpoint("miracast-send");
        cdp.Click+=(_,_)=>UseEndpoint("cdp");
        kde.Click+=(_,_)=>UseEndpoint("kde");
        webDav.Click+=(_,_)=>UseEndpoint("webdav");
        smb.Click+=(_,_)=>UseEndpoint("smb");
        sshFiles.Click+=(_,_)=>UseEndpoint("ssh-files");
        ftp.Click+=(_,_)=>UseEndpoint("ftp");
        nfs.Click+=(_,_)=>UseEndpoint("nfs");
        syncthing.Click+=(_,_)=>UseEndpoint("syncthing");
        webRtc.Click+=(_,_)=>UseEndpoint("webrtc");
        privateMedia.Click+=(_,_)=>UseEndpoint("private-media");
        timer.Tick+=(_,_)=>Tick();FormClosed+=(_,_)=>{lifetime.Cancel();End();timer.Dispose();};
        Shown+=async (_,_)=>{
            if(pending is {} intent){pending=null;pairing.Checked=intent.Request.Pair;minutes.Value=intent.Request.Minutes;Begin(intent);}
            else if(chooseForTransfer)await Discover();
        };
        if(discovered is {Kind:"wifi-direct"})
        {WindowsDeviceList.Fill(devices,[discovered],wifi:true);if(devices.Items.Count!=0)devices.Items[0].Selected=true;}
        RefreshControls();status.Text=I18n.Get("Select direct connection or wait for a quote for a limited time.", "2168bb7070ce");
    }
    private async Task Discover()
    {
        if(busy || session!=null || LocalSessionGuard.Covered || LocalUsers.Locked)return;
        if(MessageBox.Show(this,"Eight seconds to search for Wi-Fi Direct devices nearby?",
            "Wi-Fi Direct",MessageBoxButtons.OKCancel,MessageBoxIcon.Question)!=DialogResult.OK)return;
        busy=true;RefreshControls();status.Text=I18n.Get("Devices are being sought …", "d596ccefc3bd");
        try
        {
            var result=await engine.DiscoverWindowsDevices(new("wifi-direct",Confirm:true),lifetime.Token);
            if(IsDisposed)return;WindowsDeviceList.Fill(devices,result,wifi:true);status.Text=result.Length+(" " + I18n.Get("Devices found.", "c60fcc48e64a"));
        }
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=error is OperationCanceledException?I18n.Get("Search ended.", "6a0c02f9c95a"):error.Message;}
        finally{busy=false;if(!IsDisposed)RefreshControls();}
    }
    private void BeginSelected(bool passive)
    {
        try
        {
            var selected=passive?null:WindowsDeviceList.Selected(devices)??throw new FormatException(I18n.Get("Select a Wi-Fi Direct device.", "886b1d3d0545"));
            var request=new WindowsDirectRequest(selected?.Id,passive,pairing.Checked,(int)minutes.Value,
                Purpose:((ProfileOption)purpose.SelectedItem!).Id,
                GroupOwnerIntent:int.TryParse(((ProfileOption)intent.SelectedItem!).Id,out int group)?group:null,
                PairingMethod:((ProfileOption)method.SelectedItem!).Id,PairingProcedure:((ProfileOption)procedure.SelectedItem!).Id);
            var review=engine.PreviewWindowsDirect(request);
            string question=passive?$"For {review.Minutes} Minutes for Wi-Fi Direct to be visible? Incoming requests are confirmed individually.":
                $"Direct Windows Device Connection with {review.Device!.Name} for up to {review.Minutes} Opening minutes?";
            if(review.Pair)question+=("\n" + I18n.Get("Windows can request pairing and PIN confirmation.", "a0e24255e51b"));
            if(review.Purpose=="miracast-sink")question+=("\n" + I18n.Get("After confirmation of the opposite office, open the Miracast reception.", "8256d39e1b07"));
            if(review.Purpose=="miracast-source")question+=("\n" + I18n.Get("The image source is then selected and confirmed separately.", "aa473b4d5620"));
            if(MessageBox.Show(this,question,"Wi-Fi Direct",MessageBoxButtons.OKCancel,MessageBoxIcon.Question)!=DialogResult.OK)return;
            Begin(new(profile,request with{Revision=review.Revision,Confirm=true}));
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    private void Begin(WindowsDirectLaunch launch)
    {
        if(session!=null || busy || LocalSessionGuard.Covered || LocalUsers.Locked || Storage.Root!=profile)
        {engine.FailWindowsDirectLaunch(launch,I18n.Get("The Wi-Fi Direct selection is not available right now.", "d18725becd9b"));return;}
        try
        {
            var reviewed=engine.OpenReviewedWindowsDirect(launch);
            activeId=reviewed.Id;peer=reviewed.Review.Device;activePurpose=reviewed.Review.Purpose;autoMiracast=false;
            session=new(reviewed.Review.Device?.Id,reviewed.Review.Pair,reviewed.Review.Purpose,reviewed.Review.GroupOwnerIntent,
                reviewed.Review.PairingMethod,reviewed.Review.PairingProcedure);
            deadline=Environment.TickCount64+reviewed.Review.Minutes*60000L;
            timer.Start();status.Text=reviewed.Review.Listen?I18n.Get("Wi-Fi Direct Visibility is being prepared.", "8f4cfda9c4a2"):I18n.Get("Direct connection is being prepared.", "0be9a9f69cb8");
        }
        catch(Exception error)when(error is not OutOfMemoryException){engine.FailWindowsDirectLaunch(launch,error.Message);End(error.Message);}
        RefreshControls();
    }
    private void AnswerOffer(bool approve)
    {
        if(session==null || current is not {Offer:>0} value || LocalSessionGuard.Covered || LocalUsers.Locked)return;
        if(approve && MessageBox.Show(this,(I18n.Get("Direct connection from", "89b6524afa05") + " ")+value.Name+(" " + I18n.Get("Allowed?", "52d02913a681")),"Wi-Fi Direct",
            MessageBoxButtons.OKCancel,MessageBoxIcon.Question)!=DialogResult.OK)return;
        try{session.AnswerOffer(value.Offer,approve,pairing.Checked);offerPanel.Visible=false;Tick();}
        catch(Exception failure)when(failure is not OutOfMemoryException){status.Text=I18n.Display(failure.Message);}
    }
    private void AnswerCode(bool approve)
    {
        if(session==null || current is not {Prompt:>0} value || LocalSessionGuard.Covered || LocalUsers.Locked)return;
        try
        {
            string text=pin.Text.Trim();
            if(approve && value.PairKind==4 && (text.Length<4 || text.Length>16 || text.Any(c=>!char.IsAsciiDigit(c))))
                throw new FormatException(I18n.Get("Enter the PIN from the other device.", "141801a5b227"));
            session.AnswerPair(value.Prompt,approve,value.PairKind==4 && approve?text:"");pin.Clear();pairPanel.Visible=false;Tick();
        }
        catch(Exception failure)when(failure is not OutOfMemoryException){status.Text=I18n.Display(failure.Message);}
    }
    private void Tick()
    {
        if(session==null || activeId==null)return;
        if(LocalSessionGuard.Covered || !engine.WindowsDeviceAllowed(profile,false)){End();return;}
        if(Environment.TickCount64>=deadline){End("Wi-Fi Direct session has expired.");return;}
        try
        {
            foreach(var command in engine.TakeWindowsDirectCommands(activeId))
            {
                if(command.Action=="stop"){End();return;}
                if(command.Action=="offer" && current?.Offer==command.Offer && current.DeviceId==command.Device)
                    session.AnswerOffer(command.Offer,command.Accept,command.Pair && pairing.Checked);
            }
            var value=session.Current();current=value;
            string? issue=WindowsDevices.DirectIssue(value);
            engine.SetWindowsDirectState(activeId,value,issue);
            if(issue!=null || value.Phase is 6 or 7){End(issue??I18n.Get("The device has disconnected the direct connection.", "0045443b4ee5"));return;}
            offerPanel.Visible=value.Offer>0;
            if(value.Offer>0)offerText.Text=(value.Name.Length==0?I18n.Get("One device", "fb6bcef42ed3"):value.Name)+(" " + I18n.Get("I want a direct connection.", "9e42692dfacc"));
            pairPanel.Visible=value.Prompt>0;
            if(value.Prompt!=shownPrompt){shownPrompt=value.Prompt;pin.Clear();}
            if(value.Prompt>0)
            {
                pin.Visible=value.PairKind==4;
                codeText.Text=value.PairKind switch
                {2=>(I18n.Get("Enter PIN on the other device:", "e46203d085f2") + " ")+value.Pin,4=>I18n.Get("Enter PIN from the other device.", "a5f341860c70"),
                 8=>(I18n.Get("Does this PIN match on both devices?", "69568408988b") + " ")+value.Pin,_=>I18n.Get("Confirm coupling with the selected device.", "061186cae271")};
            }
            var selected=SelectedEndpoint();
            if(!endpoints.Items.Cast<ListViewItem>().Select(row=>row.Tag as WindowsDirectEndpoint).SequenceEqual(value.Endpoints))
            {
                endpoints.BeginUpdate();endpoints.Items.Clear();
                foreach(var address in value.Endpoints)
                    endpoints.Items.Add(new ListViewItem([address.Adapter,address.Peer,address.AdapterId]){Tag=address,
                        Selected=address==selected});
                if(endpoints.Items.Count==1)endpoints.Items[0].Selected=true;
                endpoints.EndUpdate();
            }
            status.Text=value.Phase switch
            {
                1=>value.Offer>0?I18n.Get("Request awaits confirmation.", "833829cf8e6c"):I18n.Get("Wait for a direct connection.", "ab90f99d78bc"),
                2=>I18n.Get("Windows Coupling is Working …", "25c62e157ea4"),3=>I18n.Get("PIN or device confirmation required.", "00c4d31732c9"),4=>I18n.Get("Direct radio link is set up …", "79743c29cb26"),
                5=>value.Endpoints.Length==0?I18n.Get("Wait for a suitable local IP address.", "e5c50aa9b8e9"):I18n.Get("Directly connected. Select a transfer or screen reception.", "92dc55d7f4c3"),
                _=>I18n.Get("Wi-Fi Direct is being prepared …", "6c7fe5962248")
            };
            RefreshActions();
            if(activePurpose=="miracast-sink"&&!autoMiracast&&value.Phase==5&&value.Endpoints.Length>0)
            {
                var addresses=value.Endpoints.Where(item=>System.Net.IPAddress.TryParse(item.Adapter,out var ip)&&!ip.IsIPv6LinkLocal).ToArray();
                var endpoint=addresses.Length==1?addresses[0]:value.Endpoints.Length==1?value.Endpoints[0]:null;
                if(endpoint!=null)
                {
                    autoMiracast=true;
                    int sourcePort=peer?.Display is {Port:>0} display?display.Port:7236;
                    var request=new MiracastReceiveRequest(endpoint.Adapter,endpoint.Peer,sourcePort,endpoint.AdapterId,Security:"none");
                    var reviewed=engine.PreviewMiracast(request);
                    MiracastWindow.ShowReviewed(this,engine,new(profile,request with{Revision=reviewed.Revision,Confirm=true}));
                }
            }
            else if(activePurpose=="miracast-source"&&!autoMiracast&&value.Phase==5&&SelectedEndpoint() is {} sendTarget)
            {
                autoMiracast=true;using var dialog=new MiracastSendWindow(engine,sendTarget);dialog.ShowDialog(this);
            }
        }
        catch(Exception error)when(error is not OutOfMemoryException){End(error.Message);}
    }
    private WindowsDirectEndpoint? SelectedEndpoint()=>endpoints.SelectedItems.Count==1?endpoints.SelectedItems[0].Tag as WindowsDirectEndpoint:null;
    private void RefreshActions()
    {
        var endpoint=SelectedEndpoint();bool linked=session!=null && current?.Phase==5 && endpoint!=null;
        bool ipv4=linked && System.Net.IPAddress.TryParse(endpoint!.Adapter,out var address) &&
            address.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork;
        localSend.Enabled=linked;quickShare.Enabled=ipv4;miracast.Enabled=miracastSend.Enabled=cdp.Enabled=kde.Enabled=webDav.Enabled=smb.Enabled=sshFiles.Enabled=ftp.Enabled=nfs.Enabled=syncthing.Enabled=webRtc.Enabled=privateMedia.Enabled=linked;
        retain.Enabled=linked;
    }
    private void RefreshControls()
    {
        search.Enabled=connect.Enabled=listen.Enabled=pairing.Enabled=minutes.Enabled=devices.Enabled=!busy && session==null;
        purpose.Enabled=!chooseForTransfer&&!busy&&session==null;
        method.Enabled=intent.Enabled=procedure.Enabled=!busy&&session==null;
        stop.Enabled=session!=null;RefreshActions();
    }
    private void UseEndpoint(string protocol)
    {
        if(LocalSessionGuard.Covered || LocalUsers.Locked || current?.Phase!=5 || SelectedEndpoint() is not {} endpoint)return;
        try
        {
            var link=LocalLink.Select(endpoint.Adapter,endpoint.AdapterId);_=link.Peer(endpoint.Peer);
            if(protocol=="localsend"){using var dialog=new LocalSendWindow(engine,items,endpoint);dialog.ShowDialog(this);}
            else if(protocol=="quick"){using var dialog=new QuickShareWindow(engine,items,endpoint);dialog.ShowDialog(this);}
            else if(protocol=="cdp"){using var dialog=new CdpWindow(engine,items,endpoint);dialog.ShowDialog(this);}
            else if(protocol=="kde"){using var dialog=new KdeConnectWindow(engine,items,endpoint);dialog.ShowDialog(this);}
            else if(protocol=="webdav"){using var dialog=new WebDavWindow(engine,items,endpoint);dialog.ShowDialog(this);}
            else if(protocol=="smb"){using var dialog=new SmbWindow(engine,items,endpoint);dialog.ShowDialog(this);}
            else if(protocol=="ssh-files"){using var dialog=new SshFileWindow(engine,items,endpoint);dialog.ShowDialog(this);}
            else if(protocol=="ftp"){using var dialog=new PrivateFtpWindow(engine,items,endpoint);dialog.ShowDialog(this);}
            else if(protocol=="nfs"){using var dialog=new NfsWindow(engine,items,endpoint);dialog.ShowDialog(this);}
            else if(protocol=="syncthing"){using var dialog=new SyncthingWindow(engine,items,endpoint);dialog.ShowDialog(this);}
            else if(protocol=="webrtc"){using var dialog=new WebRtcWindow(engine,items,endpoint);dialog.ShowDialog(this);}
            else if(protocol=="private-media"){using var dialog=new PrivateMediaWindow(engine,endpoint:endpoint);dialog.ShowDialog(this);}
            else if(protocol=="miracast-send"){using var dialog=new MiracastSendWindow(engine,endpoint);dialog.ShowDialog(this);}
            else
            {
                int sourcePort=peer?.Display is {Port:>0} display?display.Port:7236;
                using var dialog=new MiracastWindow(engine,endpoint,sourcePort);dialog.ShowDialog(this);
            }
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    private void End(string? issue=null)
    {
        timer.Stop();var closing=session;session=null;
        try{closing?.Dispose();}catch(Exception error)when(error is not OutOfMemoryException){}
        if(activeId is {} id)engine.SetWindowsDirectState(id,null,issue,finish:true);
        activeId=null;current=null;peer=null;shownPrompt=0;autoMiracast=false;activePurpose="general";
        if(!IsDisposed)
        {
            pin.Clear();offerPanel.Visible=pairPanel.Visible=false;endpoints.Items.Clear();
            status.Text=issue??I18n.Get("Direct connection terminated.", "b1075acea26e");RefreshControls();
        }
    }
    private void RetainConnection()
    {
        if(!chooseForTransfer||session==null||activeId==null||current is not {Phase:5} state||
            SelectedEndpoint() is not {} selected||LocalSessionGuard.Covered||LocalUsers.Locked)return;
        try
        {
            var ordered=new[]{selected}.Concat(state.Endpoints.Where(value=>value!=selected)).ToArray();
            lease=new(engine,profile,activeId,session,deadline,ordered);
            session=null;activeId=null;timer.Stop();
            DialogResult=DialogResult.OK;
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    internal static WindowsDirectLease? ConnectForTransfer(IWin32Window owner,Engine engine)
    {
        using var dialog=new WifiDirectWindow(engine,chooseForTransfer:true);
        if(dialog.ShowDialog(owner)!=DialogResult.OK)return null;
        var result=dialog.lease;dialog.lease=null;return result;
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing){lease?.Dispose();lease=null;}
        base.Dispose(disposing);
    }
}
