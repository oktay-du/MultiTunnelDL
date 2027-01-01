using MultiTunnelDL.Core;

internal sealed class ObexFtpShareWindow:Form
{
    private readonly Engine engine;
    private readonly TextBox peer=new(){Width=220,AccessibleName=I18n.Get("Bluetooth device address", "495a833f3bdf")};
    private readonly TextBox folder=new(){Width=350,AccessibleName=I18n.Get("Local release folder", "8934f2a9abe0")};
    private readonly TextBox password=new(){Width=220,UseSystemPasswordChar=true,AccessibleName=I18n.Get("Optional OBEX password", "d2fb022a588c")};
    private readonly CheckBox authenticated=new(){Text=I18n.Get("Authenticated Bluetooth connection", "137213a956b4"),Checked=true,AutoSize=true};
    private readonly CheckBox upload=new(){Text=I18n.Get("Allow uploads after individual confirmation", "557d7531c26c"),AutoSize=true};
    private readonly CheckBox manage=new(){Text=I18n.Get("Allow file operations after single confirmation", "4facb3851d10"),AutoSize=true};
    private readonly NumericUpDown minutes=new(){Minimum=1,Maximum=120,Value=15,Width=90,AccessibleName=I18n.Get("Release time in minutes", "6833d37ca975")};
    private readonly NumericUpDown maximum=new(){Minimum=1,Maximum=4095,Value=1024,Width=90,AccessibleName=I18n.Get("File boundary in MiB", "b4781abd8c80")};
    private readonly Label status=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Release status", "b87d569987a5")};
    private readonly TextBox offerText=new(){Multiline=true,ReadOnly=true,Height=110,Width=510,AccessibleName=I18n.Get("Upcoming File Action", "62186c5958fd")};
    private readonly Button start=MainWindow.Button(I18n.Get("Release", "4bdc1659681c"),true),stop=MainWindow.Button(I18n.Get("Close", "b808f6e97075")),
        accept=MainWindow.Button(I18n.Get("Authorisation", "68c6dd2f40d9")),decline=MainWindow.Button(I18n.Get("Decline", "7be75ced7162"));
    private readonly System.Windows.Forms.Timer timer=new(){Interval=300};
    private readonly CancellationTokenSource lifetime=new();
    private ObexFtpShareStatus current=new();
    private bool busy,closing;

    internal ObexFtpShareWindow(Engine engine,string? selectedPeer=null)
    {
        this.engine=engine;
        ServicesWindow.Style(this,I18n.Get("Sharing Bluetooth Folder", "4480a44d5628"),new Size(680,610));
        MinimumSize=new Size(540,470);
        peer.Text=selectedPeer??"";
        var body=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,AutoScroll=true,Padding=new Padding(14)};
        void Row(string title,params Control[] controls)
        {
            var row=new FlowLayoutPanel{AutoSize=true,WrapContents=false};
            row.Controls.Add(new Label{Text=title,Width=115,Margin=new Padding(2,8,2,2)});
            row.Controls.AddRange(controls);body.Controls.Add(row);
        }
        var browse=MainWindow.Button(I18n.Get("Select …", "bdf6776cc67c"));
        browse.Click+=(_,_)=>{using var picker=new FolderBrowserDialog{Description=I18n.Get("Bluetooth Sharing Folder", "8225517c37f8")};if(picker.ShowDialog(this)==DialogResult.OK)folder.Text=picker.SelectedPath;};
        Row(I18n.Get("Device", "b32db78620d9"),peer);Row(I18n.Get("Folder", "33029ba1208b"),folder,browse);Row(I18n.Get("Password", "a36c101570cc"),password);Row(I18n.Get("Duration (min)", "98cd8609b1c6"),minutes);Row(I18n.Get("File size (MiB)", "b891c50ea798"),maximum);
        body.Controls.AddRange([authenticated,upload,manage]);
        var buttons=new FlowLayoutPanel{AutoSize=true};buttons.Controls.AddRange([start,stop]);body.Controls.Add(buttons);
        body.Controls.Add(status);body.Controls.Add(offerText);
        var approvals=new FlowLayoutPanel{AutoSize=true};approvals.Controls.AddRange([accept,decline]);body.Controls.Add(approvals);
        Controls.Add(body);
        start.Click+=async(_,_)=>await Run(async()=>
        {
            var request=new ObexFtpShareRequest(peer.Text,folder.Text,authenticated.Checked,(int)minutes.Value,
                (long)maximum.Value*1048576,upload.Checked,manage.Checked,password.Text);
            var review=engine.PreviewObexFtpShare(request);
            if(!Confirm($"{I18n.Get("Folder", "33029ba1208b")} {review.Folder}\nFor {review.Peer}\n{review.Minutes} {I18n.Get("Release minutes?", "7f31dae4b7ea")}"))return;
            current=await engine.StartObexFtpShare(request with{Revision=review.Revision,Confirm=true},lifetime.Token);
            password.Clear();
        });
        stop.Click+=async(_,_)=>await Run(async()=>{if(current.Id!=null&&Confirm(I18n.Get("Close Bluetooth folder?", "f6253219f396")))
            await engine.StopObexFtpShare(new(current.Id,true),lifetime.Token);});
        accept.Click+=(_,_)=>Decide(true);decline.Click+=(_,_)=>Decide(false);
        timer.Tick+=(_,_)=>RefreshStatus();timer.Start();RefreshStatus();
        FormClosing+=async(_,args)=>
        {
            if(closing)return;
            if(busy){args.Cancel=true;return;}
            if(current.Id==null||current.State is "idle" or "closed")return;
            args.Cancel=true;closing=true;timer.Stop();
            try{await engine.StopObexFtpShare(new(current.Id,true),CancellationToken.None);}
            finally{if(!IsDisposed)Close();}
        };
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Cancel();lifetime.Dispose();};
    }
    private bool Confirm(string message)=>MessageBox.Show(this,message,Text,MessageBoxButtons.YesNo,
        MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
    private async Task Run(Func<Task> action)
    {
        if(busy||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        busy=true;RefreshStatus();
        try{await action();}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or FormatException or InvalidOperationException or OperationCanceledException)
        {if(!IsDisposed)MessageBox.Show(this,I18n.Display(error.Message),Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);}
        finally{busy=false;if(!IsDisposed)RefreshStatus();}
    }
    private void Decide(bool allowed)
    {
        if(busy||LocalUsers.Locked||LocalSessionGuard.Covered||current.Id==null||current.Offer is not {} request)return;
        if(allowed&&!Confirm((I18n.Get("Allow this file action?", "ee7b1682e965") + "\n")+offerText.Text))return;
        try{engine.ApproveObexFtpShare(new(current.Id,request.Id,request.Revision,allowed,true));}
        catch(Exception error)when(error is IOException or FormatException or InvalidOperationException){MessageBox.Show(this,I18n.Display(error.Message),Text);}
        RefreshStatus();
    }
    private void RefreshStatus()
    {
        if(IsDisposed||closing)return;
        bool unlocked=!LocalUsers.Locked&&!LocalSessionGuard.Covered;
        if(unlocked)current=engine.ObexFtpShareCurrent();
        else current=new();
        bool active=current.Id!=null&&current.State is not ("idle" or "closed");
        foreach(Control control in new Control[]{peer,folder,password,authenticated,upload,manage,minutes,maximum})
            control.Enabled=unlocked&&!active&&!busy;
        start.Enabled=unlocked&&!active&&!busy;stop.Enabled=unlocked&&active&&!busy;
        accept.Enabled=decline.Enabled=unlocked&&current.Offer!=null&&!busy;
        status.Text=!unlocked?I18n.Get("Profile locked", "60a543216ece"):!active?I18n.Get("No active folder sharing", "375d7c6bf8ae")+(current.Issue==null?"":" · "+current.Issue):
            $"{current.State} · {current.Peer} · {current.Sent} sent to you · {current.Received} Received · {current.Bytes:N0} Bytes"+
            (current.StagedFiles+current.StagedFolders>0?$" · {current.StagedFiles} Files / {current.StagedFolders} Folders in preparation":"")+
            (current.Issue==null?"":" · "+current.Issue);
        offerText.Text=current.Offer is {} offer?$"{offer.Action}\r\n{offer.RelativeFolder}/{offer.Name}\r\n"+
            (offer.Target==null?"":$"Destination: {offer.Target}\r\n")+(offer.Bytes is long size?$"{size:N0} Bytes · ":"")+
            $"bis {offer.Until.ToLocalTime():HH:mm:ss}":"";
    }
}
