using MultiTunnelDL.Core;

internal sealed class PrivateFileDiscoveryWindow:Form
{
    private sealed record AdapterEntry(LocalLinkAdapter Adapter)
    {public override string ToString()=>Adapter.Name+" · "+Adapter.Address;}
    private sealed record ProtocolEntry(string Kind,string Name)
    {public override string ToString()=>Name;}
    private readonly Engine engine;
    private readonly string[] selected;
    private readonly ComboBox adapters=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=315,AccessibleName=I18n.Get("File service recognition adapter", "6df3c0b424c1")};
    private readonly ComboBox protocols=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=145,AccessibleName="Dateidienstprotokoll"};
    private readonly NumericUpDown seconds=new(){Minimum=3,Maximum=15,Value=8,Width=66,AccessibleName=I18n.Get("Duration of device detection in seconds", "a1ef10606dc4")};
    private readonly ListView results=new(){View=View.Details,Dock=DockStyle.Fill,FullRowSelect=true,MultiSelect=false,AccessibleName=I18n.Get("File services discovered", "ae93b6f63dfe")};
    private readonly Button run=MainWindow.Button(I18n.Get("Recognition …", "5c0efb22c984"),true),cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20")),open=MainWindow.Button(I18n.Get("Preparing a profile …", "f1357e6234f6"),true),
        copy=MainWindow.Button(I18n.Get("Copy address", "c93285e47693"));
    private readonly Label status=new(){AutoSize=true,AccessibleName=I18n.Get("Device detection status", "dc01bb723ae1")};
    private readonly CancellationTokenSource lifetime=new();
    private CancellationTokenSource? scan;
    internal PrivateFileDiscoveryWindow(Engine engine,IEnumerable<string>? selected=null,string? kind=null,LocalLinkAdapter? adapter=null)
    {
        this.engine=engine;this.selected=(selected??[]).ToArray();
        ServicesWindow.Style(this,I18n.Get("Home file services", "4392e6f519be"),new Size(960,520));MinimumSize=new Size(655,365);
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(10)};
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));grid.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        foreach(var item in Engine.DeviceLinkAdapters())adapters.Items.Add(new AdapterEntry(item));
        if(adapters.Items.Count>0)adapters.SelectedIndex=0;
        if(adapter!=null)for(int i=0;i<adapters.Items.Count;i++)if(adapters.Items[i] is AdapterEntry entry&&entry.Adapter.Id==adapter.Id&&
            entry.Adapter.Address==adapter.Address){adapters.SelectedIndex=i;break;}
        foreach(var (id,label) in new[]{("smb","SMB"),("nfs","NFS"),("webdav","WebDAV"),("sftp","SFTP / SSH"),("ftp","FTP / FTPS"),("syncthing","Syncthing")})
        {int index=protocols.Items.Add(new ProtocolEntry(id,label));if(id==kind)protocols.SelectedIndex=index;}
        protocols.SelectedIndexChanged+=(_,_)=>SetDuration();if(protocols.SelectedIndex<0)protocols.SelectedIndex=0;SetDuration();
        grid.Controls.Add(Bar(adapters,protocols,seconds,new Label{Text=I18n.Get("Secondary", "137b664ad5fb"),AutoSize=true},run,cancel),0,0);
        results.Columns.Add("Name",205);results.Columns.Add(I18n.Get("Protocol", "9c8cc5cff19d"),100);results.Columns.Add(I18n.Get("IP address", "9654ff3be5be"),160);
        results.Columns.Add("Port",75);results.Columns.Add(I18n.Get("Service / Device ID", "81dd334566e2"),295);
        grid.Controls.Add(results,0,1);grid.Controls.Add(Bar(open,copy),0,2);grid.Controls.Add(status,0,3);Controls.Add(grid);
        run.Click+=async(_,_)=>await Discover();cancel.Click+=(_,_)=>scan?.Cancel();open.Click+=(_,_)=>Open();copy.Click+=(_,_)=>CopyAddress();
        results.SelectedIndexChanged+=(_,_)=>RefreshActions();results.DoubleClick+=(_,_)=>Open();
        FormClosed+=(_,_)=>{lifetime.Cancel();lifetime.Dispose();};RefreshActions();
    }
    private static FlowLayoutPanel Bar(params Control[] controls)
    {var bar=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,WrapContents=true};bar.Controls.AddRange(controls);return bar;}
    private void SetDuration()
    {
        bool sync=(protocols.SelectedItem as ProtocolEntry)?.Kind=="syncthing";
        seconds.Maximum=sync?90:15;seconds.Value=sync?65:8;
    }
    private PrivateMediaDiscovered? Selected()=>results.SelectedItems.Count==1?results.SelectedItems[0].Tag as PrivateMediaDiscovered:null;
    private void RefreshActions()
    {
        if(IsDisposed)return;bool active=scan!=null;
        adapters.Enabled=protocols.Enabled=seconds.Enabled=run.Enabled=!active;cancel.Enabled=active;
        var item=Selected();copy.Enabled=!active&&item!=null;
        open.Enabled=!active&&item!=null&&!(item.Kind=="webdav"&&item.Service=="_webdav._tcp.local");
    }
    private async Task Discover()
    {
        if(scan!=null||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        var adapter=(adapters.SelectedItem as AdapterEntry)?.Adapter;
        var protocol=protocols.SelectedItem as ProtocolEntry;
        if(adapter==null||protocol==null)return;
        if(MessageBox.Show(this,protocol.Name+(" " + I18n.Get("Over", "b51c85417044") + " ")+adapter.Name+(" " + I18n.Get("Recognizing in the local network?", "8809821c63a2")),
            "Device recognition",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return;
        using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);scan=cancellation;results.Items.Clear();
        status.Text=protocol.Kind=="syncthing"?I18n.Get("Wait for Syncthing announcements …", "a770cf5120e7"):I18n.Get("Wait for answers …", "2731b86799e6");RefreshActions();
        try
        {
            var found=await engine.DiscoverPrivateFiles(new(adapter.Address,protocol.Kind,(int)seconds.Value,adapter.Id,true),cancellation.Token);
            if(IsDisposed)return;
            foreach(var item in found)
            {
                var row=new ListViewItem([item.Name,item.Kind,item.Peer,item.Port.ToString(),item.DeviceId??item.Service]){Tag=item};
                results.Items.Add(row);
            }
            status.Text=found.Length+(" " + I18n.Get("Service announcements · Confirm opposite before connection", "7955e9e45c21"));
        }
        catch(OperationCanceledException){if(!IsDisposed)status.Text=I18n.Get("Detection of the device", "5904f327290b");}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
        finally{scan=null;if(!IsDisposed)RefreshActions();}
    }
    private void Open()
    {
        if(scan!=null||LocalUsers.Locked||LocalSessionGuard.Covered||Selected() is not {} item||!open.Enabled)return;
        var endpoint=new WindowsDirectEndpoint(item.Adapter,item.AdapterId,item.Peer);
        using Form? dialog=item.Kind switch
        {
            "smb"=>new SmbWindow(engine,selected,endpoint,item),
            "nfs"=>new NfsWindow(engine,selected,endpoint,item),
            "webdav"=>new WebDavWindow(engine,selected,endpoint,item),
            "sftp"=>new SshFileWindow(engine,selected,endpoint,item),
            "ftp"=>new PrivateFtpWindow(engine,selected,endpoint,item),
            "syncthing"=>new SyncthingWindow(engine,selected,endpoint,item),
            _=>null
        };
        dialog?.ShowDialog(this);
    }
    private void CopyAddress()
    {
        if(scan!=null||LocalUsers.Locked||LocalSessionGuard.Covered||Selected() is not {} item)return;
        string host=item.Peer.Contains(':')?"["+item.Peer+"]":item.Peer;
        string scheme=item.Kind switch{"syncthing"=>"tcp","webdav"=>item.Service=="_webdavs._tcp.local"?"https":"http",
            "ftp"=>item.Mode=="explicit"?"ftps":item.Mode=="implicit"||item.Service=="_ftps._tcp.local"?"ftpsi":"ftp",_=>item.Kind};
        Clipboard.SetText(scheme+"://"+host+":"+item.Port+(item.Path??""));
    }
}
