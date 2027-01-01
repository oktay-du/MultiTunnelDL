using MultiTunnelDL.Core;

internal sealed class AirPlayGroupWindow:Form
{
    private sealed record Target(ServiceView Service)
    {
        public override string ToString()=>Service.Name;
    }
    private sealed record Track(TheaterMediaStream Stream)
    {
        public override string ToString()=> $"{Stream.Index} · {Stream.Language??I18n.Get("Soundtrack", "ba69d09bb277")} · {Stream.Codec} · {Stream.Channels??0} Channels";
    }
    private sealed record GroupChoice(AirPlayGroupView View)
    {
        public override string ToString()=>View.Title+" · "+View.Targets.Length+(" " + I18n.Get("Equipment", "91ba78726eec"));
    }
    private readonly Engine engine;
    private readonly DownloadItem? media;
    private readonly CancellationTokenSource lifetime=new();
    private readonly CheckedListBox targets=new(){Dock=DockStyle.Fill,CheckOnClick=true,AccessibleName=I18n.Get("Coupled AirPlay targets", "e5d45bfdc7b8")};
    private readonly TextBox adapter=new(){Width=180,AccessibleName=I18n.Get("Common private IPv4 address", "8aa654deed47")};
    private readonly ComboBox track=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=270,AccessibleName=I18n.Get("Common soundtrack", "d5b5e7581abb")};
    private readonly ComboBox quality=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=145,AccessibleName=I18n.Get("Audio formats are preferred", "9dfe0c765b24")};
    private readonly ComboBox groups=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=310,AccessibleName=I18n.Get("Active AirPlay Group", "3fa85d6bc14b")};
    private readonly NumericUpDown position=new(){Minimum=0,Maximum=604800,DecimalPlaces=1,Width=90,AccessibleName=I18n.Get("Replay position in seconds", "57deaf3ddeb4")};
    private readonly NumericUpDown volume=new(){Minimum=0,Maximum=100,Value=70,Width=60,AccessibleName=I18n.Get("Group volume in percentage", "df0c40034b46")};
    private readonly ListView members=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,AccessibleName=I18n.Get("Receiver, playback position and status", "074ddae5eae1")};
    private readonly Label notice=new(){Dock=DockStyle.Bottom,Height=52,UseMnemonic=false,AccessibleName=I18n.Get("Group status", "46d6bf63c6c1"),AutoEllipsis=true};
    private readonly Button preview=MainWindow.Button(I18n.Get("Pre-loading", "a6fa34365d75"));
    private readonly Button start=MainWindow.Button(I18n.Get("Starting the group", "b5c92686c86a"),true);
    private readonly Button inspect=MainWindow.Button(I18n.Get("Loading soundtracks", "0b31ba4d7215"));
    private readonly List<Button> actionButtons=[];
    private readonly System.Windows.Forms.Timer timer=new(){Interval=750};
    private readonly TabControl tabs=new(){Dock=DockStyle.Fill};
    private readonly TabPage current=new(I18n.Get("Active groups", "5cb4fa1b87e2"));
    private TheaterMediaInspection? inspection;
    private AirPlayGroupReview? reviewed;
    private string[] revisions=[];
    private bool busy,refreshing;

    internal AirPlayGroupWindow(Engine engine,DownloadItem? media,string? initialAdapter)
    {
        this.engine=engine;this.media=media;
        ServicesWindow.Style(this,"AirPlay · Mehrraum-Audio",new Size(880,560));
        MinimumSize=new Size(620,450);FormBorderStyle=FormBorderStyle.Sizable;
        if(media!=null)
        {
            var create=new TabPage(I18n.Get("New group", "cc08cbbad166"));
            var header=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=true};
            header.Controls.AddRange([new Label{Text=I18n.Get("Private adapter", "e55d581e6fa5"),AutoSize=true},adapter,inspect,track,quality]);
            var buttons=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true};
            buttons.Controls.AddRange([preview,start]);
            create.Controls.AddRange([targets,buttons,header]);tabs.TabPages.Add(create);
            var saved=engine.ListServices().Where(service=>service.Kind=="airplay"&&service.AirPlayPaired).ToArray();
            foreach(var service in saved)targets.Items.Add(new Target(service),false);
            var bound=saved.Select(service=>service.TheaterBinding?.Adapter).Where(value=>value!=null).Distinct().ToArray();
            adapter.Text=!string.IsNullOrWhiteSpace(initialAdapter)?initialAdapter:bound.Length==1?bound[0]!:"";
            quality.Items.AddRange([I18n.Get("Automatic", "4c2a3993c15d"),I18n.Get("ALAC · loss-free", "5511e6219817"),"PCM · unkomprimiert","AAC-LC"]);quality.SelectedIndex=0;
            adapter.TextChanged+=(_,_)=>InvalidatePreview();
            targets.ItemCheck+=(_,_)=>InvalidatePreview();
            track.SelectedIndexChanged+=(_,_)=>InvalidatePreview();
            quality.SelectedIndexChanged+=(_,_)=>InvalidatePreview();
            inspect.Click+=async (_,_)=>await Run(LoadInspection);
            preview.Click+=async (_,_)=>await Run(Prepare);
            start.Click+=async (_,_)=>await Run(Start);
            start.Enabled=false;
        }
        var controls=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=true};
        var refresh=MainWindow.Button(I18n.Get("Refresh", "96bf0098166f"));
        refresh.Click+=(_,_)=>RefreshGroups();controls.Controls.AddRange([groups,refresh]);
        AddAction("Pause","pause");AddAction(I18n.Get("Continue/synchronize", "2968918699d9"),"resume");
        controls.Controls.Add(position);AddAction(I18n.Get("Setting the position", "2f181074221c"),"seek");
        controls.Controls.Add(volume);AddAction(I18n.Get("Setting the volume", "10080eb2e891"),"volume");AddAction(I18n.Get("Exit", "60935a92d7da"),"stop");
        void AddAction(string title,string command)
        {
            var button=MainWindow.Button(title);button.Click+=async (_,_)=>await Run(()=>Command(command));
            actionButtons.Add(button);controls.Controls.Add(button);
        }
        members.Columns.Add(I18n.Get("Device", "b32db78620d9"),230);members.Columns.Add("Format",230);members.Columns.Add("Status",110);
        members.Columns.Add("Position",100);members.Columns.Add(I18n.Get("Volume", "3d1236b60cb9"),95);
        current.Controls.AddRange([members,controls]);tabs.TabPages.Add(current);
        Controls.AddRange([tabs,notice]);
        groups.SelectedIndexChanged+=(_,_)=>{if(!refreshing)UpdateMembers();};
        FormClosed+=(_,_)=>{timer.Stop();timer.Dispose();lifetime.Cancel();lifetime.Dispose();};
        timer.Tick+=(_,_)=>{if(!busy&&tabs.SelectedTab==current&&!LocalSessionGuard.Covered)RefreshGroups();};
        Shown+=(_,_)=>{RefreshGroups();timer.Start();};
    }

    private void InvalidatePreview(){reviewed=null;revisions=[];start.Enabled=false;}
    private async Task LoadInspection()
    {
        if(media==null)return;
        notice.Text=I18n.Get("Load the soundtracks of the local file …", "0c3cf5a409f0");
        inspection=await engine.InspectTheaterMedia(media.Id,lifetime.Token);
        if(IsDisposed)return;
        track.Items.Clear();
        foreach(var audio in inspection.Streams.Where(item=>item.Kind=="audio").OrderByDescending(item=>item.Default))
            track.Items.Add(new Track(audio));
        if(track.Items.Count==0)throw new FormatException(I18n.Get("The file does not contain a checked soundtrack.", "3e231ff817de"));
        track.SelectedIndex=0;notice.Text=I18n.Get("Select soundtrack and two to eight paired devices.", "07952ad745e1");
    }

    private async Task Prepare()
    {
        InvalidatePreview();
        if(media==null)return;
        var selected=targets.CheckedItems.Cast<Target>().Select(target=>target.Service).ToArray();
        string local=adapter.Text.Trim();
        if(selected.Length is <2 or >8||local.Length==0)throw new FormatException(I18n.Get("Select a common IPv4 address and two to eight devices.", "7d0d9a0ab0f3"));
        if(inspection==null)await LoadInspection();
        if(IsDisposed||inspection==null||track.SelectedItem is not Track chosen)return;
        var source=inspection;int preference=quality.SelectedIndex;
        var prepared=new List<string>();
        foreach(var service in selected)
        {
            lifetime.Token.ThrowIfCancellationRequested();
            if(service.TheaterBinding is {} binding&&binding.Adapter!=local)
                throw new FormatException(service.Name+I18n.Get(": The device uses another stored adapter.", "1658a96003a2"));
            notice.Text=(I18n.Get("Loading", "dfe149f6951e") + " ")+service.Name+" …";
            var page=await engine.BrowseTheater(service.Name,null,lifetime.Token);
            var device=page.Devices.FirstOrDefault(item=>item.AirPlay2Audio&&item.AirPlayPtp&&item.AcceptsLocal);
            if(page.Revision==null||device==null)throw new FormatException(service.Name+I18n.Get("Buffered AirPlay with PTP was not reported.", "e8600bed4508"));
            var formats=AirPlaySendAudioFormat.Modes.Where(format=>format.Buffered&&format.Available(device.AirPlayAudioFormats,
                device.AirPlayBufferedFormats,true)&&
                (preference==0||preference==1&&format.Alac||preference==2&&format.Compression==1||preference==3&&format.Aac));
            var format=formats.OrderByDescending(item=>item.Rate==chosen.Stream.SampleRate)
                .ThenByDescending(item=>item.Compression==2)
                .ThenByDescending(item=>item.Bits==Math.Min(24,chosen.Stream.BitDepth??16)).ThenByDescending(item=>item.Compression==1).FirstOrDefault();
            if(format==null)throw new FormatException(service.Name+I18n.Get(": No suitable buffered audio format available.", "3dbad07fdedc"));
            var request=new TheaterPlaybackRequest(service.Name,device.Id,"play",page.Revision,LocalItem:media.Id,
                Adapter:local,MediaRevision:source.Revision,Conversion:format.Mode,OutputProfile:"auto",AudioStream:chosen.Stream.Index);
            var item=engine.PreviewTheaterPlayback(request);
            if(item.MediaPlan is not {CanPlay:true})throw new FormatException(service.Name+I18n.Get(": Soundtrack cannot be handed over.", "fe919f0aa8be"));
            prepared.Add(item.Revision);
        }
        revisions=prepared.ToArray();reviewed=engine.PreviewAirPlayGroup(new(revisions));
        notice.Text=reviewed.Title+" · "+reviewed.Targets.Length+(" " + I18n.Get("Equipment ·", "852de23693c2") + " ")+reviewed.Adapter;
        start.Enabled=true;
    }

    private async Task Start()
    {
        if(reviewed is not {} draft)return;
        string details=string.Join(Environment.NewLine,draft.Targets.Select(target=>target.Service+" · "+target.Mode+" · "+target.Receiver));
        if(MessageBox.Show(this,draft.Title+Environment.NewLine+details+Environment.NewLine+"Are these devices starting together?",
            "AirPlay group",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        var request=new AirPlayGroupRequest(revisions,draft.Revision,true);
        InvalidatePreview();notice.Text=I18n.Get("Synchronize the selected devices …", "fb2a086bb773");
        var group=await engine.StartAirPlayGroup(request,lifetime.Token);
        if(IsDisposed)return;
        tabs.SelectedTab=current;RefreshGroups(group.Id);notice.Text=I18n.Get("The group has confirmed a common PTP playback time.", "33768d28258e");
    }

    private async Task Command(string command)
    {
        if(groups.SelectedItem is not GroupChoice selected)return;
        var latest=engine.AirPlayGroups().FirstOrDefault(group=>group.Id==selected.View.Id);
        if(latest==null)throw new FormatException(I18n.Get("Reload the AirPlay group.", "b3aa64e12020"));
        if(MessageBox.Show(this,(I18n.Get("Action for:", "9fcf5bc2f12f") + " ")+latest.Targets.Length+(" " + I18n.Get("Do you confirm AirPlay devices?", "e6d90c36e791")),
            "AirPlay group",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        await engine.CommandAirPlayGroup(new(latest.Id,latest.Revision,command,true,command=="seek"?(double)position.Value:null,
            command=="volume"?(int)volume.Value:null),lifetime.Token);
        if(!IsDisposed)RefreshGroups(latest.Id);
    }

    private void RefreshGroups(string? selectedId=null)
    {
        if(IsDisposed||LocalSessionGuard.Covered)return;
        try
        {
            selectedId??=(groups.SelectedItem as GroupChoice)?.View.Id;
            var available=engine.AirPlayGroups();
            refreshing=true;
            groups.BeginUpdate();
            try
            {
                groups.Items.Clear();
                foreach(var group in available)groups.Items.Add(new GroupChoice(group));
                if(available.Length>0)groups.SelectedIndex=Math.Max(0,Array.FindIndex(available,group=>group.Id==selectedId));
            }
            finally{groups.EndUpdate();refreshing=false;}
            UpdateMembers();
        }
        catch(Exception error)when(error is FormatException or IOException or InvalidOperationException){notice.Text=I18n.Display(error.Message);}
    }

    private void UpdateMembers()
    {
        var group=(groups.SelectedItem as GroupChoice)?.View;
        members.BeginUpdate();
        try
        {
            members.Items.Clear();
            if(group!=null)foreach(var target in group.Targets)
                members.Items.Add(new ListViewItem(new[]{target.Service,target.Mode,target.State,
                    TimeSpan.FromSeconds(Math.Clamp(target.PositionSeconds,0,604800)).ToString(@"hh\:mm\:ss"),
                    target.VolumePercent.HasValue?target.VolumePercent.Value+" %":"–"}));
        }
        finally{members.EndUpdate();}
        for(int index=0;index<actionButtons.Count;index++)
            actionButtons[index].Enabled=!busy&&group!=null&&group.State!="stopped"&&(index==actionButtons.Count-1||group.State!="degraded");
        if(tabs.SelectedTab==current)notice.Text=group==null?I18n.Get("There is no AirPlay group.", "4627e6fea748"):
            group.State+(" " + I18n.Get("· Logical position difference", "8e50b89acdac") + " ")+group.SenderPositionSpreadMilliseconds.ToString("0.0")+" ms";
    }

    private async Task Run(Func<Task> work)
    {
        if(busy||LocalSessionGuard.Covered)return;
        busy=true;preview.Enabled=start.Enabled=inspect.Enabled=targets.Enabled=adapter.Enabled=track.Enabled=quality.Enabled=false;
        foreach(var button in actionButtons)button.Enabled=false;
        try{await work();}
        catch(OperationCanceledException)when(lifetime.IsCancellationRequested){}
        catch(Exception error)when(error is IOException or FormatException or InvalidOperationException or UnauthorizedAccessException)
        {if(!IsDisposed)notice.Text=I18n.Display(error.Message);}
        finally
        {
            busy=false;
            if(!IsDisposed)
            {
                preview.Enabled=inspect.Enabled=targets.Enabled=adapter.Enabled=track.Enabled=quality.Enabled=true;start.Enabled=reviewed!=null;
                if(tabs.SelectedTab==current)UpdateMembers();
            }
        }
    }
}
