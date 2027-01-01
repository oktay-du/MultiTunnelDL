using MultiTunnelDL.Core;

internal sealed class DeviceShareDiagnosticsWindow:Form
{
    private readonly Engine engine;
    private readonly ComboBox filter=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=160,AccessibleName=I18n.Get("Filtering the release status", "3d79df9a2204")};
    private readonly TextBox search=new(){Width=235,PlaceholderText=I18n.Get("Protocol, device or adapter", "aeb76f6aeae8"),AccessibleName=I18n.Get("Search for device releases", "9d8127e69930")};
    private readonly ListView sessions=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("Joint connection diagnosis", "272bbe403ded")};
    private readonly ListView changes=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("Observed status changes", "f81b8e1b9f5e")};
    private readonly TextBox detail=new(){Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,AccessibleName="Verbindungsdetails"};
    private readonly Label status=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Diagnostic status", "229f81377764")};
    private readonly CheckBox follow=new(){Text=I18n.Get("Automatically update", "a5bdd8f9837b"),Checked=true,AutoSize=true};
    private readonly System.Windows.Forms.Timer timer=new(){Interval=1000};
    private DeviceShareDiagnosticSnapshot? snapshot;
    private bool refreshing;

    internal DeviceShareDiagnosticsWindow(Engine engine)
    {
        this.engine=engine;ServicesWindow.Style(this,I18n.Get("Device releases · Connection diagnosis", "5c5cc88961a6"),new Size(1120,690));
        MinimumSize=new Size(740,460);FormBorderStyle=FormBorderStyle.Sizable;
        filter.Items.AddRange([I18n.Get("All meetings", "20ba25ea2e80"),I18n.Get("Active sessions", "7b5e34806189"),I18n.Get("Waiting for release", "5917f75b9fb9"),I18n.Get("Errors and cancellations", "6414fea0527a"),I18n.Get("Closed sessions", "a362be3e5a78")]);filter.SelectedIndex=1;
        var refresh=MainWindow.Button(I18n.Get("Refresh", "96bf0098166f"));var copy=MainWindow.Button(I18n.Get("Copying details", "26d806d5de36"));var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.DialogResult=DialogResult.Cancel;
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(10)};
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(Bar(filter,search,refresh,follow),0,0);
        var tabs=new TabControl{Dock=DockStyle.Fill,AccessibleName=I18n.Get("Sessions and Observed Changes of Status", "10a6f0b347cc")};
        var current=new TabPage(I18n.Get("Meetings", "024d47abf2a0"));var history=new TabPage("Statuswechsel");
        var split=new SplitContainer{Dock=DockStyle.Fill,Orientation=Orientation.Horizontal,Size=new Size(1000,500),SplitterDistance=310};
        split.Panel1.Controls.Add(sessions);split.Panel2.Controls.Add(detail);current.Controls.Add(split);
        history.Controls.Add(changes);tabs.TabPages.AddRange([current,history]);layout.Controls.Add(tabs,0,1);
        layout.Controls.Add(status,0,2);layout.Controls.Add(Bar(copy,close),0,3);Controls.Add(layout);CancelButton=close;
        foreach(var column in new (string,int)[]{(I18n.Get("Protocol", "9c8cc5cff19d"),160),(I18n.Get("Process", "49f323add8fd"),95),(I18n.Get("Step", "41b8e19043ca"),150),("Transport",145),(I18n.Get("Peer", "6d1e0765218a"),135),(I18n.Get("Progress", "abfc3f29bb60"),170),("Adapter",145)})
            sessions.Columns.Add(column.Item1,column.Item2);
        foreach(var column in new (string,int)[]{(I18n.Get("Observed", "e30aec34ad48"),155),(I18n.Get("Protocol", "9c8cc5cff19d"),155),(I18n.Get("Process", "49f323add8fd"),100),(I18n.Get("Step", "41b8e19043ca"),140),("Transport",170),("Diagnose",300)})
            changes.Columns.Add(column.Item1,column.Item2);
        sessions.SelectedIndexChanged+=(_,_)=>ShowDetails();
        filter.SelectedIndexChanged+=(_,_)=>Render();search.TextChanged+=(_,_)=>Render();
        refresh.Click+=(_,_)=>RefreshSnapshot();
        copy.Click+=(_,_)=>{if(!LocalUsers.Locked&&!LocalSessionGuard.Covered&&detail.TextLength>0)Clipboard.SetText(detail.Text);};
        timer.Tick+=(_,_)=>{if(follow.Checked)RefreshSnapshot();};timer.Start();
        FormClosed+=(_,_)=>timer.Dispose();RefreshSnapshot();
    }
    private static FlowLayoutPanel Bar(params Control[] controls)
    {var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};panel.Controls.AddRange(controls);return panel;}
    private static string Stage(string value)=>value switch
    {
        "ready"=>"Ready","ended"=>"Ended","incomplete"=>"Incomplete","finished"=>"Finished","preparing"=>I18n.Get("Preparation", "64dfc21ad065"),
        "discovery"=>I18n.Get("Equipment connection", "826f0cae6cd3"),"authentication"=>I18n.Get("Registration/Coupling", "1ebc7d1976c9"),"approval"=>I18n.Get("Pending release", "4d5874ef5331"),"recovery"=>"Transportwechsel",
        "connection"=>I18n.Get("Connecting devices", "27930156a93c"),"verification"=>I18n.Get("Check", "a1ca13575987"),"transfer"=>I18n.Get("Transfers", "e3a6d154c0ba"),"available"=>I18n.Get("Related", "0338189c985e"),_=>"Status"
    };
    private static string Operation(string value)=>value switch
    {
        "send"=>I18n.Get("Send", "079bef4e232f"),"receive"=>I18n.Get("Receiving", "8e6e9ad4d24a"),"upload"=>"Upload","download"=>"Download","share"=>I18n.Get("Share", "3c540fe0d6fe"),
        "link"=>I18n.Get("Connection", "036781f17340"),"pairing"=>I18n.Get("Coupling", "ad531354d43b"),"session"=>I18n.Get("Meeting", "8573223f76fc"),"mirror"=>I18n.Get("Mirrors", "968bb36550c6"),"library"=>I18n.Get("Library", "70862cdee3da"),
        "sync"=>I18n.Get("Reconciliation", "440004f1b0a3"),"clipboard"=>I18n.Get("Clipboard", "99a88a344519"),"camera"=>I18n.Get("Camera", "32edeecd77ac"),"projection"=>I18n.Get("Projection", "5e541cb5d392"),
        "sftp-client"=>I18n.Get("Device files", "955ae46ee300"),"sftp-share"=>"Dateifreigabe",_=>value
    };
    private static string Key(DeviceShareDiagnostic value)=>value.Protocol+"/"+value.Operation+"/"+value.Session;
    private bool Matches(DeviceShareDiagnostic value)
    {
        if(filter.SelectedIndex==1&&!value.Active||filter.SelectedIndex==2&&value.Stage is not ("approval" or "authentication")||
            filter.SelectedIndex==3&&value.Stage!="incomplete"&&value.State!="cancelled"||filter.SelectedIndex==4&&value.Active)return false;
        string query=search.Text.Trim();
        return query.Length==0||new[]{value.Protocol,value.Operation,value.Peer,value.Adapter,value.LocalAddress,value.Transport,value.Issue}
            .Any(field=>field?.Contains(query,StringComparison.CurrentCultureIgnoreCase)==true);
    }
    private void RefreshSnapshot()
    {
        if(refreshing||IsDisposed)return;
        if(LocalUsers.Locked||LocalSessionGuard.Covered){snapshot=null;sessions.Items.Clear();changes.Items.Clear();detail.Clear();return;}
        refreshing=true;
        try{snapshot=engine.DeviceShareDiagnostics();Render();}
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
        finally{refreshing=false;}
    }
    private void Render()
    {
        if(snapshot==null||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        string? chosen=(sessions.SelectedItems.Cast<ListViewItem>().FirstOrDefault()?.Tag as DeviceShareDiagnostic) is {} row?Key(row):null;
        var visible=snapshot.Sessions.Where(Matches).ToArray();
        var recent=snapshot.Changes.Where(value=>search.Text.Trim().Length==0||value.Protocol.Contains(search.Text.Trim(),StringComparison.OrdinalIgnoreCase)||
            value.Peer?.Contains(search.Text.Trim(),StringComparison.OrdinalIgnoreCase)==true).ToArray();
        sessions.BeginUpdate();changes.BeginUpdate();
        try
        {
            bool same=sessions.Items.Cast<ListViewItem>().Select(item=>Key((DeviceShareDiagnostic)item.Tag!)).SequenceEqual(visible.Select(Key));
            if(!same)sessions.Items.Clear();
            for(int index=0;index<visible.Length;index++)
            {
                var item=visible[index];
                string bytes=item.TotalBytes is >0?TheaterMediaOptionsWindow.Bytes(item.Bytes)+" / "+TheaterMediaOptionsWindow.Bytes(item.TotalBytes.Value):
                    item.Bytes>0?TheaterMediaOptionsWindow.Bytes(item.Bytes):"";
                string[] values=[item.Protocol,Operation(item.Operation),Stage(item.Stage),item.Transport??"",item.Peer??"",bytes,item.Adapter??item.LocalAddress??""];
                if(same)
                {
                    var entry=sessions.Items[index];entry.Tag=item;
                    for(int column=0;column<values.Length;column++)if(entry.SubItems[column].Text!=values[column])entry.SubItems[column].Text=values[column];
                }
                else
                {
                    var entry=new ListViewItem(values){Tag=item};sessions.Items.Add(entry);if(Key(item)==chosen)entry.Selected=true;
                }
            }
            if(!changes.Items.Cast<ListViewItem>().Select(item=>item.Tag as DeviceShareTransition).SequenceEqual(recent))
            {
                changes.Items.Clear();
                foreach(var item in recent)
                    changes.Items.Add(new ListViewItem([item.Observed.LocalDateTime.ToString("g"),item.Protocol,Operation(item.Operation),Stage(item.Stage),
                        item.Transport??"",item.Issue??""]){Tag=item});
            }
            if(sessions.SelectedItems.Count==0&&sessions.Items.Count>0)sessions.Items[0].Selected=true;
        }
        finally{sessions.EndUpdate();changes.EndUpdate();}
        status.Text=snapshot.Sessions.Count(item=>item.Active)+(" " + I18n.Get("Active sessions · Updated", "2991d8ebdcbd") + " ")+snapshot.Observed.LocalDateTime.ToString("T");
        ShowDetails();
    }
    private void ShowDetails()
    {
        if(sessions.SelectedItems.Cast<ListViewItem>().FirstOrDefault()?.Tag is not DeviceShareDiagnostic item){detail.Clear();return;}
        var lines=new List<string>{item.Protocol+" · "+Operation(item.Operation)+" · "+Stage(item.Stage),"Status: "+item.State};
        void Field(string title,string? value){if(!string.IsNullOrWhiteSpace(value))lines.Add(title+": "+value);}
        Field("Transport",item.Transport);Field("Adapter",item.Adapter);Field(I18n.Get("Local address", "c3f3ab28514d"),item.LocalAddress);Field(I18n.Get("Peer", "6d1e0765218a"),item.Peer);
        Field("Port",item.Port?.ToString());Field(I18n.Get("Security", "4474c7526089"),item.Security);Field(I18n.Get("Transfers", "e3a6d154c0ba"),TheaterMediaOptionsWindow.Bytes(item.Bytes));
        if(item.TotalBytes.HasValue)Field(I18n.Get("Total", "a36bce47fdac"),TheaterMediaOptionsWindow.Bytes(item.TotalBytes.Value));
        if(item.TotalFiles.HasValue)Field(I18n.Get("Files", "09cce161bf4c"),item.Completed+"/"+item.TotalFiles.Value);
        Field(I18n.Get("Re-connections", "1240d1ede0c5"),item.Reconnects.ToString());Field(I18n.Get("Measurement values", "cb13ea105cb2"),item.Evidence);Field("Diagnose",item.Issue);Field(I18n.Get("Next action", "65dae6b1ed72"),item.NextAction);
        string text=string.Join("\r\n",lines);
        if(detail.Text!=text)detail.Text=text;
    }
}
