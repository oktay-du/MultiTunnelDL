using MultiTunnelDL.Core;

internal sealed partial class TheaterWindow
{
    private readonly TextBox sourceSearch=SearchBox(I18n.Get("Search for country, list or provider", "13d1ab5166d9"),280);
    private readonly ComboBox sourceGroup=Picker(I18n.Get("Filtering sources", "41d1f5ae99f2"),160,I18n.Get("All sources", "755f2a2054a7"),"Active","Free TV","Kodi",I18n.Get("Own files", "f45d1bad42e1"),"TV","Radio","EPG");
    private readonly ComboBox guide=Picker(I18n.Get("Program guide for the selected channel list", "ac76673f24eb"),255);
    private readonly System.Windows.Forms.Timer sourceDelay=new(){Interval=230};
    private ListView sourceTable=null!;
    private TvSource[] choices=[];
    private HashSet<string>? recent;
    private CancellationTokenSource? refresh;
    private bool bindingSources;

    private void BuildSources()
    {
        var top=Bar();var bottom=Bar(DockStyle.Bottom);
        top.Controls.AddRange([sourceSearch,sourceGroup]);
        ActionButton(top,I18n.Get("Add address …", "a8d0eebe5fae"),AddAddress);
        AsyncButton(top,I18n.Get("File …", "9cd0d32fc9e5"),()=>ChooseFile(false));
        AsyncButton(top,I18n.Get("Home network M3U …", "669e3be1c6e9"),ImportTunerFile);
        AsyncButton(top,"HDHomeRun …",ImportHdHomeRun);
        ActionButton(top,"Multicast …",AddMulticastAddress);
        AsyncButton(top,"Kodi-ZIP …",()=>ChooseFile(true));
        ActionButton(top,"Online-Repository …",OpenRemoteRepository);
        AsyncButton(top,I18n.Get("Kodi folder …", "04909b0896b6"),async ()=>{
            using var folder=new FolderBrowserDialog{Description=I18n.Get("Select Kodi folder or unpacked add-on", "74dbbe6df171"),UseDescriptionForTitle=true,
                InitialDirectory=TvLibrary.KodiPath,ShowNewFolderButton=false};
            if(folder.ShowDialog(this)==DialogResult.OK)await Import(folder.SelectedPath,true);
        });
        sourceTable=Table(I18n.Get("Sources to Activate", "643de13e2403"),(I18n.Get("List of lists", "7343841e724e"),266),(I18n.Get("Origin", "514fce97d257"),112),(I18n.Get("Type", "1b024183cb33"),74),(I18n.Get("Providers", "9080a78b3e99"),167),(I18n.Get("Entries", "b46a6b65c674"),86),
            ("Stand",140),(I18n.Get("Address", "79e5cf20de0b"),245));
        sourceTable.CheckBoxes=true;
        sourceTable.ItemCheck+=(_,e)=>{
            if(bindingSources || sourceTable.Items[e.Index].Tag is not TvSource s)return;
            bool enable=e.NewValue==CheckState.Checked;
            try
            {
                TvLibrary.Enable(s.Id,enable);
                sourceTable.Items[e.Index].Tag=s with{Enabled=enable};
                Tell(!enable?I18n.Get("Source deactivated.", "3933e1dd241d"):s.Local?I18n.Get("Local source activated.", "065e36537774"):I18n.Get("Activate the source. Use \"Load selection\" to load.", "a5a78eb65e8a"));
                choices=TvLibrary.Sources();
            }
            catch(Exception ex){e.NewValue=e.CurrentValue;Problem(ex);}
        };
        sourceTable.SelectedIndexChanged+=(_,_)=>{
            if(!bindingSources && CurrentSource() is {} source)
                PopulateGuideChoices(source);
        };
        bottom.Controls.Add(guide);
        ActionButton(bottom,I18n.Get("Assignment of EPG", "338af1e0144d"),()=>{
            if(CurrentSource() is not {} selected || selected.Kind=="EPG")throw new FormatException(I18n.Get("Select a sender list.", "1e75f36f9784"));
            string? id=(guide.SelectedItem as Choice)?.Id;
            if(id==selected.Id)throw new FormatException(I18n.Get("Select a program guide.", "d6a14cbf125a"));
            TvLibrary.MapGuide(selected.Id,string.IsNullOrEmpty(id)?null:id);
            PopulateSources(selected.Id);Tell(I18n.Get("Saved assignment. Activated program guides appear under Live TV.", "8bf1d83b6757"));
        });
        ActionButton(bottom,I18n.Get("Automatic charging …", "3cc63e46489c"),SetAutoUpdate);
        ActionButton(bottom,I18n.Get("Capacity …", "5acdd69b8872"),EditReceptionCapacity);
        AsyncButton(bottom,I18n.Get("Checking for changes", "f539371f8846"),PreviewSourceUpdate);
        AsyncButton(bottom,I18n.Get("Loading Selection", "4b8c5efc59ac"),()=>RefreshLists(false),true);
        AsyncButton(bottom,I18n.Get("All active loading", "950064ce6528"),()=>RefreshLists(true));
        ActionButton(bottom,I18n.Get("Cancel", "f7ff1178af20"),()=>refresh?.Cancel());
        ActionButton(bottom,I18n.Get("Reset …", "1035c2ee91e8"),()=>{
            if(CurrentSource() is not {} s)return;
            if(MessageBox.Show(this,I18n.Get("Stored channels, program and own assignments for \"\"", "12a00e85d6c3")+s.Name+
                I18n.Get("Remove? Even added lists are also removed from the app.", "b2f36ee54c8d"),
                "Reset the source",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            TvLibrary.Remove(s.Id);PopulateSources();
        });
        ActionButton(bottom,I18n.Get("To the broadcasters", "2296eec6b5fe"),()=>ShowPage(television));
        sourceDelay.Tick+=(_,_)=>{sourceDelay.Stop();RenderSources();};
        sourceGroup.Items.Add(I18n.Get("Last import", "32228c258921"));
        sourceSearch.TextChanged+=(_,_)=>{sourceDelay.Stop();sourceDelay.Start();};
        sourceGroup.SelectedIndexChanged+=(_,_)=>RenderSources();
        sources.Controls.AddRange([sourceTable,bottom,top]);
    }
    private TvSource? CurrentSource()=>sourceTable.SelectedItems.Count==0?null:sourceTable.SelectedItems[0].Tag as TvSource;
    private void PopulateSources(string? selected=null)
    {
        choices=TvLibrary.Sources();
        PopulateGuideChoices(choices.FirstOrDefault(s=>s.Id==selected));
        RenderSources(selected);
    }
    private void PopulateGuideChoices(TvSource? source)
    {
        var suggested=(source?.SuggestedGuideIds??[]).ToHashSet(StringComparer.Ordinal);
        guide.Items.Clear();guide.Items.Add(new Choice("",I18n.Get("Use integrated EPG", "9223cbef3b47")));
        foreach(var s in choices.Where(s=>s.Kind=="EPG").OrderByDescending(s=>suggested.Contains(s.Id))
            .ThenByDescending(s=>s.Enabled).ThenBy(s=>s.Name))
            guide.Items.Add(new Choice(s.Id,(suggested.Contains(s.Id)?"Proposal · ":"")+$"{s.Name} · {s.Publisher}"+(s.Enabled?"":" · from")));
        guide.SelectedIndex=Math.Max(0,guide.Items.Cast<Choice>().ToList().FindIndex(c=>c.Id==source?.EpgId));
    }
    private void RenderSources(string? selected=null)
    {
        if(bindingSources || IsDisposed)return;
        string term=sourceSearch.Text.Trim();
        bindingSources=true;sourceTable.BeginUpdate();
        try
        {
            sourceTable.Items.Clear();
            foreach(var s in choices.OrderByDescending(s=>s.Enabled).ThenBy(s=>s.Name,StringComparer.CurrentCultureIgnoreCase))
            {
                bool include=sourceGroup.SelectedIndex switch
                {
                    0=>true,1=>s.Enabled,8=>recent?.Contains(s.Id)==true,_=>s.Origin==sourceGroup.Text || s.Kind==sourceGroup.Text
                };
                if(!include || !($"{s.Name} {s.Publisher} {s.Server} {s.Origin} {s.Kind}").Contains(term,StringComparison.OrdinalIgnoreCase))continue;
                var row=new ListViewItem(new[]{s.Name,s.Origin,s.Kind,s.Publisher,s.Updated==null?"–":s.Count.ToString("N0"),
                    s.CacheIssue??s.Updated?.LocalDateTime.ToString("g")??"–",s.Server}){Tag=s,Checked=s.Enabled,
                        ToolTipText=s.Name+" · "+s.Server+(s.CacheIssue==null?"":" · "+s.CacheIssue)+
                            (s.GuideConflicts>0?" · "+s.GuideConflicts+(" " + I18n.Get("EPG contradictions", "64a411038097")):"")};
                sourceTable.Items.Add(row);
                if(selected==s.Id){row.Selected=true;row.EnsureVisible();}
            }
        }
        finally{sourceTable.EndUpdate();bindingSources=false;}
        if(CurrentSource() is {} current)guide.SelectedIndex=Math.Max(0,guide.Items.Cast<Choice>().ToList().FindIndex(c=>c.Id==current.EpgId));
        Tell($"{sourceTable.Items.Count:N0} Listen · {choices.Count(x=>x.Enabled)} {I18n.Get("Active · First tick, then load. Kodi extensions are read only as data.", "2648a4955e88")}");
    }
    private void Added(IEnumerable<string> ids)
    {
        recent=ids.ToHashSet();sourceSearch.Clear();sourceDelay.Stop();sourceGroup.SelectedIndex=8;
        PopulateSources(recent.FirstOrDefault());
    }
    private void AddAddress()
    {
        using var form=new Form();
        ServicesWindow.Style(form,I18n.Get("Adding Source", "e445ae5e29e2"),new Size(650,282));
        var kind=Picker(I18n.Get("Type", "1b024183cb33"),340,"TV","Radio","EPG","TV-Direktstream","Radio-Direktstream",
            I18n.Get("Home TV (RTP/TCP)", "dc4c862e55d2"),I18n.Get("Home radio (RTP/TCP)", "d25a21c00097"),I18n.Get("Home TV (RTP/UDP)", "2254fd13c6e4"),I18n.Get("Home radio (RTP/UDP)", "803fbc09e127"));
        var name=SearchBox("Anzeigename",430);
        var url=SearchBox("https://…",430);var epg=SearchBox("Optional · https://…",430);
        var grid=ServicesWindow.Grid(form,5);
        void Row(int i,string label,Control input)
        {
            grid.Controls.Add(new Label{Text=label,AutoSize=true,Padding=new Padding(0,8,0,0)},0,i);
            input.Dock=DockStyle.Top;grid.Controls.Add(input,1,i);
        }
        Row(0,I18n.Get("Type", "1b024183cb33"),kind);Row(1,"Name",name);Row(2,I18n.Get("List or stream", "304480443246"),url);Row(3,I18n.Get("XMLTV address", "0df4610bc28d"),epg);
        kind.SelectedIndexChanged+=(_,_)=>{
            epg.Enabled=kind.SelectedIndex<=1;
            url.PlaceholderText=kind.SelectedIndex>=5?"rtsp://192.168.x.x:554/…":
                kind.SelectedIndex>=3?"https://… or http://…":"https://…";
        };
        var submit=MainWindow.Button(I18n.Get("Add", "cbb95cf02b7d"),true);submit.DialogResult=DialogResult.OK;
        form.AcceptButton=submit;grid.Controls.Add(submit,1,4);
        if(form.ShowDialog(this)!=DialogResult.OK)return;
        if(kind.SelectedIndex>=5 && MessageBox.Show(this,
            "Save this private home network tuner as your own destination? When playing, only the specified local IP address and port is used.",
            "Home tuner",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        string id=kind.SelectedIndex>=5?TvLibrary.AddTuner(name.Text,url.Text.Trim(),kind.SelectedIndex is 6 or 8,kind.SelectedIndex>=7):
            kind.SelectedIndex>=3?TvLibrary.AddStream(name.Text,url.Text.Trim(),kind.SelectedIndex==4):
            TvLibrary.AddUrl(kind.Text,name.Text,url.Text.Trim(),epg.Enabled?epg.Text.Trim():null);
        Added([id]);Tell(I18n.Get("Added source. Activate via the checkbox.", "4abe6ef8b4d1"));
    }
    private async Task ChooseFile(bool kodi)
    {
        using var picker=new OpenFileDialog{Filter=kodi?"Kodi playlists and add-ons|*.zip;*.xml;*.m3u;*.m3u8;*.pls;*.xspf;*.gz;*.json":
            "Channel lists and XMLTV|*.m3u;*.m3u8;*.pls;*.xspf;*.xml;*.xmltv;*.gz"};
        if(picker.ShowDialog(this)==DialogResult.OK)await Import(picker.FileName,kodi);
    }
    private void AddMulticastAddress()
    {
        using var form=new Form();
        ServicesWindow.Style(form,I18n.Get("Adding Home Network Multicast", "5229aa3fe608"),new Size(665,355));
        var name=SearchBox("Anzeigename",430);
        var address=SearchBox("udp://239.x.x.x:1234 or rtp://239.x.x.x:1234",430);
        var adapter=SearchBox(I18n.Get("Private IPv4 address of your home network adapter", "1b645278f2cb"),430);
        var sender=SearchBox(I18n.Get("Private IPv4 address of the sender", "6e3c9293d6e2"),430);
        var radio=new CheckBox{Text=I18n.Get("Radio stations", "58d3ddd0398e"),AutoSize=true};
        var grid=ServicesWindow.Grid(form,7);
        void Row(int i,string label,Control input)
        {
            grid.Controls.Add(new Label{Text=label,AutoSize=true,Padding=new Padding(0,8,0,0)},0,i);
            input.Dock=DockStyle.Top;grid.Controls.Add(input,1,i);
        }
        Row(0,"Name",name);Row(1,"Multicastgruppe",address);Row(2,"Empfangsadapter",adapter);Row(3,I18n.Get("Transmitter IP", "ba6eeb8e91b8"),sender);
        Row(4,"Medium",radio);
        var note=new Label{Text=I18n.Get("Reception is limited to this multicast group, this local IPv4 address and this transmitter, and the connection is only opened when playing or recording.", "28f6e5bd3703"),
            AutoSize=true,MaximumSize=new Size(595,0)};
        grid.Controls.Add(note,0,5);grid.SetColumnSpan(note,2);
        var add=MainWindow.Button(I18n.Get("Store source", "e135bdd6b4eb"),true);add.DialogResult=DialogResult.OK;
        grid.Controls.Add(add,1,6);form.AcceptButton=add;
        if(form.ShowDialog(this)!=DialogResult.OK)return;
        string id=TvLibrary.AddMulticast(name.Text,address.Text.Trim(),adapter.Text.Trim(),sender.Text.Trim(),radio.Checked);
        Added([id]);Tell(I18n.Get("Home network multicast is stored.", "5c3608c50714"));
    }
    private async Task ImportTunerFile()
    {
        if(refresh!=null)return;
        using var picker=new OpenFileDialog{Filter="M3U-Senderlisten|*.m3u;*.m3u8",CheckFileExists=true};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Home network transmitter list", "e5281ba9ce5b"),new Size(680,248));
        var grid=ServicesWindow.Grid(dialog,4);
        grid.RowStyles[2].Height=63;
        var ip=SearchBox(I18n.Get("Private IPv4 address of the tuner", "b0283502f10f"),350);
        var transport=Picker(I18n.Get("RTP reception", "10e4102949c2"),310,I18n.Get("TCP · existing RTSP connection", "23f8ff2c139d"),I18n.Get("UDP · separate local reception ports", "fff6c87ad7ff"));
        ServicesWindow.Row(grid,"Tuner-IP",ip,0);
        ServicesWindow.Row(grid,"Empfangsart",transport,1);
        var note=new Label{Dock=DockStyle.Fill,UseMnemonic=false,Text=
            I18n.Get("Only RTSP transmitters for this home network device are accepted. The input of fritz.box in the list is replaced by this IP. Playback starts only when selected.", "237e77feb026")};
        grid.Controls.Add(note,0,2);grid.SetColumnSpan(note,2);
        var save=MainWindow.Button(I18n.Get("Adopt the list", "c496bba7f6d6"),true);save.DialogResult=DialogResult.OK;
        ServicesWindow.Actions(dialog,grid,save,3);
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        string approved=ip.Text.Trim();bool udp=transport.SelectedIndex==1;
        using var work=refresh=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        try
        {
            var result=await Task.Run(()=>TvLibrary.ImportTunerList(picker.FileName,approved,udp,work.Token),work.Token);
            if(IsDisposed)return;
            Added(result.SourceIds);
            Tell($"{result.Channels} {I18n.Get("Home network transmitter adopted ·", "55b5d64a5ad3")} {result.Ignored} {I18n.Get("Entries omitted · Enable list to use.", "9b93a83fd9e0")}");
        }
        finally{refresh=null;}
    }

    private sealed record HdHomeRunAdapterChoice(LocalLinkAdapter Adapter)
    {
        public override string ToString()=>Adapter.Name+" · "+Adapter.Address;
    }
    private async Task ImportHdHomeRun()
    {
        if(refresh!=null)return;
        using var file=new OpenFileDialog{Filter="HDHomeRun-Senderliste (*.json)|*.json",CheckFileExists=true};
        if(file.ShowDialog(this)!=DialogResult.OK)return;
        using var dialog=new Form();
        ServicesWindow.Style(dialog,"HDHomeRun · Senderliste",new Size(690,365));
        var grid=ServicesWindow.Grid(dialog,6);
        var name=SearchBox(I18n.Get("Name of the channel list", "e8d5b6c45102"),350);name.Text="HDHomeRun";
        var ip=SearchBox(I18n.Get("Private IPv4 address of the tuner", "b0283502f10f"),350);
        var adapters=Picker("Heimnetzadapter",350);
        foreach(var adapter in Engine.DeviceLinkAdapters().Where(x=>System.Net.IPAddress.TryParse(x.Address,out var address)&&
            address.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork&&TunerConfig.PrivateAddress(address)))
            adapters.Items.Add(new HdHomeRunAdapterChoice(adapter));
        adapters.SelectedIndex=-1;
        var country=SearchBox("Land, z. B. DE",180);
        var language=SearchBox(I18n.Get("Language, e.g. de", "31156c4f5c28"),180);
        ServicesWindow.Row(grid,I18n.Get("List name", "d9ce62bbcf09"),name,0);ServicesWindow.Row(grid,I18n.Get("Device IP", "2f7a6e8e721c"),ip,1);
        ServicesWindow.Row(grid,I18n.Get("Local adapter", "f4ff1fed1e05"),adapters,2);ServicesWindow.Row(grid,"Land (optional)",country,3);
        ServicesWindow.Row(grid,I18n.Get("Language (optional)", "37ff5559491a"),language,4);
        var accept=MainWindow.Button(I18n.Get("Read the preview", "e5e08006d6ef"),true);accept.DialogResult=DialogResult.OK;
        ServicesWindow.Actions(dialog,grid,accept,5);
        accept.Enabled=false;
        adapters.SelectedIndexChanged+=(_,_)=>accept.Enabled=adapters.SelectedItem is HdHomeRunAdapterChoice;
        if(dialog.ShowDialog(this)!=DialogResult.OK||adapters.SelectedItem is not HdHomeRunAdapterChoice chosen)return;
        var request=new HdHomeRunLineupRequest(file.FileName,ip.Text.Trim(),chosen.Adapter.Address,chosen.Adapter.Id,
            name.Text,country.Text,language.Text);
        using var work=refresh=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        try
        {
            var inspection=await Task.Run(()=>TvLibrary.PreviewHdHomeRun(request,work.Token),work.Token);
            if(IsDisposed||work.IsCancellationRequested)return;
            using var review=new Form();
            ServicesWindow.Style(review,"HDHomeRun · "+inspection.Name,new Size(720,435));
            var table=Table(I18n.Get("Sender of the selected HDHomeRun list", "39ff12f75254"),(I18n.Get("Number", "9732e5129468"),85),(I18n.Get("Channel", "c299f9b85cb2"),430),(I18n.Get("Picture", "375e84034b8f"),80));
            foreach(var channel in inspection.Preview)
                table.Items.Add(new ListViewItem(new[]{channel.Number,channel.Name,channel.HighDefinition?"HD":""}));
            var top=new Label{Dock=DockStyle.Top,Height=49,AutoEllipsis=true,
                Text=$"{inspection.Channels} {I18n.Get("Transmitter ·", "fbfcb5cb6787")} {inspection.Ignored} {I18n.Get("omitted ·", "9909800f52b5")} {inspection.Adapter}\r\n{inspection.DeviceAddress}"};
            var actions=Bar(DockStyle.Bottom);
            var save=ActionButton(actions,I18n.Get("Adopt the list", "c496bba7f6d6"),()=>review.DialogResult=DialogResult.OK,true);
            review.AcceptButton=save;review.CancelButton=ActionButton(actions,I18n.Get("Cancel", "f7ff1178af20"),()=>review.Close());
            review.Controls.AddRange([table,actions,top]);
            if(review.ShowDialog(this)!=DialogResult.OK)return;
            var result=await Task.Run(()=>TvLibrary.ImportHdHomeRun(request with{Revision=inspection.Revision,Confirm=true},work.Token),work.Token);
            if(IsDisposed)return;
            Added([result.Source]);Tell($"{result.Channels} {I18n.Get("HDHomeRun transmitter taken over. Playback after activation of the list.", "4b8286d659bf")}");
        }
        finally{refresh=null;}
    }
    private async Task Import(string path,bool kodi)
    {
        if(refresh!=null)return;
        using var work=refresh=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        try
        {
            Tell(I18n.Get("Local lists are read …", "0f22bd323767"));
            var preview=await Task.Run(()=>TvLibrary.PreviewLocalImport(path,kodi,work.Token),work.Token);
            if(IsDisposed || work.IsCancellationRequested)return;
            if(preview.Sources.Length==0){Tell(I18n.Get("No usable sources found in the selection.", "5995f5c545ab"));return;}
            using var dialog=new Form();
            ServicesWindow.Style(dialog,I18n.Get("Checking source import", "56867e26a2fc"),new Size(850,520));
            dialog.FormBorderStyle=FormBorderStyle.Sizable;
            var list=Table(I18n.Get("Sources found", "db8f118887e4"),("Name",306),(I18n.Get("Origin", "514fce97d257"),115),(I18n.Get("Type", "1b024183cb33"),105),(I18n.Get("Channel", "c299f9b85cb2"),90),(I18n.Get("Consignments", "d3b1699ac49b"),100));
            list.CheckBoxes=true;
            foreach(var source in preview.Sources)
                list.Items.Add(new ListViewItem(new[]{source.Name,source.Origin,source.Kind,source.Channels.ToString("N0"),
                    source.Programmes.ToString("N0")}){Checked=true,Tag=source.Id});
            var note=new Label{Dock=DockStyle.Top,Height=48,UseMnemonic=false,
                Text=$"{preview.Sources.Length} {I18n.Get("Sources ·", "a5a93887cef7")} {preview.Summary.Ignored} {I18n.Get("Then, the boots will determine which sources are taken over.", "88a16cc8b33e")}"};
            var footer=Bar(DockStyle.Bottom);
            ActionButton(footer,I18n.Get("All", "3801a35c5182"),()=>{foreach(ListViewItem row in list.Items)row.Checked=true;});
            ActionButton(footer,I18n.Get("None", "8a572015c49b"),()=>{foreach(ListViewItem row in list.Items)row.Checked=false;});
            var add=ActionButton(footer,I18n.Get("Selected take over", "fef2639e464c"),()=>dialog.DialogResult=DialogResult.OK,true);
            dialog.AcceptButton=add;dialog.CancelButton=ActionButton(footer,I18n.Get("Cancel", "f7ff1178af20"),()=>dialog.Close());
            dialog.Controls.AddRange([list,footer,note]);
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            string[] selected=list.CheckedItems.Cast<ListViewItem>().Select(row=>(string)row.Tag!).ToArray();
            if(selected.Length==0)return;
            var request=new TvImportChange(path,kodi,preview.Revision,true,selected);
            Tell(I18n.Get("Selected local sources are adopted …", "97601b377459"));
            var result=await Task.Run(()=>TvLibrary.ApplyReviewedLocalImport(request,work.Token),work.Token);
            if(IsDisposed)return;
            Added(result.SourceIds);
            Tell($"{result.Lists} Listen · {result.Channels} {I18n.Get("Transmitter ·", "fbfcb5cb6787")} {result.Guides} {I18n.Get("Programme Guide ·", "cc86485a8807")} {result.Entries} {I18n.Get("Consignments ·", "a3bb50ffd215")} {result.Ignored} {I18n.Get("Skipped. Selected sources.", "87c39dcd6ad4")}");
        }
        finally{refresh=null;}
    }
    private Task RefreshLists(bool all)
    {
        if(refresh!=null)return Task.CompletedTask;
        var selected=CurrentSource();
        var queue=TvLibrary.Sources().Where(x=>x.Enabled && !x.Local && (all || selected?.Id==x.Id))
            .Select(x=>x.Id).ToArray();
        if(queue.Length==0)throw new FormatException(I18n.Get("First hook up an online source and select.", "c70f0d7a4850"));
        ShowSourceBatch(queue,selected?.Id,false);
        return Task.CompletedTask;
    }
    private Task PreviewSourceUpdate()
    {
        if(refresh!=null)return Task.CompletedTask;
        if(CurrentSource() is not {Enabled:true,Local:false} item)
            throw new FormatException(I18n.Get("Please select an active online source.", "fd19dcee2c77"));
        ShowSourceBatch([item.Id],item.Id,true);
        return Task.CompletedTask;
    }
    private void ShowSourceBatch(string[] queue,string? selected,bool compareOnly)
    {
        var path=Route();
        using var work=refresh=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        try
        {
            int processed=0,succeeded=0,unchanged=0,added=0,removed=0;
            foreach(var part in queue.Chunk(4096))
            {
                if(work.IsCancellationRequested||IsDisposed||LocalSessionGuard.Covered)break;
                using var window=new TvSourceBatchWindow(engine,part,path,compareOnly,work.Token);
                window.ShowDialog(this);
                if(window.LastSummary is not {} result)break;
                processed+=result.Sources.Length;
                succeeded+=result.Sources.Count(source=>source.State is "updated" or "unchanged" or "compared");
                unchanged+=result.Sources.Count(source=>source.State=="unchanged");
                added+=result.Sources.Sum(source=>source.Changes?.AddedStations??0);
                removed+=result.Sources.Sum(source=>source.Changes?.RemovedStations??0);
                if(result.Cancelled)break;
            }
            if(IsDisposed)return;
            PopulateSources(selected);
            Tell(processed==0?I18n.Get("Source selection closed.", "f366cc306f81"):
                $"{succeeded} von {queue.Length} {I18n.Get("Sources Completed ·", "8c96fe3c2aa6")} {unchanged} {I18n.Get("unchanged ·", "971a3e9381e8")} {added} {I18n.Get("Added ·", "ca59db26ff47")} {removed} entfallen.");
        }
        finally{refresh=null;}
    }
}
