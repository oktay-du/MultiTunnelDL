using MultiTunnelDL.Core;

internal sealed class AirPlayRelayDialog:Form
{
    private sealed record Row(ServiceView Service,LocalLinkAdapter[] Adapters);
    private readonly Engine engine;
    private readonly AirPlayReceiveStatus session;
    private readonly AirPlayReceiveOffer offer;
    private readonly DataGridView targets=new(){Dock=DockStyle.Fill,AutoGenerateColumns=false,AllowUserToAddRows=false,AllowUserToDeleteRows=false,
        RowHeadersVisible=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,AccessibleName=I18n.Get("Audio outputs with adapter, delay and buffer", "be1b12741d45")};
    private readonly NumericUpDown minutes=new(){Minimum=1,Maximum=120,Value=30,Width=70,AccessibleName=I18n.Get("Maximum duration of audio transmission", "aaf490ad7ee0")};
    private readonly Label status=new(){AutoSize=true,UseMnemonic=false,AccessibleName="AirPlay-Audioangebot"};
    private readonly System.Windows.Forms.Timer timer=new(){Interval=250};
    private readonly Button start=MainWindow.Button(I18n.Get("Selected exits start …", "cbb95b5acb26"),true);
    internal AirPlayRelayDialog(Engine engine,AirPlayReceiveStatus session,AirPlayReceiveOffer offer)
    {
        this.engine=engine;this.session=session;this.offer=offer;
        ServicesWindow.Style(this,I18n.Get("AirPlay · Forward audio", "587f57e1cd41"),new Size(1050,520));MinimumSize=new Size(760,380);
        targets.Columns.Add(new DataGridViewCheckBoxColumn{HeaderText=I18n.Get("Active", "8163454f378f"),Width=55,Name="enabled"});
        targets.Columns.Add(new DataGridViewTextBoxColumn{HeaderText=I18n.Get("Playback apparatus", "ffff5f5a56f3"),Width=190,ReadOnly=true});
        targets.Columns.Add(new DataGridViewTextBoxColumn{HeaderText=I18n.Get("Type", "1b024183cb33"),Width=75,ReadOnly=true});
        targets.Columns.Add(new DataGridViewComboBoxColumn{HeaderText=I18n.Get("Private network adapter", "7aab1a096569"),Width=300,DisplayStyle=DataGridViewComboBoxDisplayStyle.DropDownButton});
        targets.Columns.Add(new DataGridViewTextBoxColumn{HeaderText=I18n.Get("Deceleration (ms)", "37881381f8ea"),Width=125});
        targets.Columns.Add(new DataGridViewTextBoxColumn{HeaderText="Startpuffer (ms)",Width=125});
        var adapters=Engine.DeviceLinkAdapters().Where(x=>!x.Address.Contains(':')).ToArray();
        foreach(var device in engine.ListServices().Where(x=>x.Kind is "dlna" or "cast"))
        {
            LocalLinkAdapter[] choices=device.TheaterBinding==null?adapters:adapters.Where(x=>x.Id==device.TheaterBinding.AdapterId&&x.Address==device.TheaterBinding.Adapter).ToArray();
            var labels=choices.Select(x=>x.Name+" · "+x.Address+" · "+x.Id).ToArray();
            var selected=Array.FindIndex(choices,x=>x.Address==session.Adapter);
            if(selected<0&&choices.Length>0)selected=0;
            int index=targets.Rows.Add();
            var row=targets.Rows[index];row.Tag=new Row(device,choices);
            row.Cells[0].Value=false;row.Cells[1].Value=device.Name;row.Cells[2].Value=device.Kind.ToUpperInvariant();
            row.Cells[4].Value="0";row.Cells[5].Value="500";
            var cell=(DataGridViewComboBoxCell)row.Cells[3];cell.Items.AddRange(labels);
            if(selected>=0)cell.Value=labels[selected];else row.Cells[0].ReadOnly=true;
            if(device.TheaterBinding!=null)cell.ReadOnly=true;
        }
        var bottom=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,Padding=new Padding(8),WrapContents=true};
        var cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));cancel.DialogResult=DialogResult.Cancel;
        bottom.Controls.AddRange([new Label{Text=I18n.Get("Minutes", "135cc4d303fb"),AutoSize=true},minutes,start,cancel,status]);
        Controls.Add(targets);Controls.Add(bottom);
        start.Click+=(_,_)=>Start();
        targets.CurrentCellDirtyStateChanged+=(_,_)=>{if(targets.IsCurrentCellDirty)targets.CommitEdit(DataGridViewDataErrorContexts.Commit);};
        targets.CellValueChanged+=(_,_)=>RefreshStatus();
        targets.DataError+=(_,e)=>{e.ThrowException=false;status.Text=I18n.Get("Select a valid value.", "836d2a832d43");};
        timer.Tick+=(_,_)=>RefreshStatus();timer.Start();
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();};
        CancelButton=cancel;RefreshStatus();
    }
    private void RefreshStatus()
    {
        if(IsDisposed||LocalUsers.Locked||LocalSessionGuard.Covered)return;
        int seconds=Math.Max(0,(int)(offer.Deadline-DateTimeOffset.UtcNow).TotalSeconds);
        start.Enabled=seconds>0&&targets.Rows.Cast<DataGridViewRow>().Any(x=>x.Cells[0].Value is true);
        status.Text=targets.Rows.Count==0?I18n.Get("Add DLNA or Cast Playback Device in the Services.", "882a7b32d496"):offer.Title+(" " + I18n.Get("· Still", "e4bdf821cdf5") + " ")+seconds+" s";
    }
    private void Start()
    {
        if(LocalUsers.Locked||LocalSessionGuard.Covered)return;
        try
        {
            targets.EndEdit();
            var choices=new List<AirPlayRelayTarget>();
            foreach(DataGridViewRow row in targets.Rows)
            {
                if(row.Cells[0].Value is not true||row.Tag is not Row entry)continue;
                string? selected=row.Cells[3].Value as string;
                var adapter=entry.Adapters.FirstOrDefault(x=>x.Name+" · "+x.Address+" · "+x.Id==selected)??
                    throw new FormatException((I18n.Get("A private network adapter for", "637b018332d2") + " ")+entry.Service.Name+(" " + I18n.Get("Selection.", "a08a364037a2")));
                if(!int.TryParse(row.Cells[4].Value?.ToString(),out int delay)||!int.TryParse(row.Cells[5].Value?.ToString(),out int buffer)||
                    delay is <0 or >5000||buffer is <0 or >5000)throw new FormatException(I18n.Get("Deceleration and buffer shall be between 0 and 5000 ms.", "d32b24bc2511"));
                choices.Add(new(entry.Service.Name,new(adapter.Address,adapter.Id),delay,buffer));
            }
            var request=new AirPlayRelayRequest(session.Id!,offer.Id,offer.Revision,choices.ToArray(),(int)minutes.Value);
            var review=engine.PreviewAirPlayRelay(request);
            string prompt=review.Title+(" " + I18n.Get("Over", "b51c85417044") + " ")+review.Targets.Length+(" " + I18n.Get("Transfer the playback device(s)?", "d23823e41223") + "\n")+
                string.Join("\n",review.Targets.Select(x=>x.Service+" · "+x.Peer+" · "+x.DelayMs+" ms"));
            if(MessageBox.Show(this,prompt,"Audio sharing",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            engine.StartAirPlayRelay(request with{Revision=review.Revision,Confirm=true});
            DialogResult=DialogResult.OK;Close();
        }
        catch(Exception error)when(error is not OutOfMemoryException){MessageBox.Show(this,I18n.Display(error.Message),I18n.Get("Audio sharing", "4b9a6a3a38c3"));}
    }
}
