using MultiTunnelDL.Core;

internal sealed class KdeSftpShareWindow:Form
{
    private readonly Engine engine;
    private readonly string session,request;
    private readonly string[] items;
    private readonly List<string> paths,folders=[];
    private readonly ListBox files=new(){Dock=DockStyle.Fill,SelectionMode=SelectionMode.MultiExtended,AccessibleName=I18n.Get("Files and folders to be shared", "a9447f5df34b")};
    private readonly NumericUpDown minutes=new(){Minimum=1,Maximum=15,Value=5,Width=70,AccessibleName=I18n.Get("Release time in minutes", "6833d37ca975")};
    private readonly NumericUpDown port=new(){Minimum=1716,Maximum=1764,Value=1764,Width=85,AccessibleName="SFTP-Port"};
    private readonly Button begin=MainWindow.Button(I18n.Get("Check release …", "c01d99c81eec"),true),reject=MainWindow.Button(I18n.Get("Decline", "7be75ced7162"));
    private readonly CancellationTokenSource lifetime=new();
    private bool busy;
    private sealed record Selection(string Path,bool Folder,bool Job)
    {public override string ToString()=>Path;}
    internal KdeSftpShareWindow(Engine engine,string session,string request,string[] items,string[] paths)
    {
        this.engine=engine;this.session=session;this.request=request;this.items=items;this.paths=paths.ToList();
        ServicesWindow.Style(this,I18n.Get("KDE Connect · Share files", "5ae8f002e743"),new Size(750,480));
        FormBorderStyle=FormBorderStyle.Sizable;MinimumSize=new Size(580,350);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(10)};
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(new Label{AutoSize=true,Text=I18n.Get("The paired device wants to search files, and the selected files and folders are released for reading for a limited time.", "aa0cd94b730a")},0,0);
        layout.Controls.Add(files,0,1);
        var add=MainWindow.Button(I18n.Get("Files …", "694a22f7c5b8"));var folder=MainWindow.Button(I18n.Get("Folder …", "779b440cbf2e"));var remove=MainWindow.Button(I18n.Get("Remove", "3828375a2d45"));
        layout.Controls.Add(Bar(add,folder,remove),0,2);
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.DialogResult=DialogResult.Cancel;
        layout.Controls.Add(Bar(new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true},minutes,new Label{Text="Port",AutoSize=true},port,begin,reject,close),0,3);
        Controls.Add(layout);CancelButton=close;
        add.Click+=(_,_)=>{using var dialog=new OpenFileDialog{Multiselect=true};if(dialog.ShowDialog(this)==DialogResult.OK)
            foreach(var value in dialog.FileNames)if(this.items.Length+this.paths.Count+folders.Count<32&&!this.paths.Contains(value,StringComparer.OrdinalIgnoreCase))this.paths.Add(value);Render();};
        folder.Click+=(_,_)=>{using var dialog=new FolderBrowserDialog();if(dialog.ShowDialog(this)==DialogResult.OK&&this.items.Length+this.paths.Count+folders.Count<32)
            if(!folders.Contains(dialog.SelectedPath,StringComparer.OrdinalIgnoreCase))folders.Add(dialog.SelectedPath);Render();};
        remove.Click+=(_,_)=>{foreach(var item in files.SelectedItems.Cast<Selection>().ToArray())if(!item.Job)
            {if(item.Folder)folders.Remove(item.Path);else this.paths.Remove(item.Path);}Render();};
        begin.Click+=async(_,_)=>await Run(Start);
        reject.Click+=async(_,_)=>await Run(async()=>{await engine.CloseKdeSftpShare(new(session,true),lifetime.Token);DialogResult=DialogResult.No;Close();});
        Render();FormClosed+=(_,_)=>{lifetime.Cancel();lifetime.Dispose();};
    }
    private static FlowLayoutPanel Bar(params Control[] controls)
    {var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};panel.Controls.AddRange(controls);return panel;}
    private void Render()
    {
        files.Items.Clear();
        foreach(string item in items)files.Items.Add(new Selection(item,false,true));
        foreach(string path in paths)files.Items.Add(new Selection(path,false,false));
        foreach(string folder in folders)files.Items.Add(new Selection(folder,true,false));
        begin.Enabled=files.Items.Count>0&&!busy;
    }
    private async Task Run(Func<Task> operation)
    {
        if(busy||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        busy=true;begin.Enabled=reject.Enabled=false;
        try{await operation();}
        catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)MessageBox.Show(this,I18n.Display(error.Message),Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);}
        finally{busy=false;if(!IsDisposed){reject.Enabled=true;Render();}}
    }
    private async Task Start()
    {
        var draft=new KdeSftpShareRequest(session,request,items,paths.ToArray(),folders.ToArray(),(int)minutes.Value,(int)port.Value);
        var reviewed=engine.PreviewKdeSftpShare(draft);
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Confirm file sharing", "b130dafc4574"),new Size(700,480));
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("Resources to be accurately released", "2304c80eca4a")};
        list.Columns.Add(I18n.Get("Path", "be2fbefc5c27"),440);list.Columns.Add("Bytes",120);
        foreach(var entry in reviewed.Entries)list.Items.Add(new ListViewItem([entry.Path,entry.Bytes?.ToString("N0")??I18n.Get("Folder", "33029ba1208b")]));
        var text=new Label{Dock=DockStyle.Top,Height=52,Text=reviewed.Peer+" · "+reviewed.Minutes+(" " + I18n.Get("Minutes · Read only", "e8c11251b7a6"))};
        var yes=MainWindow.Button(I18n.Get("Release", "4bdc1659681c"),true);yes.DialogResult=DialogResult.Yes;
        var no=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));no.DialogResult=DialogResult.Cancel;
        var actions=Bar(no,yes);actions.Dock=DockStyle.Bottom;dialog.Controls.AddRange([list,text,actions]);dialog.CancelButton=no;
        if(dialog.ShowDialog(this)!=DialogResult.Yes||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        await engine.StartKdeSftpShare(draft with{Revision=reviewed.Revision,Confirm=true},lifetime.Token);
        if(!IsDisposed){DialogResult=DialogResult.Yes;Close();}
    }
}
