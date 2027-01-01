using MultiTunnelDL.Core;

internal sealed class NetworkCenter : Form
{
    private readonly Engine engine;
    private readonly CancellationTokenSource lifetime = new();
    private readonly ToolStripStatusLabel status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };

    public NetworkCenter(Engine engine, Action network, Action region, Action inbound, bool openLists = false, bool openHost = false,
        bool inline = false, Control? inlineLeading = null, bool proxyOnly = false, Control? following = null,string? section=null)
    {
        this.engine = engine;
        ServicesWindow.Style(this, I18n.Get("MultiTunnelDL · Network Diagnostics and Routes", "c6592bd151a2"), new Size(810, 555));
        var tabs = new TabControl { Dock = DockStyle.Fill };
        Controls.Add(tabs);
        var footer = new StatusStrip(); footer.Items.Add(status); Controls.Add(footer);
        if (proxyOnly)
        {
            RelaySettings(Page(tabs, I18n.Get("Relay for public proxies", "2b4327388ff1")));
        }
        else
        {
            bool Need(string name)=>section==null || name==section;
            if(Need(I18n.Get("Leak test and services", "7454504d44a9")))Diagnose(Page(tabs,I18n.Get("Leak test and services", "7454504d44a9")));
            if(Need(I18n.Get("Automatic selection", "8a17f90eb2e6")))SelectRoutes(Page(tabs,I18n.Get("Automatic selection", "8a17f90eb2e6")));
            if(Need(I18n.Get("Subscriptions and device", "37c49acb4176")))Subscriptions(Page(tabs,I18n.Get("Subscriptions and device", "37c49acb4176")));
            if(Need(I18n.Get("VPN lists", "2f1bb2d11f42")))ProfileLists(Page(tabs,I18n.Get("VPN lists", "2f1bb2d11f42")));
            if(!inline)RelaySettings(Page(tabs,"Proxy-Relay"));
            if(Need(I18n.Get("VPN chain", "bf0fd1a9765e")))Privacy(Page(tabs,I18n.Get("VPN chain", "bf0fd1a9765e")),network,region,inbound,inline);
            if(Need("Host-VPN"))HostConnection(Page(tabs,I18n.Get("Host VPN", "10a1fafe829c")));
            if(Need("App-VPN"))LauncherConnection(Page(tabs,I18n.Get("App VPN", "21180699b55f")));
            if(Need(I18n.Get("Routing protection", "4af97ae7b7cf")))RoutingProtection(Page(tabs,I18n.Get("Routing protection", "4af97ae7b7cf")));
            if(Need(I18n.Get("Download routes", "57cf12c94653")))DownloadFavorites(Page(tabs,I18n.Get("Download routes", "57cf12c94653")));
            if(openLists || openHost)tabs.SelectedTab=tabs.TabPages.Cast<TabPage>().Single(tab=>tab.Text==(openHost?"Host-VPN":"VPN-Listen"));
        }
        if (inline)
        {
            var page = ScrollableSettings.Flatten(tabs, proxyOnly
                ? I18n.Get("Select an encrypted relay for public proxies. Tor connections are under Network.", "d90c7feb0bcd")
                : section!=null ? "" : I18n.Get("Select the Windows adapter and specify which VPN routes MultiTunnelDL will use for downloads and services.", "a5cf398b990d"),
                inlineLeading, proxyOnly || section!=null ? null : ["Host-VPN", "App-VPN", I18n.Get("Routing protection", "4af97ae7b7cf"), I18n.Get("Download routes", "57cf12c94653"),
                    I18n.Get("VPN chain", "bf0fd1a9765e"), I18n.Get("Automatic selection", "8a17f90eb2e6"), I18n.Get("Subscriptions and device", "37c49acb4176"), I18n.Get("VPN lists", "2f1bb2d11f42"), I18n.Get("Leak test and services", "7454504d44a9"), I18n.Get("Service check", "67743abc7629")]);
            if (following is not null) page.Controls[0].Controls.Add(following);
            Controls.Add(page);
            page.BringToFront();
            footer.BringToFront();
            tabs.Dispose();
        }
        FormClosing += (_, _) => lifetime.Cancel();
        Disposed += (_, _) => { lifetime.Cancel(); lifetime.Dispose(); };
    }

    private void Diagnose(FlowLayoutPanel page)
    {
        var route = ProfilePicker(includeWindowsVpn: OperatingSystem.IsWindows());
        page.Controls.Add(Line(I18n.Get("Measurement profile", "c95be5c8b6ec"), route));
        var known = MainWindow.Editor("");
        known.Width = 370;
        known.PlaceholderText = I18n.Get("Optional · already known own public IP", "a881e61e24a9");
        page.Controls.Add(Line(I18n.Get("Comparison address", "1c2415089b3c"), known));
        var box = MainWindow.Editor("", multiline: true);
        box.Width = 744; box.Height = 220; box.ReadOnly = true; box.ScrollBars = ScrollBars.Vertical;
        ConnectionCheck[] report = [];
        var showIps = new CheckBox { Text = I18n.Get("Show full IP addresses", "2ffe4a20ef52"), AutoSize = true };
        void Render()
        {
            box.Text = string.Join(Environment.NewLine + Environment.NewLine, report.Select(item =>
            {
                string detail = item.Detail;
                if (!showIps.Checked && item.Check == "Region and network")
                    detail = string.Join(Environment.NewLine, detail.Split(Environment.NewLine).Where(line =>
                        !line.StartsWith("Network: ", StringComparison.Ordinal)));
                if (!showIps.Checked && System.Net.IPAddress.TryParse(detail, out var ip))
                {
                    var bytes = ip.GetAddressBytes();
                    detail = bytes.Length == 4 ? $"{bytes[0]}.*.*.{bytes[3]}" : $"{bytes[0]:x2}{bytes[1]:x2}:…:{bytes[^2]:x2}{bytes[^1]:x2}";
                }
                return $"{item.Check} · {item.State}{Environment.NewLine}{detail}";
            }));
        }
        showIps.CheckedChanged += (_, _) => Render();
        route.SelectedIndexChanged += (_, _) => { report = []; showIps.Checked = false; Render(); };
        var diagnostics = Button(I18n.Get("Checking IP and DNS", "54da33bf00fe"), async () =>
        {
            var selected = RequireProfile(route);
            report = [];
            Render();
            var results = await engine.Diagnose(selected.Id, known.Text, lifetime.Token);
            if (!IsDisposed && (route.SelectedItem as ProfileView)?.Id == selected.Id)
            {
                report = results;
                Render();
            }
        });
        var testActions = MainWindow.Toolbar();
        testActions.AutoSize = true;
        testActions.Controls.Add(diagnostics);
        testActions.Controls.Add(showIps);
        testActions.Controls.Add(Button(I18n.Get("Copying report", "41fb546dec5d"), () =>
        {
            if (box.TextLength > 0) Clipboard.SetText(box.Text);
            return Task.CompletedTask;
        }));
        page.Controls.Add(testActions);
        page.Controls.Add(box);
        page.Controls.Add(Note(I18n.Get("IP and DNS queries ipify, IPLeak and Cloudflare via the measurement profile. A missing response, for example in IPv6, does not indicate the protection of other programs.", "8307d997ba0c")));
        page.Controls.Add(Button(I18n.Get("14 Checking services", "1d1bbb5676e0"), async () =>
        {
            var selected = RequireProfile(route);
            var results = await engine.CheckDiagnosticServices(selected.Id, lifetime.Token);
            if (!IsDisposed && (route.SelectedItem as ProfileView)?.Id == selected.Id)
            {
                report = results;
                Render();
            }
        }));
        page.Controls.Add(Note(I18n.Get("The service check measures HTTPS responses. Account access, playback, country shares and Wikipedia editing are not checked in this test.", "9d03e6e8f880")));
        var service = MainWindow.Editor("https://www.cloudflare.com/");
        service.Width = 340;
        var serviceRow = MainWindow.Toolbar();
        serviceRow.Controls.Add(service);
        serviceRow.Controls.Add(Button(I18n.Get("Checking accessibility", "132008fe8652"), async () =>
        {
            var selected = RequireProfile(route);
            var check = await engine.CheckService(selected.Id, service.Text, lifetime.Token);
            if (!IsDisposed && (route.SelectedItem as ProfileView)?.Id == selected.Id) { report = [check]; Render(); }
        }));
        page.Controls.Add(Line(I18n.Get("HTTPS service", "da01489eaa44"), serviceRow));
        var external = MainWindow.Toolbar();
        external.AutoSize = true;
        external.Controls.Add(Button(I18n.Get("Open DNS, WebRTC and Torrent Test", "fc1c296e32f7"), () => OpenBrowserTest("https://ipleak.net/")));
        external.Controls.Add(Button(I18n.Get("Testing browser fingerprint", "45d94129bdf2"), () => OpenBrowserTest("https://coveryourtracks.eff.org/")));
        page.Controls.Add(external);
        page.Controls.Add(Note(I18n.Get("The default browser uses its own connection. IPLeak shows DNS and WebRTC results and provides an optional test magnetic link for the desired torrent client.", "c2ff88953820")));
        var direction = Combo("Download", "Upload", I18n.Get("Both", "c5552f6a9beb"));
        var size = Combo("1 MiB", "5 MiB", "10 MiB", "50 MiB");
        var count = Combo(I18n.Get("Selected profile", "d4ed0481f74b"), "5 Profile", "10 Profile", "20 Profile", "50 Profile");
        var choices = MainWindow.Toolbar();
        choices.Controls.AddRange([direction, size, count]);
        page.Controls.Add(Line("Geschwindigkeitstest", choices));
        var actionRow = MainWindow.Toolbar();
        actionRow.Controls.Add(Button(I18n.Get("Starting measurement", "0b4d33389e9c"), async () =>
        {
            var amount = new[] { 1, 5, 10, 50 }[size.SelectedIndex];
            var total = new[] { 1, 5, 10, 20, 50 }[count.SelectedIndex];
            var kind = new[] { "down", "up", "both" }[direction.SelectedIndex];
            var profile = total == 1 ? RequireProfile(route).Id : null;
            if (profile == Engine.LauncherWindowsVpn)
                throw new FormatException(I18n.Get("For speed measurement, select an imported VPN or proxy profile.", "29a5ef8421d1"));
            var volume = amount * total * (kind == "both" ? 2 : 1);
            if (MessageBox.Show(this, $"{I18n.Get("Up to", "d41d167760c8")} {volume} {I18n.Get("Transfer MiB to Cloudflare via the selected tunnels?", "eb409682ed04")}",
                Text, MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            box.Text = "";
            var results = await engine.MeasureSpeed(kind, amount, total, profile, lifetime.Token);
            if (!IsDisposed) box.Text = string.Join(Environment.NewLine + Environment.NewLine, results.Select(item =>
                item.Error is null ? $"{item.Name} · ↓ {Rate(item.DownloadBytesPerSecond)}   ↑ {Rate(item.UploadBytesPerSecond)}"
                    : $"{item.Name} · {item.Error}"));
        }));
        actionRow.Controls.Add(Button(I18n.Get("Delete the measured values", "78bdb2d5c62c"), () => { engine.ResetSpeed(); report = []; Render(); return Task.CompletedTask; }));
        page.Controls.Add(actionRow);

        Task OpenBrowserTest(string url)
        {
            if (MessageBox.Show(this, "The page can see the public IP of your browser. Open in the default browser?",
                Text, MessageBoxButtons.OKCancel) == DialogResult.OK)
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
            return Task.CompletedTask;
        }
    }

    private void SelectRoutes(FlowLayoutPanel page)
    {
        var settings = engine.GetSettings();
        var modes = Combo(I18n.Get("Fastest", "d6260e120cee"), I18n.Get("Stable", "69af8f134125"), I18n.Get("Distribution", "2c4648ee839e"), I18n.Get("First operational", "6a6213c371ef"), "Gaming", "Streaming");
        modes.SelectedIndex = Math.Max(0, Array.IndexOf(Engine.RouteGoals.ToArray(), settings.RouteGoal));
        var filter = MainWindow.Editor(settings.ProtocolFilter);
        filter.Width = 400;
        filter.PlaceholderText = I18n.Get("Optional · for example vless/xhttp, wireguard, socks5", "9bdeeb4e02bb");
        var interval = new NumericUpDown { Width = 120, Minimum = 0, Maximum = 1440, Value = settings.ProbeIntervalMinutes };
        var speedInterval = new NumericUpDown { Width = 120, Minimum = 0, Maximum = 1440, Value = settings.SpeedProbeIntervalMinutes };
        var sample = new NumericUpDown { Width = 120, Minimum = 1, Maximum = 50, Value = settings.SpeedProbeMiB };
        var retryMode = Combo(I18n.Get("Previous tunnel selection", "819295f113b2"), I18n.Get("Use the country sequence", "e8548c5bc803"), I18n.Get("Automatic repetitions from", "6203b0121cf9"));
        retryMode.SelectedIndex = Math.Max(0, Array.IndexOf(Engine.RouteRetryModes.ToArray(), settings.RouteRetryMode));
        var countries = new ListBox { Width = 390, Height = 86, DisplayMember = nameof(LauncherChoice.Label) };
        var availableCountries = new ComboBox { Width = 260, DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = nameof(LauncherChoice.Label) };
        var regions = System.Globalization.CultureInfo.GetCultures(System.Globalization.CultureTypes.SpecificCultures)
            .SelectMany(WorkspaceStyle.Regions).DistinctBy(region => region.TwoLetterISORegionName)
            .Where(region => region.TwoLetterISORegionName.Length == 2)
            .OrderBy(region => region.DisplayName, StringComparer.CurrentCulture)
            .Select(region => new LauncherChoice(region.TwoLetterISORegionName.ToLowerInvariant(),
                $"{region.DisplayName} ({region.TwoLetterISORegionName})")).ToArray();
        availableCountries.DataSource = regions;
        foreach (string code in settings.RouteRetryCountries)
            countries.Items.Add(regions.FirstOrDefault(region => region.Id == code) ?? new LauncherChoice(code, code.ToUpperInvariant()));
        var retryCount = new NumericUpDown { Width = 120, Minimum = 0, Maximum = 20, Value = settings.RouteRetryLimit };
        var countryActions = MainWindow.Toolbar();
        countryActions.Controls.Add(availableCountries);
        countryActions.Controls.Add(Button(I18n.Get("Add", "cbb95cf02b7d"), () =>
        {
            if (availableCountries.SelectedItem is LauncherChoice country &&
                !countries.Items.OfType<LauncherChoice>().Any(item => item.Id == country.Id))
                countries.SelectedIndex = countries.Items.Add(country);
            return Task.CompletedTask;
        }));
        countryActions.Controls.Add(Button(I18n.Get("Up", "ed16527abbf5"), () => MoveCountry(-1)));
        countryActions.Controls.Add(Button(I18n.Get("Downwards", "54245735eed0"), () => MoveCountry(1)));
        countryActions.Controls.Add(Button(I18n.Get("Remove", "3828375a2d45"), () =>
        {
            if (countries.SelectedIndex >= 0) countries.Items.RemoveAt(countries.SelectedIndex);
            return Task.CompletedTask;
        }));
        Task MoveCountry(int delta)
        {
            int index = countries.SelectedIndex;
            if (index < 0 || index + delta < 0 || index + delta >= countries.Items.Count) return Task.CompletedTask;
            var selected = countries.Items[index];
            countries.Items.RemoveAt(index);
            countries.Items.Insert(index + delta, selected);
            countries.SelectedIndex = index + delta;
            return Task.CompletedTask;
        }
        var region = new ComboBox { Width = 250, DropDownStyle = ComboBoxStyle.DropDownList };
        region.Items.AddRange(RouteRegions.LocalRegions.Select(region => region.Name).Cast<object>().ToArray());
        region.SelectedIndex = Math.Max(0, Array.FindIndex(RouteRegions.LocalRegions, item => item.Code == settings.RoutingRegion));
        var regionNote = Note("");
        void ShowRegion()
        {
            var code = RouteRegions.LocalRegions[region.SelectedIndex].Code;
            regionNote.Text = code == "other"
                ? I18n.Get("Select other regions · additional levels as needed.", "2b847b775e44")
                : I18n.Get("If the access to the main VPN is filtered, try WARP or Psiphon before it.", "d4a108ce5a93");
        }
        region.SelectedIndexChanged += (_, _) => ShowRegion();
        ShowRegion();
        void ShowRetryOrder()
        {
            countries.Enabled = retryCount.Enabled = countryActions.Enabled = retryMode.SelectedIndex == 1;
        }
        retryMode.SelectedIndexChanged += (_, _) => ShowRetryOrder();
        page.Controls.Add(Line(I18n.Get("Destination", "f487ce396018"), modes));
        page.Controls.Add(Line(I18n.Get("Region of the device", "a78e7cfe24d3"), region));
        page.Controls.Add(regionNote);
        page.Controls.Add(Note(I18n.Get("Stable and streaming prefer successful routes per host. Distribute consistently assigns hosts to the three best profiles. Gaming and streaming also measure jitter when checking for connections.", "a95b7999a72b")));
        page.Controls.Add(Line(I18n.Get("Ping interval (minutes)", "74afdb6fc37e"), interval));
        page.Controls.Add(Line(I18n.Get("Speed test interval (minutes)", "f1392801c986"), speedInterval));
        page.Controls.Add(Line(I18n.Get("Test quantity per compound (MiB)", "6044dffc6e04"), sample));
        page.Controls.Add(Note(I18n.Get("0 switches off the respective interval. Ping measures the HTTP(S) response time through the profile. The speed test additionally measures the download speed with the set data amount.", "0598870ef533")));
        page.Controls.Add(Line("Protokollfilter", filter));
        page.Controls.Add(Line(I18n.Get("Repetition after error", "f7163b1b528c"), retryMode));
        page.Controls.Add(Note(I18n.Get("Replacement countries in the desired order", "33bb5ead420e")));
        page.Controls.Add(countries);
        page.Controls.Add(countryActions);
        page.Controls.Add(Line(I18n.Get("Max. additional attempts", "95157d1bce63"), retryCount));
        ShowRetryOrder();
        page.Controls.Add(Button(I18n.Get("Automatic storage", "3841fa0ed4c0"), () =>
        {
            var value = engine.GetSettings();
            value.RouteGoal = Engine.RouteGoals[modes.SelectedIndex];
            value.RoutingRegion = RouteRegions.LocalRegions[region.SelectedIndex].Code;
            value.ProbeIntervalMinutes = (int)interval.Value;
            value.SpeedProbeIntervalMinutes = (int)speedInterval.Value;
            value.SpeedProbeMiB = (int)sample.Value;
            value.ProtocolFilter = filter.Text;
            value.RouteRetryMode = Engine.RouteRetryModes[retryMode.SelectedIndex];
            value.RouteRetryCountries = countries.Items.OfType<LauncherChoice>().Select(item => item.Id).ToArray();
            value.RouteRetryLimit = (int)retryCount.Value;
            engine.Configure(value);
            return Task.CompletedTask;
        }));
    }

    private void ProfileLists(FlowLayoutPanel page)
    {
        var list = new ListBox { Width = 730, Height = 170 };
        var profiles = ProfilePicker(includeWindowsVpn: OperatingSystem.IsWindows());
        var address = MainWindow.Editor("");
        address.Width = 420;
        address.PlaceholderText = I18n.Get("HTTPS address of the profile list", "45158816d32c");
        var report = Note("");
        ProfileListView[] rows = [];
        var reviewed = new Dictionary<string, ProfileListPreview>(StringComparer.Ordinal);
        page.Controls.Add(list);
        var actions = MainWindow.Toolbar();
        actions.Controls.Add(Button(I18n.Get("Add lists from files", "fe43f5c335fe"), async () =>
        {
            using var picker = new OpenFileDialog { Multiselect = true, Filter =
                "Profile lists|*.json;*.txt;*.conf;*.wg;*.ovpn;*.npvt|All files|*.*" };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            var counts = new List<string>();
            foreach (string path in picker.FileNames)
            {
                try
                {
                    var candidate = await engine.PreviewProfileList(new(Path: path), lifetime.Token);
                    counts.Add(Summary(await engine.AddProfileList(path, null, lifetime.Token, expectedSha256: candidate.Sha256,
                        expectedRevision: candidate.Revision)));
                }
                catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
                { counts.Add($"{Path.GetFileName(path)} · {error.Message}"); }
            }
            if (IsDisposed) return;
            report.Text = string.Join(Environment.NewLine, counts);
            Refresh();
        }));
        actions.Controls.Add(Button(I18n.Get("Update Selected List", "6d7a4dda3b29"), async () =>
        {
            int index = list.SelectedIndex;
            if (index < 0 || index >= rows.Length) throw new FormatException(I18n.Get("Select a list.", "25a1e6025b91"));
            var updated = await UpdateReviewed(rows[index]);
            if (IsDisposed) return;
            report.Text = Summary(updated);
            Refresh(updated.Source.Id);
        }));
        actions.Controls.Add(Button(I18n.Get("All updates", "d8d1dc562d4a"), async () =>
        {
            var counts = new List<string>();
            foreach (var row in rows)
            {
                try { counts.Add(Summary(await UpdateReviewed(row))); }
                catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException or HttpRequestException)
                { counts.Add($"{row.Name} · {error.Message}"); }
            }
            if (IsDisposed) return;
            report.Text = string.Join(Environment.NewLine, counts);
            Refresh();
        }));
        var check = Button(I18n.Get("Check up to 8 open profiles", "2b3977686edb"), async () =>
        {
            int index = list.SelectedIndex;
            if (index < 0 || index >= rows.Length) return;
            var row = rows[index];
            var updated = await engine.CheckProfileListTorrents(row.Id, lifetime.Token);
            if (IsDisposed) return;
            report.Text = $"{updated.TorrentChecked - row.TorrentChecked} {I18n.Get("checked ·", "39670900e88b")} {updated.TorrentPassed - row.TorrentPassed} {I18n.Get("Confirmed ·", "bb76d1402ea2")} {updated.TorrentPending} offen";
            Refresh(updated.Id);
        });
        var selectEntries = Button(I18n.Get("Select list entries …", "f9f95fc4cfd9"), async () =>
        {
            if (list.SelectedIndex < 0 || rows[list.SelectedIndex].RouteId is not null) return;
            await ImportSelected(new(Id: rows[list.SelectedIndex].Id));
        });
        var selectFromFile = Button(I18n.Get("Select the file entries …", "3caadd41844f"), async () =>
        {
            using var picker = new OpenFileDialog { Filter = "Profile lists|*.json;*.txt;*.conf;*.wg;*.ovpn;*.npvt|All files|*.*" };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            await ImportSelected(new(Path: picker.FileName));
        });
        var details = Button(I18n.Get("History …", "5fb2f7b7bbf3"), ShowHistory);
        var preview = Button(I18n.Get("Show the fingerprint …", "77f3a0fd9787"), async () =>
        {
            int index = list.SelectedIndex;
            if (index < 0 || index >= rows.Length || rows[index].RouteId is not null) return;
            var row = rows[index];
            var candidate = await engine.PreviewProfileList(new(Id: row.Id), lifetime.Token);
            if (IsDisposed) return;
            var change = candidate.Changed switch { true => I18n.Get("Changed since last import", "f67432d48757"), false => I18n.Get("Corresponds to the last import", "ee4d9a564d01"), _ => I18n.Get("First comparison", "f11a4d77b988") };
            var formats = string.Join(", ", candidate.Protocols.Select(kind => $"{kind.Kind} {kind.NewProfiles:N0} {I18n.Get("New /", "ea071b2f5568")} {kind.DuplicateProfiles:N0} doppelt"));
            report.Text = $"{candidate.Name} · {candidate.FileBytes:N0} Bytes · {change}{Environment.NewLine}" +
                $"{candidate.ParsedProfiles:N0} Profile · {candidate.NewProfiles:N0} new · {candidate.DuplicateProfiles:N0} doubled · {candidate.Warnings:N0} Notes" +
                (formats.Length > 0 ? $" · {formats}" : "") + $"{Environment.NewLine}SHA-256 {candidate.Sha256}";
            reviewed[row.Id] = candidate;
        });
        actions.Controls.AddRange([selectEntries, selectFromFile, details, preview, check]);
        actions.Dock=DockStyle.None;
        MainWindow.FitActions(page,actions);
        list.SelectedIndexChanged += (_, _) =>
        {
            details.Enabled = list.SelectedIndex >= 0 && list.SelectedIndex < rows.Length;
            check.Enabled = details.Enabled && rows[list.SelectedIndex].TorrentPending > 0;
            selectEntries.Enabled = preview.Enabled = details.Enabled && rows[list.SelectedIndex].RouteId is null;
        };
        selectEntries.Enabled = details.Enabled = preview.Enabled = check.Enabled = false;
        page.Controls.Add(actions);
        page.Controls.Add(Line(I18n.Get("Internet address", "c9aef42f57a5"), address));
        page.Controls.Add(Line(I18n.Get("VPN for retrieval", "f6fe86511760"), profiles));
        page.Controls.Add(Button(I18n.Get("Adding the Internet List", "5a8ebfa3ec46"), async () =>
        {
            var added = await engine.AddProfileList(address.Text, RequireProfile(profiles).Id, lifetime.Token);
            if (IsDisposed) return;
            address.Clear();
            report.Text = Summary(added);
            Refresh(added.Source.Id);
        }));
        page.Controls.Add(report);
        page.Controls.Add(Note(I18n.Get("Imported profiles start deactivated. DHT and UDP tracker can be checked separately via the protected Windows adapter.", "faf7a1d2167f")));
        Refresh();

        async Task ImportSelected(ProfileListPreviewInput input)
        {
            var candidate = await engine.PreviewProfileList(input, lifetime.Token);
            if (IsDisposed) return;
            using var dialog = new ProfileListSelectionWindow(engine, input, candidate);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            var updated = await engine.ImportProfileListSelection(new(input.Id, input.Path, dialog.SelectedIndices,
                candidate.Revision, candidate.Sha256), lifetime.Token);
            if (IsDisposed) return;
            reviewed.Remove(updated.Source.Id);
            report.Text = Summary(updated);
            Refresh(updated.Source.Id);
        }

        async Task<ProfileListUpdate> UpdateReviewed(ProfileListView row)
        {
            var expected = reviewed.GetValueOrDefault(row.Id);
            var updated = await engine.UpdateProfileList(row.Id, lifetime.Token, expected?.Sha256, expected?.Revision);
            if (reviewed.GetValueOrDefault(row.Id) == expected) reviewed.Remove(row.Id);
            return updated;
        }

        void Refresh(string? selected = null)
        {
            rows = engine.ProfileLists();
            list.Items.Clear();
            list.Items.AddRange(rows.Select(row => $"{row.Name} · {row.Origin} · {row.UpdatedAt?.ToLocalTime():g} · {row.Added} {I18n.Get("New · Torrent", "cbabf00ae4b2")} {row.TorrentPassed}/{row.TorrentChecked}, {row.TorrentPending} offen")
                .Cast<object>().ToArray());
            if (rows.Length > 0) list.SelectedIndex = Math.Max(0, Array.FindIndex(rows, row => row.Id == selected));
        }

        Task ShowHistory()
        {
            if (list.SelectedIndex < 0 || list.SelectedIndex >= rows.Length) return Task.CompletedTask;
            var source = engine.ProfileListDetails(rows[list.SelectedIndex].Id);
            using var dialog = ServicesWindow.Dialog(I18n.Get("Profile list history", "3e6a6e04cfbb"), new Size(805, 390));
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(12), ColumnCount = 1, RowCount = 2 };
            layout.RowStyles.Add(new(SizeType.AutoSize));
            layout.RowStyles.Add(new(SizeType.Percent, 100));
            var heading = source.Host is { } host ? $"{source.Name} · HTTPS · {host}" : $"{source.Name} · File";
            layout.Controls.Add(Note(heading), 0, 0);
            var history = new ListView
            {
                Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, ShowItemToolTips = true,
                AccessibleName = I18n.Get("Latest list updates", "bdd33e8a3f44"),
                BackColor = DesktopAppearance.Current.Surface, ForeColor = DesktopAppearance.Current.Text
            };
            history.Columns.Add(I18n.Get("End", "2ddcd606c872"), 152);
            history.Columns.Add(I18n.Get("Result", "cd8e22cf7439"), 200);
            history.Columns.Add("Listeninhalt", 135);
            history.Columns.Add(I18n.Get("New", "d9b1e13f3b97"), 72);
            history.Columns.Add(I18n.Get("Known", "0f8dd7a3658f"), 72);
            history.Columns.Add(I18n.Get("Notes", "b791a5686bab"), 86);
            foreach (var run in source.RecentRuns)
            {
                string outcome = run.Outcome switch
                {
                    "completed" => I18n.Get("Updated", "1b4933191f5e"),
                    "partial" => I18n.Get("Updated with Notes", "1d0b4d5b076b"),
                    "invalid" => I18n.Get("No valid entries", "30b8535a19dd"),
                    "cancelled" => "Canceled",
                    "review_changed" => I18n.Get("Previews dated", "586d9e7431e1"),
                    _ => run.ErrorCode switch
                    {
                        "file_missing" => I18n.Get("File missing", "adb5f25e7789"),
                        "invalid_input" => I18n.Get("Invalid input type", "13f2482e6fe3"),
                        "access_denied" => I18n.Get("Access denied", "1919bc928bd0"),
                        "request_failed" => I18n.Get("Retrieval failed", "9f164429a3d2"),
                        _ => I18n.Get("Source not available", "9034b765c90d")
                    }
                };
                string content = run.ContentChanged switch { true => I18n.Get("New version", "c4a3c3cb8366"), false => I18n.Get("Same version", "833b2aee6b2c"), _ => "—" };
                history.Items.Add(new ListViewItem([run.FinishedAt.ToLocalTime().ToString("g"), outcome, content,
                    run.Added.ToString(), run.Known.ToString(), run.Warnings.ToString()])
                {
                    Tag = run.Id,
                    ToolTipText = string.Join(Environment.NewLine, new[] { run.Id, run.ContentSha256,
                        run.DecodedUtf8Bytes is int bytes ? $"{bytes:N0} UTF-8-Bytes" : null }.OfType<string>())
                });
            }
            using var menu = new ContextMenuStrip();
            var copy = menu.Items.Add(I18n.Get("Copying the running identifier", "3fad042ee5bc"), null, (_, _) =>
            {
                if (history.SelectedItems.Count == 1 && history.SelectedItems[0].Tag is string id) Clipboard.SetText(id);
            });
            menu.Opening += (_, _) => copy.Enabled = history.SelectedItems.Count == 1 && history.SelectedItems[0].Tag is string;
            history.ContextMenuStrip = menu;
            layout.Controls.Add(source.RecentRuns.Length > 0 ? history : Note(I18n.Get("No update has been recorded so far.", "2466c1523229")), 0, 1);
            dialog.Controls.Add(layout);
            dialog.ShowDialog(this);
            return Task.CompletedTask;
        }

        static string Summary(ProfileListUpdate result) =>
            $"{result.Source.Name} · {result.Result.Added} new, {result.Result.Duplicates} known, {result.Result.Errors.Count} Notes · Torrent {result.Source.TorrentPassed}/{result.Source.TorrentChecked}, {result.Source.TorrentPending} offen";
    }

    private void Subscriptions(FlowLayoutPanel page)
    {
        var settings = engine.GetSettings();
        var agent = MainWindow.Editor(settings.SubscriptionUserAgent);
        agent.Width = 380;
        agent.PlaceholderText = "MultiTunnelDL/0.6";
        var identify = new CheckBox { Text = I18n.Get("Send a separate device ID per provider", "437c0856d3d3"), Checked = settings.SubscriptionDeviceId, AutoSize = true };
        page.Controls.Add(Line("Subscription User-Agent", agent));
        page.Controls.Add(Line(I18n.Get("Device ID (x-hwid)", "78929aacc3d6"), identify));
        var choices = MainWindow.Toolbar();
        choices.Controls.Add(Button(I18n.Get("Save", "f6b2ff39f540"), () =>
        {
            var value = engine.GetSettings();
            value.SubscriptionUserAgent = agent.Text;
            value.SubscriptionDeviceId = identify.Checked;
            engine.Configure(value);
            return Task.CompletedTask;
        }));
        choices.Controls.Add(Button(I18n.Get("Reset device IDs", "387bbeb61800"), () =>
        {
            if (MessageBox.Show(this, "At the next call, providers will receive a new device ID. Continue?",
                Text, MessageBoxButtons.OKCancel) == DialogResult.OK) engine.ResetSubscriptionId();
            return Task.CompletedTask;
        }));
        page.Controls.Add(choices);
        page.Controls.Add(Note(I18n.Get("The header is only valid for HTTPS retrieval in this page, and the reset can trigger a new registration with the provider.", "c7a22cc5c500")));
        var profile = ProfilePicker();
        var url = MainWindow.Editor(""); url.Width = 478;
        url.PlaceholderText = "https://…";
        page.Controls.Add(Line(I18n.Get("Subscription URL", "82298fcc2e63"), url));
        page.Controls.Add(Line(I18n.Get("Tunnel for retrieval", "18a2c1fc9544"), profile));
        page.Controls.Add(Button(I18n.Get("Getting through tunnels", "419306cd9427"), async () =>
        {
            var result = await engine.ImportSubscription(url.Text, RequireProfile(profile).Id, lifetime.Token);
            if (!IsDisposed) MessageBox.Show(this,
                $"{result.Added} {I18n.Get("Imported ·", "67fbfeba76dd")} {result.Duplicates} doppelt" +
                (result.Errors.Count == 0 ? "" : Environment.NewLine + string.Join(Environment.NewLine, result.Errors.Take(4))), Text);
        }));
    }

    private void RelaySettings(FlowLayoutPanel page)
    {
        var settings = engine.GetSettings();
        var relay = ProfilePicker(allowEmpty: true);
        relay.SelectedIndex = Math.Max(0, relay.Items.Cast<object>().ToList().FindIndex(item => item is ProfileView p && p.Id == settings.RelayProfile));
        page.Controls.Add(Line(I18n.Get("Relay for public proxies", "2b4327388ff1"), relay));
        page.Controls.Add(Note(I18n.Get("Data path for plaintext public proxy: MultiTunnelDL → encrypted relay → selected proxy → destination. The visible output IP comes from the output of the last proxy.", "59ac0c93afca")));
        page.Controls.Add(Button(I18n.Get("Relay storage", "f7c18f1f6e4d"), () =>
        {
            var value = engine.GetSettings();
            value.RelayProfile = (relay.SelectedItem as ProfileView)?.Id ?? "";
            engine.Configure(value);
            return Task.CompletedTask;
        }));
    }

    private void Privacy(FlowLayoutPanel page, Action network, Action region, Action inbound, bool inline)
    {
        var entry = ChainPicker();
        var main = ChainPicker();
        var exit = ChainPicker();
        var order = Note("");
        order.AutoSize = true;
        void RefreshChainPickers()
        {
            var ids = engine.ChainOptions().ToHashSet(StringComparer.Ordinal);
            var profiles = engine.Snapshot().Profiles.Where(profile => ids.Contains(profile.Id)).Cast<object>().ToArray();
            foreach (var picker in new[] { entry, main, exit })
            {
                var selected = (picker.SelectedItem as ProfileView)?.Id;
                picker.Items.Clear();
                picker.Items.Add(picker == main ? I18n.Get("Selecting the main profile", "d1418f6fb68f") : I18n.Get("Off", "f0ce94502ed9"));
                picker.Items.AddRange(profiles);
                picker.SelectedItem = profiles.OfType<ProfileView>().FirstOrDefault(profile => profile.Id == selected);
                if (picker.SelectedIndex < 0) picker.SelectedIndex = 0;
            }
        }
        void ShowOrder()
        {
            var stages = new[] { entry, main, exit }.Select(box => box.SelectedItem as ProfileView).OfType<ProfileView>().ToArray();
            order.Text = stages.Length == 0 ? "" : $"Windows → {string.Join(" → ", stages.Select(profile => profile.Name))} {I18n.Get("Objective", "08011d537a36")}" +
                $"{Environment.NewLine}Visible source IP · {stages[^1].Name}";
        }
        foreach (var picker in new[] { entry, main, exit }) picker.SelectedIndexChanged += (_, _) => ShowOrder();
        page.Controls.Add(Line(I18n.Get("Precursor", "95bbb36ac40a"), entry));
        page.Controls.Add(Line("Hauptprofil", main));
        page.Controls.Add(Line(I18n.Get("Additional output", "0785c8005cba"), exit));
        page.Controls.Add(order);
        var chainActions = MainWindow.Toolbar();
        chainActions.Controls.Add(Button(I18n.Get("Add Psiphon · Car", "bbb119789653"), () =>
        {
            var result = engine.AddPublicPsiphon("auto");
            if (result.Errors.Count > 0) throw new IOException(string.Join(Environment.NewLine, result.Errors));
            RefreshChainPickers();
            return Task.CompletedTask;
        }));
        chainActions.Controls.Add(Button(I18n.Get("Adding WARP", "62e6a18f34fa"), async () =>
        {
            if (!engine.HasWarpRegistration() && MessageBox.Show(this, "Registering a WARP device with Cloudflare?",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            var result = await engine.RegisterWarp(lifetime.Token);
            if (result.Errors.Count > 0) throw new IOException(string.Join(Environment.NewLine, result.Errors));
            if (!IsDisposed) RefreshChainPickers();
        }));
        chainActions.Controls.Add(Button(I18n.Get("Save chain as profile", "ff25bb1a6417"), () =>
        {
            var saved = engine.AddChain(RequireProfile(main).Id, (entry.SelectedItem as ProfileView)?.Id, (exit.SelectedItem as ProfileView)?.Id);
            MessageBox.Show(this, $"{saved.Name}{Environment.NewLine}The profile is now available for connection selection.", Text);
            return Task.CompletedTask;
        }));
        page.Controls.Add(chainActions);
        RefreshChainPickers();
        static ComboBox ChainPicker() => new() { Width = 390, DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = nameof(ProfileView.Name) };
        if (inline) return;
        page.Controls.Add(Note(I18n.Get("TLS in MultiTunnelDL: Windows certificate trust. DNS, local app proxy and the regional rules are accessible in the respective dialogs.", "373ee8f62ac1")));
        var shortcuts = MainWindow.Toolbar();
        foreach (var (title, action) in new[] { (I18n.Get("DNS and network", "1e6ba4525dac"), network), (I18n.Get("Region and routing", "358575e317c1"), region), (I18n.Get("Assign Windows app", "235ac68f851d"), inbound) })
            shortcuts.Controls.Add(Button(title, () => { action(); return Task.CompletedTask; }));
        page.Controls.Add(shortcuts);
    }

    private void HostConnection(FlowLayoutPanel page)
    {
        var automatic = new HostVpnAdapter(I18n.Get("Automatic", "4c2a3993c15d"), "", true, I18n.Get("Active Windows VPN route", "3d1f7e54ba2f"), null);
        var adapters = new ComboBox { Width = 540, DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = nameof(HostVpnAdapter.Label) };
        var excluded = new CheckedListBox { Width = 730, Height = 125, CheckOnClick = true, DisplayMember = nameof(HostVpnAdapter.Label) };
        var allowDirect = new CheckBox { AutoSize = true, Text = I18n.Get("Allow Internet without VPN on the selected adapter", "16d8ac44411b") };
        HostVpnView? current = null;
        string? confirmedAdapter = null;
        bool updating = false;
        adapters.SelectedIndexChanged += (_, _) =>
        {
            if (updating) return;
            confirmedAdapter = null;
            allowDirect.Checked = false;
            allowDirect.Enabled = adapters.SelectedItem is HostVpnAdapter { Id.Length: > 0 };
        };
        allowDirect.CheckedChanged += (_, _) =>
        {
            if (updating || !allowDirect.Checked) return;
            var adapter = (HostVpnAdapter)adapters.SelectedItem!;
            if (MessageBox.Show(this,
                $"{I18n.Get("Without a VPN, download servers, trackers and other counterparts can see the public IP of the connection.", "ccd69f23c689")} {adapter.Name} {I18n.Get("Do you allow without VPN?", "ae2182dd7569")}",
                "Allowing Internet without VPN", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                confirmedAdapter = adapter.Id;
            else
                allowDirect.Checked = false;
        };
        var report = Note(I18n.Get("Status is loaded …", "1bd2f8286535"));
        page.Controls.Add(Line("Internetadapter", adapters));
        page.Controls.Add(Note(I18n.Get("Lock These Adapters for MultiTunnelDL", "c7ab07559ec6")));
        page.Controls.Add(excluded);
        page.Controls.Add(allowDirect);
        page.Controls.Add(report);
        page.Controls.Add(Note(I18n.Get("The rules apply to MultiTunnelDL and its registered tools, and for downloads without additional tunnels the respective service is still available.", "2d6deb31aa03")));
        var shortcuts = MainWindow.Toolbar();
        shortcuts.Controls.Add(Button(I18n.Get("Check status", "cd966674cfd5"), () => { RefreshStatus(); return Task.CompletedTask; }));
        shortcuts.Controls.Add(Button(I18n.Get("Adopt network rules", "db2f88b55e60"), async () =>
        {
            if (current is null || adapters.SelectedItem is not HostVpnAdapter adapter) throw new FormatException(I18n.Get("Choose an Internet adapter.", "19fc0b43d1da"));
            var mode = adapter.Id.Length == 0 ? "auto" : "manual";
            var deny = excluded.CheckedItems.OfType<HostVpnAdapter>().Select(item => item.Id).ToArray();
            bool direct = allowDirect.Checked && confirmedAdapter == adapter.Id;
            HostVpn.SelectAdapter(HostVpn.Status(), mode, adapter.Id, deny, direct);
            await ChangePolicy("configure", [mode, mode == "auto" ? "-" : adapter.Id, direct ? "--allow-public-ip" : "protect", .. deny]);
        }));
        shortcuts.Controls.Add(Button(I18n.Get("Remove Windows Rules", "2f77982a9ba9"), async () =>
        {
            if (MessageBox.Show(this, "Remove the selection and block list from the Windows filter?",
                "Remove network rules", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                await ChangePolicy("disable");
        }));
        shortcuts.Controls.Add(Button(I18n.Get("Restart as an administrator", "1733f702c4f0"), () =>
        {
            Program.RestartElevated();
            return Task.CompletedTask;
        }));
        page.Controls.Add(shortcuts);
        var admin = new CheckBox { Checked = engine.GetSettings().StartAsAdministrator, AutoSize = true,
            Text = I18n.Get("Always start as an administrator (recommended for host VPN filters)", "a8556c5f490c") };
        admin.CheckedChanged += (_, _) => engine.SetAdminStartup(admin.Checked);
        page.Controls.Add(admin);
        page.Controls.Add(Note(I18n.Get("In Automatic mode, the program filter follows the active VPN adapter as long as MultiTunnelDL is running with administrator privileges.", "826eff1fedcd")));
        if(OfflineTestGuard.IsSealed){
            page.Enabled=false;
            page.Controls.Add(Note(I18n.Get("Offline test · Windows filter not queried.", "095ea8e21360")));
        }else RefreshStatus();

        void RefreshStatus()
        {
            try
            {
                var view = current = HostVpn.Status();
                updating = true;
                var available = new[] { automatic }.Concat(view.Adapters).ToArray();
                adapters.Items.Clear();
                adapters.Items.AddRange(available);
                adapters.SelectedIndex = Math.Max(0, Array.FindIndex(available, adapter => adapter.Id == (view.Mode == "manual" ? view.AdapterId : "")));
                excluded.Items.Clear();
                foreach (var adapter in view.Adapters)
                    excluded.Items.Add(adapter, view.ExcludedAdapters.Contains(adapter.Id));
                foreach (var id in view.ExcludedAdapters.Where(id => !view.Adapters.Any(adapter => adapter.Id == id)))
                    excluded.Items.Add(new HostVpnAdapter(id, id, false, I18n.Get("Not yet found", "7e3b7cddd16b"), null), true);
                allowDirect.Enabled = adapters.SelectedIndex > 0;
                allowDirect.Checked = allowDirect.Enabled && view.AllowUnprotected;
                confirmedAdapter = allowDirect.Checked ? view.AdapterId : null;
                string ipv6 = view.Ipv6DisabledOutsideLoopback
                    ? $"Windows disabled (0x){view.Ipv6DisabledComponents:X})" : view.DefaultIpv6 ?? I18n.Get("None", "1452ba0a4e53");
                report.Text = $"{I18n.Get("Windows route for IPv4:", "96e84097834a")} {view.DefaultIpv4 ?? I18n.Get("None", "1452ba0a4e53")} · IPv6: {ipv6}{Environment.NewLine}" +
                    (view.ProtectionInstalled ? $"Windows-Filter · {view.InterfaceName ?? I18n.Get("Waiting for a VPN", "d9c291cb0e4f")} · {view.ExcludedAdapters.Length} gesperrt" +
                        (view.AllowUnprotected ? (" " + I18n.Get("· Internet released without VPN", "bbb9e88b4e40")) : "") +
                        (view.RoutesThroughSelection || view.InterfaceName is null ? "" : (" " + I18n.Get("· selected adapter currently without a suitable Internet route", "851f88bc7323"))) : I18n.Get("Windows filters turned off", "d948211eace9"));
            }
            catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception)
            { report.Text = I18n.Display(error.Message); }
            finally { updating = false; }
        }

        async Task ChangePolicy(string action, params string[] arguments)
        {
            var info = new System.Diagnostics.ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "multitunneldl-cli.exe"))
            {
                UseShellExecute = true, Verb = "runas"
            };
            info.ArgumentList.Add("host-vpn");
            info.ArgumentList.Add(action);
            foreach (var argument in arguments) info.ArgumentList.Add(argument);
            using var process = System.Diagnostics.Process.Start(info) ?? throw new IOException(I18n.Get("Windows network filter could not be started.", "4b20e5622d84"));
            await process.WaitForExitAsync(lifetime.Token);
            if (IsDisposed) return;
            engine.RefreshHostNetwork();
            RefreshStatus();
            if (process.ExitCode != 0) throw new IOException(I18n.Get("Windows could not change the filter rule.", "5e5024b0753f"));
        }
    }

    private void DownloadFavorites(FlowLayoutPanel page)
    {
        var settings = engine.GetSettings();
        var torrent = Picker("Torrent", settings.TorrentFavorites);
        var nzb = Picker("NZB", settings.NzbFavorites);
        var sharing = Picker(I18n.Get("File hosts and FTP", "160a0446d846"), settings.FileSharingFavorites);
        page.Controls.Add(Note(I18n.Get("Compatible favorites are placed higher in the pre-selection. Without favorites, the app sorts according to their metrics.", "0e9d2d2c4127")));
        page.Controls.Add(Button(I18n.Get("Save favorites", "a727afcf49fc"), () =>
        {
            var value = engine.GetSettings();
            value.TorrentFavorites = Selected(torrent);
            value.NzbFavorites = Selected(nzb);
            value.FileSharingFavorites = Selected(sharing);
            engine.Configure(value);
            return Task.CompletedTask;
        }));
        var layers = engine.LauncherLayers();
        var warp = LayerPicker(layers.Warp);
        var psiphon = LayerPicker(layers.Psiphon);
        page.Controls.Add(Line(I18n.Get("WARP as a substructure", "d672555eed52"), warp));
        page.Controls.Add(Line(I18n.Get("Psiphon as exit", "f04c17c17a08"), psiphon));
        var created = Note("");
        page.Controls.Add(Button(I18n.Get("Save WARP → Psiphon as an order route", "fe23bdb8eea3"), () =>
        {
            var route = engine.CreateWarpPsiphonRoute(RequireProfile(warp).Id, RequireProfile(psiphon).Id);
            foreach (var picker in new[] { torrent, nzb, sharing })
                if (!picker.Items.OfType<ProfileView>().Any(profile => profile.Id == route.Id)) picker.Items.Add(route);
            created.Text = route.Name + (" " + I18n.Get("· Available in the route selection", "948505af43c3"));
            return Task.CompletedTask;
        }));
        page.Controls.Add(created);

        ComboBox LayerPicker(string[] ids)
        {
            var box = new ComboBox { Width = 390, DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = nameof(ProfileView.Name) };
            box.DataSource = engine.Snapshot().Profiles.Where(profile => ids.Contains(profile.Id)).ToArray();
            return box;
        }

        CheckedListBox Picker(string title, string[] selected)
        {
            page.Controls.Add(Note(title));
            var picker = new CheckedListBox { Width = 730, Height = 83, CheckOnClick = true, DisplayMember = nameof(ProfileView.Name) };
            foreach (var profile in engine.Snapshot().Profiles.Where(profile => profile.Type is not ("tor" or "socks4" or "socks4a")))
                picker.Items.Add(profile, selected.Contains(profile.Id));
            page.Controls.Add(picker);
            return picker;
        }

        static string[] Selected(CheckedListBox picker) => picker.CheckedItems.OfType<ProfileView>().Select(profile => profile.Id).ToArray();
    }

    private void RoutingProtection(FlowLayoutPanel page)
    {
        var policy = engine.RoutingSafety();
        var unsafeMode = new CheckBox { Text = I18n.Get("Unsafe · Unlock exceptions", "b908a1bec4ed"), Checked = policy.Unsafe, AutoSize = true };
        var requireApp = new CheckBox { Text = I18n.Get("Require your own app VPN", "b9ad2cc46e2f"), Checked = policy.RequireApplicationVpn, AutoSize = true };
        var physical = new CheckBox { Text = I18n.Get("Allow WLAN or Ethernet without host VPN as a substructure", "1e0a6edd648b"), Checked = policy.AllowPhysicalUnderlay, AutoSize = true };
        var services = Engine.DirectServiceOptions.Select(option =>
            RouteControls.DirectCheckBox(engine, option.Id, $"{option.Name} {I18n.Get("Allowing without own tunnels", "28deb280e273")}")).ToArray();
        page.Controls.Add(Note(I18n.Get("In secure mode, the protected Windows VPN adapter connects all tunnels. The app uses its own VPN. Each job uses its assigned route.", "0d045e2cecbe")));
        page.Controls.Add(unsafeMode);
        page.Controls.Add(requireApp);
        page.Controls.Add(physical);
        page.Controls.Add(Note(I18n.Get("With the Windows filter installed, the WLAN or Ethernet adapter also needs a release under Host-VPN.", "7572857df6f3")));
        page.Controls.Add(Button(I18n.Get("Save routing protection", "73671a2bdc11"), () =>
        {
            if (unsafeMode.Checked && policy != new RoutingSafetyView(true, requireApp.Checked, physical.Checked) &&
                MessageBox.Show(this, "Exceptions can make the public IP of the connection visible. Changes to the protection level interrupt current connections. Save?",
                    "Allowing Unsafe Routes", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
                != DialogResult.Yes) return Task.CompletedTask;
            policy = engine.SetRoutingSafety(unsafeMode.Checked, requireApp.Checked, physical.Checked);
            requireApp.Checked = policy.RequireApplicationVpn;
            physical.Checked = policy.AllowPhysicalUnderlay;
            for (int i = 0; i < services.Length; i++)
                services[i].Checked = engine.DirectAllowed(Engine.DirectServiceOptions[i].Id);
            RefreshControls();
            return Task.CompletedTask;
        }));
        foreach (var service in services) page.Controls.Add(service);
        unsafeMode.CheckedChanged += (_, _) => RefreshControls();
        RefreshControls();

        void RefreshControls()
        {
            requireApp.Enabled = physical.Enabled = unsafeMode.Checked;
            foreach (var service in services) service.Enabled = unsafeMode.Checked && policy.Unsafe;
        }
    }

    private sealed record LauncherChoice(string Id, string Label);

    private void LauncherConnection(FlowLayoutPanel page)
    {
        var saved = engine.LauncherVpnStatus();
        var layerOptions = engine.LauncherLayers();
        var fallback = new CheckBox { Text = I18n.Get("Use app VPN as a replacement in the absence of Windows VPN protection", "1ca5ae66b710"),
            AutoSize = true, Checked = engine.GetSettings().AppVpnFallback };
        var choices = new ComboBox { Width = 470, DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = nameof(LauncherChoice.Label) };
        var warpOn = new CheckBox { Text = I18n.Get("Activate WARP", "e59e068c9ce1"), AutoSize = true, Checked = layerOptions.Selection?.WarpProfile.Length > 0 };
        var psiphonOn = new CheckBox { Text = I18n.Get("Activate Psiphon", "a977afab32a5"), AutoSize = true, Checked = layerOptions.Selection?.PsiphonProfile.Length > 0 };
        var warp = new ComboBox { Width = 260, DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = nameof(LauncherChoice.Label) };
        var psiphon = new ComboBox { Width = 260, DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = nameof(LauncherChoice.Label) };
        var bridge = new ComboBox { Width = 390, DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = nameof(LauncherChoice.Label) };
        var beforeMain = new CheckBox { Checked = layerOptions.Selection?.BeforeMain ?? true, AutoSize = true,
            Text = I18n.Get("Set additional levels in front of the main VPN and keep its output", "8710b64d03cb") };
        var order = Combo(I18n.Get("WARP first", "9e12e89af6ae"), I18n.Get("Psiphon first", "2bb3d04c7b27"));
        order.SelectedIndex = layerOptions.Selection?.WarpFirst == false ? 1 : 0;
        var preview = Note("");
        var state = Note("");
        var online = Note("");
        page.Controls.Add(Line(I18n.Get("VPN for internal app services", "e76e1ebee5cf"), choices));
        AddLayerRow(warpOn, warp);
        AddLayerRow(psiphonOn, psiphon);
        page.Controls.Add(Line(I18n.Get("Order of additional stages", "99ab59e5312f"), order));
        page.Controls.Add(beforeMain);
        page.Controls.Add(fallback);
        page.Controls.Add(Line(I18n.Get("XUDP bridge (optional)", "73879d11304e"), bridge));
        page.Controls.Add(preview);
        page.Controls.Add(Note(I18n.Get("Search and internal services use the selected app route. Downloads, assigned programs and portable Tor select their own profiles.", "2101424bfb11")));
        page.Controls.Add(Note(I18n.Get("The download automatic system prefers independent outputs and has at most one WARP output profile as a reserve.", "fe9ebfb5bb75")));
        foreach (var check in new[] { warpOn, psiphonOn, beforeMain }) check.CheckedChanged += (_, _) => ShowTopology();
        foreach (var picker in new[] { warp, psiphon, order, choices, bridge }) picker.SelectedIndexChanged += (_, _) => ShowTopology();
        var actions = MainWindow.Toolbar();
        actions.Controls.Add(Button(I18n.Get("Import from file", "228f8b1ad6c3"), async () =>
        {
            using var dialog = new OpenFileDialog { Filter = "VPN profiles|*.conf;*.wg;*.ovpn;*.json;*.npvt;*.txt|All files|*.*" };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            await Import(async () => await engine.ImportFiles([dialog.FileName]));
        }));
        actions.Controls.Add(Button(I18n.Get("From intermediate storage", "fd377aa3158c"), async () =>
            await Import(() => Task.FromResult(engine.Import([(Clipboard.GetText(), I18n.Get("Intermediate storage.txt", "47850b5ff3be"))])))));
        actions.Controls.Add(Button(I18n.Get("Save app VPN", "0070608589f0"), () =>
        {
            var id = ((LauncherChoice?)choices.SelectedItem)?.Id ?? "";
            var warpId = LayerValue(warp, warpOn);
            var psiphonId = LayerValue(psiphon, psiphonOn);
            var bridgeId = bridge.Enabled ? (bridge.SelectedItem as LauncherChoice)?.Id ?? "" : "";
            engine.ApplyLauncherLayers(new(id, warpId, psiphonId, order.SelectedIndex == 0, beforeMain.Checked, bridgeId),
                requireHostFilter: true);
            var settings = engine.GetSettings();
            if (settings.AppVpnFallback != fallback.Checked)
            {
                settings.AppVpnFallback = fallback.Checked;
                engine.Configure(settings);
            }
            Refresh();
            return Task.CompletedTask;
        }));
        page.Controls.Add(actions);
        page.Controls.Add(Button(I18n.Get("Check Launcher Connection Now", "a1bfd00ffb0e"), async () =>
        {
            var route = await engine.CheckLauncherVpn(lifetime.Token);
            if (route.Ready) await engine.Probe(route.ProfileId, exitAddress: true);
            if (!IsDisposed) Refresh();
        }));
        page.Controls.Add(state);
        page.Controls.Add(Button(I18n.Get("Show VPN status", "dafc9aca35c5"), async () =>
        {
            var result = await engine.CheckVpnConnection(false, lifetime.Token);
            if (!IsDisposed) online.Text = FormatStatus(result);
        }));
        page.Controls.Add(Button(I18n.Get("Checking accessibility online", "15e132fd8ce4"), async () =>
        {
            online.Text = I18n.Get("Tested …", "df0cf35686ff");
            try
            {
                var result = await engine.CheckVpnConnection(true, lifetime.Token);
                if (!IsDisposed) online.Text = FormatStatus(result) + Environment.NewLine + (result.Online switch
                {
                    true => I18n.Get("HTTPS test target is achievable.", "01c949e6da0a"),
                    false => I18n.Get("HTTPS test target did not respond as expected.", "c39cc584506e"),
                    null => I18n.Get("Online exam awaits an active shared route.", "3ad2b002a781")
                });
            }
            catch (Exception error) when (!IsDisposed) { online.Text = I18n.Display(error.Message); }
        }));
        page.Controls.Add(online);
        page.Controls.Add(Note(I18n.Get("The VPN status comes from the app and Windows routes. The optional online check is an HTTPS request to gstatic.com; the server sees the initial IP as with every request. The result does not change any sharing.", "4e818e4d9acd")));
        Populate(layerOptions.Selection?.BaseProfile ?? saved.ProfileId);
        PopulateLayers(layerOptions.Selection?.WarpProfile, layerOptions.Selection?.PsiphonProfile, layerOptions.Selection?.UdpBridge);
        Refresh();
        var timer = new System.Windows.Forms.Timer { Interval = 1500 };
        timer.Tick += (_, _) => Refresh();
        timer.Start();
        Disposed += (_, _) => timer.Dispose();

        static string FormatStatus(VpnConnectionView view) =>
            view.Route is null ? view.Finding : $"{view.Finding} · {view.Route}";

        void Populate(string selected)
        {
            var usable = engine.LauncherVpnOptions().ToHashSet();
            var list = engine.Snapshot().Profiles.Where(profile => usable.Contains(profile.Id))
                .OrderByDescending(profile => profile.Enabled).ThenByDescending(profile => profile.MeasuredDownload ?? 0)
                .ThenBy(profile => profile.Latency ?? int.MaxValue).Select(profile =>
                    new LauncherChoice(profile.Id, Engine.RouteDisplayName(profile.Type, profile.Name, profile.SourceName, profile.Country))).ToArray();
            LauncherChoice[] entries = [new("", I18n.Get("No basic profile · also for a pure WARP/Psiphon chain", "17846a0c1fc3")), .. list];
            choices.Items.Clear();
            choices.Items.AddRange(entries);
            choices.SelectedIndex = Math.Max(0, Array.FindIndex(entries, choice => choice.Id == selected));
        }

        void Refresh()
        {
            var view = engine.LauncherVpnStatus();
            state.Text = view.ProfileId.Length == 0 ?
                engine.RoutingSafety().RequireApplicationVpn ? I18n.Get("Internal app services are waiting for an app VPN.", "47d279ed4612") : I18n.Get("Windows requires direct sharing for internal app services.", "5cef4df24d14") :
                $"{view.Name ?? I18n.Get("Profile missing", "bef180e3805a")} · {view.Status}{(view.Address is null ? "" : $" · {view.Address}")}";
        }

        async Task Import(Func<Task<ImportResult>> import)
        {
            var before = engine.LauncherVpnOptions().ToHashSet();
            var result = await import();
            if (IsDisposed) return;
            var added = engine.LauncherVpnOptions().FirstOrDefault(id => !before.Contains(id));
            Populate(added ?? ((LauncherChoice?)choices.SelectedItem)?.Id ?? "");
            PopulateLayers((warp.SelectedItem as LauncherChoice)?.Id, (psiphon.SelectedItem as LauncherChoice)?.Id,
                (bridge.SelectedItem as LauncherChoice)?.Id);
            if (result.Errors.Count > 0) online.Text = string.Join(Environment.NewLine, result.Errors.Take(3));
        }

        void AddLayerRow(CheckBox enabled, ComboBox picker)
        {
            var row = MainWindow.Toolbar();
            row.Controls.AddRange([enabled, picker]);
            page.Controls.Add(row);
        }

        void PopulateLayers(string? warpId, string? psiphonId, string? bridgeId)
        {
            var options = engine.LauncherLayers();
            var profiles = engine.Snapshot().Profiles;
            Fill(warp, options.Warp, warpId);
            Fill(psiphon, options.Psiphon, psiphonId);
            Fill(bridge, options.Bridges, bridgeId, true);
            ShowTopology();

            void Fill(ComboBox picker, string[] ids, string? selected, bool optional = false)
            {
                var entries = profiles.Where(profile => ids.Contains(profile.Id))
                    .Select(profile => new LauncherChoice(profile.Id, profile.Name)).ToArray();
                if (optional) entries = [new("", I18n.Get("None", "8a572015c49b")), .. entries];
                picker.Items.Clear();
                picker.Items.AddRange(entries);
                if (entries.Length > 0) picker.SelectedIndex = Math.Max(0, Array.FindIndex(entries, entry => entry.Id == selected));
            }
        }

        void ShowTopology()
        {
            warp.Enabled = warpOn.Checked;
            psiphon.Enabled = psiphonOn.Checked;
            bool psiphonExit = warpOn.Checked && psiphonOn.Checked && order.SelectedIndex == 0;
            choices.Enabled = !psiphonExit;
            var basis = psiphonExit ? null : choices.SelectedItem as LauncherChoice;
            bool windows = basis?.Id == Engine.LauncherWindowsVpn;
            beforeMain.Enabled = !windows && !psiphonExit;
            bridge.Enabled = (windows || beforeMain.Checked) && warpOn.Checked && psiphonOn.Checked && order.SelectedIndex == 1;
            var bridgeLabel = bridge.Enabled && bridge.SelectedItem is LauncherChoice { Id.Length: > 0 } hop ? hop.Label : null;
            var warpLabel = warpOn.Checked ? (warp.SelectedItem as LauncherChoice)?.Label : null;
            var psiLabel = psiphonOn.Checked ? (psiphon.SelectedItem as LauncherChoice)?.Label : null;
            var first = order.SelectedIndex == 0 ? warpLabel : psiLabel;
            var last = order.SelectedIndex == 0 ? psiLabel : warpLabel;
            string?[] hops = basis?.Id is null or "" ? [first, bridgeLabel, last] : windows ? [basis.Label, first, bridgeLabel, last] :
                beforeMain.Checked ? [first, bridgeLabel, last, basis.Label] : [first, basis.Label, last];
            var selected = hops.OfType<string>().ToArray();
            preview.Text = selected.Length == 0 ? "" : $"{string.Join(" → ", selected)} {I18n.Get("· Exit:", "043351e6b650")} {selected[^1]}";
        }

        static string LayerValue(ComboBox picker, CheckBox active) => !active.Checked ? "" :
            (picker.SelectedItem as LauncherChoice)?.Id ?? throw new FormatException(I18n.Get("First, import a profile for the selected additional level.", "33ef70582036"));
    }

    private ComboBox ProfilePicker(bool allowEmpty = false, bool includeWindowsVpn = false)
    {
        var box = new ComboBox { Width = 390, DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = nameof(ProfileView.Name) };
        if (allowEmpty) box.Items.Add(I18n.Get("No relay", "1a6dbb38c5c5"));
        if (includeWindowsVpn)
            box.Items.Add(new ProfileView(Engine.LauncherWindowsVpn, I18n.Get("Windows VPN with host filter", "70fb89fc9ac8"), "launcher/windows",
                true, null, "", null, null));
        box.Items.AddRange(engine.Snapshot().Profiles.Where(item => item.Enabled && item.Type != "tor").Cast<object>().ToArray());
        if (box.Items.Count > 0) box.SelectedIndex = 0;
        return box;
    }

    private static ProfileView RequireProfile(ComboBox box) => box.SelectedItem as ProfileView ??
        throw new FormatException(I18n.Get("Select an active VPN or proxy profile.", "69055ea7b2a8"));
    private static string Rate(double? value) => value is double rate ? $"{rate / 1048576:0.00} MiB/s" : "—";
    private static ComboBox Combo(params string[] values)
    {
        var box = new ComboBox { Width = 170, DropDownStyle = ComboBoxStyle.DropDownList };
        box.Items.AddRange(values);
        box.SelectedIndex = 0;
        return box;
    }
    private static FlowLayoutPanel Page(TabControl tabs, string title)
    {
        var tab = new TabPage(title) { BackColor = Color.FromArgb(16,22,31), ForeColor = Color.FromArgb(235,242,246) };
        tabs.TabPages.Add(tab);
        var page = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new(12), AutoScroll = true,
            FlowDirection = FlowDirection.TopDown, WrapContents = false };
        tab.Controls.Add(page);
        return page;
    }
    private static Label Note(string text) => new() { Text = text, AutoSize = true, MaximumSize = new Size(735, 0), Margin = new(0, 7, 0, 10) };
    private static Control Line(string label, Control value)
    {
        var row = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Width = 750, Height = 38, Margin = new(0) };
        row.Controls.Add(new Label { Width = 213, Text = label, TextAlign = ContentAlignment.MiddleLeft, Height = 30 });
        if (value is FlowLayoutPanel panel) { panel.Dock = DockStyle.None; panel.AutoSize = true; }
        row.Controls.Add(value);
        return row;
    }
    private Button Button(string label, Func<Task> action)
    {
        var button = MainWindow.Button(label);
        button.Click += async (_, _) =>
        {
            button.Enabled = false;
            status.Text = I18n.Get("Procedure is ongoing …", "500ed9b0aac3");
            try { await action(); if (!IsDisposed) status.Text = I18n.Get("Ready.", "3fd371040d28"); }
            catch (Exception error) when (!IsDisposed) { status.Text = error is OperationCanceledException ? I18n.Get("Aborted or time limit reached.", "99d0eca454d4") : error.Message; }
            catch (OperationCanceledException) { }
            finally { if (!IsDisposed) button.Enabled = true; }
        };
        return button;
    }
}
