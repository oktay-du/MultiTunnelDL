using MultiTunnelDL.Core;

internal sealed partial class AppleUsbWindow:Form
{
    private sealed record FileScope(string? Identifier,string Name){public override string ToString()=>Name;}
    private readonly Engine engine;
    private readonly ListView devices=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,HideSelection=false,
        AccessibleName=I18n.Get("Apple devices connected via USB", "db65d276daeb")};
    private readonly ListView apps=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,
        AccessibleName=I18n.Get("Installed user apps", "0dc5eaf6262e")};
    private readonly ListView archives=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,HideSelection=false,
        AccessibleName=I18n.Get("Apple app archives on the selected device", "fbb20279f490")};
    private readonly Button uninstallApp=MainWindow.Button(I18n.Get("Remove the app …", "52507da4ac81")),archiveApp=MainWindow.Button(I18n.Get("Archive the app …", "3e1ea48ea57d")),
        readArchives=MainWindow.Button("Archive laden"),restoreArchive=MainWindow.Button(I18n.Get("Restoration …", "71d5787bf470")),
        exportArchive=MainWindow.Button(I18n.Get("Download the archive …", "23ac5df886fa")),deleteArchive=MainWindow.Button(I18n.Get("Remove the archive …", "03e1aac3bc0c"));
    private readonly ComboBox archiveType=new(){Width=175,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Type of restoration", "b9c628de0873")};
    private readonly CheckBox replaceApp=new(){Text=I18n.Get("Recover existing app/documents", "2a0a68c6506c"),AutoSize=true};
    private string? managedOperation;
    private readonly TextBox pairRecord=new(){Width=440,ReadOnly=true,PlaceholderText=I18n.Get("Existing interconnection data set (optional)", "d4734ffbf131"),AccessibleName=I18n.Get("Local interconnection file", "7962439123d8")};
    private readonly Label status=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Apple-USB connection status", "a893e47cbc2a")};
    private readonly ListView files=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,HideSelection=false,
        AccessibleName=I18n.Get("Apple USB Media Folder and Files", "a78da3ef9289")};
    private readonly TextBox filePath=new(){Width=350,Text="/",AccessibleName=I18n.Get("Apple USB Media Folder", "cf9ef4d956fb")};
    private readonly ComboBox fileScope=new(){Width=300,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Media area or app documents", "10044899e086")};
    private readonly TextBox ipaPath=new(){Width=470,ReadOnly=true,AccessibleName=I18n.Get("Tested IPA package for USB installation", "8ede9dc52b7e")};
    private readonly CheckBox upgrade=new(){Text=I18n.Get("Update existing app", "8ecc044c5e47"),AutoSize=true};
    private readonly Label fileStatus=new(){AutoSize=true,UseMnemonic=false,AccessibleName="Apple USB Dateiseite"},
        packageStatus=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("IPA test result", "d6161a506b37")},
        transferStatus=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Apple USB Transfer Status", "52e3058944d5")};
    private readonly Button fileBrowse=MainWindow.Button(I18n.Get("Loading folders", "8db8f7decb41")),fileUp=MainWindow.Button(I18n.Get("Higher", "98bfa9560cc8")),
        filePrevious=MainWindow.Button(I18n.Get("Previous page", "e626e7985513")),fileNext=MainWindow.Button(I18n.Get("Next page", "85cd976e06fc")),fileOpen=MainWindow.Button(I18n.Get("Opening the folder", "86c38b0a00e4")),
        fileDownload=MainWindow.Button(I18n.Get("Download file …", "40a31ddc494a"),true),chooseIpa=MainWindow.Button(I18n.Get("Select IPA …", "636a498c0235")),
        install=MainWindow.Button(I18n.Get("Install on device …", "218892335559"),true),cancelTransfer=MainWindow.Button(I18n.Get("Aborting of the transmission", "3bdccb271d92"));
    private readonly Button fileUpload=MainWindow.Button(I18n.Get("Upload file …", "c97e806445f2")),folderUpload=MainWindow.Button(I18n.Get("Upload folders …", "496d89730b29")),
        newFolder=MainWindow.Button(I18n.Get("Create a folder …", "f3e7fdb8ccb1")),renameFile=MainWindow.Button(I18n.Get("Rename …", "137a20330286")),deleteFile=MainWindow.Button(I18n.Get("Remove …", "ffcb437988b3")),
        fileHistory=MainWindow.Button(I18n.Get("Transmission history …", "48ead150e31c"));
    private readonly ProgressBar progress=new(){Dock=DockStyle.Fill,Maximum=1000,AccessibleName=I18n.Get("Apple USB Transmission Progression", "a88960319a5a")};
    private readonly TextBox mirrorLibrary=new(){Width=440,ReadOnly=true,AccessibleName=I18n.Get("Local libusb runtime for Apple mirroring", "bc7e863632ba")};
    private readonly CheckBox mirrorSwitch=new(){Text=I18n.Get("Temporarily Activate USB Video Configuration of the Selected Device", "4f473c4a8d99"),AutoSize=true};
    private readonly NumericUpDown mirrorMinutes=new(){Minimum=1,Maximum=240,Value=60,Width=75,AccessibleName=I18n.Get("USB mirroring time in minutes", "49ad17ae1af2")};
    private readonly CheckBox mirrorRecord=new(){Text=I18n.Get("Recording image and sound locally", "1f22558e3528"),AutoSize=true};
    private readonly NumericUpDown mirrorLimit=new(){Minimum=1,Maximum=1048576,Value=4096,Width=100,AccessibleName="Aufnahmelimit in MiB"};
    private readonly Label mirrorStatus=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Apple USB mirror status", "9c092212db1c")};
    private readonly Button mirrorChoose=MainWindow.Button(I18n.Get("Select libusb …", "1b30b13a0dcb")),mirrorPlay=MainWindow.Button(I18n.Get("Display screen …", "c6cda76a13c8"),true);
    private readonly System.Windows.Forms.Timer timer=new(){Interval=400};
    private IpaPackageInfo? package;
    private AppleAfcPage? page;
    private readonly Button refresh=MainWindow.Button(I18n.Get("Display USB devices …", "b061e22ccb5a"),true),pair=MainWindow.Button(I18n.Get("Select the link file …", "ec760a2ac52c")),
        clear=MainWindow.Button(I18n.Get("Use of service coupling", "4e7b4ae25dae")),info=MainWindow.Button(I18n.Get("Device information …", "3d06b0a05df5")),readApps=MainWindow.Button(I18n.Get("Installed apps …", "fb61e00da697"));
    private readonly CancellationTokenSource lifetime=new();
    private bool busy;
    internal AppleUsbWindow(Engine engine,IpaPackageInfo? initialPackage=null)
    {
        this.engine=engine;ServicesWindow.Style(this,I18n.Get("Apple devices via USB", "4ac03a1327b8"),new Size(1050,650));MinimumSize=new Size(690,440);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=8,Padding=new Padding(10)};
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.Percent,30));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent,70));layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(Bar(refresh,new Label{Text="Apple Devices / Apple Mobile Device Service",AutoSize=true}),0,0);
        devices.Columns.Add(I18n.Get("Device identification", "556a46e81281"),430);devices.Columns.Add(I18n.Get("USB device", "053340f32694"),140);devices.Columns.Add(I18n.Get("Product ID", "3efacd018dff"),140);
        layout.Controls.Add(devices,0,1);
        layout.Controls.Add(Bar(pairRecord,pair,clear),0,2);
        layout.Controls.Add(Bar(info,readApps),0,3);
        apps.Columns.Add("Name",240);apps.Columns.Add("Bundle-ID",310);apps.Columns.Add("Version",110);apps.Columns.Add("Build",110);apps.Columns.Add(I18n.Get("Type", "1b024183cb33"),100);
        apps.Columns.Add("Dateifreigabe",115);
        var tabs=new TabControl{Dock=DockStyle.Fill,AccessibleName=I18n.Get("Apple USB Apps, Files and App Installation", "d0542e7736b0")};
        var appTab=new TabPage(I18n.Get("Installed Apps", "33f23d71c2c5"));
        var appActions=Bar(uninstallApp,archiveApp);appActions.Dock=DockStyle.Bottom;
        appTab.Controls.AddRange([apps,appActions]);tabs.TabPages.Add(appTab);
        var archiveTab=new TabPage("App-Archive");
        archives.Columns.Add("App",210);archives.Columns.Add("Bundle-ID",290);archives.Columns.Add("Version",100);archives.Columns.Add(I18n.Get("Archive size", "383e6f69cbdd"),130);
        var archiveActions=Bar(readArchives,archiveType,replaceApp,restoreArchive,exportArchive,deleteArchive);archiveActions.Dock=DockStyle.Bottom;
        archiveType.Items.AddRange([I18n.Get("App and Documents", "a0aa7aa9fef7"),I18n.Get("Documents only", "7779b55be640")]);archiveType.SelectedIndex=0;
        archiveTab.Controls.AddRange([archives,archiveActions]);tabs.TabPages.Add(archiveTab);
        var fileTab=new TabPage(I18n.Get("Media and files", "0bb002fa8609"));
        files.Columns.Add(I18n.Get("File", "e9028a569297"),300);files.Columns.Add(I18n.Get("Type", "1b024183cb33"),100);files.Columns.Add("Bytes",140);files.Columns.Add(I18n.Get("Path", "be2fbefc5c27"),380);
        var fileLayout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3};
        fileLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));fileLayout.RowStyles.Add(new RowStyle(SizeType.Percent,100));fileLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        fileScope.Items.Add(new FileScope(null,I18n.Get("Apple Media", "4189a601d58d")));fileScope.SelectedIndex=0;
        fileLayout.Controls.Add(Bar(fileScope,filePath,fileBrowse,fileUp,filePrevious,fileNext),0,0);fileLayout.Controls.Add(files,0,1);
        fileLayout.Controls.Add(Bar(fileOpen,fileDownload,fileUpload,folderUpload,newFolder,renameFile,deleteFile,fileHistory,fileStatus),0,2);
        fileTab.Controls.Add(fileLayout);tabs.TabPages.Add(fileTab);
        var installTab=new TabPage(I18n.Get("Installing IPA", "75bfeade94d9"));
        var installLayout=new FlowLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(10),FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true};
        installLayout.Controls.AddRange([Bar(ipaPath,chooseIpa),packageStatus,upgrade,install]);installTab.Controls.Add(installLayout);tabs.TabPages.Add(installTab);
        var mirrorTab=new TabPage(I18n.Get("Screen", "13cae1916493"));
        var mirrorLayout=new FlowLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(10),FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true};
        mirrorLayout.Controls.AddRange([Bar(mirrorLibrary,mirrorChoose),mirrorSwitch,Bar(new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true},mirrorMinutes),
            Bar(mirrorRecord,new Label{Text="Max. MiB",AutoSize=true},mirrorLimit),
            mirrorPlay,mirrorStatus]);mirrorTab.Controls.Add(mirrorLayout);tabs.TabPages.Add(mirrorTab);
        mirrorLimit.Enabled=false;mirrorRecord.CheckedChanged+=(_,_)=>mirrorLimit.Enabled=mirrorRecord.Checked;
        var tools=engine.AppleMirrorTools();mirrorLibrary.Text=tools.Library??"";mirrorStatus.Text=tools.Issue??I18n.Get("USB video runtime is available.", "5f4217a02060");
        if(initialPackage!=null){package=initialPackage;ipaPath.Text=initialPackage.Path;packageStatus.Text=PackageDescription(initialPackage);tabs.SelectedTab=installTab;}
        layout.Controls.Add(tabs,0,4);layout.Controls.Add(status,0,5);layout.Controls.Add(Bar(cancelTransfer,transferStatus),0,6);
        layout.Controls.Add(progress,0,7);Controls.Add(layout);
        refresh.Click+=async(_,_)=>await Run(RefreshDevices);
        pair.Click+=(_,_)=>ChoosePair();clear.Click+=(_,_)=>{pairRecord.Clear();ClearDeviceContents();Buttons();};
        info.Click+=async(_,_)=>await Run(Info);
        readApps.Click+=async(_,_)=>await Run(ReadApps);
        readArchives.Click+=async(_,_)=>await Run(ReadArchives);
        uninstallApp.Click+=async(_,_)=>await Run(()=>ManageApp("uninstall"));
        archiveApp.Click+=async(_,_)=>await Run(()=>ManageApp("archive"));
        restoreArchive.Click+=async(_,_)=>await Run(()=>ManageApp("restore"));
        deleteArchive.Click+=async(_,_)=>await Run(()=>ManageApp("delete-archive"));
        exportArchive.Click+=async(_,_)=>await Run(ExportArchive);
        apps.SelectedIndexChanged+=(_,_)=>Buttons();archives.SelectedIndexChanged+=(_,_)=>Buttons();
        devices.SelectedIndexChanged+=(_,_)=>{ClearDeviceContents();Buttons();};
        fileBrowse.Click+=async(_,_)=>await Run(()=>BrowseFiles(filePath.Text.Trim(),0,true));
        filePath.KeyDown+=async(_,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;await Run(()=>BrowseFiles(filePath.Text.Trim(),0,true));}};
        fileUp.Click+=async(_,_)=>await Run(()=>BrowseFiles(ParentPath(page?.Path??"/"),0,false));
        filePrevious.Click+=async(_,_)=>await Run(()=>BrowseFiles(page?.Path??"/",Math.Max(0,(page?.Start??0)-64),false));
        fileNext.Click+=async(_,_)=>await Run(()=>BrowseFiles(page?.Path??"/",(page?.Start??0)+64,false));
        fileOpen.Click+=async(_,_)=>await Run(OpenDirectory);files.DoubleClick+=async(_,_)=>await Run(OpenDirectory);
        files.SelectedIndexChanged+=(_,_)=>Buttons();
        fileDownload.Click+=async(_,_)=>await Run(DownloadFile);
        fileUpload.Click+=async(_,_)=>await Run(UploadFile);
        folderUpload.Click+=async(_,_)=>await Run(UploadFolder);
        newFolder.Click+=async(_,_)=>await Run(()=>EditFile("mkdir"));
        renameFile.Click+=async(_,_)=>await Run(()=>EditFile("rename"));
        deleteFile.Click+=async(_,_)=>await Run(()=>EditFile("delete"));
        fileHistory.Click+=(_,_)=>ShowFileHistory();
        fileScope.SelectedIndexChanged+=(_,_)=>{files.Items.Clear();page=null;filePath.Text="/";fileStatus.Text="";Buttons();};
        apps.DoubleClick+=(_,_)=>{
            if(apps.SelectedItems.Count!=1||apps.SelectedItems[0].Tag is not AppleUsbApp app||app.FileSharing==false)return;
            for(int i=0;i<fileScope.Items.Count;i++)if(fileScope.Items[i] is FileScope scope&&scope.Identifier==app.Identifier)
            {fileScope.SelectedIndex=i;tabs.SelectedTab=fileTab;break;}
        };
        chooseIpa.Click+=async(_,_)=>await Run(ChooseIpa);
        install.Click+=async(_,_)=>await Run(Install);
        mirrorChoose.Click+=(_,_)=>ChooseMirrorLibrary();
        mirrorPlay.Click+=async(_,_)=>await Run(Mirror);
        cancelTransfer.Click+=(_,_)=>{var value=engine.AppleUsbCurrent();if(value.Id!=null&&Confirm(I18n.Get("Cancel this Apple USB transmission?", "b7cd9a79df9e")))engine.StopAppleUsbTransfer(new(value.Id,true));};
        timer.Tick+=(_,_)=>RefreshTransfer();timer.Start();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Cancel();lifetime.Dispose();};
        status.Text=I18n.Get("Connect USB device and trust Apple devices.", "899bb939803b");Buttons();
    }
    private static FlowLayoutPanel Bar(params Control[] controls)
    {var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};bar.Controls.AddRange(controls);return bar;}
    private bool Unlocked()=>!LocalUsers.Locked&&!LocalSessionGuard.Covered;
    private bool Confirm(string prompt)=>Unlocked()&&MessageBox.Show(this,prompt,"Apple devices",MessageBoxButtons.YesNo,
        MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    private AppleUsbDevice? Selected()=>devices.SelectedItems.Count==1?devices.SelectedItems[0].Tag as AppleUsbDevice:null;
    private AppleUsbApp? SelectedApp()=>apps.SelectedItems.Count==1?apps.SelectedItems[0].Tag as AppleUsbApp:null;
    private AppleUsbAppArchive? SelectedArchive()=>archives.SelectedItems.Count==1?archives.SelectedItems[0].Tag as AppleUsbAppArchive:null;
    private AppleAfcEntry? SelectedFile()=>files.SelectedItems.Count==1?files.SelectedItems[0].Tag as AppleAfcEntry:null;
    private static bool Running(AppleUsbTransferStatus state)=>state.State is "connecting" or "checking" or "downloading" or "uploading" or
        "verifying" or "installing" or "preparing" or "sending" or "receiving" or "publishing" or
        "archiving" or "restoring" or "uninstalling" or "deleting-archive";
    private void Buttons()
    {
        if(IsDisposed)return;
        if(!Unlocked())return;
        var current=engine.AppleUsbCurrent();
        bool enabled=!busy&&!Running(current);
        refresh.Enabled=pair.Enabled=devices.Enabled=enabled;clear.Enabled=enabled&&pairRecord.TextLength>0;
        info.Enabled=readApps.Enabled=enabled&&Selected()!=null;
        readArchives.Enabled=enabled&&Selected()!=null;
        uninstallApp.Enabled=archiveApp.Enabled=enabled&&Selected()!=null&&SelectedApp()!=null;
        restoreArchive.Enabled=deleteArchive.Enabled=enabled&&Selected()!=null&&SelectedArchive()!=null;
        exportArchive.Enabled=enabled&&Selected()!=null&&SelectedArchive()?.File is {Bytes:>=0};
        archiveType.Enabled=replaceApp.Enabled=enabled;
        filePath.Enabled=fileBrowse.Enabled=enabled&&Selected()!=null;
        fileScope.Enabled=enabled&&Selected()!=null;
        fileUp.Enabled=enabled&&page!=null&&page.Path!="/";
        filePrevious.Enabled=enabled&&page is {Start:>0};fileNext.Enabled=enabled&&page!=null&&page.Start+64<page.Total;
        fileOpen.Enabled=enabled&&SelectedFile()?.Kind=="directory";
        fileDownload.Text=SelectedFile()?.Kind=="directory"?I18n.Get("Download the folder …", "247b25ade2f7"):I18n.Get("Download file …", "40a31ddc494a");
        fileDownload.Enabled=enabled&&SelectedFile() is {Kind:"file",Bytes:>=0} or {Kind:"directory"};
        bool currentPage=enabled&&page!=null&&page.Serial==Selected()?.Serial&&page.AppIdentifier==Scope;
        fileUpload.Enabled=folderUpload.Enabled=newFolder.Enabled=currentPage;
        renameFile.Enabled=deleteFile.Enabled=currentPage&&SelectedFile()?.Kind is "file" or "directory";
        fileHistory.Enabled=!busy;
        chooseIpa.Enabled=enabled;upgrade.Enabled=enabled;install.Enabled=enabled&&package!=null&&Selected()!=null;
        mirrorChoose.Enabled=mirrorSwitch.Enabled=mirrorMinutes.Enabled=enabled;
        mirrorRecord.Enabled=enabled;mirrorLimit.Enabled=enabled&&mirrorRecord.Checked;
        mirrorPlay.Enabled=enabled&&Selected()!=null&&mirrorLibrary.TextLength>0;
        cancelTransfer.Enabled=Running(current);
    }
    private string? Scope=>(fileScope.SelectedItem as FileScope)?.Identifier;
    private string? PairPath=>pairRecord.TextLength==0?null:pairRecord.Text;
    private void ClearDeviceContents()
    {
        apps.Items.Clear();archives.Items.Clear();files.Items.Clear();page=null;filePath.Text="/";fileStatus.Text="";
        fileScope.Items.Clear();fileScope.Items.Add(new FileScope(null,I18n.Get("Apple Media", "4189a601d58d")));fileScope.SelectedIndex=0;
    }
    private async Task RefreshDevices()
    {
        if(!Confirm(I18n.Get("View the USB device list of Apple’s local device service?", "18b71e4d9413")))return;
        string? selected=Selected()?.Serial;
        var result=await engine.AppleUsbList(new(true),lifetime.Token);
        if(IsDisposed)return;
        devices.Items.Clear();ClearDeviceContents();
        foreach(var device in result.Devices)
        {
            var row=new ListViewItem([device.Serial,device.DeviceId.ToString(),device.ProductId<0?"–":device.ProductId.ToString()]){Tag=device};
            devices.Items.Add(row);if(device.Serial==selected)row.Selected=true;
        }
        if(devices.Items.Count==1)devices.Items[0].Selected=true;
        status.Text=result.Devices.Length==0?I18n.Get("No USB device found.", "3799e3ffa036"):result.Devices.Length+(" " + I18n.Get("USB device(s) found.", "4b5185fb11ea"));
    }
    private void ChoosePair()
    {
        if(busy||!Unlocked())return;
        using var picker=new OpenFileDialog{Title=I18n.Get("Selecting your own Apple collaborative dataset", "94a895ff77e5"),Filter="Property List (*.plist)|*.plist|All files|*.*",CheckFileExists=true};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        pairRecord.Text=picker.FileName;ClearDeviceContents();Buttons();
    }
    private AppleUsbRequest Request(AppleUsbDevice device)=>new(device.Serial,pairRecord.TextLength==0?null:pairRecord.Text,true);
    private async Task Info()
    {
        if(Selected() is not {} device||!Confirm((I18n.Get("Device information of", "18cbe65d56e3") + " ")+device.Serial+(" " + I18n.Get("Retrieve from the existing USB coupling?", "f87b9dc1e40f"))))return;
        var value=await engine.AppleUsbInfo(Request(device),lifetime.Token);
        if(IsDisposed)return;
        status.Text=value.Name+" · "+value.Product+" · "+value.Version+" ("+value.Build+") · "+value.DeviceClass+
            (value.SessionEncrypted?(" " + I18n.Get("· Encrypted", "f2c26a812edd")):"");
    }
    private async Task ReadApps()
    {
        if(Selected() is not {} device||!Confirm((I18n.Get("The installed user apps of", "7786f28eb1db") + " ")+device.Serial+(" " + I18n.Get("Showing?", "143029bfe2e6"))))return;
        var result=await engine.AppleUsbApplications(Request(device),lifetime.Token);
        if(IsDisposed)return;
        apps.BeginUpdate();apps.Items.Clear();foreach(var item in result.Applications)
            apps.Items.Add(new ListViewItem([item.Name,item.Identifier,item.Version,item.Build,item.Type,
                item.FileSharing==true?I18n.Get("Yes", "cde9e58a9a4e"):item.FileSharing==false?I18n.Get("No", "90ebc1bde6f3"):I18n.Get("Check for opening", "f672f0880a35")]){Tag=item});
        apps.EndUpdate();status.Text=result.Applications.Length+(" " + I18n.Get("User App(s).", "f75f11231d83"));
        string? previous=Scope;
        fileScope.Items.Clear();fileScope.Items.Add(new FileScope(null,I18n.Get("Apple Media", "4189a601d58d")));
        foreach(var app in result.Applications.Where(item=>item.FileSharing!=false))
            fileScope.Items.Add(new FileScope(app.Identifier,app.Name+(" " + I18n.Get("· Documents", "d8139bd387cc"))));
        fileScope.SelectedIndex=0;
        for(int i=1;i<fileScope.Items.Count;i++)if(fileScope.Items[i] is FileScope scope&&scope.Identifier==previous)fileScope.SelectedIndex=i;
    }
    private static string ParentPath(string path)
    {int cut=path.LastIndexOf('/');return cut>0?path[..cut]:"/";}
    private async Task BrowseFiles(string path,int start,bool confirm)
    {
        if(Selected() is not {} device)return;
        if(confirm&&!Confirm((I18n.Get("The media folder", "656cd70d1d97") + " ")+path+" auf "+device.Serial+(" " + I18n.Get("Opening?", "c9e832413e9d"))))return;
        var result=await engine.AppleUsbFiles(new(device.Serial,path,start,64,PairPath,true,Scope),lifetime.Token);
        if(IsDisposed)return;
        page=result;filePath.Text=result.Path;files.BeginUpdate();files.Items.Clear();
        foreach(var item in result.Entries)
            files.Items.Add(new ListViewItem([item.Name,item.Kind switch{"file"=>I18n.Get("File", "e9028a569297"),"directory"=>I18n.Get("Folder", "33029ba1208b"),"link"=>I18n.Get("Linking", "bbfc3ee7fba1"),_=>I18n.Get("Other", "9f3d5f8d94cf")},
                item.Bytes?.ToString("N0")??"–",item.Path]){Tag=item});
        files.EndUpdate();fileStatus.Text=result.Total+(" " + I18n.Get("Entries · from", "973ff4099660") + " ")+(result.Start+1);
    }
    private async Task OpenDirectory()
    {
        if(SelectedFile() is {Kind:"directory"} item)await BrowseFiles(item.Path,0,false);
    }
    private async Task DownloadFile()
    {
        if(Selected() is not {} device||SelectedFile() is not {} item||page?.AppIdentifier!=Scope)return;
        using var folder=new FolderBrowserDialog{Description=I18n.Get("Destination folder for the selected Apple file", "51aefcb4bd47"),ShowNewFolderButton=false};
        if(folder.ShowDialog(this)!=DialogResult.OK)return;
        if(item.Kind=="directory")
        {
            var request=new AppleAfcTreeRequest(device.Serial,item.Path,folder.SelectedPath,MaximumBytes:1099511627776,
                PairRecordPath:PairPath,AppIdentifier:Scope,Confirm:true);
            if(!Confirm(I18n.Get("Check the selected Apple folder for transfer?", "c5ee7915419f")))return;
            var review=await engine.PreviewAppleTree(request,lifetime.Token);
            if(!Confirm(TreeSummary(review)))return;
            await engine.StartAppleTree(request with{Revision=review.Revision},lifetime.Token);
        }
        else if(item is {Kind:"file",Bytes:long bytes})
        {
            if(!Confirm(item.Path+" · "+bytes.ToString("N0")+(" " + I18n.Get("Bytes of", "f0f55564bc3d") + " ")+device.Serial+" laden?"))return;
            engine.StartAppleUsbDownload(new(device.Serial,item,folder.SelectedPath,Math.Max(1,bytes),PairPath,true,Scope));
        }
        RefreshTransfer();
    }
    private string? FileNameDialog(string title,string initial)
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,title,new Size(490,165));
        var name=new TextBox{Dock=DockStyle.Top,Text=initial,AccessibleName=I18n.Get("New file or folder name", "a50914e0a2c9")};
        var save=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);save.DialogResult=DialogResult.OK;
        var cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));cancel.DialogResult=DialogResult.Cancel;
        var bar=Bar(save,cancel);bar.Dock=DockStyle.Bottom;
        dialog.Controls.AddRange([name,bar]);dialog.AcceptButton=save;dialog.CancelButton=cancel;
        return dialog.ShowDialog(this)==DialogResult.OK?name.Text:null;
    }
    private static string TreeSummary(AppleAfcTreeReview review)=>
        (review.Upload?I18n.Get("Transfer folders to the Apple device?", "c77dc6603db9"):I18n.Get("Download folder from Apple device?", "936d3cfe36d2"))+
        "\n"+review.Entries.Count(item=>!item.Directory)+(" " + I18n.Get("Files ·", "ecc4b8a1c48d") + " ")+review.Entries.Count(item=>item.Directory)+(" " + I18n.Get("Folders ·", "7fdba01e37ad") + " ")+
        review.TotalBytes.ToString("N0")+" Bytes\n"+review.Target+
        (review.AppIdentifier==null?"":("\n" + I18n.Get("App documents:", "d78f13d91900") + " ")+review.AppIdentifier)+
        (review.Upload?("\n" + I18n.Get("The publication uses the renaming of the Apple file service after re-targeting.", "56faaf6e190d")):"");
    private async Task UploadFile()
    {
        if(Selected() is not {} device||page==null||page.AppIdentifier!=Scope)return;
        using var picker=new OpenFileDialog{Title=I18n.Get("Transfer local file to Apple device", "bbabc42112f8"),CheckFileExists=true};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        string? name=FileNameDialog(I18n.Get("Target name on the Apple device", "5312f7cd4575"),Path.GetFileName(picker.FileName));
        if(name==null||!Confirm(I18n.Get("Check the new file for this Apple folder?", "1098d22fc930")))return;
        string target=AppleAfc.RelativeChild(page.Path,LocalSendProtocol.FileName(name));
        var request=new AppleAfcUploadRequest(device.Serial,picker.FileName,target,1099511627776,PairPath,Scope,true,true);
        var review=await engine.PreviewAppleUpload(request,lifetime.Token);
        if(!Confirm((I18n.Get("File on", "587141f17fae") + " ")+device.Serial+(" " + I18n.Get("Transferred?", "58d6048ceef0") + "\n")+review.Bytes.ToString("N0")+" Bytes\n"+review.Target+
            ("\n" + I18n.Get("The checked intermediate file is renamed after a renewed target check by the Apple file service.", "49338c9b82aa"))))return;
        await engine.StartAppleUpload(request with{Revision=review.Revision},lifetime.Token);RefreshTransfer();
    }
    private async Task UploadFolder()
    {
        if(Selected() is not {} device||page==null||page.AppIdentifier!=Scope)return;
        using var folder=new FolderBrowserDialog{Description=I18n.Get("Select local source folder", "9cf33ab2dcc6"),ShowNewFolderButton=false};
        if(folder.ShowDialog(this)!=DialogResult.OK)return;
        string? name=FileNameDialog(I18n.Get("New Apple destination folder", "05ca0ba58894"),Path.GetFileName(Path.TrimEndingDirectorySeparator(folder.SelectedPath)));
        if(name==null||!Confirm(I18n.Get("Check the selected local folder for Apple transfer?", "b79ed729ca21")))return;
        var request=new AppleAfcTreeRequest(device.Serial,AppleAfc.RelativeChild(page.Path,LocalSendProtocol.FileName(name)),
            folder.SelectedPath,true,MaximumBytes:1099511627776,ConfirmServerRename:true,PairRecordPath:PairPath,AppIdentifier:Scope,Confirm:true);
        var review=await engine.PreviewAppleTree(request,lifetime.Token);
        if(!Confirm(TreeSummary(review)))return;
        await engine.StartAppleTree(request with{Revision=review.Revision},lifetime.Token);RefreshTransfer();
    }
    private async Task EditFile(string action)
    {
        if(Selected() is not {} device||page==null||page.AppIdentifier!=Scope)return;
        AppleAfcEntry? entry=action=="mkdir"?null:SelectedFile();
        if(action!="mkdir"&&entry==null)return;
        string? target=action=="delete"?null:FileNameDialog(action=="mkdir"?I18n.Get("New folders", "8db66921d50b"):I18n.Get("New name", "57673cd44378"),entry?.Name??"");
        if(action!="delete"&&target==null)return;
        var request=new AppleAfcEditRequest(device.Serial,action,entry?.Path??page.Path,target,entry,PairPath,Scope,
            ConfirmServerRename:action=="rename",Confirm:true);
        var review=await engine.PreviewAppleEdit(request,lifetime.Token);
        string prompt=action switch
        {
            "mkdir"=>(I18n.Get("Create folders?", "9d4983853ad6") + "\n")+review.Target,
            "rename"=>(I18n.Get("Rename Apple resource?", "f7f912f3b52e") + "\n")+review.Path+" → "+review.Target+("\n" + I18n.Get("The target shall be re-examined immediately beforehand.", "792302f00f15")),
            _=>(I18n.Get("Permanently remove this file or empty folder on Apple device?", "6c70d8946646") + "\n")+review.Path
        };
        if(!Confirm(prompt))return;
        var result=await engine.ApplyAppleEdit(request with{Revision=review.Revision},lifetime.Token);
        if(!result.Applied)fileStatus.Text=result.Issue??I18n.Get("Unknown result. Reload folder.", "bb73e921dd42");
        if(result.Applied)await BrowseFiles(page.Path,page.Start,false);
    }
    private void ShowFileHistory()
    {
        if(!Unlocked())return;
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Apple-USB transmission history", "f057250bae01"),new Size(940,440));
        var list=new ListView{View=View.Details,Dock=DockStyle.Fill,FullRowSelect=true,AccessibleName=I18n.Get("Apple USB File Actions and Transfers", "aaa5da0f4204")};
        list.Columns.Add(I18n.Get("Time", "74f24931f4dc"),150);list.Columns.Add(I18n.Get("File or folder", "f79d421d3bd6"),230);list.Columns.Add(I18n.Get("Action", "a4ad259e71cb"),125);
        list.Columns.Add("Status",120);list.Columns.Add("Bytes",110);list.Columns.Add(I18n.Get("Objective or intermediate", "60e05e1aa830"),300);
        foreach(var row in engine.AppleAfcHistory().OrderByDescending(item=>item.At))
            list.Items.Add(new ListViewItem([row.At.ToLocalTime().ToString("g"),row.Name,row.Action,row.State,row.Bytes.ToString("N0"),
                row.Staging??row.Destination??row.Issue??""]));
        dialog.Controls.Add(list);dialog.ShowDialog(this);
    }
    private static string PackageDescription(IpaPackageInfo info)
    {
        var main=info.Bundles.FirstOrDefault(bundle=>bundle.ArchivePath.Count(x=>x=='/')==2);
        return (main?.Name??info.FileName)+" · "+(main?.Identifier??"")+" · "+(main?.Version??"")+"\nSHA-256 "+info.Sha256;
    }
    private async Task ChooseIpa()
    {
        using var picker=new OpenFileDialog{Title=I18n.Get("Select IPA for installation on the coupled device", "f0357cae9360"),Filter="Apple App-Paket (*.ipa)|*.ipa",CheckFileExists=true};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        package=null;ipaPath.Text=picker.FileName;packageStatus.Text=I18n.Get("Package is checked …", "73a05d40f6cf");
        var reviewed=await engine.InspectIpa(new(Path:picker.FileName,Confirm:true),lifetime.Token);
        if(!IsDisposed){package=reviewed;packageStatus.Text=PackageDescription(reviewed);}
    }
    private Task Install()
    {
        if(package==null||Selected() is not {} device)return Task.CompletedTask;
        if(Confirm(package.FileName+" auf "+device.Serial+(" " + I18n.Get("The device checks the authorization and signature.", "f9ae4a271d35") + " ")+
            (upgrade.Checked?I18n.Get("An existing app may be updated.", "eee744ffbb7e"):I18n.Get("An existing app is not updated.", "534a96f4665a"))))
            engine.StartAppleIpaInstall(new(device.Serial,package.Path,package.Sha256,upgrade.Checked,pairRecord.TextLength==0?null:pairRecord.Text,true));
        RefreshTransfer();return Task.CompletedTask;
    }
    private void ChooseMirrorLibrary()
    {
        if(busy||!Unlocked())return;
        using var picker=new OpenFileDialog{Title=I18n.Get("Select compatible libusb runtime", "0aadd87e3419"),Filter="libusb-1.0.dll|libusb-1.0.dll",CheckFileExists=true};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        var result=engine.AppleMirrorTools(picker.FileName);
        mirrorLibrary.Text=result.Library??"";mirrorStatus.Text=result.Issue??I18n.Get("USB video runtime is available.", "5f4217a02060");Buttons();
    }
    internal static string DescribeMirror(AppleMirrorStatus value)
    {
        string text=value.State switch
        {
            "connecting"=>I18n.Get("USB video device opens …", "9cdd326b2f26"),
            "playing"=>value.Width+" × "+value.Height+" · "+value.Frames+(" " + I18n.Get("Images ·", "92913c4f0b23") + " ")+value.AudioPackets+" Audiopakete",
            "ended"=>I18n.Get("USB mirroring ended", "85ec0e4cb999")+(value.Issue==null?"":" · "+value.Issue),
            "failed"=>value.Issue??I18n.Get("USB mirroring failed", "7e19c31507e6"),
            _=>value.Issue??""
        };
        if(value.RecordingState!=null)text+=(" " + I18n.Get("· Inclusion", "a0082b292cf5") + " ")+(value.RecordingState switch
        {
            "recording"=>I18n.Get("is running", "870fa7cc6152"),"partial"=>"begrenzt","saved"=>"gespeichert","partial-saved"=>I18n.Get("partially stored", "d7d6bedc3b4b"),
            "saved-unindexed"=>I18n.Get("File stored", "45617926b4e4"),"failed"=>I18n.Get("Failed", "3004002a782a"),_=>value.RecordingState
        })+" · "+(value.RecordingBytes/1048576d).ToString("N1")+" MiB"+
            (value.RecordingIssue==null?"":" · "+value.RecordingIssue);
        return text;
    }
    private Task Mirror()
    {
        if(Selected() is not {} device)return Task.CompletedTask;
        string prompt=(I18n.Get("The screen and sound of", "03ef9d5a337d") + " ")+device.Serial+(" " + I18n.Get("View via USB in MultiTunnelDL?", "e88e010164fc"));
        if(mirrorSwitch.Checked)prompt+=("\n" + I18n.Get("The USB video configuration can temporarily reconnect the selected device.", "0014cf94068c"));
        string? recordingPath=null;
        if(mirrorRecord.Checked)
        {
            using var save=new SaveFileDialog{Title=I18n.Get("Save Apple Screen Recording", "71ea428c587e"),Filter="Matroska|*.mkv",
                FileName="Apple screen"+DateTime.Now.ToString("yyyy-MM-dd-HH-mm")+".mkv",DefaultExt="mkv",AddExtension=true,OverwritePrompt=false};
            if(save.ShowDialog(this)!=DialogResult.OK)return Task.CompletedTask;
            recordingPath=save.FileName;
            prompt+=("\n" + I18n.Get("Inclusion in", "7ba100365741") + " ")+recordingPath+(" " + I18n.Get("· Maximum", "0376f3c8bfee") + " ")+mirrorLimit.Value+" MiB.";
        }
        if(!Confirm(prompt))return Task.CompletedTask;
        var launch=engine.ReviewAppleMirror(new(device.Serial,mirrorLibrary.Text,mirrorSwitch.Checked,(int)mirrorMinutes.Value,true,
            pairRecord.TextLength==0?null:pairRecord.Text,recordingPath,(long)mirrorLimit.Value*1024*1024));
        using var viewer=new TheaterPlayerPreview(I18n.Get("Apple USB mirroring", "69979b239b5c"),(sink,token)=>engine.PlayAppleMirror(launch,sink,token),
            telemetry:()=>DescribeMirror(engine.AppleMirrorCurrent()),startupSeconds:90);
        viewer.ShowDialog(this);
        var final=engine.AppleMirrorCurrent();
        mirrorStatus.Text=DescribeMirror(final)+(final.RecordingPath==null?"":"\n"+final.RecordingPath);
        return Task.CompletedTask;
    }
    private void RefreshTransfer()
    {
        if(IsDisposed||!Unlocked())return;
        var value=engine.AppleUsbCurrent();
        string label=value.State switch{"connecting"=>I18n.Get("Connecting devices", "27930156a93c"),"checking"=>I18n.Get("Checking the package", "c54c82c77cc4"),"downloading"=>"Dateiabruf","uploading"=>I18n.Get("Transfer file", "9578f7d9c454"),
            "preparing"=>I18n.Get("Prepare the folders", "e59bfc105912"),"sending"=>I18n.Get("Transfer folders", "ce77fe657c06"),"receiving"=>I18n.Get("Received folders", "4fd1f3e7ef39"),"publishing"=>I18n.Get("Publishing", "eb6a0da04cab"),
            "verifying"=>I18n.Get("Test results", "5bdd1a314485"),"installing"=>I18n.Get("Install on Device", "039292c59118"),"archiving"=>"Archiviere App","restoring"=>I18n.Get("Restoring the App", "2a3a9587c778"),
            "uninstalling"=>I18n.Get("Remove the app", "6a240fe30dd5"),"deleting-archive"=>I18n.Get("Remove archives", "760ea9689b72"),"completed"=>"Finished","saved-unindexed"=>I18n.Get("Saved", "5e2338e21142"),
            "partial"=>I18n.Get("Partial transfer", "0229e3d0328e"),"publication-unknown"=>I18n.Get("Check publication", "e8d03b7c2bab"),"staging-unknown"=>I18n.Get("Check intermediate folders", "4e8610b7ba59"),
            "unknown"=>I18n.Get("Re-checking the device status", "1575d0c445bf"),"cancelled" or "stopped"=>"Canceled","failed"=>I18n.Get("Error", "f6cc01cb7edb"),_=>""};
        transferStatus.Text=value.Name==null?"":value.Name+" · "+label+(value.Detail==null?"":" · "+value.Detail)+
            (value.Tree?" · "+value.FilesCompleted+"/"+value.TotalFiles+(" " + I18n.Get("Files", "09cce161bf4c")):"")+
            (!Running(value)&&value.Staging!=null?(" " + I18n.Get("· Intermediate", "12658cb37e38") + " ")+value.Staging:"")+
            (!Running(value)&&value.RemotePath!=null?" · "+value.RemotePath:"");
        bool deviceAction=value.State is "installing" or "archiving" or "restoring" or "uninstalling" or "deleting-archive";
        progress.Style=Running(value)&&(deviceAction?value.Percent==null:value.Total==null)?ProgressBarStyle.Marquee:ProgressBarStyle.Continuous;
        progress.Value=value.State=="completed"?1000:deviceAction&&value.Percent is int percent?percent*10:
            value.Total is >0?(int)Math.Clamp(value.Bytes*1000.0/value.Total.Value,0,1000):0;
        if(managedOperation!=null&&managedOperation==value.Id&&!Running(value))
        {
            managedOperation=null;ClearDeviceContents();
            status.Text=I18n.Get("App action ended. Reload installed apps or archives.", "34fc1b3006ee");
        }
        Buttons();
    }
    private async Task Run(Func<Task> action)
    {
        if(busy||!Unlocked())return;
        busy=true;Buttons();
        try{await action();}
        catch(OperationCanceledException){if(!IsDisposed)status.Text=I18n.Get("Apple device query is terminated.", "5dde15503a4b");}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
        finally{busy=false;if(!IsDisposed)Buttons();}
    }
}
