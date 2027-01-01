using MultiTunnelDL.Core;

internal sealed class ArchiveWindow : Form
{
    public ArchiveWindow(Engine engine, string? source, bool inline = false)
    {
        ServicesWindow.Style(this, source is null ? I18n.Get("Archive settings", "e2972a3d6028") : I18n.Get("Unpacking the archive", "a59c27b8f54b"), new Size(740, source is null ? 765 : 723));
        var options = engine.ArchiveOptions();
        var rows = ServicesWindow.Grid(this, inline ? 17 : 16);
        rows.ColumnStyles[0].Width = 238;
        rows.RowStyles[10].Height = 83;
        if (source is null) rows.RowStyles[14].Height = 66;
        var folder = MainWindow.Editor(options.Folder ?? "");
        var fallback = source is null ? engine.GetSettings().Folder : Path.GetDirectoryName(source)!;
        folder.PlaceholderText = source is null ? I18n.Get("Download folder", "3eb908627d17") : fallback;
        var destination = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new(0) };
        destination.ColumnStyles.Add(new(SizeType.Percent, 100));
        destination.ColumnStyles.Add(new(SizeType.Absolute, 104));
        var browse = MainWindow.Button(I18n.Get("Choose …", "ac5a663a2010"));
        destination.Controls.Add(folder, 0, 0);
        destination.Controls.Add(browse, 1, 0);
        browse.Click += (_, _) =>
        {
            using var picker = new FolderBrowserDialog { SelectedPath = string.IsNullOrWhiteSpace(folder.Text)
                ? fallback : folder.Text };
            if (picker.ShowDialog(this) == DialogResult.OK) folder.Text = picker.SelectedPath;
        };
        var subfolder = Check(I18n.Get("Create subfolders", "7d73b778c948"), options.Subfolder);
        var pattern = MainWindow.Editor(options.SubfolderPattern);
        pattern.PlaceholderText = "{archive} or {date}";
        var files = Number(options.MinimumFiles);
        var folders = Number(options.MinimumFolders);
        var items = Number(options.MinimumItems);
        var conflict = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        conflict.Items.AddRange([I18n.Get("Stops", "67c37ff20e11"), I18n.Get("Skip the line", "8e463fdd540e"), I18n.Get("Rename", "83e07ed1f359"), I18n.Get("Overriding", "2ce55d9df162")]);
        conflict.SelectedIndex = Math.Clamp((int)options.OnConflict, 0, 3);
        var preserve = Check(I18n.Get("Take over archive timestamps", "a75491afe14d"), options.PreserveTime);
        var size = Number((int)Math.Clamp(options.MaxBytes / 1048576, 1, 1048576), 1048576, 1);
        var exclusions = MainWindow.Editor(string.Join(Environment.NewLine, options.Excludes ?? []));
        exclusions.Multiline = true;
        exclusions.ScrollBars = ScrollBars.Vertical;
        exclusions.MinimumSize = new(0, 77);
        var message = MainWindow.MakeLabel("", Color.Silver);
        message.AutoEllipsis = true;
        var password = MainWindow.Editor("");
        password.UseSystemPasswordChar = true;
        password.PlaceholderText = I18n.Get("Optional password for this archive", "38ebbe6c3a0c");
        var usePasswords = Check(source is null ? I18n.Get("Use in automatic mode", "bca16248ce19") : I18n.Get("Use for this archive", "c6c620beee98"),
            source is null && engine.UseSavedArchivePasswords());
        usePasswords.Enabled = source is null || engine.ArchivePasswords().Length > 0;
        var configurePasswords = MainWindow.Button(I18n.Get("Managing the Password List …", "2b13da551eb6"));
        configurePasswords.Click += (_, _) =>
        {
            if(MainWindow.OpenSection(this,I18n.Get("Archive passwords", "0f0a83c8d79a")))return;
            using var dialog = new ArchivePasswordsWindow(engine);
            dialog.ShowDialog(this);
            usePasswords.Enabled = source is null || engine.ArchivePasswords().Length > 0;
            if (!usePasswords.Enabled) usePasswords.Checked = false;
        };
        configurePasswords.Visible = !inline;

        var automatic = Check(I18n.Get("Archives are automatically unpacked", "ddf7deb72a58"), engine.AutomaticZipExtraction());
        var automation = engine.ArchiveAutomation();
        var formats = Check(I18n.Get("Unpacking individual RAR, 7z and TAR archives", "120e17711ae8"), automation.AdditionalFormats);
        var volumes = Check(I18n.Get("Unpacking of shared zip archives (.z01 ... .zip)", "a251d85071e2"), automation.SplitZip);
        var nested = Check(I18n.Get("Inner ZIP files unpack a layer deep", "b4d5c64a66f1"), options.ExtractNestedZip);
        if (source is null) ServicesWindow.Row(rows, I18n.Get("Automatic unpacking", "ab8597828ac6"), automatic, 0);
        else ServicesWindow.Row(rows, "Archive", MainWindow.MakeLabel(Path.GetFileName(source), ForeColor), 0);
        ServicesWindow.Row(rows, I18n.Get("Unpacking after", "9225d87686f9"), destination, 1);
        ServicesWindow.Row(rows, I18n.Get("Subfolders", "aca944319a96"), subfolder, 2);
        ServicesWindow.Row(rows, I18n.Get("Subfolder name", "564b058c5077"), pattern, 3);
        ServicesWindow.Row(rows, I18n.Get("At least files", "97f91b01fcef"), files, 4);
        ServicesWindow.Row(rows, I18n.Get("At least folders", "000cfcc957ff"), folders, 5);
        ServicesWindow.Row(rows, I18n.Get("Total at least entries", "d21cece261fe"), items, 6);
        ServicesWindow.Row(rows, I18n.Get("If the file already exists", "7f5b7345d9a0"), conflict, 7);
        ServicesWindow.Row(rows, "Dateidatum", preserve, 8);
        ServicesWindow.Row(rows, I18n.Get("Unpacking limit in MiB", "b0d46b712b58"), size, 9);
        ServicesWindow.Row(rows, I18n.Get("Regex exclusions, one per line", "0493485250b1"), exclusions, 10);
        if (source is null) ServicesWindow.Row(rows, I18n.Get("Conflict in Automatic", "3d0244c49d06"), MainWindow.MakeLabel(I18n.Get("Overwriting stops at the automatic.", "f83da5a08555"), Color.Silver), 11);
        else ServicesWindow.Row(rows, I18n.Get("Archive password", "ea60ac36e906"), password, 11);
        var passwordActions = MainWindow.Toolbar();
        passwordActions.Controls.Add(usePasswords);
        passwordActions.Controls.Add(configurePasswords);
        ServicesWindow.Row(rows, I18n.Get("Password list", "dc9606220751"), passwordActions, 12);
        ServicesWindow.Row(rows, I18n.Get("Nested zip archives", "b50b6163e06d"), nested, 13);
        if (source is null)
        {
            var variants = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
            variants.Controls.AddRange([formats, volumes]);
            ServicesWindow.Row(rows, I18n.Get("Other formats", "462bd5ec2a51"), variants, 14);
        }
        else ServicesWindow.Row(rows, "Status", message, 14);

        var actions = MainWindow.Toolbar();
        var extract = MainWindow.Button(source is null ? I18n.Get("Save", "f6b2ff39f540") : I18n.Get("Unpacking", "0a22b0906b9a"), true);
        var preview = MainWindow.Button(I18n.Get("Preview …", "f8a45e75bd3e"));
        var cancel = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        actions.Controls.AddRange([extract, preview, cancel]);
        preview.Visible = source is not null;
        cancel.Visible = !inline;
        rows.Controls.Add(actions, 1, 15);
        if (inline) ServicesWindow.Row(rows, "Status", message, 16);
        CancellationTokenSource? running = null;
        string? reviewedRevision = null;
        cancel.Click += (_, _) => { if (running is null) Close(); else running.Cancel(); };
        FormClosing += (_, change) =>
        {
            if (running is null) return;
            change.Cancel = true;
            running.Cancel();
        };
        extract.Click += async (_, _) => await RunArchive(previewOnly: false);
        preview.Click += async (_, _) => await RunArchive(previewOnly: true);
        subfolder.CheckedChanged += (_, _) => UpdateSubfolder();
        UpdateSubfolder();

        async Task RunArchive(bool previewOnly)
        {
            var selected = new ArchiveExtractOptions(string.IsNullOrWhiteSpace(folder.Text) ? null : folder.Text.Trim(),
                subfolder.Checked, pattern.Text.Trim(), (int)files.Value, (int)folders.Value, (int)items.Value, preserve.Checked,
                (ArchiveConflict)conflict.SelectedIndex, exclusions.Lines, (long)size.Value * 1048576) { ExtractNestedZip = nested.Checked };
            if (source is null)
            {
                try
                {
                    engine.SaveArchiveOptions(selected, automatic.Checked, usePasswords.Checked, formats.Checked, volumes.Checked);
                    if (inline) message.Text = I18n.Get("Archive settings are stored.", "338ee6f15d30");
                    else Close();
                }
                catch (Exception error)
                {
                    if (inline) message.Text = I18n.Display(error.Message);
                    else MessageBox.Show(this, I18n.Display(error.Message), I18n.Get("Archive settings", "e2972a3d6028"));
                }
                return;
            }

            using var work = new CancellationTokenSource();
            running = work;
            extract.Enabled = preview.Enabled = false;
            cancel.Text = I18n.Get("Cancel", "f7ff1178af20");
            message.Text = I18n.Get("Archive is checked …", "de4f0074884b");
            try
            {
                string? enteredPassword = string.IsNullOrEmpty(password.Text) ? null : password.Text;
                string[]? saved = usePasswords.Checked ? engine.ArchivePasswords() : null;
                if (previewOnly || selected.OnConflict == ArchiveConflict.Replace)
                {
                    var plan = await ReadPage(0, previewOnly ? null : reviewedRevision, work.Token);
                    reviewedRevision = plan.Revision;
                    message.Text = $"{plan.Files:N0} {I18n.Get("Files ·", "ecc4b8a1c48d")} {plan.Conflicts:N0} {I18n.Get("Conflicts of objectives", "bd5fe403464f")}";
                    if (previewOnly || !plan.CanExtract)
                    {
                        ShowPreview(this, plan, (offset, ct) => ReadPage(offset, plan.Revision, ct));
                        return;
                    }
                    if (plan.Conflicts > 0 && MessageBox.Show(this,
                        $"{plan.Conflicts:N0} {I18n.Get("existing files in", "bf749e5cc7de")}{Environment.NewLine}{plan.Destination}{Environment.NewLine}Overwrite?",
                        "Confirm override", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                }
                var progress = new Progress<(int Files, long Bytes)>(value =>
                {
                    if (running == work && !IsDisposed) message.Text = $"{value.Files} {I18n.Get("Files ·", "ecc4b8a1c48d")} {DownloadIntakeWindow.FormatSize(value.Bytes)}";
                });
                var revision = reviewedRevision;
                var result = await engine.ExtractReviewedArchive(source, selected, revision,
                    work.Token, enteredPassword, saved, progress);
                reviewedRevision = null;
                password.Clear();
                engine.SaveArchiveOptions(selected);
                message.Text = $"{result.Files} {I18n.Get("Files ·", "ecc4b8a1c48d")} {result.Skipped} {I18n.Get("skipped ·", "f131cd8a8735")} {result.Excluded} ausgeschlossen";
                MessageBox.Show(this, $"{message.Text}{Environment.NewLine}{result.Folder}", "Archive unpacked");

                Task<ArchiveExtractionPreview> ReadPage(int offset, string? revision, CancellationToken token) =>
                    Task.Run(() => ArchiveExtraction.Preview(source, selected, token, offset: offset,
                        password: enteredPassword, savedPasswords: saved, expectedRevision: revision), token);
            }
            catch (ArchivePreviewChangedException error)
            {
                message.Text = I18n.Get("Update Archive Preview.", "1a358344e1eb");
                MessageBox.Show(this, I18n.Display(error.Message), "Archivvorschau", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (OperationCanceledException)
            {
                message.Text = previewOnly ? I18n.Get("Preview aborted.", "118617efc696") : I18n.Get("Files that have already been unpacked are in the destination folder.", "bc924a01ebb2");
            }
            catch (Exception error)
            {
                message.Text = previewOnly ? I18n.Get("Preview failed.", "630c4d9e113a") : I18n.Get("Unpacking was interrupted.", "56dc4fe9cc20");
                MessageBox.Show(this, I18n.Display(error.Message), previewOnly ? "Archivvorschau" : I18n.Get("Unpacking the archive", "a59c27b8f54b"),
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                running = null;
                extract.Enabled = preview.Enabled = true;
                cancel.Text = I18n.Get("Close", "b808f6e97075");
            }
        }

        void UpdateSubfolder()
        {
            pattern.Enabled = files.Enabled = folders.Enabled = items.Enabled = subfolder.Checked;
        }
    }

    private static void ShowPreview(IWin32Window owner, ArchiveExtractionPreview plan,
        Func<int, CancellationToken, Task<ArchiveExtractionPreview>> readPage)
    {
        using var dialog = new Form();
        using var lifetime = new CancellationTokenSource();
        ServicesWindow.Style(dialog, "Archivvorschau", new Size(930, 520));
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(12), ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new(SizeType.Absolute, 78));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.Absolute, 43));
        dialog.Controls.Add(layout);
        var summary = MainWindow.MakeLabel("", dialog.ForeColor);
        summary.AutoSize = false;
        summary.Dock = DockStyle.Fill;
        summary.AutoEllipsis = true;
        layout.Controls.Add(summary, 0, 0);
        var list = new ListView { View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill };
        list.Columns.Add(I18n.Get("Entry", "99b9259f15b1"), 220);
        list.Columns.Add(I18n.Get("Target envisaged", "92e85c920e48"), 455);
        list.Columns.Add(I18n.Get("Action and size", "fa34f267f0c3"), 195);
        layout.Controls.Add(list, 0, 1);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill };
        var previous = MainWindow.Button(I18n.Get("Back", "548611ce58f7"));
        var next = MainWindow.Button(I18n.Get("Next", "1e14bdf34c3b"));
        var close = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        close.DialogResult = DialogResult.OK;
        dialog.AcceptButton = dialog.CancelButton = close;
        actions.Controls.AddRange([previous, next, close]);
        layout.Controls.Add(actions, 0, 2);
        previous.Click += async (_, _) => await Navigate(Math.Max(0, plan.Offset - 100));
        next.Click += async (_, _) => { if (plan.NextOffset is int offset) await Navigate(offset); };
        dialog.FormClosed += (_, _) => lifetime.Cancel();
        Render();
        dialog.ShowDialog(owner);

        async Task Navigate(int offset)
        {
            previous.Enabled = next.Enabled = false;
            try
            {
                plan = await readPage(offset, lifetime.Token);
                if (!lifetime.IsCancellationRequested) Render();
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception error) when (!lifetime.IsCancellationRequested)
            { summary.Text = I18n.Display(error.Message); }
        }

        void Render()
        {
            var range = plan.Entries.Length == 0 ? "0" : $"{plan.Offset + 1:N0}–{plan.Offset + plan.Entries.Length:N0}";
            summary.Text = $"{plan.Destination}{Environment.NewLine}{plan.Files:N0} Files · {plan.Folders:N0} Folders · " +
                $"{DownloadIntakeWindow.FormatSize(plan.BytesToWrite)} to write · {plan.Conflicts:N0} Conflicts · " +
                $"{plan.Blocked:N0} blocked · {plan.Excluded:N0} ausgeschlossen{Environment.NewLine}" +
                $"{range} von {plan.TotalEntries:N0} Entries" + (plan.FitsFreeSpace ? "" : (" " + I18n.Get("· Too little storage space", "7233101a0207"))) +
                (plan.Volumes.Length > 1 ? $" · {plan.Volumes.Length:N0} Archivteile" : "");
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach (var entry in plan.Entries)
                {
                    var action = entry.Action switch
                    {
                        "keep" => I18n.Get("Take over the folder", "fe3a16defaf3"), "skip" => I18n.Get("Skip the line", "8e463fdd540e"), "rename" => I18n.Get("Rename", "83e07ed1f359"),
                        "replace" => I18n.Get("Overriding", "2ce55d9df162"), "verify" => I18n.Get("Check existing file", "a75ca4d9e8bc"), "blocked" => I18n.Get("Target blocked", "91d15e0ec0de"),
                        _ => entry.Folder ? I18n.Get("Create a folder", "05d80097b340") : I18n.Get("Unpacking", "0a22b0906b9a")
                    };
                    if (!entry.Folder) action += " · " + DownloadIntakeWindow.FormatSize(entry.Bytes);
                    list.Items.Add(new ListViewItem([entry.Entry, entry.OutputTarget ?? entry.Target, action]));
                }
            }
            finally { list.EndUpdate(); }
            previous.Enabled = plan.Offset > 0;
            next.Enabled = plan.NextOffset is not null;
        }
    }

    private static NumericUpDown Number(int value, int maximum = 50000, int minimum = 0) => new()
    {
        Minimum = minimum, Maximum = maximum, Value = Math.Clamp(value, minimum, maximum), Width = 120
    };

    private static CheckBox Check(string title, bool value) => new() { Text = title, Checked = value, AutoSize = true };
}
