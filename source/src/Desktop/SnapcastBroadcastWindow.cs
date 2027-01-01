using MultiTunnelDL.Core;

internal sealed class SnapcastBroadcastWindow:Form
{
    private sealed record AdapterChoice(LocalLinkAdapter Adapter)
    {public override string ToString()=>Adapter.Name+" · "+Adapter.Address;}
    private readonly Engine engine;
    private readonly AirPlayReceiveStatus? session;
    private readonly AirPlayReceiveOffer? offer;
    private readonly TextBox file=new(){Dock=DockStyle.Fill,AccessibleName=I18n.Get("Local audio file", "17b6fd7ea136")};
    private readonly ComboBox adapters=new(){Dock=DockStyle.Fill,DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="Heimnetzadapter"};
    private readonly NumericUpDown port=Number("Snapcast-Audioport",1,65535,1704);
    private readonly NumericUpDown buffer=Number(I18n.Get("Common buffer in milliseconds", "cf974bc8fece"),250,5000,1000);
    private readonly NumericUpDown minutes=Number(I18n.Get("Release time in minutes", "6833d37ca975"),1,120,30);
    private readonly NumericUpDown waiting=Number(I18n.Get("Waiting for recipients in seconds", "ff9e1495a471"),5,300,120);
    private readonly CheckBox plain=new(){AutoSize=true,Text=I18n.Get("Allow unencrypted audio transmission in the selected home network", "14d09a8af950")};
    private readonly DataGridView targets=new(){Dock=DockStyle.Fill,AllowUserToAddRows=true,AllowUserToDeleteRows=true,
        AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,AccessibleName=I18n.Get("Confirmed Snapcast receivers", "50fa03d2e906"),SelectionMode=DataGridViewSelectionMode.FullRowSelect};
    private readonly ListView recipients=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,HideSelection=false,
        MultiSelect=false,AccessibleName=I18n.Get("Snapcast recipient status", "703546dcc3de")};
    private sealed record CodecChoice(string Id,string Name,bool Available)
    {public override string ToString()=>Name+(Available?"":(" " + I18n.Get("· Duration is missing", "a616e828b2be")));}
    private readonly ComboBox codec=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=220,AccessibleName="Snapcast-Ausgabecodec"};
    private readonly NumericUpDown opusBitrate=Number("Opus-Bitrate in kbit/s",6,512,192);
    private readonly NumericUpDown opusComplexity=Number(I18n.Get("Opus complexity", "0479df217997"),0,10,8);
    private readonly NumericUpDown vorbisQuality=new(){Minimum=-.1m,Maximum=1,Value=.6m,Increment=.1m,DecimalPlaces=1,Width=85,AccessibleName=I18n.Get("Vorbis quality", "1141f294d3da")};
    private readonly NumericUpDown flacPredictor=Number(I18n.Get("FLAC maximum predictor order", "90d73a2103a5"),0,4,2);
    private readonly NumericUpDown minimumReady=Number(I18n.Get("At least simultaneously ready recipients", "c798a60edc88"),1,8,1);
    private readonly CheckBox pauseFile=new(){Text=I18n.Get("Pausing file in case of missing recipients", "12fbda8a2323"),Checked=true,AutoSize=true};
    private readonly Label codecHint=new(){AutoSize=true,AccessibleName=I18n.Get("Audio encoder availability", "a736c27be6f0")};
    private readonly Label status=new(){AutoSize=true,UseMnemonic=false,AccessibleName=I18n.Get("Snapcast Audio Sharing Status", "ea683239e85a")};
    private readonly Button start=MainWindow.Button(I18n.Get("Preview and start …", "97316f3b5d47"),true);
    private readonly Button stop=MainWindow.Button(I18n.Get("End of release", "5fe2681d3307"));
    private readonly Button update=MainWindow.Button(I18n.Get("Change of recipients …", "fff73c14cde4"));
    private readonly NumericUpDown latency=Number(I18n.Get("Individual latency compensation in milliseconds", "7f936842ee46"),-1000,2000,0);
    private readonly NumericUpDown volume=Number(I18n.Get("Receiver volume", "d5d5a728b25b"),0,100,100);
    private readonly CheckBox muted=new(){AutoSize=true,Text=I18n.Get("Silent", "d9b25d566f67"),AccessibleName=I18n.Get("Mute receiver", "ecb4e6fd5f7e")};
    private readonly System.Windows.Forms.Timer timer=new(){Interval=500};
    private readonly TabControl tabs=new(){Dock=DockStyle.Fill};
    private SnapcastBroadcastStatus last=new();
    private bool busy,refreshing;

    internal SnapcastBroadcastWindow(Engine engine,AirPlayReceiveStatus? session=null,AirPlayReceiveOffer? offer=null)
    {
        this.engine=engine;this.session=session;this.offer=offer;
        ServicesWindow.Style(this,I18n.Get("Snapcast · Share multi-room audio", "f1dd3d89d76d"),new Size(960,650));
        MinimumSize=new Size(700,480);
        foreach(var adapter in Engine.DeviceLinkAdapters())adapters.Items.Add(new AdapterChoice(adapter));
        if(adapters.Items.Count>0)adapters.SelectedIndex=0;
        if(session?.Adapter!=null)
            for(int index=0;index<adapters.Items.Count;index++)
                if(adapters.Items[index] is AdapterChoice item&&item.Adapter.Address==session.Adapter){adapters.SelectedIndex=index;break;}
        var setup=new TabPage(I18n.Get("Prepare audio release", "270fc8c2ef4b"));
        var monitor=new TabPage(I18n.Get("Recipients and status", "c4d1145d8367"));
        tabs.TabPages.Add(setup);tabs.TabPages.Add(monitor);
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=12,Padding=new Padding(10)};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,210));grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        for(int i=0;i<12;i++)grid.RowStyles.Add(new RowStyle(i==10?SizeType.Percent:SizeType.AutoSize,i==10?100:0));
        void Row(int row,string label,Control control)
        {
            grid.Controls.Add(new Label{Text=label,AutoSize=true,Anchor=AnchorStyles.Left},0,row);grid.Controls.Add(control,1,row);
        }
        var choose=MainWindow.Button(I18n.Get("Select the file …", "b1897ca551d8"));
        if(offer!=null){file.Text=offer.Title;file.ReadOnly=true;choose.Enabled=false;file.AccessibleName=I18n.Get("Confirmed AirPlay Audio Offer", "9d425ebbc240");}
        choose.Click+=(_,_)=>{using var dialog=new OpenFileDialog{Title=I18n.Get("Select local audio source", "47ddbc5bd6f6"),CheckFileExists=true};if(dialog.ShowDialog(this)==DialogResult.OK)file.Text=dialog.FileName;};
        var fileRow=new TableLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2};
        fileRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));fileRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        fileRow.Controls.Add(file,0,0);fileRow.Controls.Add(choose,1,0);
        Row(0,offer==null?I18n.Get("Local file", "1f4c4343d60b"):I18n.Get("AirPlay offer", "cca7d2b9ae7c"),fileRow);Row(1,"Adapter",adapters);Row(2,"Audioport",port);Row(3,"Audiopuffer (ms)",buffer);
        Row(4,I18n.Get("Minutes", "135cc4d303fb"),minutes);Row(5,I18n.Get("Receiver waiting time (s)", "cf43aeff2464"),waiting);Row(6,I18n.Get("Connection", "036781f17340"),plain);
        bool compressed=engine.SnapcastCapabilities().BroadcastCodecs?.Contains("opus")==true;
        codec.Items.AddRange([new CodecChoice("pcm","PCM · unkomprimiert",true),new CodecChoice("flac",I18n.Get("FLAC · loss-free", "87d96241e665"),true),
            new CodecChoice("opus","Opus",compressed),new CodecChoice("ogg","Ogg Vorbis",compressed)]);
        codec.SelectedIndex=0;Row(7,"Ausgabecodec",codec);
        var options=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        options.Controls.AddRange([new Label{Text="Opus kbit/s",AutoSize=true},opusBitrate,new Label{Text=I18n.Get("Complexity", "b39a3cb16d12"),AutoSize=true},opusComplexity,
            new Label{Text=I18n.Get("Vorbis quality", "1141f294d3da"),AutoSize=true},vorbisQuality,new Label{Text=I18n.Get("FLAC predictor", "5bce5f85af6e"),AutoSize=true},flacPredictor,codecHint]);
        Row(8,I18n.Get("Audio quality", "0a6a956ebfb3"),options);codec.SelectedIndexChanged+=(_,_)=>RefreshStatus();
        var groupOptions=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        groupOptions.Controls.AddRange([new Label{Text=I18n.Get("Ready recipients at least", "0c3941913fbc"),AutoSize=true},minimumReady,pauseFile]);
        Row(9,"Mehrraum",groupOptions);pauseFile.Enabled=offer==null;
        targets.Columns.Add(new DataGridViewTextBoxColumn{Name="Peer",HeaderText=I18n.Get("Private Recipient IP", "cbd5a405a5cc"),FillWeight=40});
        targets.Columns.Add(new DataGridViewTextBoxColumn{Name="Client",HeaderText="Client-ID (optional)",FillWeight=30});
        targets.Columns.Add(new DataGridViewTextBoxColumn{Name="Latency",HeaderText=I18n.Get("Latency (ms)", "ee8a80c9aace"),FillWeight=12});
        targets.Columns.Add(new DataGridViewTextBoxColumn{Name="Volume",HeaderText=I18n.Get("Volume %", "d567dd7aeb01"),FillWeight=12});
        targets.Columns.Add(new DataGridViewCheckBoxColumn{Name="Mute",HeaderText=I18n.Get("Silent", "d9b25d566f67"),FillWeight=8});
        targets.DefaultValuesNeeded+=(_,e)=>{e.Row.Cells[2].Value="0";e.Row.Cells[3].Value="100";e.Row.Cells[4].Value=false;};
        grid.Controls.Add(targets,0,10);grid.SetColumnSpan(targets,2);
        grid.Controls.Add(start,1,11);setup.Controls.Add(grid);
        var view=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new Padding(10)};
        view.RowStyles.Add(new RowStyle(SizeType.AutoSize));view.RowStyles.Add(new RowStyle(SizeType.Percent,100));view.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        view.Controls.Add(status,0,0);
        recipients.Columns.Add(I18n.Get("Recipient", "2f3ce594bc51"),170);recipients.Columns.Add(I18n.Get("Device", "b32db78620d9"),180);recipients.Columns.Add("Status",110);
        recipients.Columns.Add(I18n.Get("Latent", "9addcbc9817b"),85);recipients.Columns.Add(I18n.Get("Volume", "3d1236b60cb9"),85);recipients.Columns.Add(I18n.Get("Sent", "4b6a7afab7b4"),120);recipients.Columns.Add("Zeitproben",85);recipients.Columns.Add("Puffer",80);recipients.Columns.Add("Neuverbunden",90);recipients.Columns.Add(I18n.Get("Note:", "2e2011d96a41"),220);
        view.Controls.Add(recipients,0,1);
        var controls=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,WrapContents=true};
        controls.Controls.AddRange([new Label{Text=I18n.Get("Latency (ms)", "ee8a80c9aace"),AutoSize=true,Anchor=AnchorStyles.Left},latency,
            new Label{Text=I18n.Get("Volume %", "d567dd7aeb01"),AutoSize=true,Anchor=AnchorStyles.Left},volume,muted,update,stop]);
        view.Controls.Add(controls,0,2);monitor.Controls.Add(view);Controls.Add(tabs);
        start.Click+=(_,_)=>Safe(Start);stop.Click+=(_,_)=>Safe(Stop);
        recipients.SelectedIndexChanged+=(_,_)=>{if(!refreshing)FillSelected();};
        update.Click+=async(_,_)=>await UpdateRecipient();
        timer.Tick+=(_,_)=>RefreshStatus();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();};
        Shown+=(_,_)=>{RefreshStatus();if(Active(last.State))tabs.SelectedIndex=1;timer.Start();};
    }
    private static NumericUpDown Number(string name,int minimum,int maximum,int value)=>new()
    {AccessibleName=name,Minimum=minimum,Maximum=maximum,Value=value,Width=110};
    private static bool Active(string state)=>state is "opening" or "waiting" or "waiting-receivers" or "streaming" or "paused" or "draining";
    private bool Unlocked()=>!LocalUsers.Locked&&!LocalSessionGuard.Covered;
    private bool Confirm(string message)=>Unlocked()&&MessageBox.Show(this,message,Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes;
    private void Safe(Action action)
    {
        if(!Unlocked()||busy)return;
        try{action();}catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(this,I18n.Display(error.Message),Text);}
        if(!IsDisposed)RefreshStatus();
    }
    private SnapcastBroadcastRequest Request()
    {
        targets.EndEdit();
        if(adapters.SelectedItem is not AdapterChoice selected)throw new FormatException(I18n.Get("Select a local adapter.", "acd80439d2b0"));
        var peers=new List<SnapcastBroadcastTarget>();
        foreach(DataGridViewRow row in targets.Rows)
        {
            if(row.IsNewRow)continue;
            string peer=Convert.ToString(row.Cells[0].Value)?.Trim()??"";
            string? client=Convert.ToString(row.Cells[1].Value)?.Trim();
            string delay=Convert.ToString(row.Cells[2].Value)??"",gain=Convert.ToString(row.Cells[3].Value)??"";
            if(peer.Length==0||!int.TryParse(delay,out int ms)||!int.TryParse(gain,out int level))
                throw new FormatException(I18n.Get("Check IP address, latency and volume in each receiver line.", "b7605083ca61"));
            peers.Add(new(peer,string.IsNullOrWhiteSpace(client)?null:client,ms,level,row.Cells[4].Value is true));
        }
        return new(offer==null?file.Text:null,selected.Adapter.Address,peers.ToArray(),selected.Adapter.Id,(int)port.Value,(int)buffer.Value,
            (int)minutes.Value,(int)waiting.Value,plain.Checked,Session:session?.Id,Offer:offer?.Id,OfferRevision:offer?.Revision,Codec:(codec.SelectedItem as CodecChoice)?.Id??"pcm",
            OpusBitrate:(int)opusBitrate.Value*1000,OpusComplexity:(int)opusComplexity.Value,VorbisQuality:(double)vorbisQuality.Value,FlacPredictor:(int)flacPredictor.Value,MinimumReady:(int)minimumReady.Value,PauseFileOnDisconnect:pauseFile.Checked);
    }
    private void Start()
    {
        var request=Request();var review=engine.PreviewSnapcastBroadcast(request);
        string peers=string.Join(Environment.NewLine,review.Targets.Select(item=>item.Peer+" · "+item.Volume+" % · "+item.LatencyMs+" ms"+
            (item.ClientId==null?"":" · "+item.ClientId)));
        if(!Confirm((review.SourceKind=="airplay"?I18n.Get("Share the current AirPlay audio offering via Snapcast?", "aece5e92af02"):I18n.Get("Share this local file via Snapcast?", "bc3117015d3b"))+
            Environment.NewLine+(review.SourceKind=="airplay"?review.File:Path.GetFileName(review.File))+
            Environment.NewLine+review.Adapter+":"+review.Port+" · "+review.BufferMs+" ms Puffer · "+review.Codec+Environment.NewLine+peers+
            Environment.NewLine+"The receivers connect themselves. The audio channel is unencrypted."))return;
        engine.StartSnapcastBroadcast(request with{Revision=review.Revision,Confirm=true});
        tabs.SelectedIndex=1;
    }
    private void Stop()
    {
        if(last.Id!=null&&Confirm(I18n.Get("End your own Snapcast audio release now?", "02b82670c215")))engine.StopSnapcastBroadcast(new(last.Id,true));
    }
    private SnapcastBroadcastPeerStatus? Selected()=>recipients.SelectedItems.Count==1?recipients.SelectedItems[0].Tag as SnapcastBroadcastPeerStatus:null;
    private void FillSelected()
    {
        var peer=Selected();
        update.Enabled=peer!=null&&Active(last.State)&&!busy;
        if(peer==null)return;
        latency.Value=Math.Clamp(peer.LatencyMs,(int)latency.Minimum,(int)latency.Maximum);
        volume.Value=Math.Clamp(peer.Volume,0,100);muted.Checked=peer.Muted;
    }
    private async Task UpdateRecipient()
    {
        if(!Unlocked()||busy||last.Id==null||Selected() is not {} peer)return;
        if(!Confirm((I18n.Get("The playback settings for", "61228bed3039") + " ")+peer.Peer+(" " + I18n.Get("change?", "84811ff5da73"))))return;
        busy=true;update.Enabled=false;
        try
        {
            if(!await engine.UpdateSnapcastBroadcast(new(last.Id,peer.Peer,(int)latency.Value,(int)volume.Value,muted.Checked,true)))
                throw new IOException(I18n.Get("The confirmed recipient is no longer available.", "0a7550a3c3f8"));
        }
        catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)MessageBox.Show(this,I18n.Display(error.Message),Text);}
        finally{busy=false;if(!IsDisposed)RefreshStatus();}
    }
    private static string StateName(string state)=>state switch
    {
        "idle"=>"Ready","opening"=>I18n.Get("It is opened", "ab6cbb5e1c3d"),"waiting"=>I18n.Get("Waiting for recipients", "f1bf2b321c15"),"connecting"=>I18n.Get("Connect", "0eefbbbcecf6"),
        "synchronizing"=>"Zeitabgleich","ready"=>"Ready","playing"=>I18n.Get("Playback", "033e8fc05dca"),"streaming"=>I18n.Get("Audio is transmitted", "4cddb91c571a"),
        "waiting-receivers"=>I18n.Get("Wait for recipients", "4351efeea83a"),"paused"=>"Paused","draining"=>I18n.Get("Audio buffer is played", "abfa6ab08839"),"completed"=>"Finished","stopped"=>"Ended","disconnected"=>I18n.Get("Separately", "b0caf73f4640"),"failed"=>I18n.Get("Error", "f6cc01cb7edb"),_=>state
    };
    private void RefreshStatus()
    {
        if(!Unlocked()||IsDisposed)return;
        string? previousId=last.Id;last=engine.SnapcastBroadcastCurrent();bool active=Active(last.State);
        bool expired=offer!=null&&offer.Deadline<=DateTimeOffset.UtcNow;
        var selectedCodec=codec.SelectedItem as CodecChoice;
        start.Enabled=!active&&!busy&&!expired&&selectedCodec?.Available==true;stop.Enabled=active&&!busy;targets.ReadOnly=active;
        codec.Enabled=!active&&!busy;minimumReady.Enabled=codec.Enabled;pauseFile.Enabled=codec.Enabled&&offer==null;opusBitrate.Enabled=opusComplexity.Enabled=codec.Enabled&&selectedCodec?.Id=="opus";
        vorbisQuality.Enabled=codec.Enabled&&selectedCodec?.Id=="ogg";flacPredictor.Enabled=codec.Enabled&&selectedCodec?.Id=="flac";
        codecHint.Text=selectedCodec?.Available==false?I18n.Get("Update Snapcast Codec Runtime in Media Dependencies.", "86d61b343f12"):"";
        status.Text=StateName(last.State)+(last.File==null?"":" · "+last.File)+(last.Address==null?"":" · "+last.Address+":"+last.Port)+
            (last.Frames==0?"":" · "+TimeSpan.FromSeconds(last.Frames/48000d).ToString(@"hh\:mm\:ss"))+
            (last.Id==null?"":" · "+last.Codec+" · "+TheaterMediaOptionsWindow.Bytes(last.EncodedBytes)+" codiert")+
            (last.SourceKind=="airplay"?" · AirPlay "+last.SourceVolume+" %":"")+
            (last.Issue==null?"":" · "+last.Issue);
        if(offer!=null&&!active&&last.Offer!=offer.Id)
            status.Text=expired?I18n.Get("The AirPlay offer has expired.", "77d3f48ca58d"):offer.Title+(" " + I18n.Get("· Still", "e4bdf821cdf5") + " ")+
                Math.Max(0,(int)(offer.Deadline-DateTimeOffset.UtcNow).TotalSeconds)+(" " + I18n.Get("s for release", "197dfc64cdaa"));
        var visible=last.Targets??[];
        string? selected=Selected()?.Peer;
        bool same=previousId==last.Id&&recipients.Items.Count==visible.Length&&
            recipients.Items.Cast<ListViewItem>().Select(item=>(item.Tag as SnapcastBroadcastPeerStatus)?.Peer)
                .SequenceEqual(visible.Select(peer=>peer.Peer));
        refreshing=true;recipients.BeginUpdate();
        try
        {
            if(!same)recipients.Items.Clear();
            for(int index=0;index<visible.Length;index++)
            {
                var peer=visible[index];
                string[] values=[peer.Peer,peer.Name??peer.ClientId??"",StateName(peer.State),peer.LatencyMs+" ms",
                    peer.Muted?I18n.Get("Silent", "d9b25d566f67"):peer.Volume+" %",peer.Bytes.ToString("N0")+" B",peer.TimeSamples.ToString(),peer.QueuedChunks.ToString(),peer.Reconnects.ToString(),peer.Issue??""];
                if(same)
                {
                    var entry=recipients.Items[index];entry.Tag=peer;
                    for(int column=0;column<values.Length;column++)
                        if(entry.SubItems[column].Text!=values[column])entry.SubItems[column].Text=values[column];
                }
                else
                {
                    var entry=new ListViewItem(values){Tag=peer};
                    recipients.Items.Add(entry);if(peer.Peer==selected&&previousId==last.Id)entry.Selected=true;
                }
            }
        }
        finally{recipients.EndUpdate();refreshing=false;}
        if(!same)FillSelected();
        update.Enabled=Selected()!=null&&active&&!busy;
    }
}
