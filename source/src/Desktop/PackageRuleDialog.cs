using MultiTunnelDL.Core;

internal sealed class PackageRuleDialog : Form
{
    public PackageRule? Rule { get; private set; }

    public PackageRuleDialog(Engine engine, PackageRule? original)
    {
        ServicesWindow.Style(this, I18n.Get("Processing the package rule", "8e4739d5696a"), new Size(735, 615));
        var action = original?.Apply ?? new();
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(12), RowCount = 4, ColumnCount = 1 };
        root.RowStyles.Add(new(SizeType.Absolute, 92));
        root.RowStyles.Add(new(SizeType.Percent, 100));
        root.RowStyles.Add(new(SizeType.Absolute, 30));
        root.RowStyles.Add(new(SizeType.Absolute, 46));
        Controls.Add(root);
        var common = Fields(2);
        root.Controls.Add(common, 0, 0);
        var name = MainWindow.Editor(original?.Name ?? "");
        Row(common, 0, I18n.Get("Rule name", "b9ea09f6218a"), name);
        var switches = MainWindow.Toolbar();
        var enabled = Toggle("Active", original?.Enabled ?? true);
        var more = Toggle(I18n.Get("Checking for other rules", "fef8ba846d48"), original?.ContinueMatching ?? false);
        switches.Controls.AddRange([enabled, more]);
        Row(common, 1, I18n.Get("Processing", "8a23436be0ec"), switches);
        var tabs = new TabControl { Dock = DockStyle.Fill };
        root.Controls.Add(tabs, 0, 1);
        var conditions = Tab(I18n.Get("Conditions", "8c667eeed937"), 12);
        var host = Field(conditions, 0, I18n.Get("Host or domain", "68c677c42ee8"), original?.HostSuffix, "example.org");
        var extension = Field(conditions, 1, I18n.Get("File content", "078167d6c796"), original?.Extension, ".zip");
        var source = Field(conditions, 2, I18n.Get("Address containing:", "aa030f75e9cf"), original?.SourceContains);
        var file = Field(conditions, 3, I18n.Get("File name contains", "6e0d7c39e74f"), original?.FileNameContains);
        var previousPackage = Field(conditions, 4, I18n.Get("Package name includes", "8d4a378a6205"), original?.PackageContains);
        var minimum = Field(conditions, 5, I18n.Get("At least bytes", "a37fae7f0c2a"), original?.MinimumBytes?.ToString());
        var maximum = Field(conditions, 6, I18n.Get("Not more than bytes", "3ab61c64c64e"), original?.MaximumBytes?.ToString());
        string?[] statuses = [null, "available", "unavailable", "authentication", "password", "unknown"];
        var availability = Combo(conditions, 7, I18n.Get("Checked file status", "792abd7cc8cb"), [I18n.Get("Any", "d0c50fd56cbc"), "Online", "Offline", I18n.Get("Login Required", "f239bbcb864b"), I18n.Get("Password Requirements", "dbfb162e6a40"), "Unknown"],
            Array.IndexOf(statuses, original?.Availability));
        var category = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Dock = DockStyle.Fill };
        category.Items.AddRange(engine.KnownContentCategories());
        category.Text = original?.Category ?? "";
        Row(conditions, 8, I18n.Get("Category", "52f2a87a419c"), category);
        string?[] protocols = [null, "http", "hls", "dash", "ftp", "torrent", "usenet", "nzb", "ed2k", "gnutella", "youtube",
            "torrent-i2p", "ares", "fasttrack"];
        var protocol = Combo(conditions, 9, I18n.Get("Protocol", "9c8cc5cff19d"), [I18n.Get("Any", "d0c50fd56cbc"), "HTTP(S)", "HLS", "DASH", "FTP(S)", "BitTorrent",
            "Usenet", "NZB-Dateiabruf", "eD2k", "Gnutella", "YouTube", "I2P-Torrent", "Ares", "FastTrack"],
            Array.IndexOf(protocols, original?.Protocol));
        var provider = Field(conditions, 10, I18n.Get("Search providers", "26ac2e8ec10a"), original?.SearchProvider, I18n.Get("Name as in the search hit", "01cee2750a42"));
        var requiredTags = Field(conditions, 11, I18n.Get("Tags required", "d7facfe117d8"), string.Join(", ", original?.RequiredTags ?? []), "Kommagetrennt");

        var effects = Tab(I18n.Get("Actions", "5656f92db78d"), 10);
        var package = Field(effects, 0, I18n.Get("Package name", "d85af98f9f0c"), action.Package);
        var folder = Field(effects, 1, I18n.Get("Absolute destination folder", "90811e4792ba"), action.Folder);
        var subfolder = Toggle(I18n.Get("Create package subfolders", "5790ab143bda"), action.PackageFolder);
        Row(effects, 2, I18n.Get("Folder structure", "ab7da4725ea8"), subfolder);
        var pattern = Field(effects, 3, I18n.Get("File name template", "eb80c1919544"), action.NamePattern, "{index}-{name}{ext}");
        var comment = Field(effects, 4, I18n.Get("Comments", "7284227d681d"), action.Comment);
        var priority = Combo(effects, 5, I18n.Get("Priority", "787e02f4cc65"), [I18n.Get("Lowest", "bd03332dcc6c"), I18n.Get("Lower", "123e7da2ebff"), I18n.Get("Low", "ee12538381b9"), I18n.Get("Unchanged", "575e9d10ccd7"), I18n.Get("High", "5f9d45fa2f0b"), I18n.Get("Higher", "98bfa9560cc8"), I18n.Get("Maximum", "b9470ef4b2ff")],
            action.Priority + 3);
        var paused = Toggle(I18n.Get("Take over paused", "42d539f01de5"), action.StartPaused);
        Row(effects, 6, I18n.Get("Queue", "f0e0c64b1eaa"), paused);
        var limits = MainWindow.Toolbar();
        var speed = MainWindow.Editor(action.DownloadLimitKiB?.ToString() ?? "");
        speed.Dock = DockStyle.None;
        speed.Width = 155;
        speed.PlaceholderText = I18n.Get("KiB/s per order", "aed2c7b1a8ba");
        var height = MainWindow.Editor(action.HlsMaximumHeight?.ToString() ?? "");
        height.Dock = DockStyle.None;
        height.Width = 145;
        height.PlaceholderText = I18n.Get("HLS/DASH resolution", "d13c7da85fa9");
        limits.Controls.AddRange([speed, height]);
        Row(effects, 7, I18n.Get("Limit / Media resolution", "69098c3a8e55"), limits);
        string?[] policies = [null, "rename", "ask", "skip"];
        var collision = Combo(effects, 8, I18n.Get("For the same file name", "6d69e586b36d"), [I18n.Get("Unchanged", "575e9d10ccd7"), I18n.Get("Rename", "83e07ed1f359"), I18n.Get("Demands", "77684c335bf8"), I18n.Get("Skip the line", "8e463fdd540e")],
            Array.IndexOf(policies, action.DestinationPolicy));
        var date = ServicesWindow.StartTime(action.NotBefore);
        Row(effects, 9, I18n.Get("Early start", "881f8ff4ec4d"), date);

        var postProcessing = Tab(I18n.Get("Post-processing", "d44362a9b12c"), 5);
        var archive = Override(0, I18n.Get("Automatically unpacking", "0f7681e4a936"), action.AutoExtractZip);
        var formats = Override(1, I18n.Get("Additional archive formats", "be360b378086"), action.AutoExtractAdditionalFormats);
        var splitZip = Override(2, I18n.Get("Classic ZIP Volumes", "b109e6c0a4e2"), action.AutoExtractSplitZip);
        var target = Field(postProcessing, 3, I18n.Get("Absolute unpacking objective", "8fe5c61ad504"), action.ArchiveFolder, I18n.Get("Empty = Accept default", "ee966dfdd520"));
        var repair = Override(4, I18n.Get("PAR2 for Usenet", "8bde9c733ca3"), action.UsenetPar2Repair);

        var status = MainWindow.MakeLabel("", Color.Silver);
        root.Controls.Add(status, 0, 2);
        var buttons = MainWindow.Toolbar(FlowDirection.RightToLeft);
        var save = MainWindow.Button(I18n.Get("Apply", "936378b371b9"), true);
        var cancel = MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;
        buttons.Controls.AddRange([save, cancel]);
        root.Controls.Add(buttons, 0, 3);
        save.Click += (_, _) =>
        {
            try
            {
                var next = new PackageRule(name.Text, host.Text, extension.Text, source.Text,
                    new(package.Text, folder.Text, subfolder.Checked, pattern.Text, comment.Text,
                        priority.SelectedIndex - 3, paused.Checked, ReadOverride(archive),
                        HlsMaximumHeight: Number(height), DownloadLimitKiB: Number(speed), DestinationPolicy: policies[collision.SelectedIndex],
                        NotBefore: ServicesWindow.ReadStartTime(date), HttpConnections: action.HttpConnections)
                    {
                        UsenetPar2Repair = ReadOverride(repair), AutoExtractAdditionalFormats = ReadOverride(formats),
                        AutoExtractSplitZip = ReadOverride(splitZip), ArchiveFolder = target.Text
                    }, enabled.Checked, file.Text, previousPackage.Text,
                    Long(minimum), Long(maximum), statuses[availability.SelectedIndex], more.Checked)
                {
                    Category = category.Text,
                    Protocol = protocols[protocol.SelectedIndex],
                    SearchProvider = provider.Text,
                    RequiredTags = ContentClassificationEditor.ReadTags(requiredTags)
                };
                Rule = engine.ValidatePackageRules([next]).Single();
                DialogResult = DialogResult.OK;
            }
            catch (Exception error) when (error is FormatException or ArgumentException or IOException or OverflowException)
            { status.Text = I18n.Display(error.Message); }
        };

        ComboBox Override(int row, string label, bool? value) => Combo(postProcessing, row, label,
            [I18n.Get("Adopt the specification", "f5e468fd474a"), "An", I18n.Get("Off", "f0ce94502ed9")], value switch { true => 1, false => 2, _ => 0 });

        static bool? ReadOverride(ComboBox field) => field.SelectedIndex switch { 1 => true, 2 => false, _ => null };

        TableLayoutPanel Tab(string label, int rows)
        {
            var page = new TabPage(label) { BackColor = BackColor, ForeColor = ForeColor, AutoScroll = true };
            tabs.TabPages.Add(page);
            var fields = Fields(rows);
            fields.Dock = DockStyle.Top;
            fields.Height = rows * 34 + 12;
            page.Controls.Add(fields);
            return fields;
        }

        static int? Number(TextBox field)
        {
            var number = Long(field);
            return number is null ? null : checked((int)number.Value);
        }

        static long? Long(TextBox field) => string.IsNullOrWhiteSpace(field.Text) ? null :
            long.TryParse(field.Text, out var number) ? number : throw new FormatException("Size, limit and resolution require whole numbers.");
    }

    private static TableLayoutPanel Fields(int rows)
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(8), ColumnCount = 2, RowCount = rows };
        panel.ColumnStyles.Add(new(SizeType.Absolute, 196));
        panel.ColumnStyles.Add(new(SizeType.Percent, 100));
        for (int index = 0; index < rows; index++) panel.RowStyles.Add(new(SizeType.Absolute, 34));
        return panel;
    }

    private static void Row(TableLayoutPanel panel, int row, string label, Control field) => ServicesWindow.Row(panel, label, field, row);

    private static TextBox Field(TableLayoutPanel panel, int row, string label, string? value, string hint = "")
    {
        var field = MainWindow.Editor(value ?? "");
        field.PlaceholderText = hint;
        Row(panel, row, label, field);
        return field;
    }

    private static ComboBox Combo(TableLayoutPanel panel, int row, string label, string[] values, int selected)
    {
        var field = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        field.Items.AddRange(values);
        field.SelectedIndex = Math.Max(0, selected);
        Row(panel, row, label, field);
        return field;
    }

    private static CheckBox Toggle(string caption, bool value) => new() { Text = caption, Checked = value, AutoSize = true };
}
