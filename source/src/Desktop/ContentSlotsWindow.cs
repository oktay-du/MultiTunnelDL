using MultiTunnelDL.Core;

internal sealed class ContentSlotsWindow : Form
{
    private readonly ContentExportMenu exports;
    private readonly Engine engine;
    private readonly string id;
    private readonly Func<ContentView, Task> seed;
    private readonly CancellationTokenSource stop = new();
    private readonly ListView slots = List(I18n.Get("Networks and release status", "3663e10ca48e"), (I18n.Get("Network", "e44dfb1f2b54"), 188), (I18n.Get("Status and next action", "4a09643d927d"), 333),
        ("Netzsuche", 140), (I18n.Get("Supporting documents", "43bb32d9baa7"), 70));
    private readonly ListView details = List(I18n.Get("Files and references", "8035169eb60c"), (I18n.Get("Test", "ffdca298a34e"), 165), (I18n.Get("Source", "0378894a522e"), 165), (I18n.Get("File", "e9028a569297"), 260), (I18n.Get("ID", "f1f479e20fad"), 320));
    private readonly Label summary = MainWindow.MakeLabel(I18n.Get("Local files are read …", "a69c473ceada"), DesktopAppearance.Current.Text);
    private readonly Label note = MainWindow.MakeLabel("", DesktopAppearance.Current.Text);
    private readonly Button capabilities = MainWindow.Button("Netzfunktionen …");
    private readonly Button refresh = MainWindow.Button(I18n.Get("Check again", "7da626487f35"));
    private readonly Button search = MainWindow.Button(I18n.Get("Searching in all networks …", "d781bc68ad00"), true);
    private readonly Button action = MainWindow.Button(I18n.Get("Opening the network …", "9c3f5674d1c6"));
    private readonly Button link = MainWindow.Button(I18n.Get(".Torrent checking …", "05b8d498e380"));
    private readonly Button metadata = MainWindow.Button(I18n.Get("Checking hits …", "6a2268241671"));
    private readonly Button share = MainWindow.Button(I18n.Get("Release everyone …", "9662e6503e67"));
    private readonly Button reuse = MainWindow.Button(I18n.Get("Local parts …", "36ccbca3bb14"));
    private readonly Button direct = MainWindow.Button(I18n.Get("HTTPS source …", "f61836cd9566"));
    private readonly Button halt = MainWindow.Button(I18n.Get("Everyone stops", "274569526e29"));
    private readonly Button approvals = MainWindow.Button("Einmalfreigaben …");
    private readonly Button copy = MainWindow.Button(I18n.Get("Copying the reference", "0c5789b8b61f"));
    private ContentView? review;
    private bool busy;

    internal ContentSlotsWindow(Engine engine, string id, Func<ContentView, Task> seed)
    {
        this.engine = engine; this.id = id; this.seed = seed;
        ServicesWindow.Style(this, I18n.Get("All networks · File and references", "581116b990d4"), new Size(1040, 740));
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        MinimumSize = new(740, 510);
        Size = new(Math.Min(Width, Screen.FromControl(this).WorkingArea.Width), Math.Min(Height, Screen.FromControl(this).WorkingArea.Height));
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new(12) };
        grid.ColumnStyles.Add(new(SizeType.Percent, 100));
        foreach (float weight in new[] { 0, 65, 0, 35, 0 }) grid.RowStyles.Add(new(weight == 0 ? SizeType.AutoSize : SizeType.Percent, weight));
        summary.UseMnemonic = note.UseMnemonic = false;
        summary.MaximumSize = note.MaximumSize = new(920, 86);
        grid.SizeChanged += (_, _) => summary.MaximumSize = note.MaximumSize = new(Math.Max(360, grid.ClientSize.Width - 40), 86);
        var bar = MainWindow.Toolbar();
        bar.WrapContents = true;
        exports=new(this,engine,id,target=>Run(async ()=>{
            if(review!=null)await ContentExportMenu.Write(this,engine,new(id,review.Identity.Key,target),note,stop.Token);
        }),share);
        bar.Controls.AddRange([search, refresh, direct, reuse, metadata, exports.Button, share, halt, approvals, link, action, capabilities, copy]);
        grid.Controls.Add(summary, 0, 0); grid.Controls.Add(slots, 0, 1); grid.Controls.Add(bar, 0, 2);
        grid.Controls.Add(details, 0, 3); grid.Controls.Add(note, 0, 4);
        Controls.Add(grid);
        slots.SelectedIndexChanged += (_, _) => RenderEvidence();
        details.SelectedIndexChanged += (_, _) => Buttons();
        capabilities.Click += async (_, _) =>
        {
            if (Selected is not { } selected) return;
            using var dialog = CapabilityDialog(selected);
            var settings = MainWindow.Button(I18n.Get("Change permissions …", "1c6beab78261"));
            settings.Dock=DockStyle.Bottom;
            dialog.Controls.Add(settings);
            settings.Click+=(_,_)=>{
                using var change=new NetworkPermissionsWindow(engine,selected.Id);
                if(change.ShowDialog(dialog)==DialogResult.OK) dialog.DialogResult=DialogResult.OK;
            };
            if(dialog.ShowDialog(this)==DialogResult.OK && !IsDisposed)await Run(()=>Reload());
        };
        refresh.Click += async (_, _) => await Run(() => Reload());
        search.Click += async (_, _) =>
        {
            if (review == null || !Confirm($"{I18n.Get("The name ‘", "670208c2baa0")}{review.Query}{I18n.Get("Send to all enabled, suitable search sources? The file remains local.", "e452e62db503")}")) return;
            await Run(() => Reload(true));
        };
        link.Click += async (_, _) =>
        {
            if (review == null) return;
            using var file = new OpenFileDialog { Title = I18n.Get("Compare existing swarm with local bytes", "677a7049f360"), Filter = "BitTorrent|*.torrent" };
            if (file.ShowDialog(this) == DialogResult.OK) await Run(async () =>
                Display(await engine.LinkContentTorrent(id, review.Identity.Key, file.FileName, stop.Token), "torrent"));
        };
        share.Click += async (_, _) => await Run(Share);
        reuse.Click+=(_,_)=>{
            try
            {
                var list=engine.LocalRanges(new(id));
                if(!list.Editable){note.Text=I18n.Get("Pause the job first and reopen it.", "980194099bca");return;}
                if(list.Options.Length==0 && !list.Attached)
                {note.Text=I18n.Get("No matching local source of the same size and name, only single shared files are possible.", "b5662167e948");return;}
                using var dialog=new Form {StartPosition=FormStartPosition.CenterParent,Text=I18n.Get("Use local parts", "aa54a3305fa4"),ClientSize=new(660,190),MinimizeBox=false,MaximizeBox=false};
                var header=new Label{Dock=DockStyle.Top,Height=70,Padding=new(10),Text=
                    I18n.Get("The source file remains unchanged. The target job checks the bytes with its own torrent pieces, eD2k partial hashes or a confirmed THEX tree.", "458038661e67")};
                var box=new ComboBox{Dock=DockStyle.Top,DropDownStyle=ComboBoxStyle.DropDownList};
                box.Items.Add(I18n.Get("No additional local parts", "d85a8ff52dc8"));
                foreach(var file in list.Options)box.Items.Add($"{file.Source}  ·  {file.File}  ·  {file.Available:N0} von {file.Size:N0} Bytes");
                box.SelectedIndex=Array.FindIndex(list.Options,c=>c.Selected)+1;
                var row=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=50,Padding=new(8)};
                row.Controls.Add(new Button{Text=I18n.Get("Save", "f6b2ff39f540"),AutoSize=true,DialogResult=DialogResult.OK});
                row.Controls.Add(new Button{Text=I18n.Get("Cancel", "f7ff1178af20"),AutoSize=true,DialogResult=DialogResult.Cancel});
                dialog.Controls.Add(box);dialog.Controls.Add(header);dialog.Controls.Add(row);
                if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                var saved=engine.LocalRanges(new(id,list.Revision,box.SelectedIndex==0?"off":list.Options[box.SelectedIndex-1].Key));
                note.Text=saved.Attached?I18n.Get("Local parts are checked at the next start.", "342091b4a952"):I18n.Get("Assignment removed.", "5255f1582e64");
            }
            catch(Exception error){if(!IsDisposed)note.Text=I18n.Display(error.Message);}
        };
        direct.Click+=(_,_)=>{
            try
            {
                var list=engine.TorrentHttps(new(id));
                if(!list.Editable){note.Text=I18n.Get("First, pause the torrent and reopen it.", "5793d815585c");return;}
                if(list.Options.Length==0 && !list.Attached)
                {note.Text=I18n.Get("No matching public HTTPS file with a known name and the same length. load torrent metadata first.", "623ace552e4c");return;}
                using var dialog=new Form {StartPosition=FormStartPosition.CenterParent,Text=I18n.Get("HTTPS source for torrent", "832c81d26d65"),ClientSize=new(680,210),MinimizeBox=false,MaximizeBox=false};
                var header=new Label{Dock=DockStyle.Top,Height=75,Padding=new(10),Text=
                    (I18n.Get("Load an existing direct file via the main route. The name and length are for selection.", "7b001ab65b62") + " ")+
                    I18n.Get("Only complete pieces with valid torrent checksum are taken over, and the URL remains removed from the torrent metadata.", "c0fe54320760")};
                var box=new ComboBox{Dock=DockStyle.Top,DropDownStyle=ComboBoxStyle.DropDownList};
                box.Items.Add(I18n.Get("Without additional HTTPS source", "0b6a4076f919"));
                foreach(var file in list.Options)box.Items.Add($"{file.Domain}  ·  {file.File}  ·  {file.Length:N0} Bytes");
                box.SelectedIndex=Array.FindIndex(list.Options,c=>c.Selected)+1;
                var row=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=55,Padding=new(8)};
                row.Controls.Add(new Button{Text=I18n.Get("Save", "f6b2ff39f540"),AutoSize=true,DialogResult=DialogResult.OK});
                row.Controls.Add(new Button{Text=I18n.Get("Cancel", "f7ff1178af20"),AutoSize=true,DialogResult=DialogResult.Cancel});
                dialog.Controls.Add(box);dialog.Controls.Add(header);dialog.Controls.Add(row);
                if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                var saved=engine.TorrentHttps(new(id,list.Revision,box.SelectedIndex==0?"off":list.Options[box.SelectedIndex-1].Key));
                note.Text=saved.Attached?I18n.Get("HTTPS source for the next torrent start.", "5d50b141bb5f"):I18n.Get("HTTPS mapping removed.", "1b27cdbe170f");
            }
            catch(Exception error){if(!IsDisposed)note.Text=I18n.Display(error.Message);}
        };
        halt.Click+=async (_,_)=>{
            try
            {
                bool blocked=engine.SharingIsStopped(id,out var revision);
                string question=blocked?I18n.Get("Unlock for this order? Releases must be restarted.", "afec09cace29"):
                    (I18n.Get("Stop all local releases, deliveries and seeds of this file and block further offers?", "2c670ba2ff20") + "\n\n")+
                    I18n.Get("Other copies are retained. Shared release services may pause.", "4c5bc5fdd385");
                if(MessageBox.Show(this,question,halt.Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                var result=engine.ChangeSharingStop(new(id,blocked,revision));
                Buttons();
                if(!busy)await Run(()=>Reload());
                if(!IsDisposed)note.Text=result.Note+$"  ·  {result.Entries} {I18n.Get("Entries ·", "b942623a60c6")} {result.Permissions} {I18n.Get("Releases ·", "94641ca16696")} {result.Seeds} Seeds · {result.Deliveries} {I18n.Get("Service", "5ab533cd3759")}";
            }
            catch(Exception e){if(!IsDisposed){note.Text=(I18n.Get("Releases ·", "94641ca16696") + " ")+e.Message;Buttons();}}
        };
        approvals.Click+=async (_,_)=>{
            if(review==null || busy)return;
            using var dialog=new ContentGrantsWindow(engine,review);
            dialog.ShowDialog(this);
            if(!IsDisposed)await Run(()=>Reload());
        };
        metadata.Click += async (_, _) => await Run(ReviewMetadata);
        action.Click += async (_, _) =>
        {
            if (Selected?.Action == "link") link.PerformClick();
            else await Run(OpenNetwork);
        };
        copy.Click += (_, _) =>
        {
            if (details.SelectedItems.Count == 0 || details.SelectedItems[0].Tag is not string text) return;
            if(Selected is not {} slot || !engine.AllowsNetworkAction(slot.Id,"export")){note.Text=I18n.Get("Exports are blocked.", "509859639c0e");return;}
            try { Clipboard.SetText(text); note.Text = I18n.Get("Reference copied.", "89deaeaa5afb"); }
            catch (System.Runtime.InteropServices.ExternalException) { note.Text = I18n.Get("Intermediate storage occupied.", "c3387db67200"); }
        };
        Shown += async (_, _) => await Run(() => Reload());
        FormClosing += (_, _) => stop.Cancel();
        Disposed += ReleaseSearch;
        Buttons();
    }

    internal static Form CapabilityDialog(ContentSlot selected)
    {
        var dialog = new Form();
        ServicesWindow.Style(dialog, selected.Name + " · Netzfunktionen", new Size(880, 440));
        var rows=List(I18n.Get("Functions and evidence", "b242f8c13508"),(I18n.Get("Function", "c2b8f4dd3100"),176),("Stand",180),(I18n.Get("Last document", "eaf4a2ca4db3"),155),(I18n.Get("Explanation", "27def65a5967"),375));
        rows.ShowItemToolTips=true;
        rows.Dock=DockStyle.Fill;
        foreach (var feature in selected.Capabilities)
            rows.Items.Add(new ListViewItem(new[]{feature.Title,feature.State,feature.ObservedAt?.LocalDateTime.ToString("g")??"—",feature.Detail}){ToolTipText=feature.Detail});
        dialog.Controls.Add(rows);
        return dialog;
    }

    private static ListView List(string title, params (string Label, int Width)[] columns)
    {
        var list = new ListView { View = View.Details, Dock = DockStyle.Fill, MultiSelect = false, FullRowSelect = true,
            AccessibleName = title, HideSelection = false, BackColor = DesktopAppearance.Current.Surface, ForeColor = DesktopAppearance.Current.Text };
        foreach (var column in columns) list.Columns.Add(column.Label, column.Width);
        return list;
    }

    private void ReleaseSearch(object? sender, EventArgs args)
    {
        Disposed -= ReleaseSearch;
        try { stop.Cancel(); }
        finally { stop.Dispose(); }
    }

    private ContentSlot? Selected => slots.SelectedItems.Count == 1 ? slots.SelectedItems[0].Tag as ContentSlot : null;
    private bool Confirm(string message) => MessageBox.Show(this, message, Text, MessageBoxButtons.YesNo,
        MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private void Buttons()
    {
        bool blocked=engine.SharingIsStopped(id,out _);
        reuse.Visible=review?.Protection=="pending" && review.Slots.Any(s=>s.Original && s.Id is "torrent" or "gnutella" or "ed2k");
        reuse.Enabled=!busy && !blocked;
        direct.Visible=review?.Protection=="pending" && review.Slots.Any(s=>s.Original && s.Id=="torrent");
        direct.Enabled=!busy && !blocked;
        halt.Text=blocked?I18n.Get("Release of the lock …", "709f30219a66"):I18n.Get("Everyone stops", "274569526e29");
        halt.Enabled=review?.Protection!="pending" && (!blocked || !busy);
        exports.Button.Enabled=!busy && review?.Protection=="local";
        capabilities.Enabled = !busy && Selected?.Capabilities.Length > 0;
        refresh.Enabled = !busy;
        approvals.Enabled=!busy && review!=null;
        metadata.Enabled = !busy && review?.Protection == "local" && Selected?.Findings.Any(f => f.ReviewId != null) == true;
        metadata.Text = Selected?.Id == "usenet" ? I18n.Get("NCBs compare …", "69a9d3d5668b") : I18n.Get("Checking hits …", "6a2268241671");
        link.Enabled = !busy && review?.Protection == "local";
        search.Enabled = !busy && !blocked && (review?.Protection=="local" || review?.SearchRevision!=null);
        share.Enabled = !blocked && !busy && review?.Slots.Any(s => s.Action == "share") == true;
        link.Enabled &= engine.AllowsNetworkAction("torrent","identity");
        action.Text = Selected?.Action switch
        {
            "seed" => I18n.Get("Existing swarm of seeds …", "08ae92f1afc8"), "create" => I18n.Get("Creating torrent and seeding …", "b4d6c9e23205"),
            "share" => I18n.Get("Released here …", "c85a912310da"), "link" => I18n.Get("Assign torrent …", "7e26b98d7696"), _ => I18n.Get("Opening of the service …", "6fee164e7da5")
        };
        action.Enabled = !busy && Selected?.Action != null;
        copy.Enabled = !busy && Selected is {} selected && engine.AllowsNetworkAction(selected.Id,"export") && details.SelectedItems.Count == 1 && details.SelectedItems[0].Tag is string;
    }

    private async Task Run(Func<Task> work)
    {
        if (busy) return;
        busy = true; Buttons();
        note.Text = I18n.Get("Exam running ... · Closing window to break off", "4326a54414ad");
        try { await work(); }
        catch (OperationCanceledException) { if (!IsDisposed) note.Text = I18n.Get("Canceled.", "f629eb18bf7f"); }
        catch (Exception e)
        {
            if (!IsDisposed) { review = null; slots.Items.Clear(); details.Items.Clear(); summary.Text = I18n.Get("Test failed", "652a3aebe3cf"); note.Text = I18n.Display(e.Message); }
        }
        finally { busy = false; if (!IsDisposed) Buttons(); }
    }

    private async Task Reload(bool online = false)
    {
        string? selected = Selected?.Id;
        var view = await engine.InspectContent(new(id, online ? review?.SearchRevision??review?.Identity.Key : null, online), stop.Token);
        Display(view, selected);
    }

    internal void Display(ContentView view, string? selected = null)
    {
        if (IsDisposed || stop.IsCancellationRequested) return;
        review = view;
        summary.Text = view.Protection == "pending" ? $"{view.Name}  ·  {view.Category}  {I18n.Get("· File not yet complete", "601108b828e6")}" : $"{view.Name}  ·  {view.Identity.Length:N0} Bytes  ·  {view.Identity.Files.Length} {I18n.Get("File(s) ·", "993830d9c9c7")}  {view.Category}\n{view.Identity.Key}";
        note.Text = view.Warnings.Length > 0 ? string.Join("  ·  ", view.Warnings) :
            I18n.Get("Receipts count references, not active peers. Only the release passes on files.", "826ff5d07453");
        slots.Items.Clear();
        foreach (var slot in view.Slots)
        {
            var searchLabel = slot.Search switch { "complete" => I18n.Get("Requested", "f8cd3d03220b"), "incomplete" => "Incomplete", _ => I18n.Get("Not inquired", "187eab55bba8") };
            var row = new ListViewItem(new[] { (slot.Original ? "1 · " : "") + slot.Name, slot.Detail, searchLabel,
                slot.Findings.Length.ToString() }) { Tag = slot };
            slots.Items.Add(row);
            if (slot.Id == (selected ?? view.Slots[0].Id)) row.Selected = true;
        }
        RenderEvidence();
    }

    private void RenderEvidence()
    {
        details.Items.Clear();
        if (Selected is { } slot && review != null)
        {
            if(slot.Publication is {} publication)
            {
                var policy=publication.Policy switch {"automatic"=>I18n.Get("Automatic", "4c2a3993c15d"),"private"=>I18n.Get("Private", "ca2bb5f431f0"),_=>I18n.Get("Demands", "77684c335bf8")};
                details.Items.Add(new ListViewItem(new[]{I18n.Get("Transfer", "4a3855fefe6c"),policy,publication.Detail,
                    publication.Updated?.LocalDateTime.ToString("g")??"—"}){ToolTipText=publication.Detail});
            }
            foreach (var hit in slot.Findings)
            {
                string kind = hit.Evidence switch { "verified" => "Bytegleich", "original" => "Original", "identifier" => I18n.Get("Identifier fits", "3845e7722171"),
                    "different" => I18n.Get("Deviations", "ecf5b86d5fc0"), "pieces" => I18n.Get("Pieces tested", "1806ef0f8e65"), "stale" => I18n.Get("Obsolete", "d9075b29ee27"),
                    "articles" => "Artikelsatz " + (1 + Array.FindIndex(slot.Sources, g => g.NetworkId == hit.NetworkId)),
                    _ => I18n.Get("Hits · Unchecked", "7e875c1edacf") };
                details.Items.Add(new ListViewItem(new[] { kind, hit.Provider, hit.Name, hit.NetworkId ?? hit.JobId ?? "—" })
                    { Tag = hit.Reference ?? hit.JobId });
            }
            if(engine.AllowsNetworkAction(slot.Id,"identity"))foreach (var file in review.Identity.Files)
            {
                string digest = slot.Id switch { "ed2k" => file.Ed2k, "gnutella" or "ares" => file.Sha1, "opennap" => file.Md5, _ => file.Sha256 };
                var algo = slot.Id switch { "ed2k" => "eD2k", "gnutella" or "ares" => "SHA-1", "opennap" => "MD5", _ => "SHA-256" };
                details.Items.Add(new ListViewItem(new[] { algo, I18n.Get("Local", "f69c25b51b80"), file.Name, digest }) { Tag = digest });
            }
        }
        Buttons();
    }

    private async Task ReviewMetadata()
    {
        if (review == null || Selected is not { } slot) return;
        bool nzb = slot.Id == "usenet";
        var available = slot.Findings.Where(f => f.ReviewId != null).ToArray();
        var routes = engine.BuiltinRoutes().Where(r => nzb || engine.PublicationRoutes().Any(p => p.Id == r.Id)).ToArray();
        if (routes.Length == 0) { note.Text = I18n.Get("No suitable protected route available.", "5c9007984575"); return; }
        using var dialog = new Form();
        ServicesWindow.Style(dialog, nzb ? I18n.Get("Compare NZB Articles", "928bd4996292") : I18n.Get("Test torrent pieces", "d01f3a5b9ebb"), new Size(740, 438));
        var grid = ServicesWindow.Grid(dialog, 4);
        var route = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
            DisplayMember = nameof(RouteServiceChoice.Name), DataSource = routes, AccessibleName = I18n.Get("Protected metadata route", "625b043015ec") };
        ServicesWindow.Row(grid, I18n.Get("Connection", "036781f17340"), route, 0);
        var picks = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, HorizontalScrollbar = true,
            AccessibleName = nzb ? I18n.Get("Up to eight indexer hits", "0fd749d3c7e1") : I18n.Get("A torrent hit", "29aabbe51638") };
        int selectedIndex = details.SelectedIndices.Count == 1 ? details.SelectedIndices[0] : -1;
        foreach (var hit in available)
            picks.Items.Add($"{hit.Provider} · {hit.Name} · {hit.NetworkId}", selectedIndex >= 0 &&
                selectedIndex < slot.Findings.Length && hit.ReviewId == slot.Findings[selectedIndex].ReviewId);
        picks.ItemCheck += (_, e) =>
        {
            if (e.NewValue != CheckState.Checked) return;
            if (!nzb)
            {
                foreach (int i in picks.CheckedIndices.Cast<int>().ToArray()) if (i != e.Index) picks.SetItemChecked(i, false);
            }
            else if (picks.CheckedIndices.Count >= 8) e.NewValue = CheckState.Unchecked;
        };
        ServicesWindow.Row(grid, nzb ? I18n.Get("Up to 8 NCBs", "937f58a8128d") : I18n.Get("One hit", "881d28040562"), picks, 1);
        grid.RowStyles[1] = new RowStyle(SizeType.Percent, 100);
        var info = MainWindow.MakeLabel(nzb ? I18n.Get("Each NZB can count as a download from the indexer; identical articles are grouped together; no useful data is retrieved.", "9d85039ba01e") :
            I18n.Get("The check can contact trackers, DHT or peers. Only suitable public metadata is stored. Seeding remains turned off.", "810706e9ebd2"), DesktopAppearance.Current.Text);
        info.MaximumSize = new Size(500, 80);
        ServicesWindow.Row(grid, I18n.Get("Note:", "2e2011d96a41"), info, 2);
        grid.RowStyles[2] = new RowStyle(SizeType.AutoSize);
        var go = MainWindow.Button(I18n.Get("Retrieve and check metadata", "0ffeadaf3b70"), true);
        ServicesWindow.Actions(dialog, grid, go, 3);
        go.DialogResult = DialogResult.OK;
        if (dialog.ShowDialog(this) != DialogResult.OK || picks.CheckedIndices.Count == 0 || route.SelectedItem is not RouteServiceChoice selected)
        { note.Text = I18n.Get("No change.", "850e8e1e7b3c"); return; }
        var ids = picks.CheckedIndices.Cast<int>().Select(i => available[i].ReviewId!).ToArray();
        Display(await engine.ReviewContentMetadata(new(id, review.Identity.Key, selected.Id, ids), stop.Token), slot.Id);
    }

    private async Task Share() => await Share(null);

    private async Task Share(string? target)
    {
        if (review == null) return;
        using var dialog = new Form();
        ServicesWindow.Style(dialog, I18n.Get("Select releases", "1f9e5c50e000"), new Size(640, 480));
        var choices = new CheckedListBox { Dock = DockStyle.Top, Height = 94, CheckOnClick = true, AccessibleName = "Zielnetze" };
        var files = new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true, AccessibleName = I18n.Get("Files to be released", "422e78d3f805") };
        files.Items.AddRange(review.Identity.Files.Select(f => f.Name).ToArray());
        var targets = review.Slots.Where(s => s.Action == "share").ToArray();
        foreach (var slot in targets) choices.Items.Add(slot.Name, slot.Id == target);
        var info = new Label { Text = I18n.Get("eMule and Gnutella save shares. Ongoing services can pause. OpenNap offers the files immediately. Select only files with share rights.", "b86edd663958"),
            Dock = DockStyle.Top, Height = 80, Padding = new(8) };
        var accept = MainWindow.Button(I18n.Get("Share selected files", "71e80bfa295a"), true);
        accept.Dock = DockStyle.Bottom;
        accept.DialogResult = DialogResult.OK;
        dialog.Controls.AddRange([files, choices, info, accept]);
        if (dialog.ShowDialog(this) != DialogResult.OK || choices.CheckedIndices.Count == 0) { note.Text = I18n.Get("No change.", "850e8e1e7b3c"); return; }
        var selectedTargets=choices.CheckedIndices.Cast<int>().Select(i => targets[i].Id).ToArray();
        var key=review.Identity.Key;
        var recovery=await RecoveryOptionsPanel.Confirm(this,engine,new(id,key),note,stop.Token);
        if(recovery==null){if(!IsDisposed)note.Text=I18n.Get("No change.", "850e8e1e7b3c");return;}
        var results=await ReleasePrompt.Try(this,revision=>engine.PrepareContentShares(id,key,selectedTargets,stop.Token,revision,recovery));
        await Reload();
        if (!IsDisposed) note.Text = string.Join("  ·  ", results.Select(r => $"{r.Network} · {r.Detail} ({r.Added})"));
    }

    private async Task OpenNetwork()
    {
        if (Selected is not { } slot || review == null) return;
        if (slot.Action == "share") { await Share(slot.Id); return; }
        if (slot.Action == "manage")
        {
            using Form dialog = slot.Id == "ed2k" ? new Ed2kSharingWindow(engine) : new GnutellaSharingWindow(engine, null);
            dialog.ShowDialog(this);
        }
        else if (slot.Action is "seed" or "create")
        {
            var check = await engine.InspectContent(new(id, review.Identity.Key), stop.Token);
            var current = check.Slots.Single(s => s.Id == "torrent");
            if (current.Action != slot.Action) { Display(check, slot.Id); return; }
            if (current.Findings.FirstOrDefault(f => f.JobId != null && f.Evidence is "original" or "verified")?.JobId is { } task)
            {
                using var dialog = new TorrentSeedingWindow(engine, task);
                dialog.ShowDialog(this);
            }
            else await seed(check);
        }
        await Reload();
    }
}
