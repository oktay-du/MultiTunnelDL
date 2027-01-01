using MultiTunnelDL.Core;

internal sealed class XiaomiLyraLoginWindow:Form
{
    private sealed record LoginRegion(string Id,string Name){public override string ToString()=>Name;}
    private readonly Engine engine;
    private readonly ComboBox routes=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=300,DisplayMember="Name",AccessibleName=I18n.Get("Protected Xiaomi registration tunnel", "d6f4f2c1313b")};
    private readonly ComboBox regions=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=160,AccessibleName="Xiaomi-Dienstregion"};
    private readonly CheckBox send=new(){Text=I18n.Get("Transmission identity", "3bff92bc1c9f"),Checked=true,AutoSize=true};
    private readonly CheckBox receive=new(){Text=I18n.Get("Receiving identity", "3e4c240f22d0"),Checked=true,AutoSize=true};
    private readonly PictureBox image=new(){Dock=DockStyle.Fill,SizeMode=PictureBoxSizeMode.Zoom,TabStop=false,AccessibleName=I18n.Get("Xiaomi registration QR code", "288108142519")};
    private readonly Label status=new(){Dock=DockStyle.Fill,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("Xiaomi registration status", "e17379cf5fbc")};
    private readonly Label identities=new(){Dock=DockStyle.Fill,UseMnemonic=false,AccessibleName=I18n.Get("Registered Xiaomi device identities", "b8fd0fe9cd8e")};
    private readonly Button start=MainWindow.Button(I18n.Get("Starting QR registration …", "f29b47fa05f1"),true),cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
    private readonly System.Windows.Forms.Timer timer=new(){Interval=500};
    private string? shown;
    internal XiaomiLyraLoginWindow(Engine engine)
    {
        this.engine=engine;
        ServicesWindow.Style(this,I18n.Get("Signing up for a Xiaomi account", "3d2b6b008744"),new Size(740,680));
        MinimumSize=new Size(570,490);
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=5,Padding=new Padding(12)};
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent,100));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        routes.Items.AddRange(engine.Snapshot().Profiles.Where(profile=>profile.Enabled&&!profile.TorrentOnly&&profile.Type!="tor"&&
            profile.Id!=Engine.DirectRoute).Cast<object>().ToArray());
        regions.Items.AddRange(new object[]{new LoginRegion("de",I18n.Get("Europe / Germany", "90b217a5e455")),new LoginRegion("cn","China"),new LoginRegion("sg",I18n.Get("Singapore", "8b0f8751e01e")),
            new LoginRegion("ru",I18n.Get("Russia", "273ebf746efe")),new LoginRegion("i2",I18n.Get("India", "5ddccc3890e8")),new LoginRegion("us","USA")});
        regions.SelectedIndex=0;
        if(routes.Items.Count>0)routes.SelectedIndex=0;
        var options=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        options.Controls.AddRange([routes,regions,send,receive,start,cancel]);root.Controls.Add(options,0,0);
        root.Controls.Add(new Label{AutoSize=true,Text=I18n.Get("Confirm QR code with your Xiaomi account. Device identities are stored locally.", "394d5f53a6ad")},0,1);
        root.Controls.Add(image,0,2);root.Controls.Add(identities,0,3);root.Controls.Add(status,0,4);Controls.Add(root);
        start.Click+=(_,_)=>Safe(Start);cancel.Click+=(_,_)=>Safe(()=>
        {
            var current=engine.XiaomiLyraLoginCurrent();
            if(current.Id!=null)engine.StopXiaomiLyraLogin(new(current.Id,true));
        });
        send.CheckedChanged+=(_,_)=>RefreshStatus();receive.CheckedChanged+=(_,_)=>RefreshStatus();
        routes.SelectedIndexChanged+=(_,_)=>RefreshStatus();timer.Tick+=(_,_)=>RefreshStatus();timer.Start();
        FormClosing+=(_,_)=>Safe(()=>
        {
            var current=engine.XiaomiLyraLoginCurrent();
            if(current.Id!=null&&Active(current.State))engine.StopXiaomiLyraLogin(new(current.Id,true));
        });
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();ClearImage();};
        RefreshStatus();
    }
    private void Start()
    {
        if(routes.SelectedItem is not ProfileView route||regions.SelectedItem is not LoginRegion region)
            throw new FormatException(I18n.Get("Select protected tunnels and Xiaomi service region.", "d9fe8d67328a"));
        var types=new List<int>();if(send.Checked)types.Add(4);if(receive.Checked)types.Add(21);
        string locale=System.Globalization.CultureInfo.CurrentUICulture.Name;
        var request=new XiaomiLyraLoginRequest(route.Id,region.Id,types.ToArray(),locale.Length==0?"de-DE":locale);
        var review=engine.PreviewXiaomiLyraLogin(request);
        if(MessageBox.Show(this,(I18n.Get("Xiaomi registration and device registration via", "ebd36e1101a7") + " ")+review.RouteName+" ("+region.Name+I18n.Get(") Starting?", "687e9d93a9e1"),
            "Xiaomi account",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes)
            engine.StartXiaomiLyraLogin(request with{Revision=review.Revision,Confirm=true});
    }
    private void Safe(Action action)
    {
        if(LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try{action();}
        catch(Exception error)when(error is not OutOfMemoryException)
        {MessageBox.Show(this,I18n.Display(error.Message),I18n.Get("Xiaomi account", "1335aea18d13"),MessageBoxButtons.OK,MessageBoxIcon.Information);}
        RefreshStatus();
    }
    private static bool Active(string state)=>state is "connecting" or "awaiting-qr" or "registering";
    private void ClearImage()
    {
        var previous=image.Image;image.Image=null;previous?.Dispose();shown=null;
    }
    private void RefreshStatus()
    {
        if(IsDisposed)return;
        if(LocalUsers.Locked||LocalSessionGuard.Covered){ClearImage();return;}
        var current=engine.XiaomiLyraLoginCurrent();
        bool active=Active(current.State);
        routes.Enabled=regions.Enabled=send.Enabled=receive.Enabled=!active;
        start.Enabled=!active&&routes.SelectedItem!=null&&(send.Checked||receive.Checked);
        cancel.Enabled=active;
        if(current.State=="awaiting-qr"&&current.QrAvailable&&current.Id!=null)
        {
            if(shown!=current.Id)
            {
                ClearImage();
                if(engine.XiaomiLyraLoginQr(current.Id) is {} bytes)
                {
                    try
                    {
                        using var stream=new MemoryStream(bytes);
                        using var decoded=Image.FromStream(stream,true,true);
                        if(decoded.Width is >1024 or <1||decoded.Height is >1024 or <1)
                            throw new IOException(I18n.Get("Xiaomi login image is too big.", "decfe2f253d0"));
                        image.Image=new Bitmap(decoded);shown=current.Id;
                    }
                    catch(Exception error)when(error is ArgumentException or IOException)
                    {status.Text=I18n.Get("QR code could not be displayed.", "2d8a4960b893");shown=current.Id;return;}
                }
            }
            int seconds=(int)Math.Clamp((current.Expires.GetValueOrDefault()-DateTimeOffset.UtcNow).TotalSeconds,0,600);
            if(seconds==0)ClearImage();
            status.Text=(I18n.Get("Waiting for Xiaomi confirmation ·", "4d8e051b4259") + " ")+seconds+(" " + I18n.Get("Secondary", "137b664ad5fb"));
        }
        else
        {
            ClearImage();
            status.Text=current.State switch
            {
                "connecting"=>I18n.Get("Opening a protected connection …", "f7b0c5cb8abc"),"registering"=>I18n.Get("Register device identity …", "067fd27f7772"),
                "registered"=>I18n.Get("Registration and registration completed", "83ccfcc8d602"),"partial"=>I18n.Get("Part of the device identities were registered", "8d6894e00e0d"),
                "failed"=>I18n.Get("Xiaomi registration failed", "dd563ded5377"),"cancelled"=>I18n.Get("Application closed", "9c3cf7d027da"),_=>"Ready"
            };
        }
        if(current.Issue!=null)status.Text+=" · "+current.Issue;
        identities.Text=string.Join(" · ",(current.Registered??[]).Select(item=>
            (item.DeviceType==21?I18n.Get("Receive", "20f20868a0fe"):I18n.Get("Send", "079bef4e232f"))+" · "+item.DeviceId+" · "+item.Expires?.LocalDateTime.ToString("g")));
    }
}
