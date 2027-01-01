using MultiTunnelDL.Core;
using QRCoder;

internal sealed class XiaomiQrWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Value)
    {public override string ToString()=>Value.Name+" · "+Value.Address;}
    private readonly Engine engine;
    private readonly ComboBox adapters=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=275,AccessibleName="ShareMe-Netzwerkadapter"};
    private readonly TextBox sender=new(){Width=155,PlaceholderText=I18n.Get("Transmitter IP", "ba6eeb8e91b8"),AccessibleName=I18n.Get("ShareMe sender address", "cc852127e7a3")};
    private readonly TextBox name=new(){Width=160,Text="MultiTunnelDL",MaxLength=60,AccessibleName=I18n.Get("Own device name", "dac1716101db")};
    private readonly TextBox directory=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("ShareMe reception folder", "159dad4b64a4")};
    private readonly NumericUpDown minutes=new(){Minimum=1,Maximum=120,Value=10,Width=65,AccessibleName=I18n.Get("Reception time in minutes", "0c101cd69665")};
    private readonly NumericUpDown capacity=new(){Minimum=1,Maximum=131072,Value=1024,Width=100,AccessibleName=I18n.Get("Maximum reception size in MiB", "a5d196c69525")};
    private readonly CheckBox legacy=new(){Text=I18n.Get("Allow older QR compatibility mode", "a477063ef690"),AutoSize=true,
        AccessibleDescription=I18n.Get("ShareMe uses an older DH/DES channel and unencrypted HTTP in this mode.", "a005d117877f")};
    private readonly TextBox ssid=new(){Width=180,MaxLength=64,PlaceholderText=I18n.Get("Wifi name, if required", "1bbd604ee40c"),AccessibleName=I18n.Get("WLAN name for QR code", "8a452e6b1acc")};
    private readonly TextBox password=new(){Width=180,MaxLength=128,UseSystemPasswordChar=true,PlaceholderText=I18n.Get("Optional Wi-Fi password", "922b758c3fc8"),
        AccessibleName=I18n.Get("WLAN password for QR code", "480665c1b83d")};
    private readonly PictureBox qr=new(){Dock=DockStyle.Fill,SizeMode=PictureBoxSizeMode.Zoom,TabStop=false,AccessibleName=I18n.Get("ShareMe connection QR code", "50f402e7ff6c")};
    private readonly ListView list=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("ShareMe files offered", "102370a40dd4")};
    private readonly Label status=new(){Dock=DockStyle.Fill,UseMnemonic=false,AutoEllipsis=true,AccessibleName=I18n.Get("ShareMe Receipt Status", "6cc65912a154")};
    private readonly ProgressBar progress=new(){Dock=DockStyle.Fill,Maximum=1000,AccessibleName=I18n.Get("ShareMe reception progress", "eeb092db98d8")};
    private readonly Button start=MainWindow.Button(I18n.Get("Open reception …", "246ac4938912"),true),stop=MainWindow.Button(I18n.Get("End of reception", "d272240e9dbb")),
        makeQr=MainWindow.Button(I18n.Get("Showing QR code", "2dbe57747eee")),approve=MainWindow.Button(I18n.Get("Assuming …", "4cf9a2578e11"),true),reject=MainWindow.Button(I18n.Get("Decline", "7be75ced7162"));
    private readonly List<Control> editing=[];
    private readonly System.Windows.Forms.Timer timer=new(){Interval=300};
    private string? currentRevision,currentSession;
    private long total;

    internal XiaomiQrWindow(Engine engine,WindowsDirectEndpoint? endpoint=null)
    {
        this.engine=engine;
        ServicesWindow.Style(this,I18n.Get("Xiaomi ShareMe · QR reception", "35a600f20778"),new Size(1020,650));
        MinimumSize=new Size(670,480);
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=6,Padding=new Padding(10)};
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent,100));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.Controls.Add(Bar(adapters,sender,name),0,0);
        var folder=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2};
        folder.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));folder.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var choose=MainWindow.Button(I18n.Get("Receiving folder …", "2d9f2a3fe31c"));
        choose.Click+=(_,_)=>Safe(()=>
        {
            using var picker=new FolderBrowserDialog{Description=I18n.Get("Select the existing receiving folder", "a02ca83207d9"),ShowNewFolderButton=false};
            if(picker.ShowDialog(this)==DialogResult.OK)directory.Text=picker.SelectedPath;
        });
        folder.Controls.Add(directory,0,0);folder.Controls.Add(choose,1,0);root.Controls.Add(folder,0,1);
        root.Controls.Add(Bar(minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true},capacity,new Label{Text=I18n.Get("MIB maximum", "eaa7567cc777"),AutoSize=true},legacy,start,stop),0,2);
        root.Controls.Add(Bar(ssid,password,makeQr),0,3);
        var content=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1};
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,38));content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,62));
        content.Controls.Add(qr,0,0);content.Controls.Add(list,1,0);
        list.Columns.Add(I18n.Get("File", "e9028a569297"),350);list.Columns.Add(I18n.Get("Size", "aedc3f80989a"),125);root.Controls.Add(content,0,4);
        var bottom=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=1,RowCount=3};
        bottom.Controls.Add(Bar(approve,reject),0,0);bottom.Controls.Add(progress,0,1);bottom.Controls.Add(status,0,2);
        root.Controls.Add(bottom,0,5);Controls.Add(root);
        editing.AddRange([adapters,sender,name,choose,minutes,capacity,legacy]);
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
        legacy.CheckedChanged+=(_,_)=>RefreshStatus();
        start.Click+=(_,_)=>Safe(Start);
        stop.Click+=(_,_)=>Safe(()=>{var current=engine.XiaomiQrCurrent();if(current.Id!=null)engine.StopXiaomiQrReceive(new(current.Id,true));});
        makeQr.Click+=(_,_)=>Safe(RenderQr);
        approve.Click+=(_,_)=>Safe(()=>Decide(true));reject.Click+=(_,_)=>Safe(()=>Decide(false));
        timer.Tick+=(_,_)=>RefreshStatus();timer.Start();
        FormClosed+=(_,_)=>{password.Clear();ClearQr();timer.Stop();timer.Dispose();};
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
        {MessageBox.Show(this,I18n.Display(error.Message),"ShareMe",MessageBoxButtons.OK,MessageBoxIcon.Information);}
        RefreshStatus();
    }
    private void Start()
    {
        if(adapters.SelectedItem is not AdapterChoice choice)throw new FormatException(I18n.Get("Select a local IPv4 adapter.", "9409647572ca"));
        var request=new XiaomiQrReceiveRequest(choice.Value.Address,sender.Text.Trim(),directory.Text,name.Text,0,
            (int)minutes.Value,(long)capacity.Value*1024*1024,legacy.Checked,choice.Value.Id);
        var review=engine.PreviewXiaomiQrReceive(request);
        string text=(I18n.Get("ShareMe reception of", "435bfafc0b78") + " ")+review.Sender+" auf "+review.Adapter+"\n"+directory.Text+"\n"+
            TheaterMediaOptionsWindow.Bytes(review.MaximumBytes)+" · "+review.Minutes+(" " + I18n.Get("Minutes", "135cc4d303fb") + "\n\n")+
            I18n.Get("This older mode uses DES for control and HTTP for file data.", "a2baa7afbf40");
        if(MessageBox.Show(this,text,"Confirm ShareMe reception",MessageBoxButtons.YesNo,MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2)==DialogResult.Yes)
            engine.StartXiaomiQrReceive(request with{Revision=review.Revision,Confirm=true});
    }
    private void ClearQr()
    {
        var image=qr.Image;qr.Image=null;image?.Dispose();
    }
    private void RenderQr()
    {
        var current=engine.XiaomiQrCurrent();
        if(current.Id==null||current.State!="listening")return;
        if(password.TextLength>0&&MessageBox.Show(this,"The entered WLAN password is displayed in the QR code for the selected device.",
            "ShareMe-QR-Code",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        ClearQr();
        try
        {
            string payload=engine.XiaomiQrCode(current.Id,ssid.Text,password.Text);
            using var data=QRCodeGenerator.GenerateQrCode(payload,QRCodeGenerator.ECCLevel.M);
            using var png=new PngByteQRCode(data);
            using var stream=new MemoryStream(png.GetGraphic(6));
            using var image=Image.FromStream(stream);
            qr.Image=new Bitmap(image);
        }
        finally{password.Clear();}
    }
    private void Decide(bool allow)
    {
        var current=engine.XiaomiQrCurrent();
        if(current.Id==null||current.Offer is not {} offer||current.State!="approval")return;
        if(allow&&MessageBox.Show(this,offer.Files.Length+(" " + I18n.Get("Files of", "1f13b605cfd2") + " ")+current.Sender+" ("+offer.Name+")\n"+
            TheaterMediaOptionsWindow.Bytes(offer.Bytes)+"\n\n"+string.Join("\n",offer.Files.Select(file=>file.Name)),
            "ShareMe-Dateiangebot",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        engine.ApproveXiaomiQrReceive(new(current.Id,offer.Revision,allow,true));
    }
    internal static bool Active(string state)=>state is "listening" or "connecting" or "approval" or "receiving";
    internal static string Describe(XiaomiQrStatus current)=>current.State switch
    {
        "listening"=>(I18n.Get("Wait for ShareMe device · Port", "4c8ba7bbe5d5") + " ")+current.Port,"connecting"=>I18n.Get("Key exchange", "3ac079dd4960"),
        "approval"=>I18n.Get("Confirm the file offer", "27ba48c86a6d"),"receiving"=>(I18n.Get("Received ·", "95c618a37ef9") + " ")+current.Completed+(" " + I18n.Get("Files", "09cce161bf4c")),
        "received"=>I18n.Get("Received files", "16c6b0b8a677"),"partial"=>I18n.Get("Partially received", "707a1bfa186c"),"cancelled"=>"Ended","failed"=>I18n.Get("Reception failed", "eac75b05dfd5"),_=>"Ready"
    };
    private void RefreshStatus()
    {
        if(IsDisposed)return;
        if(LocalSessionGuard.Covered||LocalUsers.Locked){ClearQr();password.Clear();list.Items.Clear();currentRevision=null;return;}
        var current=engine.XiaomiQrCurrent();
        if(currentSession!=current.Id){currentSession=current.Id;total=0;currentRevision=null;list.Items.Clear();ClearQr();}
        bool active=Active(current.State),listening=current.State=="listening";
        foreach(var control in editing)control.Enabled=!active;
        start.Enabled=!active&&legacy.Checked;stop.Enabled=active;makeQr.Enabled=listening;
        approve.Enabled=reject.Enabled=current.State=="approval";
        if(!listening){ClearQr();password.Clear();}
        if(current.Offer is {} offer&&offer.Revision!=currentRevision)
        {
            currentRevision=offer.Revision;total=offer.Bytes;list.Items.Clear();
            foreach(var file in offer.Files)list.Items.Add(new ListViewItem([file.Name,TheaterMediaOptionsWindow.Bytes(file.Bytes)]));
        }
        progress.Value=total>0?(int)Math.Clamp((double)current.Bytes/total*1000,0,1000):0;
        status.Text=Describe(current)+(current.Sender==null?"":" · "+current.Sender)+(current.Issue==null?"":" · "+current.Issue);
    }
}
