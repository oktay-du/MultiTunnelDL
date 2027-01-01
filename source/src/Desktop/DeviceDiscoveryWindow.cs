using MultiTunnelDL.Core;

internal sealed class DeviceDiscoveryWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Adapter)
    {public override string ToString()=>Adapter.Name+" · "+Adapter.Address;}
    private sealed record ProtocolChoice(DeviceDiscoveryProtocol Protocol)
    {public override string ToString()=>Protocol.Name+(Protocol.Available?"":" · "+Protocol.Issue);}
    private readonly Engine engine;
    private readonly string[] selected;
    private readonly ComboBox adapters=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=320,AccessibleName=I18n.Get("Adaptor for common device recognition", "f9b07f8b09d7")};
    private readonly CheckedListBox protocols=new(){Dock=DockStyle.Fill,CheckOnClick=true,AccessibleName=I18n.Get("Protocols to be recognized", "490c9b2086a5")};
    private readonly NumericUpDown seconds=new(){Minimum=3,Maximum=90,Value=10,Width=65,AccessibleName=I18n.Get("Waiting time in seconds", "7bfc2f4a2e32")};
    private readonly CheckBox airDropLan=new(){AutoSize=true,Text=I18n.Get("Allow AirDrop on LAN", "ba22597e2c7b")};
    private readonly CheckBox bluetooth=new(){AutoSize=true,Text="Bluetooth LE"},
        classic=new(){AutoSize=true,Text="Bluetooth Classic"},wifi=new(){AutoSize=true,Text="Wi-Fi Direct"},
        casting=new(){AutoSize=true,Text=I18n.Get("Windows Playback Devices", "f7551441fc5c")},activeBluetooth=new(){AutoSize=true,Text=I18n.Get("Active BLE responses", "687efa5226f1")};
    private readonly CheckBox announce=new(){AutoSize=true,Text=I18n.Get("Actively make LocalSend visible", "ffd96a3fd19c")},activeHuawei=new(){AutoSize=true,Text=I18n.Get("Huawei Share Actively Searching for a Share", "34bc75c33825")};
    private readonly ListView results=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,
        AccessibleName=I18n.Get("Devices and announced services", "a98059dd25d4")};
    private readonly ListView report=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,
        AccessibleName=I18n.Get("Result per protocol", "01d6952e03e7")};
    private readonly Button run=MainWindow.Button(I18n.Get("Devices detecting …", "5fa514773ecf"),true),stop=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20")),
        open=MainWindow.Button(I18n.Get("Prepare connection …", "07a5c1f54483"),true),copy=MainWindow.Button(I18n.Get("Copy address", "c93285e47693"));
    private readonly Label status=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Common device identification status", "86e51660cd7f")};
    private readonly CancellationTokenSource lifetime=new();
    private CancellationTokenSource? active;
    private bool changing;
    private bool reviewedAirDropLan;
    internal DeviceDiscoveryWindow(Engine engine,IEnumerable<string>? selected=null)
    {
        this.engine=engine;this.selected=(selected??[]).ToArray();
        ServicesWindow.Style(this,I18n.Get("Recognizing devices and services", "50b82bb1dbfe"),new Size(1170,680));
        MinimumSize=new Size(770,470);
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=4,Padding=new Padding(10)};
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,280));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.Percent,67));
        root.RowStyles.Add(new RowStyle(SizeType.Percent,33));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var update=MainWindow.Button(I18n.Get("Update the adapter", "fab154cbfe29"));
        var controls=Bar(adapters,update,seconds,new Label{Text=I18n.Get("Secondary", "137b664ad5fb"),AutoSize=true},airDropLan,announce,activeHuawei,bluetooth,classic,wifi,casting,activeBluetooth,run,stop);
        root.Controls.Add(controls,0,0);root.SetColumnSpan(controls,2);
        var protocolGroup=new GroupBox{Text=I18n.Get("Protocols", "b4026e97bc84"),Dock=DockStyle.Fill};
        Button all=MainWindow.Button(I18n.Get("All available", "16afe6b6bcbc")),none=MainWindow.Button(I18n.Get("None", "8a572015c49b"));
        var selection=Bar(all,none);selection.Dock=DockStyle.Bottom;
        protocolGroup.Controls.Add(protocols);protocolGroup.Controls.Add(selection);
        root.Controls.Add(protocolGroup,0,1);root.SetRowSpan(protocolGroup,2);
        results.Columns.Add(I18n.Get("Device/Service", "433989567472"),235);results.Columns.Add(I18n.Get("Protocol", "9c8cc5cff19d"),130);
        results.Columns.Add(I18n.Get("IP address", "9654ff3be5be"),170);results.Columns.Add("Port",75);results.Columns.Add(I18n.Get("Announced service", "b2f33c48a0d5"),220);
        root.Controls.Add(results,1,1);
        report.Columns.Add(I18n.Get("Protocol", "9c8cc5cff19d"),140);report.Columns.Add("Status",130);report.Columns.Add(I18n.Get("Number", "7174de22bac6"),70);report.Columns.Add("Details",430);
        root.Controls.Add(report,1,2);var actions=Bar(open,copy,status);
        root.Controls.Add(actions,0,3);root.SetColumnSpan(actions,2);Controls.Add(root);
        adapters.SelectedIndexChanged+=(_,_)=>{if(!changing)RefreshProtocols();};
        airDropLan.CheckedChanged+=(_,_)=>{if(!changing)RefreshProtocols();};
        update.Click+=(_,_)=>RefreshAdapters();
        foreach(var option in new[]{bluetooth,classic,wifi,casting})option.CheckedChanged+=(_,_)=>RefreshActions();
        all.Click+=(_,_)=>SetAll(true);none.Click+=(_,_)=>SetAll(false);
        protocols.ItemCheck+=(_,eventArgs)=>
        {
            if(protocols.Items[eventArgs.Index] is ProtocolChoice choice&&!choice.Protocol.Available)
                eventArgs.NewValue=CheckState.Unchecked;
        };
        results.SelectedIndexChanged+=(_,_)=>RefreshActions();results.DoubleClick+=async(_,_)=>await Open();
        run.Click+=async(_,_)=>await Search();stop.Click+=(_,_)=>active?.Cancel();
        open.Click+=async(_,_)=>await Open();copy.Click+=(_,_)=>Copy();
        FormClosed+=(_,_)=>{active?.Cancel();lifetime.Cancel();lifetime.Dispose();};
        RefreshAdapters();
    }
    private static FlowLayoutPanel Bar(params Control[] controls)
    {var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};bar.Controls.AddRange(controls);return bar;}
    private void RefreshAdapters()
    {
        if(active!=null||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        var previous=(adapters.SelectedItem as AdapterChoice)?.Adapter;
        changing=true;adapters.Items.Clear();
        try
        {
            foreach(var item in Engine.DeviceLinkAdapters())adapters.Items.Add(new AdapterChoice(item));
            if(adapters.Items.Count>0)adapters.SelectedIndex=0;
            for(int i=0;i<adapters.Items.Count;i++)
                if(previous!=null&&adapters.Items[i] is AdapterChoice choice&&choice.Adapter.Id==previous.Id&&choice.Adapter.Address==previous.Address)
                {adapters.SelectedIndex=i;break;}
        }
        finally{changing=false;}
        RefreshProtocols();
    }
    private void RefreshProtocols()
    {
        protocols.Items.Clear();results.Items.Clear();results.Groups.Clear();report.Items.Clear();
        try
        {
            if(adapters.SelectedItem is AdapterChoice choice)
                foreach(var protocol in Engine.DeviceDiscoveryProtocols(choice.Adapter.Address,choice.Adapter.Id,airDropLan.Checked))
                    protocols.Items.Add(new ProtocolChoice(protocol),protocol.Available);
            status.Text=protocols.Items.Count==0?I18n.Get("No local adapter selected.", "13ed02cd6fe1"):I18n.Get("Select protocols and start detection.", "4229159ac28a");
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
        RefreshActions();
    }
    private void SetAll(bool value)
    {
        if(active!=null)return;
        for(int i=0;i<protocols.Items.Count;i++)
            if(protocols.Items[i] is ProtocolChoice item)protocols.SetItemChecked(i,value&&item.Protocol.Available);
    }
    private object? SelectedAny()=>results.SelectedItems.Count==1?results.SelectedItems[0].Tag:null;
    private PrivateMediaDiscovered? Selected()=>results.SelectedItems.Count==1?results.SelectedItems[0].Tag as PrivateMediaDiscovered:null;
    private static bool CanOpen(PrivateMediaDiscovered item)=>item.Kind is ("smb" or "nfs" or "sftp" or "syncthing" or "ftp" or
        "localsend" or "quick-share" or "nearby-sharing" or "airdrop" or "kde-connect" or "huawei-share" or "xiaomi-lyra" or "snapcast" or "daap" or "dacp" or "mpd" or "roku" or "soundbridge" or "sonos" or "lms" or "webrtc")||
        item.Kind=="webdav"&&item.RequiresTls||
        item.Kind is ("airplay" or "raop" or "cast" or "dlna-renderer" or "dlna-server")&&!item.Peer.Contains(':')&&
            (item.Kind is not ("dlna-renderer" or "dlna-server")||!item.RequiresTls);
    private void RefreshActions()
    {
        if(IsDisposed)return;
        bool busy=active!=null;adapters.Enabled=protocols.Enabled=seconds.Enabled=airDropLan.Enabled=announce.Enabled=activeHuawei.Enabled=!busy;
        bluetooth.Enabled=classic.Enabled=wifi.Enabled=casting.Enabled=!busy;activeBluetooth.Enabled=!busy&&bluetooth.Checked;
        run.Enabled=!busy&&(adapters.SelectedItem!=null||bluetooth.Checked||classic.Checked||wifi.Checked||casting.Checked);stop.Enabled=busy;
        var selectedItem=SelectedAny();open.Enabled=!busy&&((selectedItem is BluetoothNearbyDevice or WindowsNearbyDevice)||(selectedItem is PrivateMediaDiscovered item&&CanOpen(item)));copy.Enabled=!busy&&selectedItem!=null;
    }
    private async Task Search()
    {
        if(active!=null||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        var binding=(adapters.SelectedItem as AdapterChoice)?.Adapter;
        string[] kinds=protocols.CheckedItems.Cast<ProtocolChoice>().Where(item=>item.Protocol.Available).Select(item=>item.Protocol.Id).ToArray();
        if(kinds.Length==0&&!bluetooth.Checked&&!classic.Checked&&!wifi.Checked&&!casting.Checked){status.Text=I18n.Get("Select at least one protocol.", "d08395970edf");return;}
        string prompt=kinds.Length==0?I18n.Get("Use the selected short range procedures?", "0992f1cb9861"):(I18n.Get("The", "d3c2d6d34104") + " ")+kinds.Length+(" " + I18n.Get("selected protocols on", "b7f086e0f014") + " ")+binding?.Name+" ("+binding?.Address+I18n.Get(") Recognize?", "07d2d352282e");
        if(bluetooth.Checked)prompt+="\nBluetooth LE"+(activeBluetooth.Checked?(" " + I18n.Get("with active scan responses", "149d72f52acb")):" passiv");
        if(classic.Checked)prompt+="\nBluetooth Classic";if(wifi.Checked)prompt+="\nWi-Fi Direct";if(casting.Checked)prompt+=("\n" + I18n.Get("Windows Playback Devices", "f7551441fc5c"));
        if(announce.Checked&&kinds.Contains("localsend"))prompt+="\nMultiTunnelDL is temporarily visible to other LocalSend devices.";
        if(activeHuawei.Checked&&kinds.Contains("huawei-share"))prompt+="\nHuawei Share temporarily sends a local search request.";
        if(MessageBox.Show(this,prompt,"Local device detection",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);active=cancellation;
        reviewedAirDropLan=airDropLan.Checked;
        results.Items.Clear();results.Groups.Clear();report.Items.Clear();status.Text=I18n.Get("Wait for device announcements …", "6ef8ac4195fb");RefreshActions();
        try
        {
            var result=await engine.DiscoverDeviceServices(new(binding?.Address??"",kinds,(int)seconds.Value,binding?.Id,
                announce.Checked&&kinds.Contains("localsend"),reviewedAirDropLan,true,bluetooth.Checked,bluetooth.Checked&&activeBluetooth.Checked,false,
                classic.Checked,wifi.Checked,casting.Checked,activeHuawei.Checked&&kinds.Contains("huawei-share")),cancellation.Token);
            if(IsDisposed)return;
            foreach(var device in result.Groups)
            {
                var group=new ListViewGroup(device.Peer+" · "+device.Services.Length+(" " + I18n.Get("Service announcements", "aa39a02ac8b9")));
                results.Groups.Add(group);
                foreach(var item in device.Services)
                    results.Items.Add(new ListViewItem([item.Name,item.Kind,item.Peer,item.Port.ToString(),item.Service]){Tag=item,Group=group});
            }
            if(result.Bluetooth is {Length:>0} radio)
            {
                var group=new ListViewGroup(I18n.Get("Bluetooth LE · announced services", "dd48ff623db7"));results.Groups.Add(group);
                foreach(var item in radio)
                    results.Items.Add(new ListViewItem([item.Name.Length==0?I18n.Get("Bluetooth apparatus", "92e842311083"):item.Name,string.Join(", ",item.Protocols),
                        item.Address,"",item.Signal+" dBm · "+item.AddressType]){Tag=item,Group=group});
            }
            foreach(var kind in (result.Windows??[]).GroupBy(item=>item.Kind))
            {
                var group=new ListViewGroup(kind.Key+(" " + I18n.Get("· Windows devices", "1fd5e0e693d9")));results.Groups.Add(group);
                foreach(var item in kind)
                    results.Items.Add(new ListViewItem([item.Name,kind.Key,item.BluetoothAddress??"","",
                        string.Join(", ",item.Protocols)+(item.Paired?(" " + I18n.Get("· Coupled", "968527b33960")):"")]){Tag=item,Group=group});
            }
            foreach(var item in result.Protocols)
            {
                string state=item.State switch{"found"=>I18n.Get("Found", "f671b115fac5"),"none"=>I18n.Get("No reply", "7a94ba74dab8"),"unavailable"=>I18n.Get("Not available", "5db96a2a9332"),_=>I18n.Get("Error", "f6cc01cb7edb")};
                report.Items.Add(new ListViewItem([item.Id,state,item.Count.ToString(),item.Issue??""]));
            }
            status.Text=result.Groups.Length+(" " + I18n.Get("local addresses ·", "fa5c2eec31d7") + " ")+result.Groups.Sum(item=>item.Services.Length)+
                (" " + I18n.Get("Service announcements ·", "95db10af9328") + " ")+((result.Bluetooth?.Length??0)+(result.Windows?.Length??0))+" Nahbereichsergebnisse";
        }
        catch(OperationCanceledException){if(!IsDisposed)status.Text=I18n.Get("Detection of the device", "5904f327290b");}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
        finally{active=null;if(!IsDisposed)RefreshActions();}
    }
    private async Task Open()
    {
        if(active!=null||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        if(SelectedAny() is BluetoothNearbyDevice ble){using var dialog=new BluetoothNearbyWindow(engine,selected,ble);dialog.ShowDialog(this);return;}
        if(SelectedAny() is WindowsNearbyDevice win){OpenWindows(win);return;}
        if(Selected() is not {} item||!CanOpen(item))return;
        try
        {
            if(!Engine.DeviceLinkAdapters().Any(adapter=>adapter.Id==item.AdapterId&&adapter.Address==item.Adapter))
                throw new IOException(I18n.Get("The selected adapter is no longer available. Re-detecting devices.", "368c00ca6a95"));
            var endpoint=new WindowsDirectEndpoint(item.Adapter,item.AdapterId,item.Peer);
            if(item.Kind is ("airplay" or "raop" or "cast" or "dlna-renderer"))
            {
                if(MessageBox.Show(this,(I18n.Get("The announced device address", "2ef9936866db") + " ")+item.Peer+":"+item.Port+(" " + I18n.Get("Take over for the institution?", "5522488ad704"))+
                    (item.Kind=="dlna-renderer"?("\n" + I18n.Get("The device description is retrieved from the selected device.", "e827e3ccc141")):""),"Home cinema equipment",
                    MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                active=cancellation;RefreshActions();
                DiscoveredTheaterEndpoint[] choices;
                try{choices=await engine.ReviewDiscoveredTheater(new(item,true),cancellation.Token);}
                finally{active=null;if(!IsDisposed)RefreshActions();}
                if(IsDisposed)return;
                if(choices.Length==0){status.Text=I18n.Get("No suitable playback interface found.", "135401f1c87f");return;}
                var selected=ChooseTheater(choices);
                if(selected!=null){using var setup=new ServicesWindow(engine,discovered:selected);setup.ShowDialog(this);}
                return;
            }
            using Form? dialog=item.Kind switch
            {
                "smb"=>new SmbWindow(engine,selected,endpoint,item),
                "nfs"=>new NfsWindow(engine,selected,endpoint,item),
                "webdav"=>new WebDavWindow(engine,selected,endpoint,item),
                "sftp"=>new SshFileWindow(engine,selected,endpoint,item),
                "ftp"=>new PrivateFtpWindow(engine,selected,endpoint,item),
                "syncthing"=>new SyncthingWindow(engine,selected,endpoint,item),
                "localsend"=>new LocalSendWindow(engine,selected,endpoint,item.Port),
                "quick-share"=>new QuickShareWindow(engine,selected,endpoint,item.Port),
                "huawei-share"=>new HuaweiShareWindow(engine,selected,endpoint,item.Port),
                "xiaomi-lyra"=>new XiaomiLyraWindow(engine,selected,endpoint,item.Port),
                "nearby-sharing"=>new CdpWindow(engine,selected,endpoint,item.Port),
                "kde-connect"=>new KdeConnectWindow(engine,selected,endpoint,item),
                "airdrop"=>new AirDropWindow(engine,selected,item,reviewedAirDropLan),
                "dlna-server"=>new DlnaClientWindow(engine,item),
                "webrtc" when item.Mode=="media"=>new WebRtcMediaWindow(engine,selected,endpoint,item),
                "webrtc"=>new WebRtcWindow(engine,selected,endpoint,item),
                "snapcast" or "daap" or "dacp" or "mpd" or "roku" or "soundbridge" or "sonos" or "lms"=>new PrivateMediaWindow(engine,item.Kind,endpoint,item),
                _=>null
            };
            dialog?.ShowDialog(this);
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    private void OpenWindows(WindowsNearbyDevice device)
    {
        using Form? dialog=device.Kind switch
        {
            "wifi-direct"=>new WifiDirectWindow(engine,selected,discovered:device),
            "cast-video" or "cast-audio"=>new WindowsCastWindow(engine,selected,discovered:device),
            "bluetooth" when device.BluetoothAddress!=null=>new ObexWindow(engine,selected,device.BluetoothAddress),
            _=>new BluetoothNearbyWindow(engine,selected,windows:device)
        };
        dialog?.ShowDialog(this);
    }
    private DiscoveredTheaterEndpoint? ChooseTheater(DiscoveredTheaterEndpoint[] choices)
    {
        if(choices.Length==1)return choices[0];
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Selecting a reproduction device", "02851e74e77b"),new Size(620,350));
        var list=new ListBox{Dock=DockStyle.Fill,AccessibleName=I18n.Get("Announced playback interfaces", "e6068313fad0")};
        foreach(var choice in choices)list.Items.Add(choice.Name+" · "+choice.Url);
        var ok=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);ok.Dock=DockStyle.Bottom;ok.DialogResult=DialogResult.OK;
        dialog.Controls.Add(list);dialog.Controls.Add(ok);dialog.AcceptButton=ok;
        list.SelectedIndex=0;
        return dialog.ShowDialog(this)==DialogResult.OK&&list.SelectedIndex>=0?choices[list.SelectedIndex]:null;
    }
    private void Copy()
    {
        if(active!=null||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        if(SelectedAny() is BluetoothNearbyDevice radio){Clipboard.SetText(radio.Address);return;}
        if(SelectedAny() is WindowsNearbyDevice device){Clipboard.SetText(device.BluetoothAddress??device.Id);return;}
        if(Selected() is not {} item)return;
        string host=item.Peer.Contains(':')?"["+item.Peer.Replace("%","%25")+"]":item.Peer;
        string scheme=item.Kind switch
        {
            "syncthing"=>"tcp","webdav" or "dlna-renderer" or "dlna-server"=>item.RequiresTls?"https":"http",
            "airplay" or "raop"=>"http","cast" or "localsend" or "airdrop" or "webrtc"=>"https",
            "ftp"=>item.Mode=="explicit"?"ftps":item.Mode=="implicit"||item.Service=="_ftps._tcp.local"?"ftpsi":"ftp",
            _=>item.Kind
        };
        try{Clipboard.SetText(scheme+"://"+host+":"+item.Port+(item.Path??""));}
        catch(System.Runtime.InteropServices.ExternalException){status.Text=I18n.Get("The intermediate storage is currently occupied.", "150094e9af9b");}
    }
}
