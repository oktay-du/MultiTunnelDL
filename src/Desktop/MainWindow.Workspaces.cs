using MultiTunnelDL.Core;

internal sealed partial class MainWindow
{
    private readonly ListViewGroup manualTunnelGroup = new(I18n.Get("Manual", "961cacaa6e41"), HorizontalAlignment.Left);
    private readonly Dictionary<string, ListViewGroup> tunnelGroups = new(StringComparer.Ordinal);
    private readonly TextBox tunnelFilter = Editor("");
    private readonly Label tunnelCounts = MakeLabel("", Accent);
    private readonly Dictionary<string, (bool IsTor, DateTimeOffset Checked)> torChecks = [];
    private readonly Dictionary<string, (string Status, DateTimeOffset Checked)> inactiveTorrentChecks = [];
    private readonly List<Button> workspaceButtons = [];
    private ListView? publishingRows;
    private readonly ComboBox libraryCategory = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 212,
        AccessibleName = I18n.Get("Filtering Library by Category", "02d79e1f152d") };
    private readonly TextBox librarySearch = Editor("");
    private readonly ComboBox libraryGrouping = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180,
        AccessibleName = I18n.Get("Grouping the library", "4c2c17f9e34d") };
    private readonly ComboBox libraryOrdering = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 148,
        AccessibleName = I18n.Get("Sorting the library", "961ced4fa6d7") };
    private static readonly string?[] LibraryOrders = [null, "oldest", "name", "size"];
    private readonly Button libraryMediaButton = Button("Medienfilter …");
    private readonly Button libraryConstraintsButton = Button(I18n.Get("Other filters …", "c0ee195f2581"));
    private LibraryConstraints? libraryConstraints;
    private readonly ComboBox libraryView = new() { Width = 220, DropDownStyle = ComboBoxStyle.DropDownList,
        DisplayMember = nameof(LibraryView.Name), AccessibleName = I18n.Get("Saved Library View", "a9a825be720f") };
    private readonly ComboBox libraryProtocol = new() { Width = 145, DropDownStyle = ComboBoxStyle.DropDownList,
        DisplayMember = nameof(LibraryProtocolOption.Label), AccessibleName = I18n.Get("Filtering the library by protocol", "dcd14ae9c179") };
    private readonly ComboBox libraryProvider = new() { Width = 165, DropDownStyle = ComboBoxStyle.DropDownList,
        DisplayMember = nameof(LibraryProviderOption.Label), AccessibleName = I18n.Get("Filtering Library by Search Provider", "9d7bf066776c") };
    private readonly TextBox libraryTag = Editor("");
    private static readonly string[] LibraryGroupKinds = ["category", "folder", "artist", "album", "format", "protocol", "source"];
    private sealed record LibraryProtocolOption(string? Kind, string Label);
    private sealed record LibraryProviderOption(string? Name, string Label, bool WithoutProvider = false);
    private SearchMediaFilter libraryMedia = new();
    private bool refreshingLibraryCategories;
    private bool checkingTunnels;
    private bool browserClosedForExit;

    private async void CloseBrowser(object? sender, FormClosingEventArgs args)
    {
        if (browserClosedForExit || body.Controls.OfType<ProxyBrowserPage>().SingleOrDefault() is not { } browser) return;
        args.Cancel = true;
        browserClosedForExit = true;
        try { await browser.Shutdown(); }
        catch (Exception error) { if (!IsDisposed) ShowError(error); }
        if (!IsDisposed) BeginInvoke(Close);
    }

    private Control? settingsWorkspace;
    private readonly Button settingsNavigation;

    internal void LeaveProtectedSettings()
    {
        bool onSettingsPage=settingsWorkspace is {Visible:true};
        // Standalone protocol and network dialogs can also be opened from
        // the tunnel workspace. Determine ownership before hiding any editor.
        bool ProtectedEditor(Form dialog)
        {
            if(dialog==this || dialog.IsDisposed || dialog.InvokeRequired || !dialog.TopLevel || !dialog.Visible)return false;
            for(Form? parent=dialog;parent!=null;parent=parent.Owner)
            {
                if(parent==this)return onSettingsPage;
                if(parent is SettingsWindow or ProtocolWindow or NetworkCenter or SessionOptionsWindow or LocalUsersWindow)
                    return true;
            }
            return false;
        }
        var editors=Application.OpenForms.Cast<Form>().Where(ProtectedEditor).Reverse().ToArray();
        foreach(var dialog in editors)
        {
            if(dialog.IsDisposed)continue;
            dialog.DialogResult=DialogResult.Cancel;
            dialog.Hide();
        }
        if(!onSettingsPage)return;
        ShowPage(false);
        downloadNav.Select();
    }

    private Button PageButton(string name, Func<Control> create,bool requiresLogin=false)
    {
        var button = Button(name);
        workspaceButtons.Add(button);
        Control? page = null;
        button.Click += (_, _) =>
        {
            if(LocalSessionGuard.Covered || (requiresLogin && !LocalSessionGuard.AllowSettings(this)))return;
            if (page is null || page.IsDisposed)
            {
                page = create();
                if(!requiresLogin && page is not UnifiedToolsPanel)WorkspaceStyle.Apply(page);
                if(requiresLogin)settingsWorkspace=page;
                page.Dock = DockStyle.Fill;
                page.Visible = false;
                if (!body.Controls.Contains(page)) body.Controls.Add(page);
            }
            SelectWorkspace(button, page);
        };
        return button;
    }

    private readonly List<Button> pageHistory=[];
    private int pagePointer=-1;
    private bool movingInHistory;

    private void VisitPage(int step)
    {
        if(step<0 && settingsWorkspace is SettingsNavigator {Visible:true} current && current.Back())return;
        int next=pagePointer+step;
        if(next<0 || next>=pageHistory.Count || !pageHistory[next].CanSelect)return;
        var previous=pagePointer;
        movingInHistory=true;
        try
        {
            pagePointer=next;
            pageHistory[next].PerformClick();
            if(pageHistory[next]==settingsNavigation && !LocalSessionGuard.SettingsAvailable){pagePointer=previous;return;}
            pageHistory[next].Select();
        }
        catch{pagePointer=previous;throw;}
        finally{movingInHistory=false;}
    }

    private void SelectWorkspace(Button button, Control page)
    {
        if(!movingInHistory && (pagePointer<0 || pageHistory[pagePointer]!=button))
        {
            if(pagePointer+1<pageHistory.Count)pageHistory.RemoveRange(pagePointer+1,pageHistory.Count-pagePointer-1);
            pageHistory.Add(button);
            if(pageHistory.Count>64)pageHistory.RemoveAt(0);
            pagePointer=pageHistory.Count-1;
        }
        foreach (Control control in body.Controls) control.Visible = control == page;
        page.BringToFront();
        foreach (var tab in workspaceButtons.Prepend(profileNav).Prepend(downloadNav))
        {
            tab.BackColor = tab == button ? Selection : Surface;
            tab.ForeColor = DesktopContrast.Readable(tab==button?Accent:Muted,tab.BackColor);
            tab.AccessibleDescription = tab==button ? I18n.Get("Active area", "d909dddac1cd") : I18n.Get("Open area", "fc79f1046973");
            if(tab is AccentButton navigation)navigation.SelectedPage=tab==button;
        }
        pageTitle.Text = button.Text;
        backButton.Enabled=pagePointer>0 || page is SettingsNavigator {CanGoBack:true};
    }

    private void RefreshTunnelRows(EngineView view)
    {
        var term = tunnelFilter.Text.Trim();
        var services = engine.RouteServiceResults().Where(result => result.Fresh).ToDictionary(result => result.Id);
        int automatic = view.Profiles.Count(profile => profile.PublicSource);
        var selected = view.Profiles.Where(profile => term.Length == 0 ||
            new[] { profile.Name, profile.Type, profile.Country, profile.ExitAddress, profile.SourceName, profile.Health }
                .Any(value => value?.Contains(term, StringComparison.OrdinalIgnoreCase) == true))
            .OrderBy(profile => profile.PublicSource).ToArray();
        var assignments = new Dictionary<string, ListViewGroup>(StringComparer.Ordinal);
        var visibleNames = view.Profiles.GroupBy(TunnelGroup).Where(group => group.Key != "").OrderBy(group => group.First().PublicSource)
            .ThenBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase).ToArray();
        foreach (var stale in tunnelGroups.Keys.Except(visibleNames.Select(group => group.Key)).ToArray())
        {
            profiles.Groups.Remove(tunnelGroups[stale]);
            tunnelGroups.Remove(stale);
        }
        for (int index = 0; index < visibleNames.Length; index++)
        {
            var source = visibleNames[index];
            if (!tunnelGroups.TryGetValue(source.Key, out var group))
            {
                group = new ListViewGroup(source.Key, source.Key) { CollapsedState = ListViewGroupCollapsedState.Collapsed };
                profiles.Groups.Insert(index + 1, group);
                tunnelGroups.Add(source.Key, group);
            }
            var caption = $"{source.Key}  ·  {source.Count()}";
            if (group.Header != caption) group.Header = caption;
            foreach (var profile in source) assignments.Add(profile.Id, group);
        }
        var manualCaption = $"Manual ·  {view.Profiles.Count(profile => TunnelGroup(profile).Length == 0)}";
        if (manualTunnelGroup.Header != manualCaption) manualTunnelGroup.Header = manualCaption;
        tunnelCounts.Text = $"{view.Profiles.Length - automatic} {I18n.Get("manually;", "26ee2659eae8")}   {automatic} {I18n.Get("publicly ·", "e57129e3d3c8")}   {view.Profiles.Count(profile => profile.Enabled)} aktiv";
        UpdateRows(profiles, selected.Select(profile => (profile.Id, new[]
        {
            profile.Name, profile.Type, profile.Health,
            profile.Latency is int latency ? $"{latency} ms" : "—",
            profile.MeasuredDownload is double speed ? Rate(speed) : "—", (profile.ExitAddress ?? I18n.Get("Unchecked", "3116c262dcd5")) + " ▾",
            profile.Country.Length == 0 ? "—" : profile.Country.ToUpperInvariant(),
            (profile.Enabled ? I18n.Get("Active", "8163454f378f") : profile.TorrentOnly ? I18n.Get("only torrent", "ceff45b81aeb") : I18n.Get("Off", "f0ce94502ed9")) +
                (profile.FreeTier is bool free ? free ? " · Free" : " · Premium" : ""),
            TorrentCheck(profile),
            torChecks.TryGetValue(profile.Id, out var tor) && tor.Checked >= DateTimeOffset.UtcNow.AddMinutes(-30)
                ? tor.IsTor ? I18n.Get("Confirmed", "61794f0a3e3a") : I18n.Get("No Tor exit", "c717bdaf2b9c") : engine.CachedTunnelCheck(profile.Id, profile.ExitAddress, true) ?? I18n.Get("Unchecked", "3116c262dcd5"),
            services.GetValueOrDefault(profile.Id) is { } access ?
                $"{(access.Https.Confirmed ? "HTTPS ✓" : I18n.Get("HTTPS open", "73f77fb90b33"))} / {(access.Nntp.Confirmed ? "NZB ✓" : I18n.Get("NZB open", "5bfea0ecd93b"))}" : I18n.Get("Unchecked", "3116c262dcd5"),
            profile.SourceName ?? I18n.Get("Own profile", "9183d9c6c3cf")
        })), id => assignments.GetValueOrDefault(id, manualTunnelGroup));
        profileEmpty.Text = term.Length == 0 ? I18n.Get("Import profile files or select a public source.", "43063bbb394a") : I18n.Get("No suitable profiles.", "b34793fe94fd");
        profileEmpty.Visible = selected.Length == 0;

        string TorrentCheck(ProfileView profile)
        {
            if (services.GetValueOrDefault(profile.Id) is { } result)
            {
                if (result.Dht.Confirmed || result.UdpTracker.Confirmed) return I18n.Get("UDP confirmed", "8a6089bd78ef");
                if (result.TcpTracker.Confirmed) return "Tracker-TCP";
            }
            if (inactiveTorrentChecks.TryGetValue(profile.Id, out var audit) &&
                audit.Checked >= DateTimeOffset.UtcNow.AddMinutes(-30)) return audit.Status;
            return engine.CachedTunnelCheck(profile.Id, profile.ExitAddress, false) ??
                (profile.TorrentVerifiedAt is not null ? I18n.Get("UDP tested", "84c4dd77bdaf") : I18n.Get("Unchecked", "3116c262dcd5"));
        }
    }

    private static string TunnelGroup(ProfileView profile)
    {
        if (profile.ImportIndividually) return profile.PublicSource ? I18n.Get("Free Online VPNs / Individuals", "586a5b418b83") : "";
        var name = profile.ImportGroup ?? (profile.PublicSource ? profile.SourceName ?? I18n.Get("Public", "1dba46bd33a4") : null);
        return name is null ? "" : (profile.PublicSource ? "Free Online VPNs  /  " : (I18n.Get("Manual /", "1a493f48e9e4") + "  ")) + name;
    }

    private static void SetGroupState(ListView list, bool collapsed)
    {
        foreach (ListViewGroup group in list.Groups)
            if (group.CollapsedState != ListViewGroupCollapsedState.Default)
                group.CollapsedState = collapsed ? ListViewGroupCollapsedState.Collapsed : ListViewGroupCollapsedState.Expanded;
    }

    private string[] SelectedTunnels() => profiles.SelectedItems.Cast<ListViewItem>().Select(item => item.Name).ToArray();

    private void ApplyTunnelTier(bool free) => Safe(() =>
    {
        var ids = SelectedTunnels();
        if (ids.Length == 0) { Report(I18n.Get("First, select tunnel profiles.", "ef1a2835dd10")); return; }
        engine.SetProfileTier(ids, free);
        RefreshView();
    });

    private void ShareTunnels() => Safe(() =>
    {
        var ids = SelectedTunnels();
        if (ids.Length == 0) { Report(I18n.Get("First, select tunnel profiles.", "ef1a2835dd10")); return; }
        using var share = new ProfileShareWindow(engine, ids);
        share.ShowDialog(this);
    });

    private void ShareTunnelGroup() => Safe(() =>
    {
        var groups = engine.Snapshot().Profiles.GroupBy(TunnelGroup).Where(group => group.Key.Length > 0).ToArray();
        if (groups.Length == 0) { Report(I18n.Get("There are no tunnel groups.", "780406ad9a6a")); return; }
        using var dialog = new Form();
        ServicesWindow.Style(dialog, I18n.Get("Sharing the tunnel group", "9a8669f9c135"), new Size(570, 115));
        var grid = ServicesWindow.Grid(dialog, 2);
        var list = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
            DataSource = groups.Select(group => group.Key).ToArray() };
        ServicesWindow.Row(grid, I18n.Get("Group or source", "3cbe5a55456b"), list, 0);
        var open = Button(I18n.Get("Parts …", "4c04662600c2"), true);
        open.DialogResult = DialogResult.OK;
        ServicesWindow.Actions(dialog, grid, open, 1);
        if (dialog.ShowDialog(this) != DialogResult.OK || list.SelectedIndex < 0) return;
        var selected = groups[list.SelectedIndex];
        using var share = new ProfileShareWindow(engine, selected.Select(profile => profile.Id).ToArray(), selected.Key);
        share.ShowDialog(this);
    });

    private async Task MeasureTunnelSelection(bool speed, bool exit, bool services)
    {
        if (checkingTunnels) return;
        var ids = profiles.SelectedItems.Cast<ListViewItem>().Select(item => item.Name).ToArray();
        if (ids.Length == 0) { Report(I18n.Get("Select at least one tunnel profile.", "9a28b6084ee5")); return; }
        checkingTunnels = true;
        Report($"{I18n.Get("Test", "4b53d35287c8")} {ids.Length} {I18n.Get("selected tunnel profiles …", "acabeb1b583b")}");
        try
        {
            if (speed || !exit) await engine.ProbeProfiles(ids, speed: speed);
            if (exit) await engine.ProbeProfiles(ids, exitAddress: true);
            if (services)
            {
                var snapshot = engine.Snapshot();
                var auditIds = snapshot.Profiles.Where(profile => ids.Contains(profile.Id) &&
                    !profile.Enabled && !profile.TorrentOnly && profile.Type != "tor").Select(profile => profile.Id).ToArray();
                var liveIds = ids.Except(auditIds).ToArray();
                if (liveIds.Length != 0) await engine.CheckRouteServices(liveIds, CancellationToken.None);
                if (auditIds.Length != 0)
                {
                    var results = new System.Collections.Concurrent.ConcurrentQueue<TorrentRouteAudit>();
                    await engine.AuditTorrentRoutes(auditIds, audit => { results.Enqueue(audit); return ValueTask.CompletedTask; },
                        CancellationToken.None, udpOnly: true);
                    foreach (var audit in results)
                        inactiveTorrentChecks[audit.Id] = (audit.Dht.Outcome == "ok" || audit.UdpTracker.Outcome == "ok"
                            ? I18n.Get("UDP confirmed", "8a6089bd78ef") : I18n.Get("UDP open", "03101e3156d0"), DateTimeOffset.UtcNow);
                }
                var tor = engine.TorStatus();
                var minimum = engine.TunnelChecks().TorMinimumMbps * 125000d;
                bool suitableTor = snapshot.Profiles.Any(profile => profile.Id == tor.Settings.UpstreamRoute &&
                    profile.ExitAddress is not null && profile.Health == "Reachable" && profile.MeasuredDownload >= minimum &&
                    !torChecks.ContainsKey(profile.Id) && engine.CachedTunnelCheck(profile.Id, profile.ExitAddress, true) is null);
                foreach (var route in engine.BrowserRoutes().Where(route => suitableTor && route.Id.StartsWith("tor-managed-", StringComparison.Ordinal) &&
                    (ids.Contains(route.Id) || ids.Contains(tor.Settings.UpstreamRoute))))
                {
                    try
                    {
                        var checkedRoute = (await engine.CheckBrowserTor(route.Id, CancellationToken.None), DateTimeOffset.UtcNow);
                        torChecks[route.Id] = checkedRoute;
                        if (tor.Settings.UpstreamRoute.Length > 0) torChecks[tor.Settings.UpstreamRoute] = checkedRoute;
                    }
                    catch (Exception error) when (error is IOException or HttpRequestException or OperationCanceledException or FormatException)
                    { torChecks.Remove(route.Id); torChecks.Remove(tor.Settings.UpstreamRoute); }
                }
            }
            if (!IsDisposed) Report(I18n.Get("Tunnel testing completed.", "86191be6805a"));
        }
        catch (Exception error) { if (!IsDisposed) ShowError(error); }
        finally { checkingTunnels = false; }
    }

    private void EditTunnelChecks()
    {
        using var dialog = BuildTunnelCheckSettings();
        dialog.ShowDialog(this);
    }

    private Form BuildTunnelCheckSettings()
    {
        var dialog = new Form();
        ServicesWindow.Style(dialog, I18n.Get("Tunnel test intervals", "be16cd627ba2"), new Size(560, 290));
        var grid = ServicesWindow.Grid(dialog, 7);
        var plan = engine.TunnelChecks();
        var reply = Number(plan.ReplyMinutes, 0, 1440);
        var speed = Number(plan.SpeedMinutes, 0, 1440);
        var torrent = Number(plan.TorrentMinutes, 0, 1440);
        var tor = Number(plan.TorMinutes, 0, 1440);
        var minimum = Number(plan.TorMinimumMbps, 1, 1000);
        ServicesWindow.Row(grid, I18n.Get("Response time and initial IP", "7a7f10a2532a"), reply, 0);
        ServicesWindow.Row(grid, "Downloadtempo", speed, 1);
        ServicesWindow.Row(grid, I18n.Get("Torrent test", "9a8c96eaf0ff"), torrent, 2);
        ServicesWindow.Row(grid, I18n.Get("Gate test", "e47450974a7f"), tor, 3);
        ServicesWindow.Row(grid, I18n.Get("Minimum Tor speed in Mbit/s", "8a5bb6a9b1f0"), minimum, 4);
        var note = MakeLabel(I18n.Get("Intervals in minutes · 0 = off · Tor and torrent once per IP", "3492e25f3509"), Muted);
        ServicesWindow.Row(grid, "", note, 5);
        var save = Button(I18n.Get("Save", "f6b2ff39f540"), true);
        ServicesWindow.Actions(dialog, grid, save, 6);
        save.Click += (_, _) =>
        {
            try
            {
                engine.SetTunnelChecks(new((int)reply.Value, (int)speed.Value, (int)torrent.Value,
                    (int)tor.Value, (int)minimum.Value));
                if (dialog.TopLevel) dialog.DialogResult = DialogResult.OK;
                else note.Text = I18n.Get("Tunnel test intervals are stored.", "4637a2ba3f5d");
            }
            catch (FormatException error) { MessageBox.Show(dialog, error.Message, I18n.Get("Tunnel test intervals", "be16cd627ba2")); }
        };
        return dialog;

        static NumericUpDown Number(int value, int minimum, int maximum) => new()
        { Value = value, Minimum = minimum, Maximum = maximum, Width = 112 };
    }

    private void ShowPublicSources()
    {
        SettingsSection(I18n.Get("Public sources", "04f814d84fad"));
    }

    private async Task RepairPar2()
    {
        using var picker = new OpenFileDialog
        {
            Filter = "PAR2-Reparaturdateien|*.par2", Multiselect = true,
            Title = I18n.Get("Select PAR2 index and related recovery volumes", "2f517f5460fd")
        };
        if (picker.ShowDialog(this) != DialogResult.OK) return;
        var separate=MessageBox.Show(this,I18n.Get("Are the data to be checked in a different folder than the PAR2 files?", "d927d52de4be"),
            I18n.Get("PAR2 · Location", "a898e841d27a"),MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2);
        if(separate==DialogResult.Cancel)return;
        string? sourceFolder=null;
        if(separate==DialogResult.Yes)
        {
            using var directory=new FolderBrowserDialog {Description=I18n.Get("Folders with the original files to be checked", "85e63e22d97a"),ShowNewFolderButton=false};
            if(directory.ShowDialog(this)!=DialogResult.OK)return;
            sourceFolder=directory.SelectedPath;
        }
        using var cancel = new CancellationTokenSource();
        using var dialog = new Form();
        ServicesWindow.Style(dialog, I18n.Get("PAR2 repair", "145903ffb241"), new Size(570, 155));
        var grid = ServicesWindow.Grid(dialog, 3);
        var status = MakeLabel(I18n.Get("Check selected volumes and source files …", "05986f045ff1"), Muted);
        status.MaximumSize = new Size(520, 0);
        grid.Controls.Add(status, 0, 0);
        grid.SetColumnSpan(status, 2);
        var stop = Button(I18n.Get("Cancel", "f7ff1178af20"));
        grid.Controls.Add(stop, 1, 2);
        bool complete = false;
        stop.Click += (_, _) => { if (complete) dialog.Close(); else cancel.Cancel(); };
        dialog.CancelButton = stop;
        dialog.FormClosing += (_, args) =>
        {
            if (complete) return;
            args.Cancel = true;
            cancel.Cancel();
        };
        dialog.Shown += async (_, _) =>
        {
            try
            {
                var result = await Task.Run(() => Par2Repair.RepairFromFolder(picker.FileNames,sourceFolder,cancel.Token), cancel.Token);
                status.Text = result.Output is null ? $"{result.Verified.Length} {I18n.Get("Files checked. No repairs needed.", "ee6daa31e7a9")}" :
                    $"{result.Repaired.Length} {I18n.Get("Files repaired and checked.", "9dfc51a98d6e")}";
                if (result.Output is { } folder)
                {
                    var open = Button(I18n.Get("Opening the result folder", "1a123b3391d5"));
                    open.Click += (_, _) => Safe(() => System.Diagnostics.Process.Start(
                        new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose());
                    grid.Controls.Add(open, 1, 1);
                }
            }
            catch (OperationCanceledException) { status.Text = I18n.Get("PAR2 repair is aborted.", "6b631d880966"); }
            catch (Exception error) when (error is IOException or FormatException or ArgumentException or UnauthorizedAccessException)
            { status.Text = I18n.Display(error.Message); }
            finally { complete = true; stop.Text = I18n.Get("Close", "b808f6e97075"); }
        };
        dialog.ShowDialog(this);
    }

    private Control BuildSettingsPage()
    {
        var nav = new SettingsNavigator();
        string group=I18n.Get("Basics", "8f27347e109a");
        void Page(string name,Func<Control> create)=>nav.Add(group,name,create);
        Page(I18n.Get("General", "24eddd710b88"),GeneralSettings);
        Page(I18n.Get("Appearance", "1da7a3b4eea2"),AppearanceSettings);
        Page(I18n.Get("Accessibility", "4e0b1087084f"),()=>new AccessibilityWindow(SetAppearance));
        Page(I18n.Get("AI & models", "f359fc1341b8"),()=>{
            var panel=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=false,
                FlowDirection=FlowDirection.TopDown,Padding=new(18,10,18,10)};
            AddAiSettings(panel);return panel;
        });
        Page(I18n.Get("Interfaces", "9737c3e601d9"),InterfaceSettings);
        Page(I18n.Get("Privacy", "f624fcf0dcbb"),()=>{
            var panel=new FlowLayoutPanel{FlowDirection=FlowDirection.TopDown,AutoSize=true,WrapContents=false,Padding=new Padding(16)};
            foreach(var (title,section) in new[]{(I18n.Get("Local and online AI", "e5bfa9aff140"),I18n.Get("AI & models", "f359fc1341b8")),(I18n.Get("Registration and profile protection", "bb7610d39242"),I18n.Get("Sign-in", "32ddf6ae0bab")),
                (I18n.Get("Network access", "09a28b060385"),I18n.Get("Permissions", "036b749f6118")),(I18n.Get("Browsers and Cookies", "d4c4f4e90537"),I18n.Get("Browser", "d31de1a5c5c8")),(I18n.Get("DNS and ads", "fe8057d2cdcb"),I18n.Get("DNS and ads", "fe8057d2cdcb"))}){
                var open=Button(title);open.Click+=(_,_)=>SettingsSection(section);panel.Controls.Add(open);
            }
            return panel;
        });
        Page(I18n.Get("Update", "c1c1009d3f37"),UpdateSettings);
        Page(I18n.Get("About", "170322a32f3c"),()=>Stack(("MultiTunnelDL",MakeLabel("Version "+AppUpdate.Installed+" · "+DesktopPlatform.Label,TextColor)),
            (I18n.Get("Keyboard", "6fe9b6c0fc47"),MakeLabel(I18n.Get("F1 Keyboard commands · Find Ctrl+K actions", "ff4272204c5f"),Muted))));
        group=I18n.Get("Profile and alerts", "132f111271dc");
        Page(I18n.Get("Notifications", "f7205df4f1e2"),()=>{
            var center=new NoticeWindow(engine);
            center.FormClosed+=(_,_)=>{if(center.OpenTask!=null && !IsDisposed && !Disposing){
                notificationJob=center.OpenTask;ShowNotificationDownload();}};
            return center;
        });
        Page(I18n.Get("Email account", "287ed5d63776"),()=>NoticeWindow.MailSettings(engine));
        Page(I18n.Get("Sign-in", "32ddf6ae0bab"),()=>new SessionOptionsWindow());
        if(LocalUsers.List().Length>0)Page(I18n.Get("Local users", "29f0976fc827"),()=>new LocalUsersWindow(false));
        group=I18n.Get("Models and services", "3aeb0c6fa984");
        Page(I18n.Get("Language models", "ed9d298a9a5e"),()=>new TextModelsWindow(engine));
        Page(I18n.Get("Windows AI", "0c6762cc613c"),()=>new WindowsAiWindow());
        group=I18n.Get("Transfers", "bf8c75399f58");
        Page(I18n.Get("Downloads", "d5fdc1af021e"),DownloadFolderSettings);
        Page(I18n.Get("Bandwidth", "d5e18c1ec0d2"),()=>Hosted(Protocol(I18n.Get("Transfers", "bf8c75399f58"))));
        Page(I18n.Get("Allocate bandwidth", "a38223225607"),()=>new BandwidthWindow(engine));
        Page(I18n.Get("Automation", "08c56becd2e4"),AutomationSettings);
        Page(I18n.Get("Crawl job inbox", "ec5e76b7ef8a"),CrawlInboxSettingsPage);
        Page(I18n.Get("Package rules", "343c4a036aea"),()=>new PackageRulesWindow(engine,inline:true));
        Page(I18n.Get("Host limits", "972bf6069a8f"),()=>new AdaptiveHosterWindow(engine,inlineSection:"rules"));
        Page(I18n.Get("Archives", "66f4804ee23d"),()=>new ArchiveWindow(engine,null,inline:true));
        Page(I18n.Get("Archive passwords", "0f0a83c8d79a"),()=>new ArchivePasswordsWindow(engine,inline:true));
        group=I18n.Get("Protocols", "b4026e97bc84");
        Page("HTTP",()=>Hosted(Protocol("HTTP")));
        Page(I18n.Get("HTTPS sessions", "8a8fc869f6c5"),HttpSessionSettingsPage);
        Page("Torrent",()=>Hosted(Protocol("Torrent")));
        Page("Tracker",()=>new TorrentTrackerSourcesWindow(engine));
        Page(I18n.Get("Saved trackers", "f4876da28a5f"),()=>TorrentTrackerSourcesWindow.Library(engine));
        Page("Azureus-DHT",()=>new AzureusDhtWindow(engine));
        Page(I18n.Get("Vuze and BiglyBT", "932561ce9187"),()=>new BiglyBtProfileWindow(engine));
        Page(I18n.Get("RSS jobs", "694b3e76b179"),()=>new TorrentRssWindow(engine));
        Page("NZB",()=>Hosted(Protocol("NZB")));
        Page("eD2k",Ed2kSettingsPage);
        Page(I18n.Get("eD2k shares", "b6298e453eff"),()=>new Ed2kSharingWindow(engine));
        Page("Gnutella",GnutellaSettingsPage);
        Page(I18n.Get("Gnutella shares", "390838a5e69a"),()=>new GnutellaSharingWindow(engine));
        Page("I2P",I2pSettingsPage);
        Page("FTP / FTPS",FtpTransferSettings);
        Page(I18n.Get("FTPS accounts", "73c64839983e"),()=>new FtpLoginsWindow(engine));
        group=I18n.Get("Media and devices", "124dbd9451dc");
        Page(I18n.Get("Video tools", "48e7d1d39c10"),()=>new VideoSetupWindow(engine,-1));
        Page(I18n.Get("GPU and effects", "9f7c504d5c4a"),()=>new PlayerGpuSetup(PlaybackAdapters.Select(DesktopAppearance.Current.PlaybackAdapter)));
        Page(I18n.Get("Windows media controls", "96b2a02d4933"),WindowsMediaSession.Options);
        Page(I18n.Get("Playback devices", "13804fcf3664"),()=>new TheaterServicesWindow(engine));
        Page(I18n.Get("Media and indexers", "ab76d89f040d"),()=>new MediaBridgeWindow(engine));
        Page(I18n.Get("Devices and shares", "2c6bd717d9e9"),()=>new DeviceSharingWindow(engine));
        Page(I18n.Get("Media protocols", "d729d6568e31"),()=>new PrivateMediaWindow(engine));
        group=I18n.Get("Network", "7831c04124b6");
        Page(I18n.Get("Connections", "3b9577b6907e"),ConnectionSettings);

        Page(I18n.Get("Region", "d3a008ef1335"),BuildRegionSettings);
        Page(I18n.Get("Check intervals", "5c99fcf3ed8e"),BuildTunnelCheckSettings);
        Page(I18n.Get("Tools", "3f0eefe1fd3c"),VpnToolSettings);
        Page(I18n.Get("Backup VPN", "e098b64fa211"),()=>new AdaptiveHosterWindow(engine,inlineSection:"reserve"));
        Page(I18n.Get("Proxy", "a68ee4167406"),()=>new NetworkCenter(engine,EditSettings,EditRegion,AssignWindowsApp,inline:true,proxyOnly:true));
        Page("Tor",()=>Hosted(Protocol("Tor")));
        Page(I18n.Get("Public sources", "04f814d84fad"),()=>new PublicSourcesWindow(engine,address=>BeginInvoke(async()=>{
            workspaceButtons.Single(button=>button.Text=="Proxy-Browser").PerformClick();
            if(body.Controls.OfType<ProxyBrowserPage>().SingleOrDefault() is {} browser)await browser.OpenWebsite(address);
        }),()=>SettingsSection(I18n.Get("VPN lists", "2f1bb2d11f42"))));
        Page(I18n.Get("Sources", "c7860048458f"),()=>new ConnectionInventoryWindow(engine,path=>StartPublication(path)));
        Page(I18n.Get("Shares", "e3365406964c"),()=>Stack((I18n.Get("Rules for new releases", "d03d641516b4"),new SharingRulesPanel(engine)),(I18n.Get("PAR2 · Current Profile", "d2c166a03c7a"),new RecoveryOptionsPanel(engine,null))));
        Page(I18n.Get("Permissions", "036b749f6118"),()=>new NetworkPermissionsWindow(engine));
        group=I18n.Get("VPN and routing", "c5d85b857a56");
        foreach(string section in new[]{I18n.Get("Host VPN", "10a1fafe829c"),I18n.Get("App VPN", "21180699b55f"),I18n.Get("Routing protection", "4af97ae7b7cf"),I18n.Get("Download routes", "57cf12c94653"),I18n.Get("VPN chain", "bf0fd1a9765e"),I18n.Get("Automatic selection", "8a17f90eb2e6"),
            I18n.Get("Subscriptions and device", "37c49acb4176"),I18n.Get("VPN lists", "2f1bb2d11f42"),I18n.Get("Leak test and services", "7454504d44a9")})
            Page(section,()=>new NetworkCenter(engine,EditSettings,EditRegion,AssignWindowsApp,inline:true,section:section));
        Page(I18n.Get("Service check", "67743abc7629"),()=>new RouteServicesWindow(engine));
        group=I18n.Get("Other networks", "2ffc10475993");
        Page("OpenNap",()=>new OpenNapWindow(engine,path=>StartPublication(path)));
        Page("WinMX WPN",()=>new WinMxWpnWindow(engine));
        Page("Ares Galaxy",()=>new AresNetworkWindow(engine));
        Page("KaZaA / FastTrack",()=>new FastTrackNetworkWindow(engine));
        Page("LimeWire",()=>new LimeWireWindow(engine));
        group=I18n.Get("Accounts and services", "a259f07b36cc");
        Page(I18n.Get("Accounts", "ce35e3a4074c"),()=>{
            var accounts=new AccountWindow(engine,inline:true);
            var rules=new HosterRulesWindow(engine,inline:true);
            accounts.AccountsChanged+=rules.ReloadAccounts;
            return Stack((I18n.Get("Download accounts", "fbf87361dd39"),Hosted(accounts,675)),(I18n.Get("Hoster Rules", "c5a0de5a2ec5"),Hosted(rules,630)));
        });
        Page("Usenet",()=>Stack(("",new UsenetSettingsPanel(engine,indexers:false))));
        Page(I18n.Get("Search services", "e5d50297f928"),()=>Stack(("",new UsenetSettingsPanel(engine,servers:false)),("",SearchSettings())));
        Page(I18n.Get("Services and clients", "ca06dffda58c"),()=>new ServicesWindow(engine,inline:true));
        group=I18n.Get("Web and privacy", "45f940c2e475");
        Page(I18n.Get("Browser", "d31de1a5c5c8"),BrowserSettings);
        Page(I18n.Get("Download handoff", "983f21566646"),BrowserCaptureSettings);
        Page(I18n.Get("Handoff history", "fc4e31fba0ba"),BrowserCaptureHistory);
        Page(I18n.Get("DNS and ads", "fe8057d2cdcb"),BuildDomainFilterDialog);
        group=I18n.Get("Extensions", "16dd474303f2");
        Page(I18n.Get("Plugins", "9514b7ff4860"),()=>Stack(("",new BuiltinPluginsPanel(engine))));
        Page(I18n.Get("External extensions", "0c37ad78e17c"),()=>{
            var installed=new GopeedManifestsWindow(engine,enableCatalog:false,inline:true);
            var catalog=new GopeedStoreWindow(engine,inline:true);
            installed.ExtensionsChanged+=catalog.Reload;
            catalog.ExtensionInstalled+=installed.Reload;
            return Stack((I18n.Get("External extensions", "0c37ad78e17c"),Hosted(installed,375)),(I18n.Get("Active plugins", "2de5e325adf5"),installed.ActivePluginSettings),
                (I18n.Get("Sources and Updates", "c931bbe8ece1"),PluginCatalogSettings(catalog.ReloadSources)),(I18n.Get("Community catalogue", "6d63015c6b4f"),Hosted(catalog,620)));
        });
        Page("YouTube",YouTubeSettings);
        Page(I18n.Get("Search providers", "26ac2e8ec10a"),()=>new TorrentSearchProvidersWindow(engine,inline:true));
        Page(I18n.Get("Torrent plugins", "62e54d7a7cc5"),()=>new TorrentPluginsWindow(engine,inline:true));
        nav.Visited+=()=>backButton.Enabled=pagePointer>0 || nav.CanGoBack;
        nav.Rebuild();
        nav.SelectPage(I18n.Get("All settings", "bf2b434a10a1"));
        return nav;

        ProtocolWindow Protocol(string name, Control? following = null) =>
            new(engine, inline: true, inlineSection: name, following: following);

        static Control Stack(params (string Title, Control Content)[] sections)
        {
            var rows = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new(12, 8, 14, 14) };
            rows.ColumnStyles.Add(new(SizeType.Percent, 100));
            foreach (var (title, content) in sections)
            {
                if (title.Length > 0)
                {
                    var heading = MakeLabel(title, Accent);
                    heading.Font = new("Segoe UI Semibold", 14);
                    heading.Margin = new(3, 14, 3, 7);
                    rows.Controls.Add(heading);
                }
                content.Dock = DockStyle.Top;
                rows.Controls.Add(content);
            }
            return rows;
        }

        static Form Hosted(Form form, int? height = null)
        {
            form.TopLevel = false;
            form.FormBorderStyle = FormBorderStyle.None;
            form.MinimumSize = Size.Empty;
            if (height is int pixels) form.Height = pixels;
            form.Visible = true;
            return form;
        }

    }

    internal static bool OpenSection(Control sender,string name)
    {
        for(Control? c=sender;c!=null;c=c.Parent){
            if(c is not MainWindow main)continue;
            main.SettingsSection(name);
            return true;
        }
        return false;
    }

    internal void SettingsSection(string name)
    {
        if(!LocalSessionGuard.SettingsAvailable || settingsWorkspace is not {Visible:true})settingsNavigation.PerformClick();
        if(LocalSessionGuard.SettingsAvailable && settingsWorkspace is SettingsNavigator {Visible:true} nav)nav.SelectPage(name switch{
            "VPN"=>I18n.Get("Host VPN", "10a1fafe829c"),"Transfers"=>I18n.Get("Bandwidth", "d5e18c1ec0d2"),"Services"=>I18n.Get("Services and clients", "ca06dffda58c"),"Extensions"=>I18n.Get("Plugins", "9514b7ff4860"),
            "Bedienhilfen"=>I18n.Get("Accessibility", "4e0b1087084f"),"Updates"=>I18n.Get("Update", "c1c1009d3f37"),"KI" or "Model selection"=>I18n.Get("AI & models", "f359fc1341b8"),"Network"=>I18n.Get("Connections", "3b9577b6907e"),"Archive"=>I18n.Get("Archives", "66f4804ee23d"),_=>name});
    }

    private Control BuildPublishingPage()
    {
        var page = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = new(0) };
        page.RowStyles.Add(new(SizeType.AutoSize));
        page.RowStyles.Add(new(SizeType.AutoSize));
        page.RowStyles.Add(new(SizeType.Percent, 100));
        publishingRows = CreateList((I18n.Get("File", "e9028a569297"), 245), (I18n.Get("Source", "0378894a522e"), 85), ("Status", 190), ("Port", 65), (I18n.Get("Uploaded", "9ed323d68644"), 98),
            (I18n.Get("Category", "52f2a87a419c"), 140), ("Tags", 125), (I18n.Get("Media information", "bfaad15f147e"), 180), (I18n.Get("Storage location", "f834717aa61a"), 250), (I18n.Get("Search providers", "26ac2e8ec10a"), 145));
        publishingRows.ShowGroups = true;
        var filters = Toolbar();
        librarySearch.Width = 220;
        librarySearch.Dock = DockStyle.None;
        librarySearch.PlaceholderText = I18n.Get("Name, tag, album or location", "65812d94ac6d");
        librarySearch.AccessibleName = I18n.Get("Searching for a library", "7ab6ef4d8a47");
        librarySearch.MaxLength = 200;
        libraryTag.Width = 130;
        libraryTag.Dock = DockStyle.None;
        libraryTag.MaxLength = 40;
        libraryTag.PlaceholderText = I18n.Get("Exact day", "5324cc17f3a5");
        libraryTag.AccessibleName = I18n.Get("Filter the library by exact tag", "d7f8e2c67488");
        libraryTag.AutoCompleteSource = AutoCompleteSource.CustomSource;
        libraryTag.AutoCompleteMode = AutoCompleteMode.Suggest;
        libraryGrouping.Items.AddRange([I18n.Get("By category", "9169662e61f2"), I18n.Get("By storage folder", "8c2a7e4040e5"), I18n.Get("After the interpreter", "c8b6803fd224"), I18n.Get("by album", "9936d2b5cecb"), I18n.Get("By type of file", "5d73a9e2a719"), I18n.Get("According to the Minutes", "cc7dec886bb4"), I18n.Get("By search provider", "3fb16299a5a8")]);
        libraryGrouping.SelectedIndex = 0;
        libraryGrouping.SelectedIndexChanged += (_, _) => RefreshLibraryAfterFilterChange();
        libraryOrdering.Items.AddRange([I18n.Get("Latest first", "0dd3229282f5"), I18n.Get("Oldest first", "2b6a73949d13"), I18n.Get("By name", "46efe0cf6a6d"), I18n.Get("Biggest first", "39c6461f87de")]);
        libraryOrdering.SelectedIndex = 0;
        libraryOrdering.SelectedIndexChanged += (_, _) => RefreshLibraryAfterFilterChange();
        libraryMediaButton.Click += (_, _) =>
        {
            var media = (current ?? engine.Snapshot()).Jobs.Where(job => DownloadDisplayStatus(job) == "Finished").Select(Engine.TaskMedia);
            using var filter = new MediaFilterWindow(libraryMedia, media);
            if (filter.ShowDialog(this) != DialogResult.OK) return;
            SetLibraryMediaFilter(filter.Filter);
            RefreshPublicationRows();
        };
        filters.WrapContents = true;
        libraryConstraintsButton.Click += (_, _) =>
        {
            using var dialog = new LibraryConstraintsWindow(CurrentLibraryQuery());
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            refreshingLibraryCategories = true;
            try { SetLibraryConstraints(dialog.Selection); }
            finally { refreshingLibraryCategories = false; }
            RefreshPublicationRows();
        };
        RefreshLibraryViewOptions(null);
        libraryView.DropDown += (_, _) => RefreshLibraryViewOptions((libraryView.SelectedItem as LibraryView)?.Id);
        libraryView.SelectionChangeCommitted += (_, _) => ApplyLibraryView((LibraryView)libraryView.SelectedItem!);
        var viewActions = Button(I18n.Get("View …", "0f3693a2f8f3"));
        var viewMenu = new ContextMenuStrip();
        viewMenu.Items.Add(I18n.Get("Save current filters as a new view …", "3453e693858d"), null, (_, _) => Safe(() => SaveLibrarySelection(null)));
        var updateView = viewMenu.Items.Add(I18n.Get("Update the selected view …", "436594e0b3e1"), null, (_, _) => Safe(() =>
        {
            if (libraryView.SelectedItem is LibraryView { Id.Length: > 0 } selected) SaveLibrarySelection(selected);
        }));
        var removeView = viewMenu.Items.Add(I18n.Get("Remove the selected view", "a5a4ef458d56"), null, (_, _) => Safe(RemoveLibrarySelection));
        viewMenu.Opening += (_, _) => updateView.Enabled = removeView.Enabled =
            libraryView.SelectedItem is LibraryView { Id.Length: > 0 };
        viewActions.ContextMenuStrip = viewMenu;
        viewActions.Click += (_, _) => viewMenu.Show(viewActions, new Point(0, viewActions.Height));
        filters.Controls.AddRange([libraryView, viewActions, libraryCategory, librarySearch, libraryProtocol, libraryProvider, libraryTag,
            libraryGrouping, libraryOrdering, libraryMediaButton, libraryConstraintsButton]);
        libraryCategory.SelectedIndexChanged += (_, _) => RefreshLibraryAfterFilterChange();
        libraryProtocol.SelectedIndexChanged += (_, _) => RefreshLibraryAfterFilterChange();
        libraryProvider.SelectedIndexChanged += (_, _) => RefreshLibraryAfterFilterChange();
        librarySearch.TextChanged += (_, _) => RefreshLibraryAfterFilterChange();
        libraryTag.TextChanged += (_, _) => RefreshLibraryAfterFilterChange();
        var actions = Toolbar();
        actions.Dock = DockStyle.Top;
        actions.AutoSize = true;
        actions.WrapContents = true;
        var create = Button(I18n.Get("Creating a torrent …", "cc026009469a"));
        create.Click += (_, _) => ShowTorrentCreator();
        var start = Button(I18n.Get("Seed your own files …", "a4f553c0f8a0"), true);
        start.Click += async (_, _) => await StartPublication();
        var startI2p = Button(I18n.Get("Own I2P torrents seeding …", "25fd871cba69"));
        startI2p.Click += async (_, _) => await StartPublication(i2p: true);
        var seedHistory = Button(I18n.Get("I2P seeding course …", "08c932ced1fd"));
        seedHistory.Click += (_, _) =>
        {
            using var window = new I2pSeedHistoryWindow(engine);
            window.ShowDialog(this);
        };
        var stop = Button(I18n.Get("Ending Seed", "9d5dfe0bca7a"));
        stop.Click += (_, _) => Safe(() =>
        {
            if (Selected(publishingRows) is { } id)
            {
                if (id.StartsWith("local-seed-", StringComparison.Ordinal)) engine.StopLocalTorrentSeed(id);
                else if (SelectedCompletedJob() is { Kind: "torrent" or "torrent-i2p" }) engine.ConfigureTorrentSeeding(id, 0, 256);
            }
            RefreshPublicationRows();
        });
        var indexContent = Button(I18n.Get("Add the file identification …", "24e84f4003e1"));
        CancellationTokenSource? indexRun = null;
        indexContent.Click += async (_, _) =>
        {
            if (indexRun is not null) { indexRun.Cancel(); return; }
            if (MessageBox.Show(this, "All finished downloads without an identifier read locally and store checksums? Large files may take some time. No search or sharing.",
                "Adding a library", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            using var run = indexRun = new CancellationTokenSource();
            indexContent.Text = I18n.Get("Stop the resumes", "be2890df2d02");
            try
            {
                var result = await engine.IndexCompletedContent(run.Token);
                if (!IsDisposed) Report($"{result.Indexed} {I18n.Get("Added to ·", "68be2b2b91ad")} {result.AlreadyKnown} {I18n.Get("known ·", "a3c800f5c8b3")} {result.Unavailable.Length} {I18n.Get("Not legible", "0bfbf99a3cd2")}");
            }
            catch (OperationCanceledException) { if (!IsDisposed) Report(I18n.Get("Hold. Stored identifiers are retained.", "ce4292b67036")); }
            catch (Exception error) { if (!IsDisposed) ShowError(error); }
            finally { indexRun = null; if (!indexContent.IsDisposed) indexContent.Text = I18n.Get("Add the file identification …", "24e84f4003e1"); }
        };
        var publish = Button(I18n.Get("All networks …", "7389ca815248"), true);
        var localPackage = Button(I18n.Get("Select the package …", "f148b2796c50"));
        localPackage.Click += (_, _) => Safe(() =>
        {
            if (SelectedCompletedJob() is not { } job) { Report(I18n.Get("Select a finished download.", "24fc7aac60f4")); return; }
            using var dialog = new ContentPackageWindow(engine, job);
            dialog.ShowDialog(this);
        });
        publish.AccessibleName = I18n.Get("Also available – Check file and share it in several networks", "99dc4fcb9215");
        publish.Click += (_, _) => Safe(ShowContentSlots);
        var originalSeed = Button("Torrent-Seeding …");
        originalSeed.Click += (_, _) => Safe(() =>
        {
            if (SelectedCompletedJob() is not { Kind: "torrent" or "torrent-i2p" } job) { Report(I18n.Get("Select the finished torrent.", "9def1d82afe5")); return; }
            using var window = new TorrentSeedingWindow(engine, job.Id);
            window.ShowDialog(this);
            RefreshPublicationRows();
        });
        var links = Button(I18n.Get("Copying eD2k link", "1d74ecf76ded"));
        links.Click += async (_, _) => await CopyCompletedEd2kLink();
        var check = Button(I18n.Get("Check file …", "6685d9f5073e"));
        check.Click += (_, _) => ShowCompletedFileChecks();
        var readText = Button(I18n.Get("Search text …", "e649360616b5"));
        readText.AccessibleDescription=I18n.Get("Opens a selected text download in the local reading window.", "e3699a6e2306");
        readText.Click+=(_,_)=>Safe(()=>{
            if(SelectedCompletedJob() is not { } job){Report(I18n.Get("Select a finished text file.", "95874b98b07b"));return;}
            using var view=new TextLabWindow(null,LocalReading.ReadDocument(job.File));
            view.ShowDialog(this);
        });
        var media = Button(I18n.Get("Media and subtitles …", "4b2286e2fcd8"));
        media.Click += (_, _) => ShowCompletedMedia();
        var details = Button(I18n.Get("Mission …", "2a2ff514c92f"));
        details.Click += (_, _) => Safe(() =>
        {
            if (SelectedCompletedJob() is not { } job) return;
            using var dialog = new TaskPropertiesWindow(engine, job.Id);
            if (dialog.ShowDialog(this) == DialogResult.OK) RefreshView();
        });
        var classify = Button(I18n.Get("Classify downloads …", "c8665fe48688"));
        classify.Click += (_, _) => Safe(() =>
        {
            var jobs = Engine.FilterLibraryDownloads(engine.Snapshot().Jobs, CurrentLibraryQuery()).ToArray();
            if (jobs.Length == 0) { Report(I18n.Get("In the current library filter there are no finished downloads.", "67b0ebb9c3d9")); return; }
            using var dialog = new LibraryClassificationWindow(engine, jobs, SelectedCompletedJob()?.Id);
            if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Result is not { } result) return;
            RefreshView();
            Report($"{result.Changes.Length} von {result.Selected} {I18n.Get("Downloads updated.", "e26733d46c4d")}");
        });
        var openFolder = Button(I18n.Get("Open the download folder", "d0c3e0388030"));
        openFolder.Click += (_, _) => Safe(() =>
        {
            if (SelectedCompletedJob() is not { } job || !Path.IsPathFullyQualified(job.File)) return;
            var folder = Directory.Exists(job.File) ? job.File : Path.GetDirectoryName(job.File);
            if (folder is null || !Directory.Exists(folder)) throw new IOException(I18n.Get("The download folder was not found.", "d2115cc76fea"));
            OpenWithWindows(folder);
        });
        var remove = Button(I18n.Get("Remove from list", "c86c7c08c3f1"));
        remove.Click += (_, _) => Safe(() =>
        {
            if (SelectedCompletedJob() is not { } job) return;
            engine.TaskBatchAction([job.Id], "remove");
            RefreshView();
        });
        var cloud = Button("LimeWire-Upload …");
        cloud.Click += (_, _) => SettingsSection("LimeWire");
        var openNap = Button(I18n.Get("Sharing Selections with OpenNap", "187bb2619770"));
        openNap.Click += async (_, _) =>
        {
            if (SelectedCompletedJob() is not { } job || !File.Exists(job.File))
            { Report(I18n.Get("For OpenNap, select a finished single file.", "74d98e424acb")); return; }
            try
            {
                await ReleasePrompt.Try(this,revision=>engine.OpenNapShareFile(job.File, CancellationToken.None,revision));
                RefreshPublicationRows();
                Report(I18n.Get("File shared in the OpenNap server.", "539f29d485a0"));
            }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
            { if (!IsDisposed) ShowError(error); }
        };
        var ed2k = Button(I18n.Get("eD2k shares …", "7848f481c819"));
        ed2k.Click += (_, _) => SettingsSection(I18n.Get("eD2k shares", "b6298e453eff"));
        var gnutella = Button(I18n.Get("Gnutella shares …", "fa7abbad9d60"));
        gnutella.Click += async (_, _) =>
        {
            using var dialog = new GnutellaSharingWindow(engine, SelectedCompletedJob()?.File);
            await EditSection(I18n.Get("Gnutella shares", "390838a5e69a"),dialog);
            RefreshPublicationRows();
        };
        var distributions = Button(I18n.Get("Sharing across the network …", "430363e94451"));
        distributions.Click += async (_, _) =>
        {
            using var dialog = new DeliveryWindow(engine);
            if (SelectedCompletedJob() is { } selected && File.Exists(selected.File))
            {
                var question = MessageBox.Show(this, I18n.Get("Passed the selected file to the enabled release targets?", "4ea18e556973"),
                    I18n.Get("Cross-network release", "be2e857e366d"), MessageBoxButtons.YesNoCancel);
                if (question == DialogResult.Cancel) return;
                if (question == DialogResult.Yes) await dialog.QueueFile(selected.File);
            }
            dialog.ShowDialog(this);
        };
        var torShare = Button("Tor-Dateifreigabe …");
        torShare.Click += (_, _) =>
        {
            if (SelectedCompletedJob() is { } job) ShowTorShare(job.Id, job.File);
            else ShowTorShare();
        };
        var approvals=Button(I18n.Get("Manage releases …", "6ad723fe672f"));
        approvals.Click+=(_,_)=>Safe(()=>{
            using var dialog=new ContentGrantsWindow(engine);
            dialog.ShowDialog(this);
            RefreshPublicationRows();
        });
        actions.Controls.AddRange([publish, approvals, localPackage, openFolder, details, classify, ed2k, gnutella, openNap, torShare, distributions,
            stop, check, indexContent, media, readText, links, remove, originalSeed, start, startI2p, seedHistory, create, cloud]);
        page.Controls.Add(filters, 0, 0);
        page.Controls.Add(actions, 0, 1);
        page.Controls.Add(publishingRows, 0, 2);
        RefreshPublicationRows();
        return page;
    }

    private void RefreshLibraryAfterFilterChange()
    {
        if (!refreshingLibraryCategories) RefreshPublicationRows();
    }

    private void RefreshLibraryViewOptions(string? id)
    {
        LibraryView[] choices = [new("", I18n.Get("All downloads", "47ab5efe451f"), new(GroupBy: "category")), .. engine.LibraryViews()];
        if (!libraryView.Items.Cast<LibraryView>().SequenceEqual(choices))
        {
            libraryView.Items.Clear();
            libraryView.Items.AddRange(choices);
        }
        libraryView.SelectedIndex = Math.Max(0, Array.FindIndex(choices, item => item.Id == id));
    }

    private LibraryQuery CurrentLibraryQuery() => new(Search: librarySearch.Text.Trim(),
        Category: libraryCategory.SelectedIndex > 0 ? libraryCategory.SelectedItem as string : null,
        Protocol: (libraryProtocol.SelectedItem as LibraryProtocolOption)?.Kind, Tag: libraryTag.Text.Trim(), Media: libraryMedia,
        GroupBy: LibraryGroupKinds[Math.Max(0, libraryGrouping.SelectedIndex)], SearchProvider: (libraryProvider.SelectedItem as LibraryProviderOption)?.Name,
        OnlyWithoutSearchProvider: libraryProvider.SelectedItem is LibraryProviderOption { WithoutProvider: true })
    { Order = LibraryOrders[Math.Max(0, libraryOrdering.SelectedIndex)], Constraints = libraryConstraints };

    private void SaveLibrarySelection(LibraryView? existing)
    {
        var name = Prompt(I18n.Get("Save library view", "cfdcb0984d37"), I18n.Get("View name", "16efd99732d1"), existing?.Name ?? "", multiline: false);
        if (name is null) return;
        try
        {
            var saved = engine.SaveLibraryView(new(name, CurrentLibraryQuery(), existing?.Id, existing?.Revision));
            RefreshLibraryViewOptions(saved.Id);
            Report($"{I18n.Get("View ‘’", "75ea0dc9452f")}{saved.Name}{I18n.Get("“stored”.", "d623a3c5be39")}");
        }
        catch (Exception error) when (error is LibraryViewRevisionException or FileNotFoundException)
        {
            RefreshLibraryViewOptions(existing?.Id);
            Report(error.Message);
        }
    }

    private void RemoveLibrarySelection()
    {
        if (libraryView.SelectedItem is not LibraryView { Id.Length: > 0 } selected ||
            MessageBox.Show(this, $"{I18n.Get("View ‘’", "75ea0dc9452f")}{selected.Name}{I18n.Get("‘Remove?’", "33d13a5c66d8")}", "Library", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        try
        {
            engine.RemoveLibraryView(selected.Id, selected.Revision);
            RefreshLibraryViewOptions(null);
            ApplyLibraryView((LibraryView)libraryView.SelectedItem!);
            Report($"{I18n.Get("View ‘’", "75ea0dc9452f")}{selected.Name}{I18n.Get("‘Removed.", "d3e3c704f0cd")}");
        }
        catch (Exception error) when (error is LibraryViewRevisionException or FileNotFoundException)
        {
            RefreshLibraryViewOptions(selected.Id);
            Report(error.Message);
        }
    }

    private void ApplyLibraryView(LibraryView view)
    {
        var query = view.Query;
        refreshingLibraryCategories = true;
        try
        {
            librarySearch.Text = query.Search ?? "";
            libraryTag.Text = query.Tag ?? "";
            if (query.Category is { } category && !libraryCategory.Items.Cast<string>().Contains(category, StringComparer.OrdinalIgnoreCase))
                libraryCategory.Items.Add(category);
            var categories = libraryCategory.Items.Cast<string>().ToArray();
            libraryCategory.SelectedIndex = Math.Max(0, Array.FindIndex(categories, value => value.Equals(query.Category, StringComparison.OrdinalIgnoreCase)));
            var finished = (current ?? engine.Snapshot()).Jobs.Where(Engine.IsLibraryDownload).ToArray();
            RefreshLibraryProtocolOptions(finished.Select(job => job.Kind), query.Protocol);
            RefreshLibraryProviderOptions(finished.Select(job => job.SearchSource), query.SearchProvider, query.OnlyWithoutSearchProvider);
            libraryGrouping.SelectedIndex = Math.Max(0, Array.IndexOf(LibraryGroupKinds, query.GroupBy));
            libraryOrdering.SelectedIndex = Math.Max(0, Array.IndexOf(LibraryOrders, query.Order));
            SetLibraryMediaFilter(query.Media ?? new());
            SetLibraryConstraints(query.Constraints);
        }
        finally { refreshingLibraryCategories = false; }
        RefreshPublicationRows();
    }

    private void RefreshLibraryProtocolOptions(IEnumerable<string> protocols, string? selected)
    {
        LibraryProtocolOption[] choices = [new(null, I18n.Get("All protocols", "89678fcbabd1")), .. protocols
            .Concat(selected is null ? [] : [selected]).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)
            .Select(kind => new LibraryProtocolOption(kind, LibraryProtocolName(kind)))];
        if (!libraryProtocol.Items.Cast<LibraryProtocolOption>().SequenceEqual(choices))
        {
            libraryProtocol.Items.Clear();
            libraryProtocol.Items.AddRange(choices);
        }
        libraryProtocol.SelectedIndex = Math.Max(0, Array.FindIndex(choices,
            item => string.Equals(item.Kind, selected, StringComparison.OrdinalIgnoreCase)));
    }

    private void RefreshLibraryProviderOptions(IEnumerable<string?> providers, string? selected, bool withoutProvider)
    {
        LibraryProviderOption[] choices = [new(null, I18n.Get("All search providers", "2953c5d9a4c0")), new(null, I18n.Get("Without search providers", "9d113dd66d2c"), true), .. providers.OfType<string>()
            .Concat(selected is null ? [] : [selected]).Where(name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)
            .Select(name => new LibraryProviderOption(name, name))];
        if (!libraryProvider.Items.Cast<LibraryProviderOption>().SequenceEqual(choices))
        {
            libraryProvider.Items.Clear();
            libraryProvider.Items.AddRange(choices);
        }
        libraryProvider.SelectedIndex = Math.Max(0, Array.FindIndex(choices,
            item => item.WithoutProvider == withoutProvider && string.Equals(item.Name, selected, StringComparison.OrdinalIgnoreCase)));
    }

    private static string LibraryProtocolName(string kind) => kind switch
    {
        "usenet" => "Usenet", "torrent" => "BitTorrent", "torrent-i2p" => "I2P-Torrent", "ed2k" => "eD2k",
        "http" => "HTTP(S)", "gnutella" => "Gnutella", "fasttrack" => "FastTrack", "ares" => "Ares", _ => kind
    };

    private void SetLibraryMediaFilter(SearchMediaFilter filter)
    {
        libraryMedia = filter;
        libraryMediaButton.Text = filter.Count > 0 ? $"Medienfilter ({filter.Count}) …" : "Medienfilter …";
    }

    private void SetLibraryConstraints(LibraryConstraints? constraints)
    {
        libraryConstraints = constraints;
        libraryTag.Enabled = constraints?.OnlyWithoutTags != true;
        if (!libraryTag.Enabled) libraryTag.Clear();
        libraryConstraintsButton.Text = constraints is null ? I18n.Get("Other filters …", "c0ee195f2581") : I18n.Get("More filters active …", "da7bc84de460");
    }

    private void RefreshPublicationRows()
    {
        if (publishingRows is not { } list) return;
        var jobs = (current ?? engine.Snapshot()).Jobs;
        var completed = jobs.Where(Engine.IsLibraryDownload).ToArray();
        string[] tagOptions = completed.SelectMany(job => job.ContentTags ?? []).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.CurrentCultureIgnoreCase).Take(1000).ToArray();
        if (!libraryTag.AutoCompleteCustomSource.Cast<string>().SequenceEqual(tagOptions))
        {
            var suggestions = new AutoCompleteStringCollection();
            suggestions.AddRange(tagOptions);
            libraryTag.AutoCompleteCustomSource = suggestions;
        }
        var previous = libraryCategory.SelectedItem as string;
        string[] options = [ContentCategories.All, .. completed.Select(Engine.TaskCategory).Concat(
            previous is null or ContentCategories.All ? [] : [previous]).Distinct(StringComparer.OrdinalIgnoreCase).Order()];
        refreshingLibraryCategories = true;
        try
        {
            if (!libraryCategory.Items.Cast<string>().SequenceEqual(options))
            {
                libraryCategory.Items.Clear();
                libraryCategory.Items.AddRange(options);
                libraryCategory.SelectedIndex = Math.Max(0, Array.FindIndex(options,
                    item => item.Equals(previous, StringComparison.OrdinalIgnoreCase)));
            }
            RefreshLibraryProtocolOptions(completed.Select(job => job.Kind), (libraryProtocol.SelectedItem as LibraryProtocolOption)?.Kind);
            var provider = libraryProvider.SelectedItem as LibraryProviderOption;
            RefreshLibraryProviderOptions(completed.Select(job => job.SearchSource), provider?.Name, provider?.WithoutProvider == true);
        }
        finally { refreshingLibraryCategories = false; }

        var query = CurrentLibraryQuery();
        bool Matches(string candidate) => query.Search is not { Length: > 0 } term || candidate.Contains(term, StringComparison.OrdinalIgnoreCase);
        var seeding = engine.CompletedTorrentSeeds().ToDictionary(item => item.Id, item => item.Status);
        bool filterMedia = libraryMedia.Count > 0;
        List<(string Id, string[] Cells, string Group)> rows = [];
        foreach (var job in Engine.FilterLibraryDownloads(jobs, query))
        {
            var media = filterMedia ? Engine.TaskMedia(job) : job.SearchDetails;
            var grouping = Engine.DescribeLibraryGroup(job, query.GroupBy!);
            string group = grouping.Kind + ":" + grouping.Name;
            var seed = seeding.GetValueOrDefault(job.Id);
            rows.Add((job.Id, [Engine.TaskName(job), LibraryProtocolName(job.Kind), seed?.Detail ?? I18n.Get("Finished", "25d52d7e8665"), seed?.IncomingPort?.ToString() ?? "—",
                seed is null ? "—" : Uploaded(seed), Engine.TaskCategory(job), string.Join(", ", job.ContentTags ?? []),
                MediaText.Summary(media), job.File, job.SearchSource ?? ""], group));
        }
        if (query.Category is null && query.Protocol is null && query.SearchProvider is null && !query.OnlyWithoutSearchProvider && string.IsNullOrEmpty(query.Tag) && !filterMedia &&
            query.Constraints is null && libraryView.SelectedItem is not LibraryView { Id.Length: > 0 })
        {
            rows.AddRange(engine.OpenNapPublicationRows().Where(item => Matches(item.Values[0]))
                .Select(item => (item.Id, (string[])[.. item.Values, "", "", "", ""], "shares")));
            rows.AddRange(engine.LocalTorrentSeeds().Where(item => Matches(item.Name)).Select(item =>
                (item.Id, new[] { item.Name, item.Network == "torrent-i2p" ? "I2P" : "BitTorrent", item.Status.Detail, item.Status.IncomingPort?.ToString() ?? "—",
                    Uploaded(item.Status), "", "", "", "" }, "shares")));
            var gnutella = engine.GetGnutellaSharingStatus();
            string port = gnutella.Endpoint is string endpoint && System.Net.IPEndPoint.TryParse(endpoint, out var address)
                ? address.Port.ToString() : "—";
            rows.AddRange(engine.GnutellaShares().Where(item => Matches(item.Name) || Matches(item.Path)).Select(item =>
                ("gnutella-share:" + item.Id,
                    new[] { item.Name, "Gnutella", gnutella.Phase == "serving" ? I18n.Get("Released", "ed04045dd2b0") : I18n.Get("In the release catalogue", "f1adcf301a94"),
                        port, "—", "", "", "", item.Path }, "shares")));
        }

        var byId = rows.ToDictionary(row => row.Id, row => row.Group, StringComparer.Ordinal);
        var names = rows.Select(row => row.Group).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var groups = list.Groups.Cast<ListViewGroup>().ToDictionary(group => group.Name!, StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            if (groups.ContainsKey(name)) continue;
            var group = new ListViewGroup(name, name == "shares" ? I18n.Get("Shares", "e3365406964c") : name[(name.IndexOf(':') + 1)..]);
            list.Groups.Add(group);
            groups.Add(name, group);
        }
        UpdateRows(list, rows.Select(row => (row.Id, row.Cells)), id => groups[byId[id]]);
        foreach (var stale in groups.Where(entry => !names.Contains(entry.Key, StringComparer.OrdinalIgnoreCase)))
            list.Groups.Remove(stale.Value);

        static string Uploaded(TorrentSeedingView status) => $"{status.Uploaded / 1024d:N1} KiB";

    }

    private async Task StartPublication(string? completedPath = null, bool i2p = false, ContentView? review = null)
    {
        IWin32Window owner = Form.ActiveForm ?? this;
        RouteServiceChoice[] routes = i2p
            ? engine.GetI2pSettings().TorrentEnabled ? [new("local-i2p-sam", I18n.Get("I2P · local SAM", "fef2ed6881d5"))] : []
            : engine.PublicationRoutes();
        if (routes.Length == 0)
        {
            Report(i2p ? I18n.Get("Activate the local SAM route under Settings → I2P.", "b010e6046f61") :
                I18n.Get("Activate a protected torrent route to seed files.", "7768f9209184"));
            return;
        }
        using var metadata = new OpenFileDialog { Title = I18n.Get("Choosing torrent metadata", "0fe31978ec5a"), Filter = "BitTorrent|*.torrent" };
        if (completedPath is null && metadata.ShowDialog(owner) != DialogResult.OK) return;
        using var dialog = new Form();
        ServicesWindow.Style(dialog, i2p ? I18n.Get("Seed own I2P torrents", "4b8dfb43cf53") : I18n.Get("Own files seed", "0a36e8dc4c98"), new Size(650, 248));
        var grid = ServicesWindow.Grid(dialog, 5);
        var source = Editor(completedPath ?? "");
        source.ReadOnly = completedPath is not null;
        source.Dock = DockStyle.Fill;
        ServicesWindow.Row(grid, I18n.Get("Original pathway", "ff3a055a299f"), source, 0);
        var file = Button(I18n.Get("Select the file …", "de42adcfe907"));
        var folder = Button(I18n.Get("Select the folder …", "72565d7ea192"));
        var browse = Toolbar();
        browse.Controls.AddRange([file, folder]);
        browse.Visible = completedPath is null;
        ServicesWindow.Row(grid, "", browse, 1);
        file.Click += (_, _) => { using var picker = new OpenFileDialog(); if (picker.ShowDialog(dialog) == DialogResult.OK) source.Text = picker.FileName; };
        folder.Click += (_, _) => { using var picker = new FolderBrowserDialog(); if (picker.ShowDialog(dialog) == DialogResult.OK) source.Text = picker.SelectedPath; };
        var route = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
            DisplayMember = nameof(RouteServiceChoice.Name), DataSource = routes };
        ServicesWindow.Row(grid, "Route", route, 2);
        var limits = Toolbar();
        var minutes = new NumericUpDown { Minimum = 1, Maximum = 1440, Value = 60, Width = 74, AccessibleName = I18n.Get("Minutes", "135cc4d303fb") };
        var uploadLimit = new NumericUpDown { Minimum = 1, Maximum = 100000, Value = 256, Width = 84, AccessibleName = "KiB/s" };
        limits.Controls.AddRange([minutes, MakeLabel(I18n.Get("Minutes", "135cc4d303fb"), Muted), uploadLimit, MakeLabel("KiB/s Upload", Muted)]);
        ServicesWindow.Row(grid, I18n.Get("Duration and speed", "d31b1451fc4d"), limits, 3);
        var confirm = Button(i2p ? I18n.Get("Seeded via I2P", "e8fec6514764") : I18n.Get("Public seeds", "a5ca5dabf8b6"), true);
        confirm.Click += (_, _) =>
        {
            if (source.Text.Length == 0 || route.SelectedItem is not RouteServiceChoice)
            { MessageBox.Show(dialog, I18n.Get("Choose the original path and an active tunnel.", "46b7434dea9b")); return; }
            dialog.DialogResult = DialogResult.OK;
        };
        ServicesWindow.Actions(dialog, grid, confirm, 4);
        if (dialog.ShowDialog(owner) != DialogResult.OK || route.SelectedItem is not RouteServiceChoice selected) return;
        try
        {
            var torrentPath = metadata.FileName;
            if (review is not null && completedPath is not null && review.Slots.Single(s => s.Id == "torrent").Action == "seed")
            {
                await ReleasePrompt.Try(this,revision=>engine.SeedContentTorrent(review,source.Text,selected.Id,(int)minutes.Value,(int)uploadLimit.Value,CancellationToken.None,revision));
                RefreshPublicationRows();
                return;
            }
            else if (completedPath is not null)
            {
                using var save = new SaveFileDialog { Title = I18n.Get("Save torrent for public release", "6ed339b04192"),
                    Filter = "BitTorrent|*.torrent", FileName = Path.GetFileName(completedPath) + ".torrent" };
                if (save.ShowDialog(owner) != DialogResult.OK) return;
                torrentPath = save.FileName;
                if (review is not null)
                    await engine.CreateContentTorrent(review.JobId, review.Identity.Key, torrentPath, CancellationToken.None);
                else await Engine.CreateTorrent(completedPath, torrentPath, [], false, CancellationToken.None);
            }
            if (i2p)
                await ReleasePrompt.Try(this,revision=>engine.SeedLocalI2pTorrent(torrentPath,source.Text,(int)minutes.Value,(int)uploadLimit.Value,CancellationToken.None,revision));
            else
                await ReleasePrompt.Try(this,revision=>engine.SeedLocalTorrent(torrentPath,source.Text,selected.Id,
                    (int)minutes.Value,(int)uploadLimit.Value,CancellationToken.None,revision));
            RefreshPublicationRows();
        }
        catch (Exception error) { if (!IsDisposed) ShowError(error); }
    }
}
