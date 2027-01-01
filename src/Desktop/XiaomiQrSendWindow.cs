using MultiTunnelDL.Core;

internal sealed class XiaomiQrSendWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Adapter)
    {public override string ToString()=>Adapter.Name+" · "+Adapter.Address;}
    private sealed record GroupChoice(PrivateWifiCard Adapter)
    {public override string ToString()=>Adapter.Name+" · "+Adapter.Address;}
    private sealed record Selection(string Value,bool Job,string Name)
    {public override string ToString()=>Name;}
    private readonly Engine engine;
    private readonly List<Selection> selected=[];
    private readonly ComboBox adapters=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=290,AccessibleName=I18n.Get("Local ShareMe adapter", "c89666f5ee71")};
    private readonly ComboBox groupAdapters=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=290,AccessibleName=I18n.Get("Separate WLAN group adapter", "654168364e40")};
    private readonly TextBox peer=new(){Width=150,PlaceholderText=I18n.Get("Recipient IP", "f5dfe7534c72"),AccessibleName=I18n.Get("ShareMe recipients", "ea84d1abc077")};
    private readonly NumericUpDown port=new(){Minimum=1,Maximum=65535,Value=38181,Width=90,AccessibleName=I18n.Get("ShareMe receiver port", "ad2127202952")};
    private readonly TextBox name=new(){Width=170,Text="MultiTunnelDL",MaxLength=60,AccessibleName=I18n.Get("Own device name", "dac1716101db")};
    private readonly CheckBox legacy=new(){Text=I18n.Get("Release older ShareMe QR mode", "baab1c16c3a8"),AutoSize=true};
    private readonly CheckBox group=new(){Text=I18n.Get("Connecting Temporary WLAN Group", "26ce8bc52907"),AutoSize=true};
    private readonly Label qrStatus=new(){Dock=DockStyle.Fill,AutoSize=true,AccessibleName=I18n.Get("Read QR offer", "d35619d274cf")};
    private readonly ListBox files=new(){Dock=DockStyle.Fill,SelectionMode=SelectionMode.MultiExtended,AccessibleName=I18n.Get("ShareMe files", "b2dc9b072d1d")};
    private readonly Label status=new(){Dock=DockStyle.Fill,AutoSize=true,AccessibleName=I18n.Get("ShareMe send status", "e878fdb34d3b")};
    private readonly ProgressBar progress=new(){Dock=DockStyle.Fill,Maximum=1000,AccessibleName=I18n.Get("ShareMe progress", "8dcd324e2301")};
    private readonly Button start=MainWindow.Button(I18n.Get("Send …", "fcc2a19a906f"),true),cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20")),import=MainWindow.Button(I18n.Get("Insert QR content …", "59e85dd791bd"));
    private readonly System.Windows.Forms.Timer timer=new(){Interval=400};
    private XiaomiQrRemoteOffer? qr;
    internal XiaomiQrSendWindow(Engine engine,IEnumerable<string>? jobs=null)
    {
        this.engine=engine;
        ServicesWindow.Style(this,I18n.Get("Xiaomi ShareMe · Send files", "d0dc46a2bb85"),new Size(890,610));MinimumSize=new Size(680,450);
        FormBorderStyle=FormBorderStyle.Sizable;
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=7,Padding=new Padding(10)};
        for(int i=0;i<7;i++)layout.RowStyles.Add(new RowStyle(i==4?SizeType.Percent:SizeType.AutoSize,i==4?100:0));
        var update=MainWindow.Button(I18n.Get("Update the adapter", "fab154cbfe29"));var add=MainWindow.Button(I18n.Get("Files …", "694a22f7c5b8"));var remove=MainWindow.Button(I18n.Get("Remove", "3828375a2d45"));
        layout.Controls.Add(Bar(adapters,update,peer,port,name),0,0);
        layout.Controls.Add(Bar(import,legacy),0,1);layout.Controls.Add(qrStatus,0,2);
        layout.Controls.Add(Bar(group,groupAdapters),0,3);layout.Controls.Add(files,0,4);
        layout.Controls.Add(Bar(add,remove,start,cancel),0,5);
        var bottom=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=1};bottom.Controls.Add(progress,0,0);bottom.Controls.Add(status,0,1);
        layout.Controls.Add(bottom,0,6);Controls.Add(layout);
        var wanted=(jobs??[]).ToHashSet(StringComparer.Ordinal);
        foreach(var job in engine.Snapshot().Jobs.Where(item=>wanted.Contains(item.Id)&&item.Status=="Finished"&&File.Exists(item.File)).Take(32))
            selected.Add(new(job.Id,true,Path.GetFileName(job.File)));
        Populate();Render();
        update.Click+=(_,_)=>Safe(Populate);import.Click+=(_,_)=>Safe(ImportQr);
        add.Click+=(_,_)=>Safe(()=>{using var dialog=new OpenFileDialog{Multiselect=true};if(dialog.ShowDialog(this)==DialogResult.OK)
            foreach(var path in dialog.FileNames)if(selected.Count<32&&!selected.Any(item=>item.Value==path))selected.Add(new(path,false,Path.GetFileName(path)));Render();});
        remove.Click+=(_,_)=>Safe(()=>{foreach(var item in files.SelectedItems.Cast<Selection>().ToArray())selected.Remove(item);Render();});
        start.Click+=(_,_)=>Safe(Start);cancel.Click+=(_,_)=>Safe(()=>{var current=engine.XiaomiQrSendCurrent();if(current.Id!=null)engine.StopXiaomiQrSend(new(current.Id,true));});
        legacy.CheckedChanged+=(_,_)=>RefreshStatus();group.CheckedChanged+=(_,_)=>RefreshStatus();
        timer.Tick+=(_,_)=>RefreshStatus();timer.Start();RefreshStatus();
        FormClosed+=(_,_)=>{timer.Dispose();engine.ClearXiaomiQrRemote(qr?.Id);};
    }
    private static FlowLayoutPanel Bar(params Control[] controls)
    {var panel=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};panel.Controls.AddRange(controls);return panel;}
    private void Safe(Action action)
    {
        if(LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try{action();}catch(Exception error)when(error is not OutOfMemoryException)
        {MessageBox.Show(this,I18n.Display(error.Message),Text,MessageBoxButtons.OK,MessageBoxIcon.Information);}
        RefreshStatus();
    }
    private void Populate()
    {
        adapters.Items.Clear();groupAdapters.Items.Clear();
        foreach(var item in Engine.DeviceLinkAdapters().Where(value=>!value.Address.Contains(':')))adapters.Items.Add(new AdapterChoice(item));
        foreach(var item in Engine.MtaGroupAdapters().Where(value=>value.Ready))groupAdapters.Items.Add(new GroupChoice(item));
        if(adapters.Items.Count>0)adapters.SelectedIndex=0;
        if(groupAdapters.Items.Count>0)groupAdapters.SelectedIndex=0;
    }
    private void Render(){files.Items.Clear();foreach(var item in selected)files.Items.Add(item);}
    private void ImportQr()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("ShareMe QR offer", "9ae2ca3bf6f6"),new Size(650,180));
        var input=new TextBox{Dock=DockStyle.Top,UseSystemPasswordChar=true,MaxLength=16384,AccessibleName=I18n.Get("Copied ShareMe QR content", "1d397038c087")};
        var ok=MainWindow.Button(I18n.Get("Reading", "18df9d34a2fa"),true);ok.DialogResult=DialogResult.OK;
        var abort=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));abort.DialogResult=DialogResult.Cancel;
        dialog.Controls.AddRange([input,Bar(abort,ok)]);dialog.CancelButton=abort;
        try
        {
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            engine.ClearXiaomiQrRemote(qr?.Id);qr=engine.ImportXiaomiQrRemote(input.Text);
            peer.Text=qr.Peer;port.Value=qr.Port;
            qrStatus.Text=qr.Name+" · "+qr.Peer+":"+qr.Port+(qr.Group==null?"":" · "+qr.Group);
        }
        finally{input.Clear();}
    }
    private void Start()
    {
        var card=group.Checked?(groupAdapters.SelectedItem as GroupChoice)?.Adapter:null;
        var adapter=(adapters.SelectedItem as AdapterChoice)?.Adapter;
        if(group.Checked&&card==null||!group.Checked&&adapter==null)throw new FormatException(I18n.Get("Select the appropriate local adapter.", "82c5951c8538"));
        var request=new XiaomiQrSendRequest(adapter?.Address??"",peer.Text.Trim(),(int)port.Value,
            selected.Where(item=>item.Job).Select(item=>item.Value).ToArray(),selected.Where(item=>!item.Job).Select(item=>item.Value).ToArray(),
            name.Text,legacy.Checked,adapter?.Id,qr?.Id,card?.Id);
        var review=engine.PreviewXiaomiQrSend(request);
        string text=review.Receiver+":"+review.Port+"\n"+review.Files.Length+(" " + I18n.Get("Files ·", "ecc4b8a1c48d") + " ")+TheaterMediaOptionsWindow.Bytes(review.Bytes)+
            (card==null?"":("\n" + I18n.Get("Temporary group", "40d9350f80b9") + " ")+review.Group+(" " + I18n.Get("Over", "b51c85417044") + " ")+card.Name)+
            ("\n\n" + I18n.Get("ShareMe uses the older DH/DES control channel and HTTP for files.", "8e908ef98e86"));
        if(MessageBox.Show(this,text,"Confirm ShareMe sends",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        engine.StartXiaomiQrSend(request with{Revision=review.Revision,Confirm=true});qr=null;qrStatus.Text="";
    }
    internal static bool Active(string state)=>state is "preparing" or "joining-group" or "connecting" or "awaiting-recipient" or "sending";
    internal static string Describe(XiaomiQrSendStatus value)=>value.State switch
    {
        "preparing"=>I18n.Get("Checking files", "e46402077c6f"),"joining-group"=>I18n.Get("Connecting the WLAN group", "ef20d0087b0d"),"connecting"=>I18n.Get("Connect", "0eefbbbcecf6"),
        "awaiting-recipient"=>I18n.Get("Wait for recipients", "4351efeea83a"),"sending"=>I18n.Get("Send", "079bef4e232f"),"served"=>I18n.Get("Files sent", "9a5a08fed68e"),
        "cancelled"=>"Canceled","partial"=>I18n.Get("Partially delivered", "5ab133cf51b1"),"failed"=>"Failed",_=>"Ready"
    };
    private void RefreshStatus()
    {
        if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        var current=engine.XiaomiQrSendCurrent();bool active=Active(current.State);
        adapters.Enabled=!active&&!group.Checked;groupAdapters.Enabled=!active&&group.Checked;
        legacy.Enabled=peer.Enabled=port.Enabled=name.Enabled=import.Enabled=!active;
        group.Enabled=!active&&qr?.Group!=null&&groupAdapters.Items.Count>0;
        if(!group.Enabled&&!active)group.Checked=false;
        start.Enabled=!active&&legacy.Checked&&selected.Count>0;cancel.Enabled=active;
        progress.Value=current.TotalBytes>0?(int)Math.Clamp(current.Bytes*1000d/current.TotalBytes,0,1000):0;
        status.Text=Describe(current)+(current.Total>0?" · "+current.Completed+"/"+current.Total:"")+
            (current.LocalAddress==null?"":" · "+current.LocalAddress)+(current.Issue==null?"":" · "+current.Issue);
    }
}
