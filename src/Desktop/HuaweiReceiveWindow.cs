using MultiTunnelDL.Core;

internal sealed class HuaweiReceiveWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Value)
    {public override string ToString()=>Value.Name+" · "+Value.Address;}
    private readonly Engine engine;
    private readonly ComboBox adapters=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=300,AccessibleName="Huawei-Empfangsadapter"};
    private readonly TextBox sender=new(){Width=145,PlaceholderText=I18n.Get("Transmitter IP", "ba6eeb8e91b8"),AccessibleName=I18n.Get("Huawei broadcaster", "e28047788b9a")};
    private readonly NumericUpDown port=new(){Minimum=0,Maximum=65535,Width=80,AccessibleName=I18n.Get("Huawei reception sport (0 automatically)", "2f5c6a47848a")};
    private readonly TextBox name=new(){Width=160,Text="MultiTunnelDL",MaxLength=60,AccessibleName=I18n.Get("Visible device name", "841ab15fc4c9")};
    private readonly TextBox destination=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Huawei reception folder", "6f26eda68c47")};
    private readonly TextBox fingerprint=new(){Width=450,MaxLength=95,PlaceholderText=I18n.Get("Optional known SHA-256 transmitter key", "9cfe8534fa03"),
        AccessibleName=I18n.Get("Known SHA-256 transmitter key", "ef90a6d980fe")};
    private readonly NumericUpDown minutes=new(){Minimum=1,Maximum=120,Value=10,Width=70,AccessibleName=I18n.Get("Reception time in minutes", "b17fa7edf925")};
    private readonly NumericUpDown size=new(){Minimum=1,Maximum=131072,Value=1024,Width=100,AccessibleName=I18n.Get("Maximum reception size in MiB", "a5d196c69525")};
    private readonly CheckBox visibility=new(){Text=I18n.Get("Show the selected device", "b505e17b5829"),Checked=true,AutoSize=true};
    private readonly ListBox offered=new(){Dock=DockStyle.Fill,AccessibleName="Huawei-Dateivorschau"};
    private readonly TextBox presentedKey=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Reported Huawei transmitter key", "94041ac54508")};
    private readonly Label status=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("Huawei Reception Status", "d0b295741e07")};
    private readonly Label information=new(){AutoSize=true,UseMnemonic=false,AccessibleName="Empfangsangebot"};
    private readonly ProgressBar progress=new(){Dock=DockStyle.Fill,Maximum=1000,AccessibleName=I18n.Get("Huawei reception progress", "c200588eb872")};
    private readonly Button start=MainWindow.Button(I18n.Get("Open reception …", "246ac4938912"),true),stop=MainWindow.Button(I18n.Get("End of reception", "d272240e9dbb")),
        accept=MainWindow.Button(I18n.Get("Accepting an offer …", "3a2bf17c80e7"),true),reject=MainWindow.Button(I18n.Get("Decline", "7be75ced7162"));
    private readonly List<Control> editing=[];
    private readonly System.Windows.Forms.Timer timer=new(){Interval=300};
    private string? currentSession;
    private long total;

    internal HuaweiReceiveWindow(Engine engine,WindowsDirectEndpoint? endpoint=null)
    {
        this.engine=engine;
        ServicesWindow.Style(this,I18n.Get("Huawei Share · Received", "88bc2b62c061"),new Size(990,600));
        MinimumSize=new Size(650,460);
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=7,Padding=new Padding(10)};
        for(int index=0;index<7;index++)root.RowStyles.Add(new RowStyle(index==4?SizeType.Percent:SizeType.AutoSize,index==4?100:0));
        root.Controls.Add(Bar(adapters,sender,port,new Label{Text=I18n.Get("Port (0 = automatic)", "e529d6d3e588"),AutoSize=true},name),0,0);
        var folder=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,AutoSize=true};
        folder.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));folder.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var choose=MainWindow.Button(I18n.Get("Receiving folder …", "2d9f2a3fe31c"));
        choose.Click+=(_,_)=>Safe(()=>
        {
            using var picker=new FolderBrowserDialog{Description=I18n.Get("Select existing local reception folders", "7a89ad16291b"),ShowNewFolderButton=false};
            if(picker.ShowDialog(this)==DialogResult.OK)destination.Text=picker.SelectedPath;
        });
        folder.Controls.Add(destination,0,0);folder.Controls.Add(choose,1,0);root.Controls.Add(folder,0,1);
        root.Controls.Add(Bar(minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true},size,new Label{Text=I18n.Get("MIB maximum", "eaa7567cc777"),AutoSize=true},visibility),0,2);
        root.Controls.Add(Bar(fingerprint,start,stop),0,3);
        root.Controls.Add(offered,0,4);
        var controls=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=1,RowCount=4};
        controls.Controls.Add(information,0,0);controls.Controls.Add(presentedKey,0,1);
        controls.Controls.Add(Bar(accept,reject),0,2);controls.Controls.Add(progress,0,3);
        root.Controls.Add(controls,0,5);root.Controls.Add(status,0,6);
        Controls.Add(root);
        editing.AddRange([adapters,sender,port,name,fingerprint,choose,minutes,size,visibility]);
        foreach(var adapter in Engine.DeviceLinkAdapters().Where(item=>!item.Address.Contains(':')))
            adapters.Items.Add(new AdapterChoice(adapter));
        if(adapters.Items.Count>0)adapters.SelectedIndex=0;
        if(endpoint!=null)
        {
            sender.Text=endpoint.Peer;
            for(int index=0;index<adapters.Items.Count;index++)
                if(adapters.Items[index] is AdapterChoice choice&&choice.Value.Id==endpoint.AdapterId&&choice.Value.Address==endpoint.Adapter)
                {adapters.SelectedIndex=index;break;}
        }
        start.Click+=(_,_)=>Safe(Start);accept.Click+=(_,_)=>Safe(()=>Decide(true));reject.Click+=(_,_)=>Safe(()=>Decide(false));
        stop.Click+=(_,_)=>Safe(()=>{var current=engine.HuaweiReceiveCurrent();if(current.Id!=null)engine.StopHuaweiReceive(new(current.Id,true));});
        timer.Tick+=(_,_)=>RefreshStatus();timer.Start();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();};
        RefreshStatus();
    }

    private static FlowLayoutPanel Bar(params Control[] controls)
    {
        var row=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        row.Controls.AddRange(controls);return row;
    }
    private void Safe(Action action)
    {
        if(LocalSessionGuard.Covered||LocalUsers.Locked)return;
        try{action();}
        catch(Exception error)when(error is not OutOfMemoryException)
        {MessageBox.Show(this,I18n.Display(error.Message),"Huawei Share",MessageBoxButtons.OK,MessageBoxIcon.Information);}
        RefreshStatus();
    }
    private void Start()
    {
        if(adapters.SelectedItem is not AdapterChoice choice)throw new FormatException(I18n.Get("Select a local IPv4 adapter.", "9409647572ca"));
        var request=new HuaweiReceiveRequest(choice.Value.Address,sender.Text.Trim(),destination.Text,name.Text,(int)port.Value,
            (int)minutes.Value,(long)size.Value*1024*1024,fingerprint.Text,visibility.Checked,choice.Value.Id);
        var review=engine.PreviewHuaweiReceive(request);
        string details=review.Sender+" → "+review.Adapter+"\n"+destination.Text+"\n"+
            TheaterMediaOptionsWindow.Bytes(review.MaximumBytes)+" · "+review.Minutes+(" " + I18n.Get("Minutes", "135cc4d303fb"));
        if(MessageBox.Show(this,details,"Confirm Huawei file reception",MessageBoxButtons.YesNo,MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2)==DialogResult.Yes)
            engine.StartHuaweiReceive(request with{Revision=review.Revision,Confirm=true});
    }
    private void Decide(bool allow)
    {
        var current=engine.HuaweiReceiveCurrent();
        if(current.Id==null||current.Offer is not {} offer||current.State!="approval")return;
        if(allow&&MessageBox.Show(this,(I18n.Get("Device", "b32db78620d9") + " ")+current.Sender+" bietet "+offer.Count+(" " + I18n.Get("Files (", "5d752d06e619"))+
            TheaterMediaOptionsWindow.Bytes(offer.Bytes)+") an. SHA-256:\n"+offer.Fingerprint+
            ("\n\n" + I18n.Get("After checking the transmitter equipment accept this offer?", "dc201b6ec02b")), "Huawei Share",
            MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        engine.ApproveHuaweiReceive(new(current.Id,offer.Revision,offer.Fingerprint,allow,true));
    }
    internal static bool Active(string state)=>state is "listening" or "connecting" or "approval" or "negotiating" or "receiving";
    internal static string Describe(HuaweiReceiveStatus current)=>current.State switch
    {
        "listening"=>(I18n.Get("Wait for Device · Port", "76cd0d1dd3f0") + " ")+current.Port, "connecting"=>I18n.Get("Connecting equipment", "ec29e875bbde"),
        "approval"=>I18n.Get("Confirm the file offer", "27ba48c86a6d"), "negotiating"=>I18n.Get("Prepare file channels", "42320309c064"),
        "receiving"=>(I18n.Get("Received ·", "95c618a37ef9") + " ")+current.Completed+(" " + I18n.Get("Files", "09cce161bf4c")), "received"=>I18n.Get("Received files", "16c6b0b8a677"),
        "partial"=>I18n.Get("Partially received", "707a1bfa186c"), "cancelled"=>"Ended", "failed"=>I18n.Get("Reception failed", "eac75b05dfd5"),_=>"Ready"
    };
    private void RefreshStatus()
    {
        if(IsDisposed||LocalSessionGuard.Covered||LocalUsers.Locked)return;
        var current=engine.HuaweiReceiveCurrent();
        if(currentSession!=current.Id){currentSession=current.Id;total=0;offered.Items.Clear();}
        bool active=Active(current.State);
        foreach(var control in editing)control.Enabled=!active;
        start.Enabled=!active;stop.Enabled=active;accept.Enabled=reject.Enabled=current.State=="approval";
        if(current.Offer is {} offer)total=offer.Bytes;
        information.Text=current.Offer is {} value?value.Count+(" " + I18n.Get("Files ·", "ecc4b8a1c48d") + " ")+TheaterMediaOptionsWindow.Bytes(value.Bytes):"";
        presentedKey.Text=current.Offer?.Fingerprint??"";
        if(current.Names is {} names&&!offered.Items.Cast<string>().SequenceEqual(names))
        {offered.Items.Clear();offered.Items.AddRange(names);}
        progress.Value=total>0?(int)Math.Clamp((double)current.Bytes/total*1000,0,1000):0;
        status.Text=Describe(current)+(current.Sender==null?"":" · "+current.Sender)+(current.Issue==null?"":" · "+current.Issue);
    }
}
