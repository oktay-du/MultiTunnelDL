using MultiTunnelDL.Core;

internal sealed class SettingsWindow : Form
{
    private sealed record RelayChoice(string Id, string Name);

    public SettingsWindow(Settings settings, ProfileView[] profiles, Func<Settings, object> save, bool vpnToolsOnly = false)
    {
        Text = I18n.Get("MultiTunnelDL · Settings", "279367e49250");
        ClientSize = new(760, 750);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = MaximizeBox = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ShowInTaskbar = false;
        BackColor = DesktopAppearance.Current.Surface;
        ForeColor = DesktopAppearance.Current.Text;
        Font = new("Segoe UI", 10);

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Padding = new(16), RowCount = 18 };
        grid.ColumnStyles.Add(new(SizeType.Absolute, 213));
        grid.ColumnStyles.Add(new(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new(SizeType.Absolute, 105));
        for (int index = 0; index < 13; index++) grid.RowStyles.Add(new(SizeType.Absolute, 38));
        grid.RowStyles.Add(new(SizeType.Absolute, 30));
        grid.RowStyles.Add(new(SizeType.Percent, 50));
        grid.RowStyles.Add(new(SizeType.Absolute, 30));
        grid.RowStyles.Add(new(SizeType.Percent, 50));
        grid.RowStyles.Add(new(SizeType.Absolute, 48));
        Controls.Add(grid);

        var folder = MainWindow.Editor(settings.Folder);
        var parallel = Number(settings.Parallel);
        var limit = Number(settings.PerHost);
        var protection = MainWindow.MakeLabel(I18n.Get("Network Diagnosis Routing Protection", "03d3c14d058e"), ForeColor);
        var probe = MainWindow.Editor(settings.ProbeUrl);
        var core = MainWindow.Editor(settings.CorePath);
        var xray = MainWindow.Editor(settings.XrayPath);
        var toolsFolder = MainWindow.Editor(settings.ProtocolToolsPath);
        var slow = new NumericUpDown { Maximum = 100000, Value = Math.Clamp(settings.SlowKiB, 0, 100000), Width = 115, Anchor = AnchorStyles.Left,
            AccessibleName = I18n.Get("Lower limit in KiB/s, zero switches off automatic change", "29063a76678c") };
        bool wasStartup = !OfflineTestGuard.IsSealed && Engine.StartsWithWindows();
        var startup = new CheckBox { Text = I18n.Get("Start MultiTunnelDL on Windows Sign-Up", "48dd6756c38a"), Checked = wasStartup, AutoSize = true };
        startup.Enabled=LocalUsers.Standard;
        var dnsAddress = MainWindow.Editor(settings.TunnelDnsAddress);
        var dnsName = MainWindow.Editor(settings.TunnelDnsName);
        dnsName.PlaceholderText = "TLS-Servername (optional)";
        var dns = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new(0) };
        dns.ColumnStyles.Add(new(SizeType.Percent, 40));
        dns.ColumnStyles.Add(new(SizeType.Percent, 60));
        dns.Controls.Add(dnsAddress, 0, 0);
        dns.Controls.Add(dnsName, 1, 0);
        var relay = new ComboBox
        {
            Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList,
            BindingContext = new(), DisplayMember = nameof(RelayChoice.Name), ValueMember = nameof(RelayChoice.Id),
            DataSource = new[] { new RelayChoice("", I18n.Get("None", "c975d12b6802")) }.Concat(profiles
                .Where(profile => profile.Type.Contains('/') || profile.Type is "https" or "http" or "socks5")
                .Select(profile => new RelayChoice(profile.Id, profile.Name))).ToArray()
        };
        relay.SelectedValue = settings.RelayProfile;
        if (relay.SelectedIndex < 0) relay.SelectedIndex = 0;
        var domains = MainWindow.Editor(string.Join(Environment.NewLine, settings.HostLimits.Select(pair => $"{pair.Key}={pair.Value}")), true);
        var endpoints = MainWindow.Editor(string.Join(Environment.NewLine, settings.EndpointAddresses.Select(pair => $"{pair.Key}={pair.Value}")), true);
        var logging = RouteUsageWindow.LoggingPicker(includeDefault: false, settings.RouteLogging);

        AddRow(0, I18n.Get("Download folder", "16914e774c42"), folder);
        AddRow(1, I18n.Get("Total downloads", "c0ffceba607b"), parallel);
        AddRow(2, I18n.Get("Per host and connection", "11ced5e6e9ef"), limit);
        AddRow(3, "Verbindungsfreigaben", protection);
        AddRow(4, I18n.Get("Check address", "ca5575e0d13a"), probe);
        AddRow(5, "sing-box.exe (optional)", core);
        AddRow(6, "xray.exe (optional)", xray);
        AddRow(7, I18n.Get("Protocol tool folder", "da44f84fdb75"), toolsFolder);
        AddRow(8, I18n.Get("Relay for public proxies", "2b4327388ff1"), relay);
        AddRow(9, "Mindesttempo in KiB/s", slow);
        AddRow(10, "Windows-Autostart", startup);
        AddRow(11, I18n.Get("DoH in the VPN Tunnel", "74400932e125"), dns);
        AddRow(12, I18n.Get("VPN protocol (24 hours)", "3410a733f575"), logging);
        var rulesLabel = MainWindow.MakeLabel(I18n.Get("Host rules · domain=limit", "afed2b829fc0"), ForeColor);
        rulesLabel.Anchor = AnchorStyles.Left;
        grid.Controls.Add(rulesLabel, 0, 13);
        grid.Controls.Add(domains, 0, 14);
        grid.SetColumnSpan(domains, 3);
        var endpointLabel = MainWindow.MakeLabel(I18n.Get("Tunnel endpoints without system DNS · server.example=IP", "01327240e050"), ForeColor);
        endpointLabel.Anchor = AnchorStyles.Left;
        grid.Controls.Add(endpointLabel, 0, 15);
        grid.SetColumnSpan(endpointLabel, 3);
        grid.Controls.Add(endpoints, 0, 16);
        grid.SetColumnSpan(endpoints, 3);

        var browseFolder = MainWindow.Button(I18n.Get("Choose …", "ac5a663a2010"));
        browseFolder.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { SelectedPath = folder.Text };
            if (dialog.ShowDialog(this) == DialogResult.OK) folder.Text = dialog.SelectedPath;
        };
        grid.Controls.Add(browseFolder, 2, 0);
        var browseCore = MainWindow.Button(I18n.Get("Choose …", "ac5a663a2010"));
        browseCore.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Filter = "sing-box.exe|sing-box.exe|Programme|*.exe" };
            if (dialog.ShowDialog(this) == DialogResult.OK) core.Text = dialog.FileName;
        };
        grid.Controls.Add(browseCore, 2, 5);
        var browseXray = MainWindow.Button(I18n.Get("Choose …", "ac5a663a2010"));
        browseXray.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Filter = "xray.exe|xray.exe|Programme|*.exe" };
            if (dialog.ShowDialog(this) == DialogResult.OK) xray.Text = dialog.FileName;
        };
        grid.Controls.Add(browseXray, 2, 6);
        var browseTools = MainWindow.Button(I18n.Get("Choose …", "ac5a663a2010"));
        browseTools.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { SelectedPath = toolsFolder.Text };
            if (dialog.ShowDialog(this) == DialogResult.OK) toolsFolder.Text = dialog.SelectedPath;
        };
        grid.Controls.Add(browseTools, 2, 7);

        var actions = MainWindow.Toolbar(FlowDirection.RightToLeft);
        var apply = MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"), primary: true);
        var cancel = MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        cancel.DialogResult = DialogResult.Cancel;
        actions.Controls.AddRange([apply, cancel]);
        grid.Controls.Add(actions, 0, 17);
        grid.SetColumnSpan(actions, 3);
        if (vpnToolsOnly)
        {
            foreach (var row in new[] { 0, 1, 2, 3, 8, 9, 10, 13, 14 })
            {
                grid.RowStyles[row].SizeType = SizeType.Absolute;
                grid.RowStyles[row].Height = 0;
                foreach (var control in grid.Controls.Cast<Control>().Where(control => grid.GetRow(control) == row).ToArray())
                {
                    grid.Controls.Remove(control);
                    Disposed += (_, _) => control.Dispose();
                }
            }
            cancel.Visible = false;
            ClientSize = new(760, 500);
        }
        else CancelButton = cancel;
        AcceptButton = apply;
        apply.Click += (_, _) =>
        {
            try
            {
                Dictionary<string, int> overrides = new(StringComparer.OrdinalIgnoreCase);
                foreach (var line in domains.Lines.Where(line => !string.IsNullOrWhiteSpace(line)))
                {
                    var pair = line.Split('=', 2, StringSplitOptions.TrimEntries);
                    if (pair.Length != 2 || !int.TryParse(pair[1], out var number))
                        throw new FormatException(I18n.Get("Enter host rules in the format domain=limit.", "fb0f5080a7e6"));
                    var domain = Uri.CheckHostName(pair[0]) == UriHostNameType.Dns
                        ? new System.Globalization.IdnMapping().GetAscii(pair[0]) : pair[0];
                    overrides[domain] = number;
                }
                settings.Folder = folder.Text.Trim();
                settings.Parallel = (int)parallel.Value;
                settings.PerHost = (int)limit.Value;
                settings.ProbeUrl = probe.Text.Trim();
                settings.CorePath = core.Text.Trim();
                settings.XrayPath = xray.Text.Trim();
                settings.ProtocolToolsPath = toolsFolder.Text.Trim();
                settings.RelayProfile = (relay.SelectedItem as RelayChoice)?.Id ?? "";
                settings.HostLimits = overrides;
                settings.SlowKiB = (int)slow.Value;
                settings.TunnelDnsAddress = dnsAddress.Text.Trim();
                settings.TunnelDnsName = dnsName.Text.Trim();
                settings.RouteLogging = (string)logging.SelectedValue!;
                Dictionary<string, string> addresses = new(StringComparer.OrdinalIgnoreCase);
                foreach (var line in endpoints.Lines.Where(line => !string.IsNullOrWhiteSpace(line)))
                {
                    var pair = line.Split('=', 2, StringSplitOptions.TrimEntries);
                    if (pair.Length != 2 || !System.Net.IPAddress.TryParse(pair[1], out _))
                        throw new FormatException(I18n.Get("Provide tunnel endpoints in the format server.example=IP address.", "457ff9c21925"));
                    addresses[new System.Globalization.IdnMapping().GetAscii(pair[0])] = pair[1];
                }
                settings.EndpointAddresses = addresses;
                save(settings);
                if (!vpnToolsOnly && startup.Checked != wasStartup)
                {
                    Engine.SetWindowsStartup(Application.ExecutablePath, startup.Checked);
                    wasStartup = startup.Checked;
                }
                if (TopLevel) DialogResult = DialogResult.OK;
                else MessageBox.Show(this, I18n.Get("Settings stored.", "9d2cc2b5ade8"), Text);
            }
            catch (Exception error)
            {
                MessageBox.Show(this, I18n.Display(error.Message), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };

        void AddRow(int index, string title, Control input)
        {
            var label = MainWindow.MakeLabel(title, ForeColor);
            label.Anchor = AnchorStyles.Left;
            grid.Controls.Add(label, 0, index);
            input.Margin = new(0, 4, 10, 4);
            grid.Controls.Add(input, 1, index);
        }
    }

    private static NumericUpDown Number(int value) => new()
    {
        Value = value, Minimum = 1, Maximum = 32, Width = 100, Anchor = AnchorStyles.Left,
        ForeColor = DesktopAppearance.Current.Text, BackColor = DesktopAppearance.Current.Raised
    };
}
