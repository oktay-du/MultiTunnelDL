using MultiTunnelDL.Core;
using System.Text;

internal sealed class XiaomiClipboardWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Value)
    {public override string ToString()=>Value.Name+" · "+Value.Address;}
    private readonly Engine engine;
    private readonly ComboBox adapters=new(){Width=255,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Xiaomi-Zwischenablageadapter"};
    private readonly TextBox peer=new(){Width=130,PlaceholderText=I18n.Get("Telephone IP", "f5e7dd567af2"),AccessibleName=I18n.Get("Xiaomi device address", "7d2c879a764e")};
    private readonly NumericUpDown port=new(){Maximum=65535,Width=80,AccessibleName="Xiaomi-Lyra-Port"};
    private readonly TextBox device=new(){Width=125,PlaceholderText=I18n.Get("Device ID (optional)", "c9aeadb89342"),MaxLength=8,AccessibleName=I18n.Get("Xiaomi device identifier", "d9044ef0ae3c")};
    private readonly TextBox text=new(){Dock=DockStyle.Fill,Multiline=true,ScrollBars=ScrollBars.Both,AccessibleName=I18n.Get("Text for release", "2a2d3974868e")};
    private readonly TextBox html=new(){Dock=DockStyle.Fill,Multiline=true,ScrollBars=ScrollBars.Both,AccessibleName=I18n.Get("HTML source text for release", "379891c188d1")};
    private readonly ListView files=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=true,AccessibleName="Zwischenablagedateien"};
    private readonly ListView offer=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName="Empfangenes Zwischenablageangebot"};
    private readonly TextBox directory=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Intermediate storage reception folder", "fde7f68a370d")};
    private readonly NumericUpDown minutes=new(){Minimum=1,Maximum=30,Value=5,Width=60,AccessibleName=I18n.Get("Release time in minutes", "6833d37ca975")};
    private readonly NumericUpDown maximum=new(){Minimum=1,Maximum=131072,Value=1024,Width=90,AccessibleName=I18n.Get("File boundary in MiB", "b4781abd8c80")};
    private readonly Label status=new(){Dock=DockStyle.Fill,AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Xiaomi intermediate storage status", "2ee274ad73de")};
    private readonly ProgressBar progress=new(){Dock=DockStyle.Fill,Maximum=1000,AccessibleName=I18n.Get("Intermediate storage progress", "37d6f2c7a133")};
    private readonly Button send=MainWindow.Button(I18n.Get("Release …", "91564992256f"),true),receive=MainWindow.Button(I18n.Get("Open reception …", "246ac4938912"),true),
        accept=MainWindow.Button(I18n.Get("Assuming …", "4cf9a2578e11"),true),reject=MainWindow.Button(I18n.Get("Decline", "7be75ced7162")),stop=MainWindow.Button(I18n.Get("Exit", "60935a92d7da")),
        result=MainWindow.Button(I18n.Get("Received content …", "37e611d8c6b1"));
    private readonly List<Control> editing=[];
    private readonly List<string> paths=[];
    private readonly System.Windows.Forms.Timer timer=new(){Interval=350};
    private string? lastOffer;
    internal XiaomiClipboardWindow(Engine engine,WindowsDirectEndpoint? endpoint=null,int? peerPort=null)
    {
        this.engine=engine;ServicesWindow.Style(this,I18n.Get("Xiaomi HyperConnect · Clipboard", "0bee72feb8e0"),new Size(960,640));
        MinimumSize=new Size(700,470);
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,Padding=new Padding(10)};
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent,100));grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var login=MainWindow.Button(I18n.Get("Xiaomi account …", "7c304d63535d"));
        grid.Controls.Add(Bar(adapters,peer,port,device,login),0,0);
        grid.Controls.Add(Bar(minutes,new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true},maximum,new Label{Text=I18n.Get("MIB maximum", "eaa7567cc777"),AutoSize=true}),0,1);
        var tabs=new TabControl{Dock=DockStyle.Fill,AccessibleName=I18n.Get("Send and receive clipboards", "4fa7593f0333")};
        var outgoing=new TabPage(I18n.Get("Send", "079bef4e232f"));var incoming=new TabPage(I18n.Get("Receive", "20f20868a0fe"));tabs.TabPages.AddRange([outgoing,incoming]);
        var formats=new TabControl{Dock=DockStyle.Fill,AccessibleName="Zwischenablageinhalte"};
        var plain=new TabPage("Text");plain.Controls.Add(text);
        var rich=new TabPage("HTML");rich.Controls.Add(html);
        var documents=new TabPage(I18n.Get("Files and images", "176cc4945682"));documents.Controls.Add(files);
        formats.TabPages.AddRange([plain,rich,documents]);
        files.Columns.Add(I18n.Get("File name", "9b5378efc9fc"),380);files.Columns.Add(I18n.Get("Size", "aedc3f80989a"),145);files.Columns.Add(I18n.Get("Path", "be2fbefc5c27"),320);
        var read=MainWindow.Button(I18n.Get("Take over Windows clipboard …", "e854739db6c9"));var add=MainWindow.Button(I18n.Get("Add files …", "a71730265cd2"));var remove=MainWindow.Button(I18n.Get("Remove", "3828375a2d45"));
        var clear=MainWindow.Button(I18n.Get("Selection of empty", "25f776818680"));
        var sendBar=Bar(read,add,remove,clear,send);sendBar.Dock=DockStyle.Top;
        outgoing.Controls.Add(formats);outgoing.Controls.Add(sendBar);
        offer.Columns.Add(I18n.Get("Content", "3cc46559245d"),440);offer.Columns.Add(I18n.Get("Size/Type", "c8ca6c86ad28"),220);
        var folder=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=2};
        folder.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));folder.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var choose=MainWindow.Button(I18n.Get("Receiving folder …", "2d9f2a3fe31c"));folder.Controls.Add(directory,0,0);folder.Controls.Add(choose,1,0);
        var receiveBar=Bar(receive,accept,reject,result);receiveBar.Dock=DockStyle.Top;
        incoming.Controls.Add(offer);incoming.Controls.Add(receiveBar);incoming.Controls.Add(folder);
        grid.Controls.Add(tabs,0,2);grid.Controls.Add(progress,0,3);
        var history=MainWindow.Button(I18n.Get("History …", "5fb2f7b7bbf3"));
        var footer=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2};
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.Controls.Add(status,0,0);footer.Controls.Add(Bar(stop,history),1,0);grid.Controls.Add(footer,0,4);Controls.Add(grid);
        foreach(var adapter in Engine.DeviceLinkAdapters().Where(item=>!item.Address.Contains(':')))adapters.Items.Add(new AdapterChoice(adapter));
        if(adapters.Items.Count>0)adapters.SelectedIndex=0;
        if(endpoint!=null)
        {
            peer.Text=endpoint.Peer;
            for(int i=0;i<adapters.Items.Count;i++)
                if(adapters.Items[i] is AdapterChoice choice&&choice.Value.Id==endpoint.AdapterId&&choice.Value.Address==endpoint.Adapter)
                {adapters.SelectedIndex=i;break;}
        }
        if(peerPort is >=1 and <=65535)port.Value=peerPort.Value;
        editing.AddRange([adapters,peer,port,device,login,minutes,maximum,text,html,read,add,remove,clear,choose]);
        login.Click+=(_,_)=>Safe(()=>{using var dialog=new XiaomiLyraLoginWindow(engine);dialog.ShowDialog(this);});
        read.Click+=(_,_)=>Safe(ReadWindowsClipboard);
        add.Click+=(_,_)=>Safe(()=>{using var picker=new OpenFileDialog{Multiselect=true,CheckFileExists=true};if(picker.ShowDialog(this)==DialogResult.OK)Add(picker.FileNames);});
        remove.Click+=(_,_)=>Safe(()=>{foreach(var row in files.SelectedItems.Cast<ListViewItem>().ToArray())if(row.Tag is string path)paths.Remove(path);Render();});
        clear.Click+=(_,_)=>Safe(()=>{paths.Clear();text.Clear();html.Clear();Render();});
        choose.Click+=(_,_)=>Safe(()=>{using var picker=new FolderBrowserDialog{ShowNewFolderButton=false};if(picker.ShowDialog(this)==DialogResult.OK)directory.Text=picker.SelectedPath;});
        send.Click+=(_,_)=>Safe(()=>Start("send"));receive.Click+=(_,_)=>Safe(()=>Start("receive"));
        accept.Click+=(_,_)=>Safe(()=>Decide(true));reject.Click+=(_,_)=>Safe(()=>Decide(false));
        result.Click+=(_,_)=>Safe(ShowResult);history.Click+=(_,_)=>Safe(History);
        stop.Click+=(_,_)=>Safe(()=>{var current=engine.XiaomiClipboardCurrent();if(current.Id!=null)engine.StopXiaomiClipboard(new(current.Id,true));});
        timer.Tick+=(_,_)=>RefreshStatus();timer.Start();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();text.Clear();html.Clear();};
        RefreshStatus();
    }
    private static FlowLayoutPanel Bar(params Control[] controls)
    {var bar=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};bar.Controls.AddRange(controls);return bar;}
    private void Safe(Action action)
    {
        if(LocalUsers.Locked||LocalSessionGuard.Covered||IsDisposed)return;
        try{action();}catch(Exception error)when(error is not OutOfMemoryException)
        {MessageBox.Show(this,I18n.Display(error.Message),I18n.Get("Xiaomi clipboard", "039fdb9a78d7"),MessageBoxButtons.OK,MessageBoxIcon.Information);}
        RefreshStatus();
    }
    private void ReadWindowsClipboard()
    {
        if(MessageBox.Show(this,"Apply currently selected text, HTML or file links from the Windows clipboard for verification?",
            "Taking over interim storage",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        if(Clipboard.ContainsText())text.Text=Clipboard.GetText(TextDataFormat.UnicodeText);
        if(Clipboard.ContainsText(TextDataFormat.Html))html.Text=ExtractHtml(Clipboard.GetText(TextDataFormat.Html));
        if(Clipboard.ContainsFileDropList())Add(Clipboard.GetFileDropList().Cast<string>());
        else if(Clipboard.ContainsImage()&&MessageBox.Show(this,"Add the current clipboard image as a PNG file to the selection?",
            "Zwischenablagebild",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes)
        {
            using var picker=new SaveFileDialog{Filter="PNG image|*.png",DefaultExt="png",AddExtension=true,OverwritePrompt=true};
            if(picker.ShowDialog(this)==DialogResult.OK)
            {
                using var image=Clipboard.GetImage();
                if(image!=null){image.Save(picker.FileName,System.Drawing.Imaging.ImageFormat.Png);Add([picker.FileName]);}
            }
        }
    }
    private static string ExtractHtml(string value)
    {
        const string start="<!--StartFragment-->",end="<!--EndFragment-->";
        int begin=value.IndexOf(start,StringComparison.OrdinalIgnoreCase);
        int finish=value.IndexOf(end,StringComparison.OrdinalIgnoreCase);
        return begin>=0&&finish>=begin+start.Length?value[(begin+start.Length)..finish]:value;
    }
    private static string WindowsHtml(string fragment)
    {
        const string header="Version:1.0\r\nStartHTML:{0:0000000000}\r\nEndHTML:{1:0000000000}\r\nStartFragment:{2:0000000000}\r\nEndFragment:{3:0000000000}\r\n";
        const string start="<html><body><!--StartFragment-->",end="<!--EndFragment--></body></html>";
        int htmlStart=Encoding.UTF8.GetByteCount(string.Format(System.Globalization.CultureInfo.InvariantCulture,header,0,0,0,0));
        int fragmentStart=htmlStart+Encoding.UTF8.GetByteCount(start);
        int fragmentEnd=fragmentStart+Encoding.UTF8.GetByteCount(fragment);
        int htmlEnd=fragmentEnd+Encoding.UTF8.GetByteCount(end);
        return string.Format(System.Globalization.CultureInfo.InvariantCulture,header,htmlStart,htmlEnd,fragmentStart,fragmentEnd)+start+fragment+end;
    }
    private void Add(IEnumerable<string> values)
    {
        foreach(string path in values)
        {
            if(paths.Count>=7)break;
            using var file=LocalShareFiles.Open(path);
            if(!paths.Contains(file.Name,StringComparer.OrdinalIgnoreCase))paths.Add(file.Name);
        }
        Render();
    }
    private void Render()
    {
        files.Items.Clear();
        foreach(string path in paths)
            files.Items.Add(new ListViewItem([Path.GetFileName(path),TheaterMediaOptionsWindow.Bytes(new FileInfo(path).Length),path]){Tag=path});
    }
    private void Start(string direction)
    {
        if(adapters.SelectedItem is not AdapterChoice choice)throw new FormatException(I18n.Get("Select a local IPv4 adapter.", "9409647572ca"));
        var request=new XiaomiClipboardRequest(choice.Value.Address,peer.Text.Trim(),(int)port.Value,direction,
            direction=="receive"?directory.Text:null,Paths:direction=="send"?paths.ToArray():null,
            Text:direction=="send"&&text.TextLength>0?text.Text:null,Html:direction=="send"&&html.TextLength>0?html.Text:null,
            DeviceId:device.Text,Minutes:(int)minutes.Value,MaximumBytes:(long)maximum.Value*1048576,AdapterId:choice.Value.Id);
        var review=engine.PreviewXiaomiClipboard(request);
        string message=review.Peer+":"+review.Port+"\n"+(direction=="send"?
            "Text "+review.TextBytes+" Byte · HTML "+review.HtmlBytes+" Byte\n"+string.Join("\n",review.Files.Select(file=>file.Name)):
            directory.Text+("\n" + I18n.Get("Not more than:", "c2ca7be053c6") + " ")+TheaterMediaOptionsWindow.Bytes(review.MaximumBytes));
        if(MessageBox.Show(this,message,"Xiaomi clipboard confirmed",MessageBoxButtons.YesNo,MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2)==DialogResult.Yes)
            engine.StartXiaomiClipboard(request with{Revision=review.Revision,Confirm=true});
    }
    private void Decide(bool accepted)
    {
        var current=engine.XiaomiClipboardCurrent();
        if(current.Id==null||current.Offer==null)return;
        if(accepted&&MessageBox.Show(this,current.Peer+"\n"+string.Join(", ",current.Offer.Types)+"\n"+
            string.Join("\n",current.Offer.Files.Select(item=>item.Name)),"Accept Xiaomi clipboard",
            MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        engine.ApproveXiaomiClipboard(new(current.Id,current.Offer.Revision,accepted,true));
    }
    private void ShowResult()
    {
        var current=engine.XiaomiClipboardCurrent();
        if(current.Id==null)return;
        var content=engine.ReadXiaomiClipboard(new(current.Id,true));
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Received Xiaomi clipboard", "e4b326daf6de"),new Size(760,480));
        var tabs=new TabControl{Dock=DockStyle.Fill,AccessibleName=I18n.Get("Content received", "8a96de3ff8f9")};
        if(content.Text!=null)AddView("Text",content.Text,()=>Clipboard.SetText(content.Text));
        if(content.Html!=null)AddView(I18n.Get("HTML source text", "2da3f06d5a0e"),content.Html,()=>
        {
            var data=new DataObject();if(content.Text!=null)data.SetData(DataFormats.UnicodeText,content.Text);
            data.SetData(DataFormats.Html,WindowsHtml(content.Html));Clipboard.SetDataObject(data,true);
        });
        if(content.Files.Length>0)
        {
            var page=new TabPage(I18n.Get("Files", "09cce161bf4c"));
            var list=new ListBox{Dock=DockStyle.Fill,AccessibleName=I18n.Get("Received local files", "9ff20ef26a11")};list.Items.AddRange(content.Files.Cast<object>().ToArray());
            var copy=MainWindow.Button(I18n.Get("Copy file list in clipboard", "a183f4ea4ed8"));copy.Dock=DockStyle.Bottom;
            copy.Click+=(_,_)=>Safe(()=>
            {
                var collection=new System.Collections.Specialized.StringCollection();
                collection.AddRange(content.Files.Where(File.Exists).ToArray());if(collection.Count>0)Clipboard.SetFileDropList(collection);
            });
            page.Controls.AddRange([list,copy]);tabs.TabPages.Add(page);
        }
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.Dock=DockStyle.Bottom;close.DialogResult=DialogResult.OK;
        using var guard=new System.Windows.Forms.Timer{Interval=300};
        guard.Tick+=(_,_)=>{
            if(LocalUsers.Locked||LocalSessionGuard.Covered){dialog.Close();return;}
            var latest=engine.XiaomiClipboardCurrent();
            if(latest.Id!=current.Id||!latest.TextAvailable&&!latest.HtmlAvailable&&(latest.ReceivedPaths?.Length??0)==0)dialog.Close();
        };
        dialog.Controls.AddRange([tabs,close]);dialog.AcceptButton=close;guard.Start();dialog.ShowDialog(this);guard.Stop();
        void AddView(string title,string value,Action copyAction)
        {
            var page=new TabPage(title);var body=new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,
                AccessibleName=title,Text=value};var copy=MainWindow.Button(I18n.Get("Copy to Windows Clipboard", "6cb80c369dc7"));copy.Dock=DockStyle.Bottom;
            copy.Click+=(_,_)=>Safe(copyAction);page.Controls.AddRange([body,copy]);tabs.TabPages.Add(page);
        }
    }
    internal static bool Active(string state)=>state is "preparing" or "connecting" or "waiting" or "offered" or "serving" or "approval" or "receiving";
    internal static string Describe(XiaomiClipboardStatus current)=>current.Issue??(current.State switch
    {
        "preparing"=>I18n.Get("Checking selection", "f4773ba0a485"),"connecting"=>I18n.Get("Connecting devices", "27930156a93c"),"waiting"=>I18n.Get("Wait for offer", "e967610e870f"),"offered" or "announced"=>I18n.Get("Intermediate storage offered", "5647a008bdc6"),
        "serving"=>I18n.Get("Waiting for on-demand", "665d7fb95b16"),"approval"=>I18n.Get("Checking the offer of reception", "ad5e9489c4fc"),"receiving"=>I18n.Get("Receipt", "1058b0930d26"),"received"=>I18n.Get("Reception completed", "7feaf237cfb7"),
        "acknowledged"=>I18n.Get("The opposite office has called", "ff9fdfff4159"),"partial"=>I18n.Get("Partial transfer", "a1a1f765da76"),"cancelled"=>"Ended","failed"=>I18n.Get("Transfer failed", "baf43a7c2313"),_=>"Ready"
    });
    private void RefreshStatus()
    {
        if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        var current=engine.XiaomiClipboardCurrent();
        bool running=Active(current.State);
        foreach(var control in editing)control.Enabled=!running;
        send.Enabled=receive.Enabled=!running;accept.Enabled=reject.Enabled=current.State=="approval";
        result.Enabled=current.TextAvailable||current.HtmlAvailable||current.ReceivedPaths?.Length>0;stop.Enabled=running||result.Enabled;
        if(lastOffer!=current.Offer?.Revision)
        {
            lastOffer=current.Offer?.Revision;offer.Items.Clear();
            if(current.Offer is {} incoming)
            {
                foreach(string type in incoming.Types.Where(type=>type.StartsWith("text/universal",StringComparison.Ordinal)))
                    offer.Items.Add(new ListViewItem(["Text / HTML",type]));
                foreach(var file in incoming.Files)offer.Items.Add(new ListViewItem([file.Name,TheaterMediaOptionsWindow.Bytes(file.Bytes)]));
            }
        }
        progress.Value=current.TotalBytes>0?(int)Math.Clamp((double)current.Bytes/current.TotalBytes*1000,0,1000):0;
        status.Text=Describe(current)+(current.Total==0?"":" · "+current.Completed+"/"+current.Total);
    }
    private void History()
    {
        using var dialog=new Form();ServicesWindow.Style(dialog,I18n.Get("Xiaomi interim storage history", "bd1d95bc5247"),new Size(840,460));
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("Intermediate depositing process", "de7c5f5bd5cf")};
        list.Columns.Add(I18n.Get("Time", "74f24931f4dc"),140);list.Columns.Add(I18n.Get("Device", "b32db78620d9"),125);list.Columns.Add("Status",165);list.Columns.Add(I18n.Get("Content", "0f55ff82f395"),330);
        foreach(var item in engine.XiaomiClipboardHistory())list.Items.Add(new ListViewItem([item.Finished.LocalDateTime.ToString("g"),
            item.Peer,Describe(new(State:item.State,Issue:item.Issue)),item.TextBytes+" B Text · "+item.HtmlBytes+" B HTML · "+string.Join(", ",item.Files.Select(file=>file.Name))]));
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.Dock=DockStyle.Bottom;close.DialogResult=DialogResult.Cancel;
        dialog.Controls.AddRange([list,close]);dialog.CancelButton=close;dialog.ShowDialog(this);
    }
}
