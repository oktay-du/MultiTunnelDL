using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using MultiTunnelDL.Core;

internal sealed class WebRtcWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Adapter)
    {public override string ToString()=>Adapter.Name+" · "+Adapter.Address;}
    private readonly Engine engine;
    private readonly PrivateMediaDiscovered? discovered;
    private readonly string[] items;
    private readonly ComboBox adapters=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=320,AccessibleName="WebRTC-Netzwerkadapter"};
    private readonly TextBox peer=new(){Width=190,PlaceholderText=I18n.Get("Device IP", "2f7a6e8e721c"),AccessibleName=I18n.Get("WebRTC counterpart", "e17ea34a8671")};
    private readonly CheckBox answer=new(){Text=I18n.Get("Reply to the offer of the opposite office", "41b8cb06fdde"),AutoSize=true};
    private readonly NumericUpDown minutes=new(){Minimum=1,Maximum=120,Value=30,Width=70,AccessibleName=I18n.Get("WebRTC duration in minutes", "5fd9b9bdfdb8")};
    private readonly CheckBox receive=new(){Text=I18n.Get("Received files after confirmation", "b5d5951192e8"),AutoSize=true};
    private readonly TextBox directory=new(){Width=260,ReadOnly=true,AccessibleName=I18n.Get("WebRTC reception folder", "d302b674ada6")};
    private readonly NumericUpDown maximum=new(){Minimum=1,Maximum=1048576,Value=1024,Width=94,AccessibleName=I18n.Get("File size in MiB", "dc69f94296d3")};
    private readonly TextBox local=new(){Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,WordWrap=false,AccessibleName=I18n.Get("Own WebRTC description", "c8e77cfac638")};
    private readonly TextBox remote=new(){Dock=DockStyle.Fill,Multiline=true,ScrollBars=ScrollBars.Both,WordWrap=false,MaxLength=65536,AccessibleName=I18n.Get("WebRTC description of the counterpart", "c530f3a97701")};
    private readonly TextBox fingerprint=new(){Width=420,MaxLength=95,PlaceholderText=I18n.Get("SHA-256 fingerprint from other device", "80ae17b26e0c"),AccessibleName=I18n.Get("Confirmed counter-position fingerprint", "5577762000fd")};
    private readonly Label info=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("WebRTC connection status", "c809f649a7c8")};
    private readonly Label pending=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Incoming tender subject to confirmation", "25c3811b0327")};
    private readonly ProgressBar progress=new(){Dock=DockStyle.Fill,Maximum=1000,AccessibleName=I18n.Get("WebRTC file progress", "21b249e5e611")};
    private readonly Button install=MainWindow.Button(I18n.Get("Setting up WebRTC …", "044931cddd0d")),start=MainWindow.Button(I18n.Get("Prepare connection …", "07a5c1f54483"),true),
        description=MainWindow.Button(I18n.Get("Show your own description …", "cdc390d1c9c0")),apply=MainWindow.Button(I18n.Get("Connecting the opposite …", "de5dfd6820fd")),
        send=MainWindow.Button(I18n.Get("Send files …", "c1a4f33f4ca3")),approve=MainWindow.Button(I18n.Get("Assuming …", "4cf9a2578e11"),true),reject=MainWindow.Button(I18n.Get("Decline", "7be75ced7162")),stop=MainWindow.Button(I18n.Get("Disconnect", "6a5ca09ccfe0"));
    private readonly CancellationTokenSource lifetime=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=500};
    private bool busy,runtime;
    private string? descriptionSession;
    internal WebRtcWindow(Engine engine,IEnumerable<string>? selected=null,WindowsDirectEndpoint? endpoint=null,PrivateMediaDiscovered? discovered=null)
    {
        this.engine=engine;this.discovered=discovered;items=(selected??[]).Take(32).ToArray();
        ServicesWindow.Style(this,"WebRTC-Dateiaustausch",new Size(1040,690));MinimumSize=new Size(680,490);
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=8,Padding=new Padding(10)};
        for(int i=0;i<8;i++)grid.RowStyles.Add(new RowStyle(i==3?SizeType.Percent:SizeType.AutoSize,i==3?100:0));
        grid.Controls.Add(Bar(adapters,Button(I18n.Get("Update the adapter", "fab154cbfe29"),Adapters),peer,start,install,
            Button(I18n.Get("Image and sound …", "81ffc3cf85cb"),()=>{using var window=new WebRtcMediaWindow(engine,items,endpoint);window.ShowDialog(this);})),0,0);
        grid.Controls.Add(Bar(answer,minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true},stop),0,1);
        grid.Controls.Add(Bar(receive,directory,Button(I18n.Get("Folder …", "779b440cbf2e"),ChooseDirectory),maximum,new Label{Text="MiB",AutoSize=true}),0,2);
        var halves=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1};
        halves.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));halves.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
        var own=new GroupBox{Text=I18n.Get("Own description", "eb0156e21d0a"),Dock=DockStyle.Fill};var other=new GroupBox{Text=I18n.Get("Description of the counterpart", "7fce1c78a388"),Dock=DockStyle.Fill};
        own.Controls.Add(local);var ownActions=Bar(description,Button(I18n.Get("Copy", "472050b730a6"),()=>{if(local.TextLength>0)Clipboard.SetText(local.Text);}));
        ownActions.Dock=DockStyle.Bottom;own.Controls.Add(ownActions);
        other.Controls.Add(remote);var otherActions=Bar(Button(I18n.Get("Paste", "96a07506f7d1"),()=>{if(Clipboard.ContainsText())remote.Text=Clipboard.GetText();}));
        otherActions.Dock=DockStyle.Bottom;other.Controls.Add(otherActions);
        halves.Controls.Add(own,0,0);halves.Controls.Add(other,1,0);grid.Controls.Add(halves,0,3);
        grid.Controls.Add(Bar(fingerprint,apply,send,Button(I18n.Get("Direct coupling …", "12611fe14574"),Signal)),0,4);
        grid.Controls.Add(Bar(pending,approve,reject),0,5);grid.Controls.Add(progress,0,6);
        grid.Controls.Add(Bar(info,Button(I18n.Get("History …", "5fb2f7b7bbf3"),History)),0,7);
        Controls.Add(grid);
        directory.Text=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        runtime=Engine.WebRtcRuntimeAvailable();Adapters();
        if(endpoint!=null)
        {
            for(int i=0;i<adapters.Items.Count;i++)if(adapters.Items[i] is AdapterChoice choice&&choice.Adapter.Id==endpoint.AdapterId&&choice.Adapter.Address==endpoint.Adapter)
            {adapters.SelectedIndex=i;break;}
            peer.Text=endpoint.Peer;
        }
        if(discovered?.Mode=="files")answer.Checked=true;
        start.Click+=async(_,_)=>await Run(Start);description.Click+=(_,_)=>Safe(ShowDescription);
        apply.Click+=async(_,_)=>await Run(Apply);send.Click+=(_,_)=>Safe(Send);
        approve.Click+=(_,_)=>Safe(()=>Approve(true));reject.Click+=(_,_)=>Safe(()=>Approve(false));
        stop.Click+=async(_,_)=>await Run(async()=>{var value=engine.WebRtcCurrent();if(value.Id!=null&&Confirm(I18n.Get("End WebRTC connection?", "a1664c6e1dfd")))
            {await engine.StopWebRtc(new(value.Id,true),lifetime.Token);local.Clear();remote.Clear();fingerprint.Clear();descriptionSession=null;}});
        install.Click+=async(_,_)=>await Run(Install);
        timer.Tick+=(_,_)=>RefreshView();timer.Start();RefreshView();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Cancel();lifetime.Dispose();};
    }
    private static FlowLayoutPanel Bar(params Control[] controls)
    {var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};bar.Controls.AddRange(controls);return bar;}
    private Button Button(string caption,Action action)
    {var button=MainWindow.Button(caption);button.Click+=(_,_)=>Safe(action);return button;}
    private bool Unlocked()=>!LocalUsers.Locked&&!LocalSessionGuard.Covered;
    private bool Confirm(string question)=>Unlocked()&&MessageBox.Show(this,question,"WebRTC",MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes;
    private void Safe(Action action)
    {if(!Unlocked()||busy)return;try{action();}catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(this,I18n.Display(error.Message),"WebRTC");}RefreshView();}
    private async Task Run(Func<Task> action)
    {
        if(!Unlocked()||busy)return;busy=true;RefreshView();
        try{await action();}catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)MessageBox.Show(this,I18n.Display(error.Message),"WebRTC");}
        finally{busy=false;if(!IsDisposed)RefreshView();}
    }
    private void Adapters()
    {
        var old=(adapters.SelectedItem as AdapterChoice)?.Adapter;adapters.Items.Clear();
        foreach(var adapter in Engine.DeviceLinkAdapters())adapters.Items.Add(new AdapterChoice(adapter));
        if(adapters.Items.Count>0)adapters.SelectedIndex=0;
        if(old!=null)for(int i=0;i<adapters.Items.Count;i++)if(adapters.Items[i] is AdapterChoice entry&&entry.Adapter.Id==old.Id&&entry.Adapter.Address==old.Address)
        {adapters.SelectedIndex=i;break;}
    }
    private void ChooseDirectory()
    {using var dialog=new FolderBrowserDialog{SelectedPath=directory.Text};if(dialog.ShowDialog(this)==DialogResult.OK)directory.Text=dialog.SelectedPath;}
    private void Signal()
    {
        var view=engine.WebRtcCurrent();
        if(view.Id==null||view.Peer==null||view.RemoteFingerprint!=null||
            view.State is not ("awaiting-offer" or "awaiting-answer"))throw new FormatException(I18n.Get("First, prepare the WebRTC connection.", "116b4f6519d8"));
        int? suggestedPort=discovered!=null&&discovered.Peer==view.Peer&&adapters.SelectedItem is AdapterChoice choice&&
            discovered.AdapterId==choice.Adapter.Id&&discovered.Adapter==choice.Adapter.Address?discovered.Port:null;
        using var dialog=new WebRtcSignalDialog(engine,view.Id,view.Peer,false,view.Offer,suggestedPort);dialog.ShowDialog(this);
    }
    private async Task Start()
    {
        if(adapters.SelectedItem is not AdapterChoice selected)throw new FormatException(I18n.Get("Select network adapters.", "7b56ccb249a6"));
        var request=new WebRtcRequest(selected.Adapter.Address,peer.Text.Trim(),!answer.Checked,receive.Checked?directory.Text:null,
            (int)minutes.Value,(long)maximum.Value*1048576,selected.Adapter.Id);
        var review=engine.PreviewWebRtc(request);
        if(!Confirm($"{I18n.Get("For", "6dd86f1d7a22")} {review.Minutes} {I18n.Get("minutes a direct WebRTC connection with", "4efb36ae45a0")} {review.Peer} {I18n.Get("Preparing?", "bd4fc395d5f0")}"))return;
        local.Clear();remote.Clear();fingerprint.Clear();descriptionSession=null;
        await engine.StartWebRtc(request with{Revision=review.Revision,Confirm=true},lifetime.Token);
    }
    private void ShowDescription()
    {
        var current=engine.WebRtcCurrent();if(current.Id==null||!Confirm(I18n.Get("Show your own WebRTC connection data for the selected location?", "2e6d09fda7bc")))return;
        var value=engine.WebRtcDescription(new(current.Id,true));local.Text=value.Sdp;descriptionSession=current.Id;
    }
    private async Task Apply()
    {
        var current=engine.WebRtcCurrent();if(current.Id==null)return;
        if(string.IsNullOrWhiteSpace(fingerprint.Text))throw new FormatException(I18n.Get("Read the certificate fingerprint separately on the other device and enter it here.", "7311f313bdd1"));
        if(!Confirm(I18n.Get("Adopt the WebRTC description and the separately compared certificate fingerprint?", "2135c67f1434")))return;
        await engine.WebRtcRemote(new(current.Id,remote.Text,fingerprint.Text,true),lifetime.Token);
    }
    private void Send()
    {
        var current=engine.WebRtcCurrent();if(current.Id==null)return;
        using var dialog=new OpenFileDialog{Multiselect=true,Title=I18n.Get("Select WebRTC files", "89e861807aab")};
        string[] ids=[];string[] paths=[];
        if(items.Length>0&&MessageBox.Show(this,"Use the files selected in the downloader?","WebRTC",MessageBoxButtons.YesNo)==DialogResult.Yes)ids=items;
        else if(dialog.ShowDialog(this)==DialogResult.OK)paths=dialog.FileNames;
        if(ids.Length+paths.Length==0)return;
        var request=new WebRtcSendRequest(current.Id,ids,paths);var review=engine.PreviewWebRtcSend(request);
        if(Confirm($"{review.Files.Length} {I18n.Get("Files (", "5d752d06e619")}{review.Bytes:N0} {I18n.Get("Bytes of the device", "a2a59eab15b2")} {current.Peer} {I18n.Get("Offering?", "179acb092697")}"))
            engine.SendWebRtc(request with{Revision=review.Revision,Confirm=true});
    }
    private void Approve(bool accept)
    {
        var current=engine.WebRtcCurrent();var offer=current.Pending;if(current.Id==null||offer==null)return;
        if(Confirm(accept?$"{I18n.Get("File", "e9028a569297")} {offer.Name} ({offer.Bytes:N0} {I18n.Get("Bytes) stored?", "cd4a78a34fc6")}":$"{I18n.Get("File", "e9028a569297")} {offer.Name} {I18n.Get("Rejection?", "4cfee1bd0f47")}"))
            engine.ApproveWebRtc(new(current.Id,offer.Id,offer.Revision,accept,true));
    }
    private async Task Install()
    {
        if(!Confirm(I18n.Get("Download the official WebRTC runtime and set it up in the existing MultiTunnelDL folder?", "edab1a5f1b05")))return;
        await InstallRuntime();runtime=Engine.WebRtcRuntimeAvailable();
    }
    internal static async Task InstallRuntime()
    {
        if(!LocalSessionGuard.SettingsAvailable||LocalUsers.Locked)throw new UnauthorizedAccessException(I18n.Get("WebRTC setup requires access to the app settings.", "81ecf9d3ceb4"));
        string script=Path.Combine(AppContext.BaseDirectory,"Install-WebRTC.ps1");
        if(!File.Exists(script))throw new IOException("The WebRTC facility script is missing.");
        using var locked=File.Open(script,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(locked.Length>65536||File.GetAttributes(script).HasFlag(FileAttributes.ReparsePoint)||
            Convert.ToHexString(SHA256.HashData(locked))!="1FC0FD62479A47109890F93B14FB9C9A952CA7D1DC5D467B1A8D311EE09F7565")
            throw new IOException(I18n.Get("The WebRTC setup script does not match the program version.", "a2bb659ca950"));
        var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe"))
        {UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=AppContext.BaseDirectory,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string argument in new[]{"-NoProfile","-NonInteractive","-File",script,"-Architecture",RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()})info.ArgumentList.Add(argument);
        using var process=Process.Start(info)??throw new IOException(I18n.Get("WebRTC setup could not be started.", "f35669b02645"));
        var output=process.StandardOutput.ReadToEndAsync();var errors=process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();_=await output;string error=await errors;
        if(process.ExitCode!=0||!Engine.WebRtcRuntimeAvailable())throw new IOException((I18n.Get("WebRTC setup failed.", "c50bfa331adc") + " ")+error.Trim());
    }
    internal static Button DependencyEntry()
    {
        var button=MainWindow.Button(Engine.WebRtcRuntimeAvailable()?I18n.Get("WebRTC set up", "adcd12042129"):I18n.Get("Setting up WebRTC …", "044931cddd0d"));
        button.AccessibleName=I18n.Get("Optional WebRTC runtime", "b0b4285a4522");button.Enabled=!Engine.WebRtcRuntimeAvailable();
        button.Click+=async(_,_)=> 
        {
            var owner=button.FindForm();if(owner==null||!LocalSessionGuard.SettingsAvailable||LocalUsers.Locked)return;
            if(MessageBox.Show(owner,"Install the official WebRTC runtime in the existing program folder?","WebRTC",
                MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return;
            button.Enabled=false;
            try{await InstallRuntime();}
            catch(Exception error)when(error is not OutOfMemoryException){if(!owner.IsDisposed)MessageBox.Show(owner,error.Message,"WebRTC");}
            finally{if(!button.IsDisposed){bool available=Engine.WebRtcRuntimeAvailable();button.Text=available?I18n.Get("WebRTC set up", "adcd12042129"):I18n.Get("Setting up WebRTC …", "044931cddd0d");button.Enabled=!available;}}
        };
        return button;
    }
    private void History()
    {
        var rows=engine.WebRtcHistory();
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("WebRTC course", "45f3a1950a62"),new Size(860,430));
        var list=new ListView{View=View.Details,Dock=DockStyle.Fill,FullRowSelect=true,AccessibleName=I18n.Get("WebRTC course", "45f3a1950a62")};
        list.Columns.Add(I18n.Get("Time", "74f24931f4dc"),130);list.Columns.Add(I18n.Get("File", "e9028a569297"),300);list.Columns.Add(I18n.Get("Direction", "73ea47c950ba"),90);list.Columns.Add("Bytes",100);list.Columns.Add("Status",120);
        foreach(var row in rows)list.Items.Add(new ListViewItem([row.Finished.LocalDateTime.ToString("g"),row.Name,row.Direction,row.Bytes.ToString("N0"),row.State]));
        dialog.Controls.Add(list);dialog.ShowDialog(this);
    }
    internal static string Describe(WebRtcStatus value)=>value.State switch
    {
        "preparing-offer"=>I18n.Get("Description is drawn up …", "319cda998200"),"awaiting-offer"=>I18n.Get("Wait for offer", "e967610e870f"),"awaiting-answer"=>I18n.Get("Wait for an answer", "2f22b9d05329"),
        "connecting"=>I18n.Get("Connection …", "d763d79afe32"),"connected"=>(I18n.Get("Connected ·", "abd2d0ddaef1") + " ")+value.Peer,"approval"=>I18n.Get("Confirmation required", "62f9e5226e7e"),
        "sending"=>(I18n.Get("Send ·", "47d2c0335843") + " ")+value.File,"receiving"=>(I18n.Get("Received ·", "9925a756267e") + " ")+value.File,"awaiting-approval"=>I18n.Get("Waiting for release", "eb1f96c79255"),
        _=>value.Issue??I18n.Get("Private WebRTC connection", "fba0e8050b80")
    };
    private void RefreshView()
    {
        if(IsDisposed||!Unlocked()){if(!IsDisposed){local.Clear();remote.Clear();fingerprint.Clear();}return;}
        var value=engine.WebRtcCurrent();bool active=value.Id!=null&&value.State!="closed"&&value.State!="idle";
        if(descriptionSession!=null&&(descriptionSession!=value.Id||!active)){local.Clear();descriptionSession=null;}
        start.Enabled=!busy&&runtime&&!active;install.Enabled=!busy&&!runtime&&!active;stop.Enabled=!busy&&active;
        apply.Enabled=!busy&&active&&value.State is "awaiting-offer" or "awaiting-answer";
        description.Enabled=!busy&&active&&value.LocalFingerprint!=null;send.Enabled=!busy&&value.State=="connected";
        approve.Enabled=reject.Enabled=!busy&&value.Pending!=null;
        pending.Text=value.Pending is {} offer?$"{offer.Name} · {offer.Bytes:N0} Bytes · {offer.Deadline.LocalDateTime:T}":I18n.Get("No incoming file offer", "4b6aae7c597d");
        progress.Value=value.Total>0?(int)Math.Clamp(1000d*value.Bytes/value.Total,0,1000):0;
        info.Text=(runtime?Describe(value):I18n.Get("Set up WebRTC to exchange files directly.", "650ba1305c79"))+
            (value.LocalFingerprint!=null&&active?(" " + I18n.Get("· Own SHA-256:", "29bdef43e695") + " ")+value.LocalFingerprint:"");
    }
}
