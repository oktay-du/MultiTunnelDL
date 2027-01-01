using MultiTunnelDL.Core;

internal sealed class PackageOptionsWindow : Form
{
    internal DownloadBatchOptions Options { get; private set; }

    internal PackageOptionsWindow(Engine engine, DownloadDraft draft, string? sourceName, DownloadBatchOptions options, string? route)
    {
        Options = options;
        ServicesWindow.Style(this, I18n.Get("Package and storage destination", "0c7ceac320a5"), new Size(780, 720));
        var rows = ServicesWindow.Grid(this, 16);
        var name = MainWindow.Editor(options.Package ?? "");
        var folder = MainWindow.Editor(options.Folder ?? "");
        folder.PlaceholderText = engine.GetSettings().Folder;
        var destination = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new(0) };
        destination.ColumnStyles.Add(new(SizeType.Percent, 100));
        destination.ColumnStyles.Add(new(SizeType.Absolute, 102));
        var browse = MainWindow.Button(I18n.Get("Choose …", "ac5a663a2010"));
        browse.Click += (_, _) =>
        {
            using var picker = new FolderBrowserDialog { SelectedPath = string.IsNullOrWhiteSpace(folder.Text)
                ? engine.GetSettings().Folder : folder.Text };
            if (picker.ShowDialog(this) == DialogResult.OK) folder.Text = picker.SelectedPath;
        };
        destination.Controls.Add(folder, 0, 0);
        destination.Controls.Add(browse, 1, 0);
        var subfolder = new CheckBox { Checked = options.PackageFolder, AutoSize = true, Text = I18n.Get("Create subfolders with package names", "434109b464f9") };
        var pattern = MainWindow.Editor(options.NamePattern ?? "");
        pattern.PlaceholderText = "{index} - {name}{ext}";
        var comment = MainWindow.Editor(options.Comment ?? "");
        var priority = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        priority.Items.AddRange([I18n.Get("Lowest", "bd03332dcc6c"), I18n.Get("Lower", "123e7da2ebff"), I18n.Get("Low", "ee12538381b9"), "Normal", I18n.Get("High", "5f9d45fa2f0b"), I18n.Get("Higher", "98bfa9560cc8"), I18n.Get("Maximum", "b9470ef4b2ff")]);
        priority.SelectedIndex = options.Priority + 3;
        var extraction = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        extraction.Items.AddRange([I18n.Get("Standard setting", "d90c8c453242"), I18n.Get("Automatically unpacking", "0f7681e4a936"), I18n.Get("Keep the Archive", "d83f9f870415")]);
        extraction.SelectedIndex = options.AutoExtractZip switch { true => 1, false => 2, _ => 0 };
        var archiveLine = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new(0) };
        archiveLine.ColumnStyles.Add(new(SizeType.Percent, 100));
        archiveLine.ColumnStyles.Add(new(SizeType.Absolute, 110));
        var advancedArchive = MainWindow.Button("Details …");
        archiveLine.Controls.Add(extraction, 0, 0);
        archiveLine.Controls.Add(advancedArchive, 1, 0);
        var useRules = new CheckBox { Checked = options.UseRules, AutoSize = true, Text = I18n.Get("Applying appropriate package rules", "c0dae4aa28d8") };
        var hls = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        int?[] heights = [null, 0, 2160, 1440, 1080, 720, 480, 360];
        hls.Items.AddRange([I18n.Get("Standard setting", "d90c8c453242"), I18n.Get("Best Available Available", "f9ab2d077c26"), I18n.Get("Up to 2160p", "010a84e3d724"), I18n.Get("Up to 1440p", "06517ff63e26"), I18n.Get("Up to 1080p", "1574beaa9b8f"), I18n.Get("Up to 720p", "162d6e1a06fe"), I18n.Get("Up to 480p", "09305b77f429"), I18n.Get("Up to 360p", "d7dafa7cbff8")]);
        hls.SelectedIndex = Math.Max(0, Array.IndexOf(heights, options.HlsMaximumHeight));
        var limit = MainWindow.Editor(options.DownloadLimitKiB?.ToString() ?? "");
        limit.PlaceholderText = I18n.Get("Empty: Package rule. 0: no additional single limit.", "47277814f0cd");
        var collision = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        string?[] policies = [null, "rename", "ask", "skip"];
        collision.Items.AddRange([I18n.Get("Standard setting", "d90c8c453242"), I18n.Get("Rename", "83e07ed1f359"), I18n.Get("Demands", "77684c335bf8"), I18n.Get("Skip the line", "8e463fdd540e")]);
        collision.SelectedIndex = Math.Max(0, Array.IndexOf(policies, options.DestinationPolicy));
        var notBefore = ServicesWindow.StartTime(options.NotBefore);
        var preview = MainWindow.Editor("",true);
        preview.ReadOnly=true;
        preview.Dock=DockStyle.Top;
        preview.Height=64;
        var state = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
        DesktopAccess.Status(state,"packageStatus","Paketvorschau");
        var apply = MainWindow.Button(I18n.Get("Apply", "936378b371b9"), true);
        ServicesWindow.Row(rows, I18n.Get("Package name", "d85af98f9f0c"), name, 0);
        ServicesWindow.Row(rows, "Zielordner", destination, 1);
        ServicesWindow.Row(rows, I18n.Get("Package folders", "dd957b437175"), subfolder, 2);
        ServicesWindow.Row(rows, I18n.Get("File name template", "eb80c1919544"), pattern, 3);
        ServicesWindow.Row(rows, I18n.Get("Place holders", "71b4052996da"), MainWindow.MakeLabel("{name}   {ext}   {type}   {host}   {index}   {package}", ForeColor), 4);
        ServicesWindow.Row(rows, "Dateinamenvorschau", preview, 5);
        ServicesWindow.Row(rows, I18n.Get("Comments", "7284227d681d"), comment, 6);
        ServicesWindow.Row(rows, I18n.Get("Priority", "787e02f4cc65"), priority, 7);
        ServicesWindow.Row(rows, I18n.Get("Archive after download", "aeb81992a9b1"), archiveLine, 8);
        ServicesWindow.Row(rows, I18n.Get("Package rules", "343c4a036aea"), useRules, 9);
        ServicesWindow.Row(rows, I18n.Get("HLS/DASH resolution", "d13c7da85fa9"), hls, 10);
        ServicesWindow.Row(rows, I18n.Get("Limit per order (KiB/s)", "e3d6fd202f7c"), limit, 11);
        ServicesWindow.Row(rows, I18n.Get("If the goal already exists", "96aadc9f4a88"), collision, 12);
        ServicesWindow.Row(rows, I18n.Get("Early start", "881f8ff4ec4d"), notBefore, 13);
        ServicesWindow.Row(rows,I18n.Get("Test", "ffdca298a34e"),state,14);
        ServicesWindow.Actions(this, rows, apply, 15);
        name.Name="packageName";
        DesktopAccess.Identify(folder,"packageFolder",I18n.Get("Destination folder of the package", "a5f6299c15b5"));
        DesktopAccess.Identify(browse,"packageBrowse",I18n.Get("Select destination folders", "4d95760aa90a"));
        subfolder.Name="packageSubfolder";
        pattern.Name="packagePattern";
        preview.Name="packagePreview";
        comment.Name="packageComment";
        priority.Name="packagePriority";
        DesktopAccess.Identify(extraction,"packageExtraction",I18n.Get("Archive after download", "5420a62d0993"));
        DesktopAccess.Identify(advancedArchive,"packageArchiveMore",I18n.Get("Processing archive details", "2f794b08d1ae"));
        useRules.Name="packageRules";
        hls.Name="packageQuality";
        limit.Name="packageRate";
        collision.Name="packageConflict";
        notBefore.Name="packageTime";
        apply.Name="packageApply";
        ((Button)CancelButton!).Name="packageCancel";
        preview.AccessibleDescription=I18n.Get("The preview may contain a file name, and the status announcement contains only the test result.", "0243e2eaa610");
        OptionFields.Adapt(this,rows,name,pattern,comment,archiveLine,limit);
        Shown+=(_,_)=>name.Focus();
        apply.Click += (_, _) =>
        {
            if (!Preview()) return;
            Options = Read();
            DialogResult = DialogResult.OK;
        };
        advancedArchive.Click += (_, _) => EditArchive();
        name.TextChanged += (_, _) => Preview();
        folder.TextChanged += (_, _) => Preview();
        subfolder.CheckedChanged += (_, _) => Preview();
        pattern.TextChanged += (_, _) => Preview();
        comment.TextChanged += (_, _) => Preview();
        priority.SelectedIndexChanged += (_, _) => Preview();
        useRules.CheckedChanged += (_, _) => Preview();
        limit.TextChanged += (_, _) => Preview();
        extraction.SelectedIndexChanged += (_, _) => Preview();
        hls.SelectedIndexChanged += (_, _) => Preview();
        collision.SelectedIndexChanged += (_, _) => Preview();
        notBefore.ValueChanged += (_, _) => Preview();
        Preview();

        DownloadBatchOptions Read() => options with
        {
            Package = name.Text, Folder = folder.Text, PackageFolder = subfolder.Checked, NamePattern = pattern.Text,
            Comment = comment.Text, Priority = priority.SelectedIndex - 3,
            AutoExtractZip = extraction.SelectedIndex switch { 1 => true, 2 => false, _ => null },
            UseRules = useRules.Checked, HlsMaximumHeight = heights[hls.SelectedIndex],
            DownloadLimitKiB = string.IsNullOrWhiteSpace(limit.Text) ? null :
                int.TryParse(limit.Text, out var value) ? value : throw new FormatException("Enter the limit as a whole number in KiB/s."),
            DestinationPolicy = policies[collision.SelectedIndex], NotBefore = ServicesWindow.ReadStartTime(notBefore)
        };

        void EditArchive()
        {
            using var form = new Form();
            ServicesWindow.Style(form, I18n.Get("Archive post-processing", "1f52f5325790"), new Size(605, 220));
            var fields = ServicesWindow.Grid(form, 4);
            var formats = Override(0, I18n.Get("Additional archive formats", "be360b378086"), options.AutoExtractAdditionalFormats);
            var splitZip = Override(1, I18n.Get("Classic ZIP Volumes", "b109e6c0a4e2"), options.AutoExtractSplitZip);
            var target = MainWindow.Editor(options.ArchiveFolder ?? "");
            target.PlaceholderText = I18n.Get("Take the Absolute Path or Prescription", "96095e9e7b66");
            ServicesWindow.Row(fields, I18n.Get("Unpacking target", "c18342ec877e"), target, 2);
            var save = MainWindow.Button(I18n.Get("Apply", "936378b371b9"), true);
            ServicesWindow.Actions(form, fields, save, 3);
            OptionFields.Adapt(form,fields,formats,target);
            save.Click += (_, _) =>
            {
                var candidate = options with { AutoExtractAdditionalFormats = Value(formats),
                    AutoExtractSplitZip = Value(splitZip), ArchiveFolder = target.Text };
                try { _ = engine.PreviewPackageRule(draft, candidate, route); }
                catch (Exception error) when (error is FormatException or ArgumentException or IOException)
                { MessageBox.Show(form, error.Message, form.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                options = candidate;
                form.DialogResult = DialogResult.OK;
            };
            if (form.ShowDialog(this) == DialogResult.OK) Preview();

            ComboBox Override(int row, string label, bool? value)
            {
                var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
                box.Items.AddRange([I18n.Get("Adopt the specification", "f5e468fd474a"), "An", I18n.Get("Off", "f0ce94502ed9")]);
                box.SelectedIndex = value switch { true => 1, false => 2, _ => 0 };
                ServicesWindow.Row(fields, label, box, row);
                return box;
            }
            static bool? Value(ComboBox field) => field.SelectedIndex switch { 1 => true, 2 => false, _ => null };
        }

        bool Preview()
        {
            try
            {
                var current = Read();
                var match = engine.PreviewPackageRule(draft, current, route);
                preview.Text = engine.PreviewDownloadName(draft, sourceName, current, 1, route) +
                    (match.Rule is string rule ? $" · Rules {rule}" : "");
                state.Text=match.Options.DestinationPolicy switch
                {
                    "skip"=>I18n.Get("For the same goal, the new download is discarded.", "eca50a62acde"),
                    "ask"=>I18n.Get("Ask for the same target before storing.", "958a283d0744"),
                    "rename"=>I18n.Get("Keep both files for the same goal.", "04608f544420"),
                    _=>I18n.Get("If the target is the same, the target applies.", "03e7bcb2c765")
                };
                apply.Enabled = true;
                return true;
            }
            catch (Exception error) when (error is ArgumentException or FormatException or IOException or NotSupportedException)
            {
                preview.Text = I18n.Display(error.Message);
                state.Text=!string.IsNullOrWhiteSpace(limit.Text) && !int.TryParse(limit.Text,out _)
                    ?I18n.Get("Enter limit as a whole number in KiB/s.", "12d31480f01f"):I18n.Get("Check input. The preview shows the reason.", "c83c47aa8ffc");
                apply.Enabled = false;
                return false;
            }
        }
    }
}
