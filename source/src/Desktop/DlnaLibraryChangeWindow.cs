using MultiTunnelDL.Core;

internal sealed class DlnaLibraryChangeWindow:Form
{
    private sealed record Selection(string? Id,string? Path,string Name,long Bytes);
    private readonly Engine engine;
    private readonly string id;
    private readonly List<Selection> additions=[];
    private readonly ListView current=new(){Dock=DockStyle.Fill,View=View.Details,CheckBoxes=true,FullRowSelect=true,
        AccessibleName=I18n.Get("Active media, ticks to remove", "5255834fa6df")};
    private readonly ListView added=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=true,
        AccessibleName=I18n.Get("New media to be released", "67990638c9d5")};
    private readonly Button apply=MainWindow.Button(I18n.Get("Check the change …", "e2dc8f9b29af"),true);
    private readonly Label status=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Media Library Change Status", "fb62a483e4a1")};
    private readonly CancellationTokenSource lifetime=new();
    private bool busy;

    internal DlnaLibraryChangeWindow(Engine engine,string id)
    {
        this.engine=engine;this.id=id;
        ServicesWindow.Style(this,I18n.Get("Editing an active DLNA library", "dfc7af1fb5b0"),new Size(960,650));
        MinimumSize=new Size(680,440);
        current.Columns.Add(I18n.Get("Title", "abcafc82daaf"),390);current.Columns.Add("Medientyp",180);current.Columns.Add(I18n.Get("Size", "aedc3f80989a"),110);
        added.Columns.Add(I18n.Get("Title", "abcafc82daaf"),390);added.Columns.Add(I18n.Get("Origin", "514fce97d257"),180);added.Columns.Add(I18n.Get("Size", "aedc3f80989a"),110);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,Padding=new Padding(10)};
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.Percent,50));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.Percent,50));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(new Label{Text=I18n.Get("Hook active media for removal", "aefabe9d6da8"),AutoSize=true},0,0);
        layout.Controls.Add(current,0,1);
        var tools=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        Button AddButton(string caption,Action action)
        {var button=MainWindow.Button(caption);button.Click+=(_,_)=>Safe(action);tools.Controls.Add(button);return button;}
        AddButton(I18n.Get("Add files …", "a71730265cd2"),ChooseFiles);AddButton(I18n.Get("From download history …", "2d5c6a747ac5"),ChooseJobs);
        AddButton(I18n.Get("Remove selected", "6cf3c2bfc54c"),RemoveAdditions);
        layout.Controls.Add(tools,0,2);layout.Controls.Add(added,0,3);
        var bottom=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.DialogResult=DialogResult.Cancel;
        bottom.Controls.AddRange([apply,close,status]);layout.Controls.Add(bottom,0,4);
        Controls.Add(layout);AcceptButton=apply;CancelButton=close;
        apply.Click+=async(_,_)=>await Apply();
        added.KeyDown+=(_,e)=>{if(e.KeyCode==Keys.Delete){e.SuppressKeyPress=true;Safe(RemoveAdditions);}};
        current.ItemChecked+=(_,_)=>RefreshCount();
        FormClosing+=(_,_)=>lifetime.Cancel();
        FormClosed+=(_,_)=>lifetime.Dispose();
        LoadCatalog();
    }
    private bool Unlocked()=>!LocalSessionGuard.Covered&&!LocalUsers.Locked;
    private void Safe(Action action)
    {
        if(busy||!Unlocked())return;
        try{action();}catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    private void LoadCatalog()
    {
        var catalog=engine.DlnaLibraryCatalogCurrent();
        if(catalog.Id!=id)throw new IOException(I18n.Get("The selected media library has been terminated.", "904569b0b963"));
        string[] checkedIds=current.CheckedItems.Cast<ListViewItem>().Select(item=>item.Tag as string).OfType<string>().ToArray();
        current.BeginUpdate();
        try
        {
            current.Items.Clear();
            foreach(var file in catalog.Files)current.Items.Add(new ListViewItem([file.Name,file.Mime,
                TheaterMediaOptionsWindow.Bytes(file.Bytes)]){Tag=file.Id,Checked=checkedIds.Contains(file.Id,StringComparer.Ordinal)});
        }
        finally{current.EndUpdate();}
        RefreshCount();
    }
    private void RefreshCount()
    {
        if(IsDisposed)return;
        int count=current.Items.Count-current.CheckedItems.Count+additions.Count;
        apply.Enabled=!busy&&count<=32&&(current.CheckedItems.Count>0||additions.Count>0);
        status.Text=(I18n.Get("After amendment", "2c1b8da7e136") + " ")+count+(" " + I18n.Get("of a maximum of 32 media.", "5b730cf03ff2"));
    }
    private void RenderAdditions()
    {
        added.BeginUpdate();
        try
        {
            added.Items.Clear();
            foreach(var item in additions)added.Items.Add(new ListViewItem([item.Name,item.Id==null?I18n.Get("Local file", "1f4c4343d60b"):I18n.Get("Download history", "5b1d5fe428af"),
                TheaterMediaOptionsWindow.Bytes(item.Bytes)]){Tag=item});
        }
        finally{added.EndUpdate();}
        RefreshCount();
    }
    private void ChooseFiles()
    {
        using var picker=new OpenFileDialog{Multiselect=true,CheckFileExists=true,Title=I18n.Get("Select additional media", "a6341e3fb951")};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        foreach(string path in picker.FileNames)
        {
            if(additions.Count>=32)break;
            if(!TheaterMediaFiles.Supported(path))continue;
            using var file=LocalShareFiles.Open(path);
            if(additions.Any(item=>string.Equals(item.Path,file.Name,StringComparison.OrdinalIgnoreCase)))continue;
            additions.Add(new(null,file.Name,Path.GetFileName(file.Name),file.Length));
        }
        RenderAdditions();
    }
    private void ChooseJobs()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Selecting finished media", "6ac3593ed935"),new Size(660,470));
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,CheckBoxes=true,FullRowSelect=true,AccessibleName=I18n.Get("Finished media", "f4905ac0c700")};
        list.Columns.Add(I18n.Get("Title", "abcafc82daaf"),430);list.Columns.Add(I18n.Get("Size", "aedc3f80989a"),130);
        var jobs=engine.Snapshot().Jobs.Where(item=>item.Status=="Finished"&&!string.IsNullOrWhiteSpace(item.File)&&
            TheaterMediaFiles.Supported(item.File)&&File.Exists(item.File)).Take(2000).ToArray();
        foreach(var item in jobs)list.Items.Add(new ListViewItem([Path.GetFileName(item.File),TheaterMediaOptionsWindow.Bytes(item.Bytes)]){Tag=item.Id});
        var choose=MainWindow.Button(I18n.Get("Take over the selection", "09fed6d02fa8"),true);choose.Dock=DockStyle.Bottom;choose.DialogResult=DialogResult.OK;
        dialog.Controls.AddRange([list,choose]);dialog.AcceptButton=choose;
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        foreach(string jobId in list.CheckedItems.Cast<ListViewItem>().Select(item=>(string)item.Tag!))
        {
            if(additions.Count>=32)break;
            var job=jobs.FirstOrDefault(item=>item.Id==jobId);
            if(job==null||additions.Any(item=>item.Id==jobId))continue;
            using var file=LocalShareFiles.Open(job.File!);additions.Add(new(jobId,null,Path.GetFileName(file.Name),file.Length));
        }
        RenderAdditions();
    }
    private void RemoveAdditions()
    {
        foreach(var entry in added.SelectedItems.Cast<ListViewItem>().ToArray())
            if(entry.Tag is Selection item)additions.Remove(item);
        RenderAdditions();
    }
    private async Task Apply()
    {
        if(busy||!Unlocked())return;
        busy=true;apply.Enabled=false;string? issue=null;
        try
        {
            var request=new DlnaLibraryChangeRequest(id,additions.Select(item=>item.Id).OfType<string>().ToArray(),
                additions.Select(item=>item.Path).OfType<string>().ToArray(),
                current.CheckedItems.Cast<ListViewItem>().Select(item=>(string)item.Tag!).ToArray());
            var review=engine.PreviewDlnaLibraryChange(request);
            string addedText=string.Join(Environment.NewLine,review.Add.Select(item=>"+ "+item.Name));
            string removedText=string.Join(Environment.NewLine,review.Remove.Select(item=>"− "+item.Name));
            if(MessageBox.Show(this,I18n.Get("Update the active library? Removed media are also revoked when it is still playing.", "c94c550711c5")+
                Environment.NewLine+Environment.NewLine+addedText+Environment.NewLine+removedText+
                Environment.NewLine+Environment.NewLine+"Subsequently "+review.Result.Length+" Media released.","DLNA library",
                MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return;
            await engine.ApplyDlnaLibraryChange(request with{Confirm=true,Revision=review.Revision},lifetime.Token);
            if(!IsDisposed){DialogResult=DialogResult.OK;Close();}
        }
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            if(!IsDisposed)
            {
                try{LoadCatalog();}catch(IOException){}
                issue=error is OperationCanceledException?I18n.Get("Change ended.", "3f098d6f80ce"):error.Message;
            }
        }
        finally{busy=false;if(!IsDisposed){RefreshCount();if(issue!=null)status.Text=issue;}}
    }
}
