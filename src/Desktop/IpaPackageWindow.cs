using MultiTunnelDL.Core;

internal sealed class IpaPackageWindow:Form
{
    private sealed record JobChoice(string Id,string Name)
    {public override string ToString()=>Name;}
    private readonly Engine engine;
    private readonly TextBox path=new(){Width=500,ReadOnly=true,AccessibleName=I18n.Get("Local IPA package", "56c76816c685")};
    private readonly ComboBox jobs=new(){Width=460,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Ready IPA downloads", "e4c5cd4f0f92")};
    private readonly TextBox url=new(){Width=500,PlaceholderText=I18n.Get("HTTPS address of the IPA package", "da22f6c796b8"),AccessibleName=I18n.Get("IPA download address", "d08e743841fb")};
    private readonly TextBox checksum=new(){Width=250,MaxLength=64,PlaceholderText=I18n.Get("Optional SHA-256", "bb60d2f87169"),AccessibleName=I18n.Get("Expected SHA-256 checksum", "53d1f4ffaab0")};
    private readonly ListView packages=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,HideSelection=false,AccessibleName="App-Bundles"};
    private readonly ListView properties=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("App metadata and profile checking", "6cc2882f94b3")};
    private readonly Label status=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("IPA test", "8ac8f53b7cb6")};
    private readonly Button choose=MainWindow.Button(I18n.Get("Select the file …", "b1897ca551d8")),inspect=MainWindow.Button(I18n.Get("Check", "a1ca13575987"),true),
        refresh=MainWindow.Button(I18n.Get("Update downloads", "55c0edcd2f89")),queue=MainWindow.Button(I18n.Get("Download the row …", "9d80a5a164ca")),
        export=MainWindow.Button(I18n.Get("Copy the tested file …", "7bdba6fc54d4")),airdrop=MainWindow.Button(I18n.Get("Share by AirDrop …", "471a7439bc41")),install=MainWindow.Button(I18n.Get("Install on USB device …", "02cf77530ac4"));
    private readonly CancellationTokenSource lifetime=new();
    private IpaPackageInfo? current;
    private bool busy;
    internal IpaPackageWindow(Engine engine,IEnumerable<string>? selected=null)
    {
        this.engine=engine;ServicesWindow.Style(this,I18n.Get("Apple App Packages", "ea8e26e321aa"),new Size(1080,690));MinimumSize=new Size(690,460);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=6,Padding=new Padding(9)};
        for(int i=0;i<6;i++)layout.RowStyles.Add(new RowStyle(i==3?SizeType.Percent:SizeType.AutoSize,i==3?100:0));
        layout.Controls.Add(Bar(path,choose,inspect),0,0);
        layout.Controls.Add(Bar(jobs,refresh),0,1);
        layout.Controls.Add(Bar(url,checksum,queue),0,2);
        var split=new SplitContainer{Dock=DockStyle.Fill,Orientation=Orientation.Horizontal,Size=new Size(900,400),SplitterDistance=145};
        packages.Columns.Add("App",230);packages.Columns.Add("Bundle-ID",300);packages.Columns.Add("Version",110);
        packages.Columns.Add(I18n.Get("System off", "69e869a12e3b"),90);packages.Columns.Add(I18n.Get("Architecture", "f00ea7eeb549"),160);
        properties.Columns.Add(I18n.Get("Characteristics", "f854eeb77d90"),265);properties.Columns.Add(I18n.Get("Value", "7e347daa5ec7"),700);
        split.Panel1.Controls.Add(packages);split.Panel2.Controls.Add(properties);
        layout.Controls.Add(split,0,3);layout.Controls.Add(Bar(export,airdrop,install),0,4);
        layout.Controls.Add(status,0,5);Controls.Add(layout);
        choose.Click+=(_,_)=>ChooseFile();
        inspect.Click+=async(_,_)=>await Run(Inspect);
        refresh.Click+=(_,_)=>RefreshJobs();
        jobs.SelectedIndexChanged+=(_,_)=>{
            if(jobs.SelectedItem is JobChoice selectedJob)
            {
                var job=engine.Snapshot().Jobs.FirstOrDefault(item=>item.Id==selectedJob.Id&&item.Status=="Finished");
                if(job!=null)path.Text=job.File;
            }
        };
        path.TextChanged+=(_,_)=>{current=null;packages.Items.Clear();properties.Items.Clear();Buttons();};
        url.TextChanged+=(_,_)=>Buttons();checksum.TextChanged+=(_,_)=>Buttons();
        packages.SelectedIndexChanged+=(_,_)=>RenderBundle();
        queue.Click+=async(_,_)=>await Run(Queue);
        export.Click+=async(_,_)=>await Run(Export);
        airdrop.Click+=async(_,_)=>await Run(Share);
        install.Click+=(_,_)=>{if(current!=null&&Unlocked()){using var dialog=new AppleUsbWindow(engine,current);dialog.ShowDialog(this);}};
        FormClosed+=(_,_)=>{lifetime.Cancel();lifetime.Dispose();};
        RefreshJobs();
        if(selected!=null)
        {
            var selectedSet=selected.ToHashSet(StringComparer.Ordinal);
            for(int i=0;i<jobs.Items.Count;i++)if(jobs.Items[i] is JobChoice job&&selectedSet.Contains(job.Id)){jobs.SelectedIndex=i;break;}
        }
        Buttons();
    }
    private static FlowLayoutPanel Bar(params Control[] controls)
    {var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};bar.Controls.AddRange(controls);return bar;}
    private bool Unlocked()=>!LocalUsers.Locked&&!LocalSessionGuard.Covered;
    private bool Confirm(string prompt)=>Unlocked()&&MessageBox.Show(this,prompt,"Apple App Packages",MessageBoxButtons.YesNo,
        MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    private void RefreshJobs()
    {
        if(busy||!Unlocked())return;
        jobs.Items.Clear();
        foreach(var item in engine.Snapshot().Jobs.Where(x=>x.Status=="Finished"&&Path.GetExtension(x.File).Equals(".ipa",StringComparison.OrdinalIgnoreCase)&&File.Exists(x.File)))
            jobs.Items.Add(new JobChoice(item.Id,Path.GetFileName(item.File)));
        Buttons();
    }
    private void ChooseFile()
    {
        if(busy||!Unlocked())return;
        using var picker=new OpenFileDialog{Title=I18n.Get("Select Apple App Package", "8964bc3d6746"),Filter="Apple App-Pakete (*.ipa)|*.ipa",CheckFileExists=true};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        jobs.SelectedIndex=-1;path.Text=picker.FileName;
    }
    private void Buttons()
    {
        if(IsDisposed)return;
        bool ready=!busy&&Unlocked();
        choose.Enabled=refresh.Enabled=jobs.Enabled=url.Enabled=checksum.Enabled=ready;
        inspect.Enabled=ready&&path.TextLength>0;
        queue.Enabled=ready&&url.TextLength>0&&(checksum.TextLength is 0 or 64);
        export.Enabled=airdrop.Enabled=install.Enabled=ready&&current!=null;
    }
    private async Task Inspect()
    {
        status.Text=I18n.Get("Read and check the local app package …", "e3025cb3c2e2");
        current=null;packages.Items.Clear();properties.Items.Clear();
        var info=await engine.InspectIpa(new(Path:path.Text,Confirm:true),lifetime.Token);
        if(IsDisposed||!Unlocked())return;
        current=info;
        foreach(var bundle in info.Bundles)
            packages.Items.Add(new ListViewItem([bundle.Name,bundle.Identifier,bundle.Version,bundle.MinimumOS,
                string.Join(", ",bundle.Executable?.Architectures??[])]){Tag=bundle});
        if(packages.Items.Count>0)packages.Items[0].Selected=true;
        status.Text=info.FileName+" · "+info.Bytes.ToString("N0")+" Bytes · "+info.Bundles.Length+" App-Bundle(s)";
        RenderBundle();
    }
    private void RenderBundle()
    {
        properties.Items.Clear();if(current==null)return;
        void Row(string key,string? value)=>properties.Items.Add(new ListViewItem([key,string.IsNullOrWhiteSpace(value)?"–":value]));
        Row("SHA-256",current.Sha256);Row("File size",current.Bytes.ToString("N0")+" Bytes");
        Row("Archivinhalt",current.Entries+(" " + I18n.Get("Entries ·", "b942623a60c6") + " ")+current.ExpandedBytes.ToString("N0")+(" " + I18n.Get("Bytes unpacked", "c5444114d6eb")));
        if(current.Notes.Length>0)Row("Archivhinweise",string.Join(" · ",current.Notes));
        if(packages.SelectedItems.Count!=1||packages.SelectedItems[0].Tag is not IpaBundle bundle)return;
        Row("App",bundle.Name);Row("Bundle-ID",bundle.Identifier);Row("Version / Build",bundle.Version+" / "+bundle.Build);
        Row("Mindestversion",bundle.MinimumOS);Row(I18n.Get("Platforms", "72c13233e2cd"),string.Join(", ",bundle.Platforms));Row(I18n.Get("Equipment", "91ba78726eec"),string.Join(", ",bundle.Devices));
        Row(I18n.Get("Conditions", "7f746fc44757"),string.Join(", ",bundle.Capabilities));Row(I18n.Get("Archive path", "566f9a1f83f5"),bundle.ArchivePath);
        Row(I18n.Get("Architecture", "f00ea7eeb549"),string.Join(", ",bundle.Executable?.Architectures??[]));
        Row(I18n.Get("Mach-O signature entry", "bd638060bb13"),bundle.Executable?.HasCodeSignature switch{true=>I18n.Get("Existing", "35d918eac1e8"),false=>I18n.Get("Missing", "380f98c64bde"),_=>I18n.Get("Not determined", "4008f3e86302")});
        Row(I18n.Get("Mach-O encryption", "01ecfe388abb"),bundle.Executable?.Encrypted switch{true=>I18n.Get("Encrypted code", "f2eeb2202531"),false=>I18n.Get("No encryption entry", "cb40339caf69"),_=>I18n.Get("Not determined", "4008f3e86302")});
        Row(I18n.Get("Resource signature file", "86a29a867328"),bundle.ResourceSeal?I18n.Get("Existing", "35d918eac1e8"):I18n.Get("Missing", "380f98c64bde"));
        if(bundle.Provisioning is {} profile)
        {
            Row(I18n.Get("Deployment profile", "c3420ab903e8"),profile.Name);Row(I18n.Get("Valid until", "ad350696ac38"),profile.Expires?.ToLocalTime().ToString("g"));
            Row(I18n.Get("Approved equipment", "37a2364779bd"),profile.AllDevices==true?I18n.Get("All according to profile", "46c3728855f2"):profile.DeviceCount?.ToString());
            Row(I18n.Get("Development profile", "bb0a94b78ac3"),profile.Development?.ToString());
            Row(I18n.Get("App ID in Profile", "386ec178e611"),profile.ApplicationIdentifier);Row(I18n.Get("Bundle ID matching", "512771d60f11"),profile.BundleMatches switch{true=>I18n.Get("Appropriate", "ac2939ea1bcc"),false=>I18n.Get("Deviations", "ecf5b86d5fc0"),_=>"Unknown"});
            Row(I18n.Get("CMS signature", "bf9b0fc7fd38"),profile.CmsSignatureValid?I18n.Get("Cryptographic signature is right", "8b799b01deb7"):I18n.Get("Signature invalid", "e8078dde395c"));
            Row(I18n.Get("Permissions", "036b749f6118"),string.Join(", ",profile.Entitlements));
        }
        else Row(I18n.Get("Deployment profile", "c3420ab903e8"),I18n.Get("No readable embedded profile", "a82876df080c"));
        Row("Installationsfreigabe",I18n.Get("Check on the selected Apple device", "9eccd36e2e16"));
        if(bundle.Notes.Length>0)Row("Paketinformationen",string.Join(" · ",bundle.Notes));
    }
    private Task Queue()
    {
        if(Confirm(I18n.Get("Load this app package via the normal download queue?", "c390b0f81cb8")))
        {
            engine.QueueIpa(new(url.Text.Trim(),checksum.TextLength==0?null:checksum.Text,true));
            status.Text=I18n.Get("Downloaded from the queue.", "8df31494fb05");
        }
        return Task.CompletedTask;
    }
    private async Task Export()
    {
        if(current==null)return;
        using var folder=new FolderBrowserDialog{Description=I18n.Get("Destination folder for the tested IPA file", "0184282a8150"),ShowNewFolderButton=false};
        if(folder.ShowDialog(this)!=DialogResult.OK||!Confirm(I18n.Get("Copy the tested IPA unchanged into the selected folder?", "9b3fc9127e02")))return;
        var result=await engine.ExportIpa(new(current.Path,current.Sha256,folder.SelectedPath,true),lifetime.Token);
        if(!IsDisposed)status.Text=(I18n.Get("Stored ·", "a24d121fda34") + " ")+result.Path;
    }
    private async Task Share()
    {
        if(current==null||!Confirm(I18n.Get("Transfer the tested IPA package to the AirDrop file selection dialog?", "bfd1750e9dd1")))return;
        var info=await engine.InspectIpa(new(Path:current.Path,Confirm:true),lifetime.Token);
        if(IsDisposed||!Unlocked())return;
        if(info.Sha256!=current.Sha256)throw new IOException("The IPA package has been changed since the audit.");
        using var dialog=new AirDropWindow(engine,initialPath:info.Path);dialog.ShowDialog(this);
    }
    private async Task Run(Func<Task> action)
    {
        if(busy||!Unlocked())return;
        busy=true;Buttons();
        try{await action();}catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
        finally{busy=false;if(!IsDisposed)Buttons();}
    }
}
