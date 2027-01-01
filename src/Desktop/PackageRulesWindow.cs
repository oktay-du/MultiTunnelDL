using System.Text.Json;
using System.Text.Json.Serialization;
using MultiTunnelDL.Core;

internal sealed class PackageRulesWindow : Form
{
    private static readonly JsonSerializerOptions Json = new(Storage.Json)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public PackageRulesWindow(Engine engine, bool inline = false)
    {
        ServicesWindow.Style(this, I18n.Get("Package rules", "343c4a036aea"), new Size(900, 620));
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new Size(610, 390);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new(16) };
        layout.RowStyles.Add(new(SizeType.Absolute, 52));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.Absolute, 30));
        layout.RowStyles.Add(new(SizeType.Absolute, 76));
        Controls.Add(layout);
        var hint = MainWindow.MakeLabel(I18n.Get("Rules are checked from top to bottom, and each rule can allow for the processing of further rules.", "28ed48386f6b"), Color.Silver);
        layout.Controls.Add(hint, 0, 0);
        var tabs = new TabControl { Dock = DockStyle.Fill };
        if (!inline) layout.Controls.Add(tabs, 0, 1);
        var graphical = new TabPage(I18n.Get("Rules", "582936c918d2")) { BackColor = BackColor, ForeColor = ForeColor };
        var advanced = new TabPage("JSON") { BackColor = BackColor, ForeColor = ForeColor };
        tabs.TabPages.AddRange([graphical, advanced]);
        var graph = Page(graphical);
        var jsonPanel = Page(advanced);
        if (inline)
        {
            var sections = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
            sections.RowStyles.Add(new(SizeType.Percent, 55));
            sections.RowStyles.Add(new(SizeType.AutoSize));
            sections.RowStyles.Add(new(SizeType.Percent, 45));
            sections.Controls.Add(graph, 0, 0);
            sections.Controls.Add(MainWindow.MakeLabel("JSON-Editor", DesktopAppearance.Current.Accent), 0, 1);
            sections.Controls.Add(jsonPanel, 0, 2);
            layout.Controls.Add(sections, 0, 1);
            tabs.Dispose();
        }
        var draft = engine.PackageRules().ToList();
        var list = new ListView { View = View.Details, Dock = DockStyle.Fill, FullRowSelect = true, MultiSelect = false,
            HideSelection = false, BackColor = Color.FromArgb(19, 31, 44), ForeColor = ForeColor };
        list.Columns.Add(I18n.Get("Rules", "4b09cd01cd32"), 240);
        list.Columns.Add("Status", 82);
        list.Columns.Add(I18n.Get("Conditions", "8c667eeed937"), 225);
        list.Columns.Add(I18n.Get("Actions", "5656f92db78d"), 275);
        graph.Controls.Add(list, 0, 0);
        var graphButtons = MainWindow.Toolbar();
        var add = MainWindow.Button(I18n.Get("New rules", "48163d560312"), true);
        var modify = MainWindow.Button(I18n.Get("Edit", "84e45ee73411"));
        var toggle = MainWindow.Button(I18n.Get("Active/off", "d79e3c567c36"));
        var up = MainWindow.Button(I18n.Get("Up", "ed16527abbf5"));
        var down = MainWindow.Button(I18n.Get("Downwards", "54245735eed0"));
        var remove = MainWindow.Button(I18n.Get("Remove", "3828375a2d45"));
        graphButtons.Controls.AddRange([add, modify, toggle, up, down, remove]);
        graph.Controls.Add(graphButtons, 0, 1);

        var editor = MainWindow.Editor(JsonSerializer.Serialize(draft, Json), multiline: true);
        editor.Font = new("Consolas", 10);
        editor.AcceptsTab = true;
        editor.ScrollBars = ScrollBars.Both;
        editor.WordWrap = false;
        jsonPanel.Controls.Add(editor, 0, 0);
        var status = MainWindow.MakeLabel("", Color.Silver);
        layout.Controls.Add(status, 0, 2);
        var actions = MainWindow.Toolbar();
        var testUrl = MainWindow.Editor("");
        testUrl.Dock = DockStyle.None;
        testUrl.Width = 190;
        testUrl.PlaceholderText = I18n.Get("Test address", "b832c937de75");
        testUrl.AccessibleName = I18n.Get("Address for previewing the package rules", "947ef7bd4112");
        var testCategory = MainWindow.Editor("");
        testCategory.Dock = DockStyle.None;
        testCategory.Width = 134;
        testCategory.PlaceholderText = I18n.Get("Category", "52f2a87a419c");
        testCategory.AccessibleName = I18n.Get("Category for previewing the package rules", "960502a619a5");
        var testProvider = MainWindow.Editor("");
        testProvider.Dock = DockStyle.None;
        testProvider.Width = 132;
        testProvider.PlaceholderText = I18n.Get("Search providers", "26ac2e8ec10a");
        testProvider.AccessibleName = I18n.Get("Search providers for previewing the package rules", "40c623c96c95");
        var testTags = MainWindow.Editor("");
        testTags.Dock = DockStyle.None;
        testTags.Width = 156;
        testTags.PlaceholderText = "Tags, kommagetrennt";
        testTags.AccessibleName = I18n.Get("Tags for previewing the package rules", "e61120041001");
        var preview = MainWindow.Button(I18n.Get("Testing rules", "d63604c41df6"));
        var save = MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"), true);
        var cancel = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        cancel.DialogResult = DialogResult.Cancel;
        actions.Controls.AddRange([testUrl, testCategory, testProvider, testTags, preview, save]);
        if (!inline)
        {
            CancelButton = cancel;
            actions.Controls.Add(cancel);
        }
        layout.Controls.Add(actions, 0, 3);
        var jsonButtons = MainWindow.Toolbar();
        var applyJson = MainWindow.Button(I18n.Get("JSON take over", "98de59b7a5b3"), true);
        var export = MainWindow.Button(I18n.Get("Exporting JSON", "259d0572ebac"));
        var import = MainWindow.Button(I18n.Get("Importing JSON", "1df38cc7b8b6"));
        jsonButtons.Controls.AddRange([applyJson, import, export]);
        jsonPanel.Controls.Add(jsonButtons, 0, 1);
        bool jsonEdited = false;
        bool updating = false;
        editor.TextChanged += (_, _) => { if (!updating) jsonEdited = true; };
        applyJson.Click += (_, _) => Safe(ReadJson);
        import.Click += (_, _) => Safe(() =>
        {
            using var picker = new OpenFileDialog { Filter = "Package rules|*.json", CheckFileExists = true };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            using var file = File.OpenRead(picker.FileName);
            if (file.Length > 262144) throw new FormatException(I18n.Get("Package rules may comprise up to 256 KiB.", "4887d4a09fbe"));
            using var reader = new StreamReader(file);
            editor.Text = reader.ReadToEnd();
            ReadJson();
        });
        export.Click += (_, _) => Safe(() =>
        {
            if (jsonEdited) ReadJson();
            using var picker = new SaveFileDialog { Filter = "Package rules|*.json", FileName = "paketregeln.json", OverwritePrompt = true };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            File.WriteAllText(picker.FileName, JsonSerializer.Serialize(draft, Json));
            status.Text = $"{draft.Count} {I18n.Get("exported rules.", "04d2a9558c2e")}";
        });
        add.Click += (_, _) => Safe(() => Edit(null));
        modify.Click += (_, _) => Safe(() => { if (Index() is int index) Edit(index); });
        list.DoubleClick += (_, _) => modify.PerformClick();
        toggle.Click += (_, _) => Change(index =>
        {
            draft[index] = draft[index] with { Enabled = !draft[index].Enabled };
            return index;
        });
        up.Click += (_, _) => Change(index => Move(index, -1));
        down.Click += (_, _) => Change(index => Move(index, 1));
        remove.Click += (_, _) => Change(index => { draft.RemoveAt(index); return Math.Min(index, draft.Count - 1); });
        list.SelectedIndexChanged += (_, _) => UpdateButtons();
        save.Click += (_, _) => Safe(() =>
        {
            if (jsonEdited) ReadJson();
            engine.SetPackageRules(draft);
            if (inline) status.Text = I18n.Get("Packet rules are stored.", "f2b57acabd37");
            else DialogResult = DialogResult.OK;
        });
        preview.Click += async (_, _) =>
        {
            try
            {
                if (jsonEdited) ReadJson();
                var input = new PackageRulePreviewInput(testUrl.Text.Trim(),
                    string.IsNullOrWhiteSpace(testCategory.Text) ? null : testCategory.Text, testProvider.Text,
                    ContentClassificationEditor.ReadTags(testTags));
                var result = await engine.PreviewPackageRuleForLink(input, default, draft);
                if (IsDisposed) return;
                status.Text = result.Rule is null ? I18n.Get("No rule fits the available data.", "a570dad02a5a") :
                    $"{result.Rule} · {result.Options.Package ?? I18n.Get("Without package", "f36cd0aad441")} · {result.Options.Folder ?? I18n.Get("Standard folders", "31aa21e9fc74")}" +
                    (result.Options.ArchiveFolder is string target ? $" · Unpacking in {target}" : "");
            }
            catch (Exception error) { if (!IsDisposed) status.Text = I18n.Display(error.Message); }
        };
        RefreshRows(-1);

        void ReadJson()
        {
            draft = [.. engine.ParsePackageRules(editor.Text)];
            RefreshRows(-1);
            status.Text = $"{draft.Count} {I18n.Get("adopted the rules.", "232a70d92540")}";
        }

        async void Edit(int? index)
        {
            if (jsonEdited){status.Text=I18n.Get("First, make the changes in the JSON tab.", "f9231b83abdb");return;}
            try{
            using var form = new PackageRuleDialog(engine, index is int row ? draft[row] : null);
            if (await SettingsNavigator.Edit(this,form) != DialogResult.OK || form.Rule is not { } rule) return;
            var next = draft.ToList();
            var target = index ?? next.Count;
            if (index is null) next.Add(rule);
            else next[target] = rule;
            draft = [.. engine.ValidatePackageRules(next)];
            RefreshRows(target);
            }catch(Exception error)when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
        }

        int Move(int index, int delta)
        {
            var target = index + delta;
            if (target < 0 || target >= draft.Count) return index;
            (draft[index], draft[target]) = (draft[target], draft[index]);
            return target;
        }

        void Change(Func<int, int> change) => Safe(() =>
        {
            if (jsonEdited) throw new FormatException(I18n.Get("First, make the changes in the JSON tab.", "f9231b83abdb"));
            if (Index() is int index) RefreshRows(change(index));
        });

        int? Index() => list.SelectedIndices.Count > 0 ? list.SelectedIndices[0] : null;

        void UpdateButtons()
        {
            var index = Index();
            modify.Enabled = remove.Enabled = toggle.Enabled = index is not null;
            up.Enabled = index > 0;
            down.Enabled = index is int last && last < draft.Count - 1;
            add.Enabled = draft.Count < 100;
        }

        void RefreshRows(int selected)
        {
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach (var rule in draft)
                {
                    string[] conditions = [.. new[] { rule.HostSuffix, rule.Extension, rule.SourceContains, rule.FileNameContains,
                        rule.PackageContains, rule.Availability, rule.Category, rule.Protocol, rule.SearchProvider }.OfType<string>(),
                        .. rule.RequiredTags ?? []];
                    string[] effects = [.. new[] { rule.Apply?.Package, rule.Apply?.Folder, rule.Apply?.NamePattern,
                        rule.Apply?.StartPaused == true ? "Paused" : null,
                        rule.Apply?.ArchiveFolder is string path ? (I18n.Get("Unpacking target", "c18342ec877e") + " ") + path : null,
                        rule.Apply?.AutoExtractSplitZip is bool split ? (split ? "ZIP-Volumes an" : I18n.Get("ZIP volume from", "30b4b479ac2f")) : null,
                        rule.Apply?.UsenetPar2Repair is bool repair ? (repair ? "PAR2 an" : I18n.Get("PAR2 from", "54ed7107d193")) : null }.OfType<string>()];
                    list.Items.Add(new ListViewItem([rule.Name, rule.Enabled ? "Active" : I18n.Get("Off", "f0ce94502ed9"),
                        conditions.Length == 0 ? I18n.Get("All addresses", "aa02d2a7b620") : string.Join(" · ", conditions),
                        effects.Length == 0 ? I18n.Get("Other settings", "d20696aefe11") : string.Join(" · ", effects)]));
                }
                if (selected >= 0 && selected < list.Items.Count) list.Items[selected].Selected = true;
            }
            finally { list.EndUpdate(); }
            updating = true;
            editor.Text = JsonSerializer.Serialize(draft, Json);
            updating = jsonEdited = false;
            UpdateButtons();
        }

        void Safe(Action action)
        {
            try { action(); }
            catch (Exception error) when (error is JsonException or ArgumentException or FormatException or IOException or UnauthorizedAccessException)
            { status.Text = I18n.Display(error.Message); }
        }

        static TableLayoutPanel Page(TabPage page)
        {
            var body = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(8), ColumnCount = 1, RowCount = 2 };
            body.RowStyles.Add(new(SizeType.Percent, 100));
            body.RowStyles.Add(new(SizeType.Absolute, 45));
            page.Controls.Add(body);
            return body;
        }
    }
}
