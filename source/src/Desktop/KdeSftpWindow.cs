using MultiTunnelDL.Core;

internal sealed class KdeSftpWindow:Form
{
    private sealed record RootChoice(KdeSftpRoot Root)
    {public override string ToString()=>Root.Name+" · "+Root.Path;}
    private readonly Engine engine;
    private readonly string session;
    private readonly CancellationTokenSource lifetime=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=400};
    private readonly ComboBox roots=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=300,AccessibleName=I18n.Get("Released device folder", "7700ef8c3e3d")};
    private readonly TextBox path=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Current device folder", "76cc3e62bd75")};
    private readonly ListView files=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("Files of the coupled device", "3f606bfcf6c4")};
    private readonly Label status=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("File access status", "1f9b045d7d40")};
    private readonly ProgressBar progress=new(){Dock=DockStyle.Fill,Maximum=1000,AccessibleName="Dateiempfang"};
    private readonly CheckBox legacy=new(){Text=I18n.Get("Allow older SSH procedures", "56c22421e227"),AutoSize=true};
    private readonly Button request=MainWindow.Button(I18n.Get("Request file access", "163cb9ce2458"),true),browse=MainWindow.Button(I18n.Get("Showing folders", "d0ad2ef16dcf")),
        up=MainWindow.Button(I18n.Get("Superior", "ad31bbccb6e3")),open=MainWindow.Button(I18n.Get("Open", "bc385a30b537")),download=MainWindow.Button(I18n.Get("Download …", "76937330d357"),true),
        revoke=MainWindow.Button(I18n.Get("Ending access", "8095e4146df7"));
    private string? offer;
    private KdeSftpDirectory? directory;
    private bool busy;
    internal KdeSftpWindow(Engine engine,string session)
    {
        this.engine=engine;this.session=session;
        ServicesWindow.Style(this,I18n.Get("KDE Connect · Files", "a3d03445f545"),new Size(840,580));MinimumSize=new Size(640,420);
        FormBorderStyle=FormBorderStyle.Sizable;
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=6,Padding=new Padding(10)};
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(Bar(request,legacy,revoke),0,0);layout.Controls.Add(Bar(roots,browse,up),0,1);
        layout.Controls.Add(path,0,2);layout.Controls.Add(files,0,3);layout.Controls.Add(progress,0,4);
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.DialogResult=DialogResult.Cancel;
        layout.Controls.Add(Bar(open,download,close,status),0,5);Controls.Add(layout);CancelButton=close;
        files.Columns.Add("Name",350);files.Columns.Add(I18n.Get("Type", "1b024183cb33"),100);files.Columns.Add("Bytes",110);files.Columns.Add(I18n.Get("Amended", "d63c93a908a9"),155);
        request.Click+=async(_,_)=>await Run(async()=>{
            if(Confirm(I18n.Get("Request file access to the coupled device?", "94c184f3b371")))
            {await engine.RequestKdeSftp(new(session,legacy.Checked,true),lifetime.Token);status.Text=I18n.Get("Wait for the equipment offer.", "fc586be3ac2f");}
        });
        revoke.Click+=(_,_)=>{if(Confirm(I18n.Get("Terminate temporary file access?", "d7049b4afa9d")))try{engine.CloseKdeSftp(new(session,true));}catch(Exception error){status.Text=I18n.Display(error.Message);}RefreshView();};
        roots.SelectedIndexChanged+=(_,_)=>{ClearDirectory();RefreshButtons();};
        browse.Click+=async(_,_)=>await Run(()=>List(null));
        up.Click+=async(_,_)=>await Run(()=>List(ParentPath(directory?.Path??"/")));
        open.Click+=async(_,_)=>await Run(OpenSelected);
        files.DoubleClick+=async(_,_)=>await Run(OpenSelected);
        files.KeyDown+=async(_,e)=>{if(e.KeyCode==Keys.Enter){e.Handled=e.SuppressKeyPress=true;await Run(OpenSelected);}};
        files.SelectedIndexChanged+=(_,_)=>RefreshButtons();
        download.Click+=async(_,_)=>await Run(Download);
        timer.Tick+=(_,_)=>RefreshView();RefreshView();timer.Start();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Cancel();
            try{engine.CloseKdeSftp(new(session,true));}catch(IOException){}catch(InvalidOperationException){}lifetime.Dispose();};
    }
    private static FlowLayoutPanel Bar(params Control[] controls)
    {var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};bar.Controls.AddRange(controls);return bar;}
    private bool Confirm(string text)=>!LocalUsers.Locked&&!LocalSessionGuard.Covered&&MessageBox.Show(this,text,Text,
        MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    private SshFileEntry? Selected()=>files.SelectedItems.Cast<ListViewItem>().FirstOrDefault()?.Tag as SshFileEntry;
    private KdeSftpRoot? Root=>(roots.SelectedItem as RootChoice)?.Root;
    private static string ParentPath(string value){int index=value.LastIndexOf('/');return index<=0?"/":value[..index];}
    private void ClearDirectory(){directory=null;files.Items.Clear();path.Clear();}
    private void RefreshButtons()
    {
        bool active=offer!=null&&Root!=null&&!busy;
        browse.Enabled=active;up.Enabled=active&&directory!=null&&directory.Path!=Root?.Path;
        open.Enabled=active&&Selected()?.Directory==true;download.Enabled=active&&Selected() is {Directory:false};
        roots.Enabled=!busy;request.Enabled=!busy;legacy.Enabled=!busy;
    }
    private void RefreshView()
    {
        if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try
        {
            var current=engine.KdeCurrent();var view=current.Id==session&&current.Paired?current.Sftp:null;
            string? next=view?.State=="ready"?view.Offer:null;
            if(offer!=next)
            {
                offer=next;roots.Items.Clear();ClearDirectory();
                if(next!=null)
                {
                    foreach(var root in view?.Roots??[])roots.Items.Add(new RootChoice(root));
                    if(roots.Items.Count!=0)roots.SelectedIndex=0;
                    status.Text=I18n.Get("Device has shared folders. The SSH key is checked against the pairing.", "32df387086d8");
                }
            }
            if(view?.Issue!=null)status.Text=view.Issue;
            if(view?.State=="requesting")status.Text=I18n.Get("Wait for release of the counterpart.", "786fb69855b6");
            if(view?.State=="expired")status.Text=I18n.Get("File access expired.", "c473a53d7d4c");
            progress.Value=current.TotalBytes>0?(int)Math.Clamp(current.Bytes*1000d/current.TotalBytes,0,1000):0;
            RefreshButtons();revoke.Enabled=view?.State is "requesting" or "ready";
            request.Enabled=!busy&&current.Id==session&&current.Paired;
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    private async Task Run(Func<Task> action)
    {
        if(busy||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        busy=true;RefreshButtons();
        try{await action();}
        catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
        finally{busy=false;if(!IsDisposed)RefreshView();}
    }
    private async Task List(string? target)
    {
        if(offer==null||Root is not {} root)return;
        string id=offer;
        var value=await engine.ListKdeSftp(new(session,id,root.Id,target,true),lifetime.Token);
        if(IsDisposed||offer!=id||Root?.Id!=root.Id)return;
        directory=value;path.Text=value.Path;files.BeginUpdate();
        try
        {
            files.Items.Clear();
            foreach(var file in value.Entries)
                files.Items.Add(new ListViewItem([file.Name,file.Directory?I18n.Get("Folder", "33029ba1208b"):I18n.Get("File", "e9028a569297"),file.Directory?"":file.Bytes.ToString("N0"),
                    file.Modified?.ToLocalTime().ToString("g")??""]){Tag=file});
        }
        finally{files.EndUpdate();}
        status.Text=value.Entries.Length+(" " + I18n.Get("Entries", "b46a6b65c674"));
    }
    private Task OpenSelected()=>Selected() is {Directory:true} folder?List(folder.Path):Task.CompletedTask;
    private async Task Download()
    {
        if(offer==null||Root is not {} root||Selected() is not {Directory:false} file)return;
        var request=new KdeSftpFileRequest(session,offer,root.Id,file.Path);
        var reviewed=engine.PreviewKdeSftp(request);
        if(!Confirm(reviewed.Name+"\n"+reviewed.Bytes.ToString("N0")+" Bytes\nIn den gewählten Empfangsordner laden?"))return;
        var result=await engine.DownloadKdeSftp(request with{Confirm=true,Revision=reviewed.Revision},lifetime.Token);
        if(!IsDisposed)status.Text=result.Name+" · "+result.State;
    }
}
