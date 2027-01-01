using System.Net;
using System.Text.Json;
using MultiTunnelDL.Core;

internal sealed class WebRtcSignalDialog:Form
{
    private readonly Engine engine;
    private readonly string session,peer;
    private readonly bool media,offer;
    private readonly TextBox address=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("WebRTC connection address", "ab73fc8a8359")};
    private readonly TextBox fingerprint=new(){Dock=DockStyle.Fill,MaxLength=95,AccessibleName=I18n.Get("Confirmed TLS fingerprint", "5afb25c624c4")};
    private readonly TextBox code=new(){Dock=DockStyle.Fill,MaxLength=48,AccessibleName=I18n.Get("Unique connection code", "88e5f28274be")};
    private readonly NumericUpDown port=new(){Minimum=0,Maximum=65535,Width=90,AccessibleName="WebRTC-Verbindungsport"};
    private readonly Label status=new(){Dock=DockStyle.Fill,UseMnemonic=false,AutoEllipsis=true,Height=44,AccessibleName=I18n.Get("Transfer of connection", "14b69d8e42d7")};
    private readonly Button connect=MainWindow.Button(I18n.Get("Connect …", "9d91c6cb3193"),true),copy=MainWindow.Button(I18n.Get("Copying connection data", "999b8a50584c")),
        paste=MainWindow.Button(I18n.Get("Insert connection data", "71bb63c12617")),stop=MainWindow.Button(I18n.Get("Exit", "60935a92d7da"));
    private readonly Button start=MainWindow.Button(I18n.Get("Open release …", "4c4758cded38"),true),find=MainWindow.Button(I18n.Get("Search for release …", "4dd89b7edafc"));
    private readonly CheckBox announce=new(){AutoSize=true,Text=I18n.Get("Findable for selected counterpart", "f6b77f290d86"),Checked=true};
    private readonly ComboBox found=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=245,AccessibleName=I18n.Get("Found WebRTC releases", "04714e3fb00b")};
    private sealed record SignalChoice(PrivateMediaDiscovered Service)
    {public override string ToString()=>Service.Name+" · TCP "+Service.Port;}
    private readonly System.Windows.Forms.Timer timer=new(){Interval=350};
    private readonly CancellationTokenSource lifetime=new();
    private WebRtcSignalCredentials? credentials;
    private string? signal;
    private bool busy;
    internal WebRtcSignalDialog(Engine engine,string session,string peer,bool media,bool offer,int? suggestedPort=null)
    {
        this.engine=engine;this.session=session;this.peer=peer;this.media=media;this.offer=offer;
        ServicesWindow.Style(this,offer?I18n.Get("WebRTC offer handed over", "2bc892be64f3"):I18n.Get("Received WebRTC offer", "20cfdf9ff560"),new Size(650,310));
        MinimumSize=new Size(520,270);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=7,Padding=new Padding(12)};
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,145));layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int row=0;row<7;row++)layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        void Row(int row,string label,Control field)
        {layout.Controls.Add(new Label{Text=label,AutoSize=true,Anchor=AnchorStyles.Left},0,row);layout.Controls.Add(field,1,row);}
        Row(0,offer?I18n.Get("Own IP", "30083590316a"):I18n.Get("Peer", "6d1e0765218a"),address);Row(1,"TCP-Port",port);Row(2,"TLS SHA-256",fingerprint);Row(3,"Verbindungscode",code);
        var note=new Label{Text=offer?I18n.Get("This data is transferred directly to the selected device.", "3194a776a299"):
            I18n.Get("Accept and confirm the fingerprint and code from the selected device.", "b4344b25fb04"),AutoSize=true};
        var options=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        options.Controls.Add(note);
        if(offer)options.Controls.Add(announce);else options.Controls.AddRange([find,found]);
        layout.Controls.Add(options,0,4);layout.SetColumnSpan(options,2);Row(5,"Status",status);
        var actions=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        if(offer)actions.Controls.AddRange([start,copy,stop]);else actions.Controls.AddRange([paste,connect]);
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));close.Click+=(_,_)=>Close();actions.Controls.Add(close);
        layout.Controls.Add(actions,0,6);layout.SetColumnSpan(actions,2);Controls.Add(layout);CancelButton=close;
        address.Text=offer?"":peer;fingerprint.ReadOnly=code.ReadOnly=offer;port.Enabled=!offer;
        if(!offer&&suggestedPort is >0 and <=65535)port.Value=suggestedPort.Value;
        copy.Click+=(_,_)=>Safe(()=>{if(credentials!=null)Clipboard.SetText(JsonSerializer.Serialize(credentials,Storage.Json));});
        paste.Click+=(_,_)=>Safe(Paste);
        connect.Click+=async(_,_)=>await Run(Connect);stop.Click+=async(_,_)=>await Run(Stop);
        start.Click+=async(_,_)=>await Run(Start);find.Click+=async(_,_)=>await Run(Find);
        found.SelectedIndexChanged+=(_,_)=>{if(found.SelectedItem is SignalChoice choice)port.Value=choice.Service.Port;};
        timer.Tick+=(_,_)=>RefreshView();timer.Start();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Cancel();lifetime.Dispose();};
        RefreshView();
    }
    private bool Confirm(string question)=>!LocalUsers.Locked&&!LocalSessionGuard.Covered&&
        MessageBox.Show(this,question,"WebRTC",MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes;
    private void Safe(Action action)
    {
        if(LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try{action();}catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
    private async Task Run(Func<Task> action)
    {
        if(busy||LocalUsers.Locked||LocalSessionGuard.Covered)return;busy=true;RefreshView();
        try{await action();}catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
        finally{busy=false;if(!IsDisposed)RefreshView();}
    }
    private async Task Start()
    {
        if(!Confirm((I18n.Get("A short-valid encrypted connection release for", "0ea1ac456c4d") + " ")+peer+(" " + I18n.Get("Opening?", "c9e832413e9d"))+
            (announce.Checked?("\n" + I18n.Get("The selected device may recognize the service.", "d345f9698038")):"")))return;
        var view=await engine.StartWebRtcSignal(new(session,media,Confirm:true,Discovery:announce.Checked),lifetime.Token);signal=view.Id;
        credentials=engine.WebRtcSignalAccess(new(signal!,true));
        address.Text=credentials.Address;port.Value=credentials.Port;fingerprint.Text=credentials.Fingerprint;code.Text=credentials.Code;
    }
    private async Task Find()
    {
        if(!Confirm((I18n.Get("After the connection has been released from", "52e0635ccd91") + " ")+peer+(" " + I18n.Get("Search for the selected adapter?", "e7bd5e877abd"))))return;
        var services=await engine.DiscoverWebRtcSignal(new(session,media,Confirm:true),lifetime.Token);
        if(IsDisposed)return;
        found.Items.Clear();
        foreach(var service in services)found.Items.Add(new SignalChoice(service));
        if(services.Length==1)found.SelectedIndex=0;
        status.Text=services.Length==0?I18n.Get("No suitable connection release was found.", "3173eacf774e"):services.Length+
            (" " + I18n.Get("Release(s). transfer TLS fingerprint and code from the selected device.", "79f7adc2a1e8"));
    }
    private void Paste()
    {
        if(!Clipboard.ContainsText())return;
        string text=Clipboard.GetText();
        if(text.Length>4096)throw new FormatException(I18n.Get("Invalid WebRTC connection data.", "6c01aa5d2d50"));
        var value=JsonSerializer.Deserialize<WebRtcSignalCredentials>(text,Storage.Json)??throw new FormatException("Invalid WebRTC connection data.");
        if(!IPAddress.TryParse(value.Address,out var offered)||!IPAddress.TryParse(peer,out var chosen)||
            !offered.GetAddressBytes().AsSpan().SequenceEqual(chosen.GetAddressBytes())||value.Until<=DateTimeOffset.UtcNow)
            throw new FormatException(I18n.Get("The connection data belong to another remote location or have expired.", "f4f751e7e54c"));
        port.Value=Math.Clamp(value.Port,0,65535);fingerprint.Text=value.Fingerprint;code.Text=value.Code;
    }
    private async Task Connect()
    {
        if(!Confirm((I18n.Get("Connection data with the confirmed remote", "b4ed081bcaf3") + " ")+peer+(" " + I18n.Get("Exchange?", "003942e36861"))))return;
        bool connected=await engine.ConnectWebRtcSignal(new(session,(int)port.Value,fingerprint.Text,code.Text,media,true),lifetime.Token);
        if(connected){code.Clear();DialogResult=DialogResult.OK;}
    }
    private async Task Stop()
    {
        if(signal!=null&&Confirm(I18n.Get("Close the temporary connection release?", "2d9ff137877a")))
        {await engine.StopWebRtcSignal(new(signal,true),lifetime.Token);signal=null;credentials=null;code.Clear();}
    }
    private void RefreshView()
    {
        if(IsDisposed)return;
        if(LocalUsers.Locked||LocalSessionGuard.Covered){code.Clear();credentials=null;Close();return;}
        try
        {
            var view=engine.WebRtcSignalCurrent();
            bool active=offer&&signal!=null&&view.Id==signal&&view.State is "listening" or "exchanging";
            if(view.Id==signal&&signal!=null||!offer&&view.Session==session)
                status.Text=view.Issue??(view.State switch
                {
                    "listening"=>(I18n.Get("Wait for the selected device ·", "266df3cecf9c") + " ")+Math.Max(0,(int)((view.Until??DateTimeOffset.UtcNow)-DateTimeOffset.UtcNow).TotalSeconds)+" s",
                    "connecting"=>I18n.Get("Connection …", "d763d79afe32"),"exchanging"=>I18n.Get("Give encrypted connection data …", "69dde02d6bdf"),"completed"=>I18n.Get("Connection set up", "8864fe63becb"),
                    _=>I18n.Get("Connection release ended", "7846d4980584")
                });
            else if(offer&&signal==null)status.Text=I18n.Get("No active connection release", "ad7b111327d1");
            copy.Enabled=active&&!busy&&credentials!=null;stop.Enabled=active&&!busy;
            connect.Enabled=!offer&&!busy;paste.Enabled=!offer&&!busy;
            start.Enabled=announce.Enabled=offer&&!active&&!busy;
            find.Enabled=found.Enabled=!offer&&!busy;
            if(offer&&!active&&!busy){credentials=null;code.Clear();}
        }
        catch(Exception error)when(error is not OutOfMemoryException){status.Text=I18n.Display(error.Message);}
    }
}
