using System.Diagnostics;
using MultiTunnelDL.Core;

internal sealed class AwdlSetupWindow:Form
{
    private readonly Engine engine;
    private readonly ListView details=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("WLAN hardware and available AWDL interfaces", "b5341827410b")};
    private readonly Label status=new(){Dock=DockStyle.Top,Height=60,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("AWDL radio status", "4bcd36293364")};
    private readonly Label installer=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("AWDL installation status", "a0b704a404ec")};
    private readonly Button refresh=MainWindow.Button(I18n.Get("Refresh", "96bf0098166f")),wait=MainWindow.Button(I18n.Get("Waiting for AWDL adapters …", "19cf7b15caa0")),
        download=MainWindow.Button(I18n.Get("Official installers loading …", "177306123f2e")),open=MainWindow.Button(I18n.Get("Opening the installer …", "cd8561317aa8")),choose=MainWindow.Button(I18n.Get("Adapt adapters", "691151ed4639"),true);
    private readonly CancellationTokenSource lifetime=new();
    private bool busy;
    internal LocalLinkAdapter? SelectedAdapter{get;private set;}
    internal AwdlSetupWindow(Engine engine)
    {
        this.engine=engine;ServicesWindow.Style(this,I18n.Get("AirDrop · Radio adapter and setup", "932dd52bc959"),new Size(1050,520));MinimumSize=new Size(700,380);
        details.Columns.Add(I18n.Get("Device", "b32db78620d9"),250);details.Columns.Add(I18n.Get("Hardware identifier", "d39bee948ed8"),200);details.Columns.Add(I18n.Get("Drivers", "4e597bfbb443"),135);details.Columns.Add(I18n.Get("Compatibility status", "c2de41a689e7"),385);
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,WrapContents=true,Padding=new Padding(8)};
        Button guide=MainWindow.Button(I18n.Get("Compatibility …", "ee1af5021870")),release=MainWindow.Button(I18n.Get("Official release …", "b036789ed675"));
        Button native=MainWindow.Button(I18n.Get("Own AWDL radio link …", "a49f933f8bff"));
        buttons.Controls.AddRange([refresh,wait,choose,native,download,open,guide,release,installer]);
        Controls.AddRange([details,buttons,status]);
        refresh.Click+=async(_,_)=>await Run(RefreshRadio);
        wait.Click+=async(_,_)=>await Run(WaitRadio);
        download.Click+=async(_,_)=>await Run(Download);
        open.Click+=async(_,_)=>await Run(OpenInstaller);
        choose.Click+=(_,_)=>{if(details.SelectedItems.Count==1&&details.SelectedItems[0].Tag is LocalLinkAdapter adapter)
            {SelectedAdapter=adapter;DialogResult=DialogResult.OK;}};
        details.SelectedIndexChanged+=(_,_)=>Buttons();
        guide.Click+=(_,_)=>OpenPage(engine.AwdlSetup().Documentation);
        release.Click+=(_,_)=>OpenPage(engine.AwdlSetup().Releases);
        native.Click+=async(_,_)=>
        {
            if(busy||LocalUsers.Locked||LocalSessionGuard.Covered)return;
            using var dialog=new NativeAwdlWindow(engine);
            if(dialog.ShowDialog(this)==DialogResult.OK&&dialog.SelectedAdapter!=null)
            {SelectedAdapter=dialog.SelectedAdapter;DialogResult=DialogResult.OK;}
            else await Run(RefreshRadio);
        };
        Shown+=async(_,_)=>await Run(RefreshRadio);
        FormClosed+=(_,_)=>{lifetime.Cancel();lifetime.Dispose();};
        Buttons();
    }
    private bool Confirm(string text)=>!LocalUsers.Locked&&!LocalSessionGuard.Covered&&
        MessageBox.Show(this,text,"AWDL",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    private void OpenPage(string url)
    {
        if(LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try{Process.Start(new ProcessStartInfo(url){UseShellExecute=true})?.Dispose();}
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    private void Buttons()
    {
        if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        var setup=engine.AwdlSetup();
        refresh.Enabled=wait.Enabled=!busy;
        choose.Enabled=!busy&&details.SelectedItems.Count==1&&details.SelectedItems[0].Tag is LocalLinkAdapter;
        download.Enabled=!busy&&setup.Job==null;
        open.Enabled=!busy&&setup.JobStatus=="Finished";
        installer.Text="NekoDrop "+setup.Version+" · "+
            (setup.InstallerReady?I18n.Get("Checksum confirmed", "72ce7cd4a734"):setup.JobStatus??I18n.Get("Optional radio service", "953335333c3f"));
    }
    private static string Provider(AwdlProviderStatus? provider)
    {
        string value=provider?.State switch
        {
            "radio-on"=>I18n.Get("AWDL radio service active", "60a9d66b366b"),"starting"=>I18n.Get("AWDL radio service is launched", "679fd2257813"),"radio-off"=>I18n.Get("AWDL radio service disabled", "f65d60ae97b1"),
            "radio-error"=>I18n.Get("AWDL radio service reports an error", "7ae195eaa066"),"untrusted"=>I18n.Get("AWDL radio service could not be identified", "ca3e02b86a8d"),
            _=>I18n.Get("NekoDrop radio service currently not available", "24bfbb70cddc")
        };
        if(provider?.Mode is string mode)value+=" · "+mode;
        if(provider?.Channel is int channel)value+=(" " + I18n.Get("· Channel", "5ee65e3472ed") + " ")+channel;
        return value;
    }
    private void AddAdapters(LocalLinkAdapter[] adapters)
    {
        foreach(var adapter in adapters)
            details.Items.Add(new ListViewItem([adapter.Name,adapter.Address,adapter.Description,I18n.Get("Active AWDL-IPv6 link", "22d9c504abf7")]){Tag=adapter});
        var links=details.Items.Cast<ListViewItem>().Where(item=>item.Tag is LocalLinkAdapter).ToArray();
        if(links.Length==1){links[0].Selected=true;links[0].EnsureVisible();}
    }
    private async Task RefreshRadio()
    {
        var result=await Task.Run(Engine.AirDropRadio,lifetime.Token);
        if(IsDisposed)return;
        details.BeginUpdate();details.Items.Clear();
        foreach(var card in result.Cards)
            details.Items.Add(new ListViewItem([card.Name,card.HardwareId,card.DriverService+(card.Problem==null?"":" · Code "+card.Problem),
                card.Family+" · "+card.ProviderStatus]));
        AddAdapters(result.AwdlInterfaces);details.EndUpdate();
        status.Text=Provider(result.Provider)+Environment.NewLine+
            (result.AwdlInterfaces.Length>0?I18n.Get("Select an existing AWDL adapter.", "9d792bf48442"):
                I18n.Get("Set up or turn on the compatible AWDL radio service and then take over the adapter.", "f8ae09b0f9c8"));
    }
    private async Task WaitRadio()
    {
        status.Text=I18n.Get("Wait up to 60 seconds for an active AWDL adapter …", "80b9ec5915d6");
        var result=await engine.WaitAwdl(new(Confirm:true),lifetime.Token);
        if(IsDisposed)return;
        foreach(var row in details.Items.Cast<ListViewItem>().Where(item=>item.Tag is LocalLinkAdapter).ToArray())details.Items.Remove(row);
        AddAdapters(result.Interfaces);
        status.Text=Provider(result.Provider)+Environment.NewLine+
            (result.Interfaces.Length>0?I18n.Get("AWDL adapter is available.", "afb2a2d344ed"):I18n.Get("Until the time limit, no active AWDL adapter was found.", "5761adc29ffb"));
    }
    private Task Download()
    {
        var setup=engine.AwdlSetup();
        if(Confirm("NekoDrop "+setup.Version+(" " + I18n.Get("Loading through the normal download queue? The published SHA-256 checksum is checked.", "ea8cd3e57900"))))
            engine.QueueAwdlInstaller(new(true));
        return Task.CompletedTask;
    }
    private async Task OpenInstaller()
    {
        if(!Confirm(I18n.Get("Open the official AWDL installer after checksum verification? The separate setup can change Wi-Fi drivers and interrupt the Internet connection.", "85eb0ed76a14")))return;
        var file=await engine.VerifyAwdlInstaller(new(true),lifetime.Token);
        if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        using var installerFile=LocalShareFiles.Open(file.Path);
        string current=Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(installerFile,lifetime.Token));
        if(!current.Equals(file.Sha256,StringComparison.OrdinalIgnoreCase))
            throw new IOException(I18n.Get("The installation file was changed before opening.", "f61656c76da9"));
        Process.Start(new ProcessStartInfo(file.Path){UseShellExecute=true})?.Dispose();
    }
    private async Task Run(Func<Task> action)
    {
        if(busy||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        busy=true;Buttons();
        try{await action();}
        catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
        finally{busy=false;if(!IsDisposed)Buttons();}
    }
}
