using MultiTunnelDL.Core;

internal sealed partial class MainWindow
{
    private void ShowMediaBridge()=>SettingsSection(I18n.Get("Media and indexers", "ab76d89f040d"));
}

internal sealed class MediaBridgeWindow : Form
{
    private readonly ComboBox target=new(){Width=112,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Target system", "6116ab5bb692")};
    private readonly ListView tasks=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,
        HideSelection=false,AccessibleName=I18n.Get("Queue and course", "f1abf9d2bc0b")};
    private readonly CheckBox past=new(){Text=I18n.Get("History", "5fd70311d1c0"),AutoSize=true,Checked=true};
    private readonly TextBox local=new(){PlaceholderText=I18n.Get("Local parent folder", "743028285342"),Width=203,AccessibleName=I18n.Get("Local parent folder", "743028285342")};
    private readonly TextBox remote=new(){PlaceholderText="/downloads",Width=148,AccessibleName=I18n.Get("Static folder at destination", "b84da6f87c0d")};
    private readonly Label info=new(){AutoSize=true,MaximumSize=new Size(810,0),UseMnemonic=false};
    private readonly Engine engine;
    internal MediaBridgeWindow(Engine engine)
    {
        this.engine=engine;
        ServicesWindow.Style(this,I18n.Get("Media and indexers", "ab76d89f040d"),new Size(867,468));
        FormBorderStyle=FormBorderStyle.Sizable;
        MinimumSize=new Size(530,390);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,Padding=new Padding(12)};
        Controls.Add(layout);
        for(int i=0;i<5;i++)layout.RowStyles.Add(new RowStyle(i==1?SizeType.Percent:SizeType.AutoSize,100));
        var top=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill};
        layout.Controls.Add(top,0,0);
        target.Items.AddRange(["sonarr","radarr","lidarr"]);
        var refresh=new Button{Text=I18n.Get("Show", "ccb27f03f03e"),AutoSize=true};
        top.Controls.AddRange([target,past,local,remote,refresh]);
        foreach(var cell in new[]{I18n.Get("Contract", "60c8820ffaf3"),"Status",I18n.Get("Category", "52f2a87a419c"),I18n.Get("Import test", "802395ab88d0"),I18n.Get("Path at the destination", "5faed79768bc")})tasks.Columns.Add(cell,cell=="Contract"?184:146);
        layout.Controls.Add(tasks,0,1);
        var bar=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill};
        layout.Controls.Add(bar,0,2);
        var verify=new Button{Text=I18n.Get("Check the import file …", "a7c4f2d3aeef"),AutoSize=true};
        bar.Controls.Add(verify);
        var services=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=260,DisplayMember="Name",AccessibleName=I18n.Get("Stored service", "a715097414bf")};
        services.Items.AddRange(engine.ListServices().Where(s=>s.Kind is "sonarr" or "radarr" or "newznab" or "torznab").ToArray());
        var probe=new Button{Text=I18n.Get("Check selected service …", "387473510c62"),AutoSize=true,Enabled=services.Items.Count>0};
        if(probe.Enabled)services.SelectedIndex=0;
        bar.Controls.AddRange([services,probe]);
        layout.Controls.Add(new Label{AutoSize=true,MaximumSize=new Size(810,0),
            Text=I18n.Get("The list shows native jobs. Optional path mappings are for display only. Select a file that has already been imported to confirm it. No automatic import, no deletion.", "132e9534f7c0")},0,3);
        layout.Controls.Add(info,0,4);
        target.Name="bridgeTarget";tasks.Name="bridgeJobs";local.Name="bridgeLocal";
        remote.Name="bridgeRemote";services.Name="bridgeService";
        DesktopAccess.Status(info,"bridgeStatus",I18n.Get("Media administration audit results", "57efb23221b4"));
        DesktopAccess.Dialog(this,layout,new Size(870,510),top,tasks,bar);
        target.SelectedIndexChanged+=(_,_)=>Reload();
        past.CheckedChanged+=(_,_)=>Reload();
        refresh.Click+=(_,_)=>Reload();
        target.SelectedIndex=0;
        probe.Click+=async (_,_)=>{
            if(services.SelectedItem is not ServiceView service)return;
            if(MessageBox.Show(this,(I18n.Get("Status or ability of", "5249b94991b1") + " ")+service.Name+(" " + I18n.Get("Now to call it?", "1149472d5424")),Text,MessageBoxButtons.YesNo,
                MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            probe.Enabled=false;
            try{
                var report=await engine.MediaServiceCheck(service.Name,CancellationToken.None);
                if(!IsDisposed)info.Text=service.Name+" · "+(report.Version??(string.Join(", ",report.Searches)+
                    $" · {report.Categories.Length} Categories · Standard {report.DefaultResults} · Maximum {report.MaxResults}"))+
                    (report.HasKey?(" " + I18n.Get("· Keys deposited", "fcb41ea91635")):(" " + I18n.Get("· Without a key", "81376843e882")));
            }
            catch(Exception ex){if(!IsDisposed)info.Text=I18n.Display(ex.Message);}
            finally{if(!IsDisposed)probe.Enabled=true;}
        };
        verify.Click+=async (_,_)=>{
            if(tasks.SelectedItems.Count!=1 || tasks.SelectedItems[0].Tag is not MediaBridgeRow row || row.Status!="finished")
            {info.Text=I18n.Get("Select a finished file from the history.", "b3975c74dcca");return;}
            using var dialog=new OpenFileDialog{Title=I18n.Get("Select an already imported file for verification", "baaaea0cc7a0")};
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            verify.Enabled=false;
            using var stop=new CancellationTokenSource();
            void Cancel(object? _,FormClosedEventArgs e)=>stop.Cancel();
            FormClosed+=Cancel;
            try{
                var receipt=await engine.ConfirmMediaImport(row.Id,new(row.Target,dialog.FileName,true),stop.Token);
                if(!IsDisposed){Reload();info.Text=$"{I18n.Get("Byte-like target file confirmed ·", "555980cb209c")} {receipt.Bytes:N0} {I18n.Get("Bytes · No deletion order.", "2829bc0a3618")}";}
            }
            catch(Exception ex){if(!IsDisposed)info.Text=I18n.Display(ex.Message);}
            finally{FormClosed-=Cancel;if(!IsDisposed)verify.Enabled=true;}
        };
    }

    private void Reload()
    {
        string? selected=tasks.SelectedItems.Count==1?tasks.SelectedItems[0].Name:null;
        tasks.BeginUpdate();
        try
        {
            tasks.Items.Clear();
            var items=engine.MediaBridge(new(target.Text,local.Text.Trim() is {Length:>0} l?l:null,remote.Text.Trim() is {Length:>0} r?r:null));
            var jobs=engine.Snapshot().Jobs.ToDictionary(j=>j.Id);
            foreach(var row in past.Checked?items.History:items.Queue)
            {
                if(!jobs.TryGetValue(row.Id,out var job))continue;
                var item=new ListViewItem([Engine.TaskName(job),job.Status,row.Category,
                    row.ImportStatus switch{"verified"=>I18n.Get("Confirmed", "61794f0a3e3a"),"recheck"=>I18n.Get("Check again", "7da626487f35"),_=>I18n.Get("Open", "64509e1af49c")},row.MappedFile??"–"])
                    {Tag=row,Name=row.Id};
                tasks.Items.Add(item);
                if(selected==row.Id)item.Selected=item.Focused=true;
            }
            info.Text=$"{items.Queue.Length} {I18n.Get("in the queue ·", "fbabb9ec895a")} {items.History.Length} {I18n.Get("Over time", "2e2d094d35d1")}";
        }
        catch(Exception error){info.Text=I18n.Display(error.Message);}
        finally{tasks.EndUpdate();}
    }
}
