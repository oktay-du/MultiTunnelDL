using MultiTunnelDL.Core;

internal sealed class SoundBridgeOfferWindow:Form
{
    private sealed record Choice(string Id,string Name){public override string ToString()=>Name;}
    private readonly Engine engine;
    private readonly TvStation? station;
    private readonly ComboBox devices=new(){Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("SoundBridge receiver", "e6d44fb1e8cd")};
    private readonly ComboBox routes=new(){Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName=I18n.Get("Protected radio tunnel", "48640e4ff06f")};
    private readonly TextBox file=new(){Dock=DockStyle.Fill,ReadOnly=true,AccessibleName=I18n.Get("Selected audio file", "b9429c954350")};
    private readonly NumericUpDown minutes=new(){Minimum=1,Maximum=240,Value=120,Width=110,AccessibleName=I18n.Get("Release time in minutes", "6833d37ca975")};
    private readonly Label status=new(){AutoSize=true,MaximumSize=new Size(570,0),AccessibleName=I18n.Get("SoundBridge Sharing Status", "98fe6a82d1cc")};
    private readonly Button start=MainWindow.Button(I18n.Get("Reproduction …", "542557ff0441"),true),stop=MainWindow.Button(I18n.Get("End of release …", "6ad203b7640f"));
    private readonly CancellationTokenSource lifetime=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=500};
    private bool busy;

    internal SoundBridgeOfferWindow(Engine engine,string? preferred=null,TvStation? station=null,string? route=null)
    {
        this.engine=engine;this.station=station;
        ServicesWindow.Style(this,I18n.Get("SoundBridge · Audio", "ad3cac5d1e7e"),new Size(670,340));MinimumSize=new Size(530,290);
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,AutoScroll=true,Padding=new Padding(11)};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,145));grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        void Row(string name,Control control)
        {
            int row=grid.RowCount++;
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.Controls.Add(new Label{AutoSize=true,Text=name,Anchor=AnchorStyles.Left},0,row);
            grid.Controls.Add(control,1,row);
        }
        foreach(var profile in engine.PrivateMediaProfiles().Where(item=>item.Kind=="soundbridge"))
            devices.Items.Add(new Choice(profile.Id,profile.Name+" · "+profile.Peer));
        if(devices.Items.Count>0)devices.SelectedIndex=0;
        for(int i=0;i<devices.Items.Count;i++)if(devices.Items[i] is Choice choice&&choice.Id==preferred)devices.SelectedIndex=i;
        Row(I18n.Get("Recipient", "2f3ce594bc51"),devices);
        if(station==null)
        {
            var select=MainWindow.Button(I18n.Get("Select the file …", "b1897ca551d8"));
            select.Click+=(_,_)=>{
                using var dialog=new OpenFileDialog{Filter="SoundBridge-Audio|*.mp3;*.aac;*.m4a;*.m4b;*.wav;*.aiff;*.aif;*.wma|All files|*.*"};
                if(dialog.ShowDialog(this)==DialogResult.OK)file.Text=dialog.FileName;
            };
            var source=new TableLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,ColumnCount=2};
            source.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));source.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            source.Controls.Add(file,0,0);source.Controls.Add(select,1,0);Row(I18n.Get("Local file", "1f4c4343d60b"),source);
        }
        else
        {
            Row(I18n.Get("Radio stations", "58d3ddd0398e"),new Label{Text=station.Name,AutoSize=true,UseMnemonic=false});
            foreach(var profile in engine.Snapshot().Profiles.Where(item=>item.Enabled&&!item.TorrentOnly&&item.Type!="tor"&&item.Id!="direct"))
                routes.Items.Add(new Choice(profile.Id,profile.Name));
            for(int i=0;i<routes.Items.Count;i++)if(routes.Items[i] is Choice choice&&choice.Id==route)routes.SelectedIndex=i;
            Row("Tunnel",routes);
        }
        Row(I18n.Get("Duration (minutes)", "99a6d467e270"),minutes);
        var buttons=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Fill};buttons.Controls.AddRange([start,stop]);
        Row("",buttons);Row("Status",status);Controls.Add(grid);
        start.Click+=async(_,_)=>await Run(Start);
        stop.Click+=async(_,_)=>await Run(Stop);
        timer.Tick+=(_,_)=>RefreshStatus();timer.Start();RefreshStatus();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Cancel();lifetime.Dispose();};
    }

    private bool Unlocked()=>!LocalSessionGuard.Covered&&!LocalUsers.Locked;
    private async Task Run(Func<Task> action)
    {
        if(busy||!Unlocked())return;
        busy=true;start.Enabled=stop.Enabled=false;
        try{await action();}
        catch(OperationCanceledException){}
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)MessageBox.Show(this,I18n.Display(error.Message),"SoundBridge");}
        finally{busy=false;if(!IsDisposed)RefreshStatus();}
    }
    private async Task Start()
    {
        if(devices.SelectedItem is not Choice device)throw new FormatException(I18n.Get("Select a SoundBridge device profile.", "f8a0a9f63f7e"));
        var request=new SoundBridgeOfferRequest(device.Id,station==null?file.Text:null,station?.SourceId,station?.Id,
            station==null?null:(routes.SelectedItem as Choice)?.Id,(int)minutes.Value);
        var review=engine.PreviewSoundBridgeOffer(request);
        string question=review.Title+" auf "+review.Device+" ("+review.Receiver+I18n.Get(") and replace its playlist?", "f9629bcf7b40")+
            (review.Route==null?"":("\n" + I18n.Get("Radio stations only via", "634c8ddabbe1") + " ")+review.Route)+
            ("\n" + I18n.Get("File or stream sharing ends after", "9be18720956a") + " ")+review.Minutes+(" " + I18n.Get("Minutes. An existing SoundBridge release will be replaced.", "1b61cc950572"));
        if(MessageBox.Show(this,question,"SoundBridge",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        status.Text=I18n.Get("Audio release is being prepared …", "dcdadfcf7427");
        await engine.StartSoundBridgeOffer(request with{Revision=review.Revision,Confirm=true},lifetime.Token);
    }
    private async Task Stop()
    {
        var current=engine.SoundBridgeOfferCurrent();
        if(current.Id==null)return;
        if(MessageBox.Show(this,I18n.Get("The audio release for “", "d95a43091d4d")+current.Title+I18n.Get("‘End it?’", "a329c2cf8cd2"),"SoundBridge",
            MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        await engine.StopSoundBridgeOffer(new(current.Id,true),lifetime.Token);
    }
    private void RefreshStatus()
    {
        if(IsDisposed||busy)return;
        if(!Unlocked()){start.Enabled=stop.Enabled=false;status.Text=I18n.Get("Profile locked", "60a543216ece");return;}
        try
        {
            var current=engine.SoundBridgeOfferCurrent();
            start.Enabled=devices.SelectedItem!=null;stop.Enabled=current.State=="offered";
            status.Text=current.State=="offered"?
                (I18n.Get("Released ·", "5c64b834ad7d") + " ")+current.Title+" · "+current.Format+(" " + I18n.Get("· up to", "53ce79cba12a") + " ")+current.Until?.ToLocalTime().ToString("t")+
                (current.Route==null?"":" · "+current.Route)+(current.Issue==null?"":"\n"+current.Issue):
                devices.Items.Count==0?I18n.Get("First, set up a SoundBridge profile under Local Media Devices.", "4e128660d1b4"):I18n.Get("No active audio release.", "387097d35e66");
        }
        catch(Exception error)when(error is not OutOfMemoryException){start.Enabled=stop.Enabled=false;status.Text=I18n.Display(error.Message);}
    }
}
