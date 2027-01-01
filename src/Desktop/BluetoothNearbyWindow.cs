using MultiTunnelDL.Core;

internal sealed class BluetoothNearbyWindow:Form
{
    private readonly Engine engine;
    private readonly string[] items;
    private readonly ListView scan=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName="Bluetooth-Nahbereichssignale"};
    private readonly ListView paired=WindowsDeviceList.Create(I18n.Get("Windows Bluetooth devices", "758e7a8e32df"));
    private readonly CheckBox active=new(){Text=I18n.Get("Active scan responses", "902d0f577daa"),AutoSize=true},other=new(){Text=I18n.Get("Display other BLE devices", "7ec9b556d935"),AutoSize=true};
    private readonly NumericUpDown seconds=new(){Minimum=1,Maximum=30,Value=8,Width=55,AccessibleName=I18n.Get("Search time in seconds", "0ef3317a4757")};
    private readonly NumericUpDown signal=new(){Minimum=-127,Maximum=-20,Value=-95,Width=65,AccessibleName=I18n.Get("Minimum signal strength in dBm", "3af7a2da8fcd")};
    private readonly Label radio=new(){Dock=DockStyle.Fill,AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Bluetooth capabilities", "0529449cb4df")};
    private readonly Label status=new(){Dock=DockStyle.Fill,UseMnemonic=false,AccessibleName="Bluetooth-Status"};
    private readonly CancellationTokenSource lifetime=new();
    private CancellationTokenSource? running;
    private readonly List<Control> commands=[];
    private readonly Button stop=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
    internal BluetoothNearbyWindow(Engine engine,string[]? selected=null,BluetoothNearbyDevice? discovered=null,WindowsNearbyDevice? windows=null)
    {
        this.engine=engine;items=selected??[];
        ServicesWindow.Style(this,I18n.Get("Bluetooth · Devices nearby", "30c310db2f89"),new Size(1000,655));MinimumSize=new Size(685,475);
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,Padding=new Padding(12)};
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent,100));grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));grid.RowStyles.Add(new RowStyle(SizeType.Absolute,45));
        radio.Text=I18n.Get("Bluetooth capabilities can be checked on request.", "dc839c8c524a");
        grid.Controls.Add(radio,0,0);
        var tabs=new TabControl{Dock=DockStyle.Fill,AccessibleName=I18n.Get("Bluetooth equipment", "70936d37b8e9")};
        var lePage=new TabPage("Nahbereichssignale");var classicPage=new TabPage(I18n.Get("Windows devices", "782768d54827"));
        tabs.TabPages.AddRange([lePage,classicPage]);
        scan.Columns.Add("Name",220);scan.Columns.Add("Protokollsignal",320);scan.Columns.Add("Signal",80);
        scan.Columns.Add(I18n.Get("Address", "79e5cf20de0b"),150);scan.Columns.Add("Adresstyp",115);scan.Columns.Add(I18n.Get("Packages", "e1a11ce2f7dc"),75);
        lePage.Controls.Add(scan);classicPage.Controls.Add(paired);
        var top=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        Button Make(string text,Func<CancellationToken,Task> action)
        {
            var button=MainWindow.Button(text);button.Click+=async (_,_)=>await Run(action);commands.Add(button);
            return button;
        }
        var inspect=Make(I18n.Get("Checking radio", "92bfa379c70f"),async token=>{
            var value=await engine.BluetoothCapabilities(token);if(IsDisposed)return;
            radio.Text=value.Adapter?$"Bluetooth {value.Radio switch{"on"=>"an","off"=>"aus","disabled"=>"deaktiviert",_=>"unbekannt"}} · "+
                string.Join(" · ",new[]{value.Classic?"Classic":"",value.LowEnergy?"LE":"",value.Central?"Central":"",value.Peripheral?"Peripheral":"",
                    value.Extended?"Extended Advertising":""}.Where(text=>text!="")):I18n.Get("No Bluetooth adapter available.", "84f8b625dfc9");
        });
        var discover=Make(I18n.Get("Searching for a close range …", "103136967d33"),async token=>{
            if(MessageBox.Show(this,$"{seconds.Value} {I18n.Get("Searching for Bluetooth release signals seconds?", "da35cc849892")}"+
                (active.Checked?(" " + I18n.Get("Active scan responses are requested.", "213c4c7f956e")):""),
                "Bluetooth",MessageBoxButtons.OKCancel,MessageBoxIcon.Question)!=DialogResult.OK)return;
            tabs.SelectedTab=lePage;status.Text=I18n.Get("Bluetooth near-range detection is running …", "c0672d5ec9f7");
            var devices=await engine.DiscoverBluetooth(new((int)seconds.Value,active.Checked,other.Checked,(int)signal.Value,true),token);
            if(IsDisposed)return;scan.Items.Clear();
            foreach(var device in devices)scan.Items.Add(new ListViewItem([device.Name.Length==0?I18n.Get("Device", "b32db78620d9"):device.Name,
                string.Join(", ",device.Protocols),device.Signal+" dBm",device.Address,device.AddressType=="random"?I18n.Get("Accidental", "4200e41dec01"):
                    device.AddressType=="public"?I18n.Get("Public", "1dba46bd33a4"):"Unknown",device.Advertisements.ToString()]){Tag=device});
            status.Text=devices.Length+(" " + I18n.Get("A release service may additionally require its WLAN connection.", "fc503ce70fa8"));
        });
        async Task WindowsScan(string kind,CancellationToken token)
        {
            if(MessageBox.Show(this,"Eight seconds to search for Windows Bluetooth devices?","Bluetooth",
                MessageBoxButtons.OKCancel,MessageBoxIcon.Question)!=DialogResult.OK)return;
            tabs.SelectedTab=classicPage;status.Text=I18n.Get("Windows devices are being searched …", "79b81c2bb249");
            var result=await engine.DiscoverWindowsDevices(new(kind,Confirm:true),token);
            if(IsDisposed)return;WindowsDeviceList.Fill(paired,result);status.Text=result.Length+(" " + I18n.Get("Devices found.", "c60fcc48e64a"));
        }
        top.Controls.AddRange([inspect,discover,Make("Classic …",token=>WindowsScan("bluetooth",token)),
            Make("Windows BLE …",token=>WindowsScan("bluetooth-le",token)),active,other,
            new Label{Text=I18n.Get("Secondary", "137b664ad5fb"),AutoSize=true,Padding=new Padding(4,7,0,0)},seconds,
            new Label{Text=I18n.Get("dBm off", "bfea4ed84ee6"),AutoSize=true,Padding=new Padding(4,7,0,0)},signal,stop]);
        commands.AddRange([seconds,signal,active,other]);
        stop.Enabled=false;stop.Click+=(_,_)=>running?.Cancel();
        grid.Controls.Add(top,0,1);grid.Controls.Add(tabs,0,2);
        var actions=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        async Task Wake(string protocol,string title,CancellationToken token)
        {
            if(MessageBox.Show(this,(I18n.Get("For eight seconds, this", "22a540149219") + " ")+title+I18n.Get("-Send wake-up signal nearby?", "c568b3a59010"),
                "Bluetooth",MessageBoxButtons.OKCancel,MessageBoxIcon.Question)!=DialogResult.OK)return;
            status.Text=title+I18n.Get("-Signal is requested …", "72454e3f0d82");
            var result=await engine.WakeBluetooth(new(protocol,8,true),token);
            if(!IsDisposed)status.Text=result.State switch
            {"published"=>title+I18n.Get("Signal was released by Windows.", "8672966fa6fe"),"partial"=>I18n.Get("Windows could only publish part of the signal data.", "b6e2c3bcec77"),
                "stopped"=>I18n.Get("Wake-up signal ended.", "5e76fd144d1c"),_=>I18n.Get("Wake-up signal is not currently available.", "5498e4c9aa8d")};
        }
        var air=MainWindow.Button("AirDrop …");air.Click+=(_,_)=>{using var window=new AirDropWindow(engine,items);window.ShowDialog(this);};
        var quick=MainWindow.Button("Quick Share …");quick.Click+=(_,_)=>{using var window=new QuickShareWindow(engine,items);window.ShowDialog(this);};
        var shareButton=MainWindow.Button(I18n.Get("Windows release …", "c8719242e963"));shareButton.Click+=(_,_)=>WindowsShareWindow.Select(this,engine,items);
        var obex=MainWindow.Button(I18n.Get("Bluetooth files …", "4b20dbd15b2e"));obex.Click+=(_,_)=>{
            string? address=WindowsDeviceList.Selected(paired) is {Kind:"bluetooth"} device?device.BluetoothAddress:null;
            using var window=new ObexWindow(engine,items,address);window.ShowDialog(this);};
        var nearby=MainWindow.Button("Nearby Sharing …");nearby.Click+=(_,_)=>{using var window=new CdpWindow(engine,items);window.ShowDialog(this);};
        var mta=MainWindow.Button(I18n.Get("MTA device release …", "3006ac3b105e"));mta.Click+=(_,_)=>{
            var device=scan.SelectedItems.Count==1?scan.SelectedItems[0].Tag as BluetoothNearbyDevice:null;
            using var window=new MtaShareWindow(engine,items,device?.Protocols.Any(protocol=>protocol.Contains("Mutual Transmission Alliance",StringComparison.OrdinalIgnoreCase))==true?device:null);
            window.ShowDialog(this);};
        var ftp=MainWindow.Button("Bluetooth-Dateiserver …");ftp.Click+=(_,_)=>{
            string? address=WindowsDeviceList.Selected(paired) is {Kind:"bluetooth"} device?device.BluetoothAddress:null;
            using var window=new ObexFtpWindow(engine,address);window.ShowDialog(this);};
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.DialogResult=DialogResult.Cancel;
        actions.Controls.AddRange([Make(I18n.Get("Wake up AirDrop", "df706b36c484"),token=>Wake("airdrop","AirDrop",token)),
            Make("Quick Share aufwecken",token=>Wake("quick-share","Quick Share",token)),air,quick,shareButton,nearby,obex,ftp,mta,close]);
        commands.AddRange([air,quick,shareButton,nearby,obex,ftp,mta]);grid.Controls.Add(actions,0,3);grid.Controls.Add(status,0,4);
        Controls.Add(grid);CancelButton=close;
        FormClosed+=(_,_)=>lifetime.Cancel();
        status.Text=I18n.Get("Bluetooth search starts on request. Device addresses remain in the current search list.", "f5612945eae7");
        if(discovered!=null)
        {
            scan.Items.Add(new ListViewItem([discovered.Name.Length==0?I18n.Get("Device", "b32db78620d9"):discovered.Name,string.Join(", ",discovered.Protocols),
                discovered.Signal+" dBm",discovered.Address,discovered.AddressType,discovered.Advertisements.ToString()]){Tag=discovered,Selected=true});
            tabs.SelectedTab=lePage;
        }
        if(windows!=null)
        {
            WindowsDeviceList.Fill(paired,[windows]);if(paired.Items.Count!=0)paired.Items[0].Selected=true;
            tabs.SelectedTab=classicPage;
        }
    }
    private async Task Run(Func<CancellationToken,Task> action)
    {
        if(running!=null || LocalSessionGuard.Covered || LocalUsers.Locked)return;
        using var operation=running=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        foreach(var control in commands)control.Enabled=false;stop.Enabled=true;
        try{await action(operation.Token);}
        catch(Exception error)when(error is not OutOfMemoryException)
        {if(!IsDisposed)status.Text=error is OperationCanceledException?I18n.Get("The process is terminated.", "5b1c073d8742"):error.Message;}
        finally
        {
            running=null;
            if(!IsDisposed){foreach(var control in commands)control.Enabled=true;stop.Enabled=false;}
        }
    }
}
