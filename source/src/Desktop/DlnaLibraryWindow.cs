using MultiTunnelDL.Core;

internal sealed class DlnaLibraryWindow:Form
{
    private sealed record Selection(string? Id,string? Path,string Title,long Bytes);
    private readonly Engine engine;
    private readonly List<Selection> selected=[];
    private readonly TextBox name=new(){Text="MultiTunnelDL Medienbibliothek",Width=300,AccessibleName=I18n.Get("Display name of the media library", "bdd9cb2b41b0"),MaxLength=180};
    private readonly TextBox adapter=new(){Width=160,PlaceholderText="Private Adapter-IP",AccessibleName=I18n.Get("Local IPv4 address", "0b8de67adb69")};
    private readonly TextBox receiver=new(){Width=160,PlaceholderText=I18n.Get("Private Recipient IP", "cbd5a405a5cc"),AccessibleName=I18n.Get("IPv4 address of the media device", "32fe383f61a2")};
    private readonly NumericUpDown minutes=new(){Minimum=1,Maximum=240,Value=30,Width=75,AccessibleName=I18n.Get("Release time in minutes", "6833d37ca975")};
    private readonly CheckBox discovery=new(){Text=I18n.Get("Respond to SSDP device search of the receiver", "57df35df4136"),AutoSize=true};
    private readonly CheckBox transcode=new(){Text=I18n.Get("Additional Compatible Stream", "3c06f85b4e74"),AutoSize=true};
    private readonly CheckBox groups=new(){Text=I18n.Get("Group by media type", "af164cc9d951"),AutoSize=true};
    private readonly CheckBox metadata=new(){Text=I18n.Get("Sharing local media library data", "778bc814d40a"),AutoSize=true,Checked=true};
    private readonly CheckBox artwork=new(){Text=I18n.Get("Release Embedded Covers", "784a6e128388"),AutoSize=true,Checked=true};
    private readonly ComboBox height=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=90,AccessibleName=I18n.Get("Maximum streaming resolution", "1d849da1d96e")};
    private readonly NumericUpDown bitrate=new(){Minimum=500,Maximum=20000,Increment=500,Value=4500,Width=90,AccessibleName="Videobitrate in kbit/s"};
    private readonly ComboBox encoder=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=130,AccessibleName="Streamingencoder"};
    private readonly ListView files=new(){Dock=DockStyle.Fill,View=View.Details,MultiSelect=true,FullRowSelect=true,AccessibleName=I18n.Get("Media released", "b037644ae8b8")};
    private readonly Button start=MainWindow.Button(I18n.Get("Release the library …", "7d2bccdfe8d6"),true),stop=MainWindow.Button(I18n.Get("End of release", "5fe2681d3307"));
    private readonly Button change=MainWindow.Button(I18n.Get("Editing an active library …", "a9b606203a8b"));
    private readonly Button addFiles,addJobs,removeSelected;
    private readonly TextBox endpoint=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("DLNA information address", "61e00143c8e9")};
    private readonly Label status=new(){Dock=DockStyle.Fill,UseMnemonic=false,AutoEllipsis=true,AccessibleName=I18n.Get("Media Server Status", "c16e896ed005")};
    private readonly System.Windows.Forms.Timer timer=new(){Interval=500};
    private readonly CancellationTokenSource work=new();
    private bool busy;
    private string? active;
    private uint displayedUpdate;
    private string? displayedLibrary;

    internal DlnaLibraryWindow(Engine engine,IEnumerable<string>? items=null)
    {
        this.engine=engine;
        ServicesWindow.Style(this,I18n.Get("Release the DLNA Media Library", "964f5e9dc780"),new Size(920,560));
        MinimumSize=new Size(635,450);FormBorderStyle=FormBorderStyle.Sizable;
        var options=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=2,RowCount=5,Padding=new Padding(8)};
        options.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,160));options.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        ServicesWindow.Row(options,I18n.Get("Library", "70862cdee3da"),name,0);
        var addresses=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        addresses.Controls.AddRange([adapter,new Label{AutoSize=true,Text="→",Padding=new Padding(0,6,0,0)},receiver]);
        ServicesWindow.Row(options,I18n.Get("Private home network", "d5b56b7b326b"),addresses,1);
        var time=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        time.Controls.AddRange([minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true,Padding=new Padding(0,6,0,0)},discovery,groups,metadata,artwork]);
        ServicesWindow.Row(options,I18n.Get("Duration", "668cbe316167"),time,2);
        height.Items.AddRange(["480p","720p","1080p","2160p"]);height.SelectedIndex=2;
        encoder.Items.AddRange([I18n.Get("Automatic", "4c2a3993c15d"),"CPU","NVIDIA","Intel","AMD"]);encoder.SelectedIndex=0;
        var variants=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        var ffmpeg=MainWindow.Button(I18n.Get("FFmpeg set up …", "165c797ebfdf"));
        ffmpeg.Click+=(_,_)=>Safe(()=>{using var setup=new VideoSetupWindow(engine,1);setup.ShowDialog(this);});
        variants.Controls.AddRange([transcode,height,bitrate,new Label{Text="kbit/s",AutoSize=true},encoder,ffmpeg]);
        void Changed(){height.Enabled=bitrate.Enabled=encoder.Enabled=transcode.Checked;}
        transcode.CheckedChanged+=(_,_)=>Changed();Changed();
        ServicesWindow.Row(options,"Streaming",variants,3);ServicesWindow.Row(options,I18n.Get("Address", "79e5cf20de0b"),endpoint,4);
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=true,Padding=new Padding(8)};
        Button Add(string text,Action action)
        {var button=MainWindow.Button(text);button.Click+=(_,_)=>Safe(action);buttons.Controls.Add(button);return button;}
        addFiles=Add(I18n.Get("Add files …", "a71730265cd2"),ChooseFiles);
        addJobs=Add(I18n.Get("From download history …", "2d5c6a747ac5"),ChooseJobs);
        removeSelected=Add(I18n.Get("Remove selected", "6cf3c2bfc54c"),()=>
        {
            foreach(var item in files.SelectedItems.Cast<ListViewItem>().ToArray())if(item.Tag is Selection row)selected.Remove(row);
            RenderFiles();
        });
        buttons.Controls.AddRange([start,change,stop]);
        change.Click+=(_,_)=>Safe(()=>
        {
            if(active==null)return;
            using var dialog=new DlnaLibraryChangeWindow(engine,active);
            dialog.ShowDialog(this);RefreshStatus();
        });
        start.Click+=async (_,_)=>await Run(Start);
        stop.Click+=async (_,_)=>await Run(Stop);
        files.Columns.Add(I18n.Get("Title", "abcafc82daaf"),470);files.Columns.Add(I18n.Get("Size", "aedc3f80989a"),150);files.Columns.Add(I18n.Get("Origin", "514fce97d257"),160);
        var bottom=new Panel{Dock=DockStyle.Bottom,Height=42,Padding=new Padding(8)};bottom.Controls.Add(status);
        Controls.AddRange([files,bottom,buttons,options]);
        if(items!=null)AddJobs(items);
        RenderFiles();RefreshStatus();timer.Tick+=(_,_)=>RefreshStatus();timer.Start();
        FormClosing+=(_,_)=>work.Cancel();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();work.Dispose();};
    }
    private void Safe(Action action)
    {
        if(busy || LocalSessionGuard.Covered)return;
        try{action();}catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    private async Task Run(Func<Task> action)
    {
        if(busy || LocalSessionGuard.Covered)return;
        busy=true;start.Enabled=stop.Enabled=change.Enabled=false;
        try{await action();}
        catch(Exception error)when(error is not OutOfMemoryException)
        {if(!IsDisposed)status.Text=error is OperationCanceledException?I18n.Get("The process is terminated.", "5b1c073d8742"):error.Message;}
        finally{busy=false;if(!IsDisposed)RefreshStatus();}
    }
    private void RefreshStatus()
    {
        if(IsDisposed || busy || LocalSessionGuard.Covered)return;
        try
        {
            var state=engine.DlnaLibraryState();
            bool wasActive=active!=null;
            active=state.State=="active"?state.Id:null;
            start.Enabled=active==null;stop.Enabled=change.Enabled=active!=null;
            addFiles.Enabled=addJobs.Enabled=removeSelected.Enabled=active==null;
            name.Enabled=adapter.Enabled=receiver.Enabled=minutes.Enabled=discovery.Enabled=groups.Enabled=metadata.Enabled=artwork.Enabled=
                transcode.Enabled=active==null;
            height.Enabled=bitrate.Enabled=encoder.Enabled=active==null&&transcode.Checked;
            endpoint.Text=state.Description??"";
            if(active!=null)
            {
                if(displayedLibrary!=active||displayedUpdate!=state.UpdateId)
                {
                    var catalog=engine.DlnaLibraryCatalogCurrent();
                    files.BeginUpdate();
                    try
                    {
                        files.Items.Clear();
                        foreach(var item in catalog.Files)files.Items.Add(new ListViewItem([item.Name,TheaterMediaOptionsWindow.Bytes(item.Bytes),
                            item.Mime+(item.StreamingMime==null?"":" · "+item.StreamingMime)+(item.HasArtwork?" · Cover":"")]));
                    }
                    finally{files.EndUpdate();}
                    displayedLibrary=catalog.Id;displayedUpdate=catalog.UpdateId;
                }
                status.Text=state.Files+(" " + I18n.Get("Media ·", "95ee557209c1") + " ")+state.Receiver+" · "+state.Transferred.ToString("N0")+(" " + I18n.Get("Transfer bytes ·", "c5baacb876c4") + " ")+
                    "bis "+state.Until?.LocalDateTime.ToString("t")+
                    (state.Discovery=="unavailable"?(" " + I18n.Get("· Device search not available", "d74ee04b8cb9")):state.Discovery=="listening"?(" " + I18n.Get("· SSDP ready", "66d32b5c671d")):"")+
                    (state.Streaming is {} streaming?$" · {streaming.Active} Konvertierungen · {streaming.Encoder??"Ready"}"+(streaming.Issue==null?"":" · "+streaming.Issue):"");
            }
            else if(wasActive||displayedLibrary!=null)
            {displayedLibrary=null;displayedUpdate=0;RenderFiles();status.Text=I18n.Get("Media release ended.", "49390d7955de");}
        }
        catch(Exception error)when(error is not OutOfMemoryException){start.Enabled=stop.Enabled=change.Enabled=false;}
    }
    private void RenderFiles()
    {
        files.BeginUpdate();
        try
        {
            files.Items.Clear();
            foreach(var item in selected)files.Items.Add(new ListViewItem([item.Title,TheaterMediaOptionsWindow.Bytes(item.Bytes),
                item.Id==null?I18n.Get("Local file", "1f4c4343d60b"):I18n.Get("Download history", "5b1d5fe428af")]){Tag=item});
        }
        finally{files.EndUpdate();}
        status.Text=selected.Count+(" " + I18n.Get("Media selected.", "b9c5fd2a15b3"));
    }
    private void ChooseFiles()
    {
        using var picker=new OpenFileDialog{Multiselect=true,CheckFileExists=true,RestoreDirectory=true,Title=I18n.Get("Selecting Media", "97374beca261")};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        foreach(string path in picker.FileNames)
        {
            if(selected.Count>=32)break;
            if(!TheaterMediaFiles.Supported(path))continue;
            using var file=LocalShareFiles.Open(path);
            if(selected.Any(item=>string.Equals(item.Path,file.Name,StringComparison.OrdinalIgnoreCase)))continue;
            selected.Add(new(null,file.Name,Path.GetFileName(file.Name),file.Length));
        }
        RenderFiles();
    }
    private void AddJobs(IEnumerable<string> ids)
    {
        var snapshot=engine.Snapshot();
        foreach(string id in ids)
        {
            if(selected.Count>=32)break;
            if(selected.Any(item=>item.Id==id))continue;
            var item=snapshot.Jobs.FirstOrDefault(job=>job.Id==id && job.Status=="Finished");
            if(item==null || string.IsNullOrWhiteSpace(item.File) || !TheaterMediaFiles.Supported(item.File) || !File.Exists(item.File))continue;
            try
            {
                using var file=LocalShareFiles.Open(item.File);
                selected.Add(new(item.Id,null,Path.GetFileName(file.Name),file.Length));
            }
            catch(Exception error)when(error is IOException or FormatException or UnauthorizedAccessException){}
        }
    }
    private void ChooseJobs()
    {
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Selecting finished media", "6ac3593ed935"),new Size(660,480));
        var list=new ListView{Dock=DockStyle.Fill,CheckBoxes=true,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("Finished media", "f4905ac0c700")};
        list.Columns.Add(I18n.Get("File", "e9028a569297"),425);list.Columns.Add(I18n.Get("Size", "aedc3f80989a"),140);
        foreach(var item in engine.Snapshot().Jobs.Where(item=>item.Status=="Finished" && !string.IsNullOrWhiteSpace(item.File) && TheaterMediaFiles.Supported(item.File) && File.Exists(item.File)).Take(2000))
            list.Items.Add(new ListViewItem([Path.GetFileName(item.File),TheaterMediaOptionsWindow.Bytes(item.Bytes)]){Tag=item.Id});
        var add=MainWindow.Button(I18n.Get("Take over the selection", "09fed6d02fa8"),true);add.Dock=DockStyle.Bottom;add.DialogResult=DialogResult.OK;
        dialog.Controls.AddRange([list,add]);dialog.AcceptButton=add;
        if(dialog.ShowDialog(this)==DialogResult.OK)AddJobs(list.CheckedItems.Cast<ListViewItem>().Select(item=>(string)item.Tag!));
        RenderFiles();
    }
    private async Task Start()
    {
        var streaming=new DlnaStreamingOptions(transcode.Checked,new[]{480,720,1080,2160}[height.SelectedIndex],(int)bitrate.Value,
            new[]{"auto","software","nvenc","qsv","amf"}[encoder.SelectedIndex]);
        var request=new DlnaLibraryRequest(name.Text,adapter.Text.Trim(),receiver.Text.Trim(),selected.Select(item=>item.Id).OfType<string>().ToArray(),
            selected.Select(item=>item.Path).OfType<string>().ToArray(),(int)minutes.Value,discovery.Checked,Streaming:streaming,GroupByType:groups.Checked,
            IncludeMetadata:metadata.Checked,IncludeArtwork:artwork.Checked);
        var review=engine.PreviewDlnaLibrary(request);
        if(MessageBox.Show(this,$"{review.Files.Length} {I18n.Get("Media for", "6234ea3b39f7")} {review.Receiver} {I18n.Get("Over", "b51c85417044")} {review.Adapter} {I18n.Get("For", "cd23c4c603b3")} {review.Minutes} Release minutes?\r\n"+
            (review.IncludeMetadata?(I18n.Get("Local media library data is offered.", "98320050ba57") + "\r\n"):"")+
            (review.IncludeArtwork?(I18n.Get("Embedded local JPEG/PNG covers are offered.", "d0bdba0183f0") + "\r\n"):"")+"\r\n"+
            string.Join("\r\n",review.Files.Select(file=>file.Name+" · "+file.Mime+
                (file.StreamingMime==null?"":" · Stream "+file.StreamingMime))),"Private DLNA library",MessageBoxButtons.YesNo,
            MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        var state=await engine.StartDlnaLibrary(request with{Revision=review.Revision,Confirm=true},work.Token);
        if(IsDisposed)return;
        active=state.Id;endpoint.Text=state.Description??"";status.Text=I18n.Get("Media library released for the selected recipient.", "608af33cd495");
    }
    private async Task Stop()
    {
        if(active==null)return;
        if(!await engine.StopDlnaLibrary(new(active,true),work.Token))return;
        if(IsDisposed)return;
        active=null;endpoint.Clear();status.Text=I18n.Get("Media release ended.", "49390d7955de");
    }
}
