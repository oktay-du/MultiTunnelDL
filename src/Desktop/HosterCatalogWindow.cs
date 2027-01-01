using MultiTunnelDL.Core;
using System.Text.Json;

internal sealed class HosterCatalogWindow : Form
{
    public string? SelectedDomain { get; private set; }

    public HosterCatalogWindow(Engine engine)
    {
        ServicesWindow.Style(this, I18n.Get("Hoster catalogue", "ad3ffc1d4911"), new Size(900, 525));
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new Size(855, 400);
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new(12) };
        grid.RowStyles.Add(new(SizeType.Absolute, 36));
        grid.RowStyles.Add(new(SizeType.Absolute, 30));
        grid.RowStyles.Add(new(SizeType.Percent, 100));
        grid.RowStyles.Add(new(SizeType.Absolute, 43));
        Controls.Add(grid);
        var search = MainWindow.Editor("");
        search.PlaceholderText = I18n.Get("Search by domain or provider", "0ac971971754");
        var status = new Label { AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        var entries = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false,
            HideSelection = false, ShowItemToolTips = true, BackColor = Color.FromArgb(24, 34, 46), ForeColor = Color.White };
        entries.Columns.Add("Domain", 230);
        entries.Columns.Add(I18n.Get("Providers", "9080a78b3e99"), 145);
        entries.Columns.Add(I18n.Get("Origin", "514fce97d257"), 205);
        entries.Columns.Add(I18n.Get("Local rule", "548fbad9ad14"), 174);
        entries.Columns.Add("Limit", 60);
        grid.Controls.Add(search, 0, 0);
        grid.Controls.Add(status, 0, 1);
        grid.Controls.Add(entries, 0, 2);
        var actions = MainWindow.Toolbar();
        var import = MainWindow.Button(I18n.Get("Opening the catalogue …", "90e47bdd0be3"));
        var rollback = MainWindow.Button(I18n.Get("Previous version", "d9c1b0ed9e9e"));
        var template = MainWindow.Button(I18n.Get("Store template …", "c9b62f906e41"));
        var choose = MainWindow.Button(I18n.Get("Adopt domain for rule", "a1279c98f117"), true);
        var close = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        close.DialogResult = DialogResult.Cancel;
        CancelButton = close;
        actions.Controls.AddRange([import, rollback, template, choose, close]);
        grid.Controls.Add(actions, 0, 3);
        var view = engine.HosterCatalog();
        entries.SelectedIndexChanged += (_, _) => choose.Enabled = entries.SelectedItems.Count != 0;
        choose.Click += (_, _) => SelectDomain();
        entries.DoubleClick += (_, _) => SelectDomain();
        search.TextChanged += (_, _) => Render();
        rollback.Click += (_, _) => Run(() =>
        {
            view = engine.RollbackHosterCatalog();
            Render();
        });
        template.Click += (_, _) => Run(() =>
        {
            using var dialog = new SaveFileDialog { Filter = "JSON file|*.json", FileName = "hoster-katalog.json" };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            File.WriteAllText(dialog.FileName, JsonSerializer.Serialize(engine.HosterCatalogTemplate(),
                new JsonSerializerOptions(Storage.Json) { WriteIndented = true }));
        });
        import.Click += async (_, _) =>
        {
            using var dialog = new OpenFileDialog { Filter = "JSON file|*.json" };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            import.Enabled = false;
            try
            {
                var preview = await engine.ReviewHosterCatalog(dialog.FileName, CancellationToken.None);
                if (IsDisposed || !ConfirmCatalog(preview)) return;
                view = await engine.ImportReviewedHosterCatalog(new(dialog.FileName, preview.Revision), CancellationToken.None);
                if (!IsDisposed) Render();
            }
            catch (Exception error) when (error is FormatException or ArgumentException or IOException or JsonException or UnauthorizedAccessException)
            { if (!IsDisposed) MessageBox.Show(this, I18n.Display(error.Message), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            finally { if (!IsDisposed) import.Enabled = true; }
        };
        Render();

        bool ConfirmCatalog(HosterCatalogReview preview)
        {
            using var review = ServicesWindow.Dialog(I18n.Get("Hoster catalog · Change preview", "f96e0849956f"), new Size(890, 440));
            var changes = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
                BackColor = entries.BackColor, ForeColor = entries.ForeColor };
            changes.Columns.Add("Domain", 225);
            changes.Columns.Add(I18n.Get("Providers", "9080a78b3e99"), 125);
            changes.Columns.Add("Dateikatalog", 145);
            changes.Columns.Add(I18n.Get("Other origin", "f2e042f663a1"), 145);
            changes.Columns.Add(I18n.Get("Local Rule/Limit", "0463537e5a10"), 205);
            foreach (var row in preview.Changes)
                changes.Items.Add(new ListViewItem([row.Domain, row.Provider,
                    row.Action switch { "add" => I18n.Get("Add", "cbb95cf02b7d"), "remove" => I18n.Get("Remove", "3828375a2d45"), _ => I18n.Get("Maintained", "05efdf1385f5") },
                    string.Join(" · ", row.OtherSources), string.Join(" · ", new[] { row.LocalRule, row.LocalLimit?.ToString() }.OfType<string>())]));
            string transition = preview.CurrentVersion is int version ? $"{version} → {preview.ProposedVersion}" : preview.ProposedVersion.ToString();
            var label = MainWindow.MakeLabel($"Version {transition} · {preview.Source}\n" +
                (preview.CanImport ? $"{preview.Added} new · {preview.Removed} Distanced · {preview.Kept} bleiben" : I18n.Get("The import requires a higher version.", "78bc6db5dde0")),
                DesktopAppearance.Current.Text);
            var accept = MainWindow.Button(I18n.Get("Take over the catalogue", "469ba391e4f3"), true);
            accept.Enabled = preview.CanImport;
            accept.DialogResult = DialogResult.OK;
            var cancel = MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
            cancel.DialogResult = DialogResult.Cancel;
            review.CancelButton = cancel;
            var buttons = MainWindow.Toolbar();
            buttons.Controls.AddRange([accept, cancel]);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new(12) };
            layout.RowStyles.Add(new(SizeType.AutoSize));
            layout.RowStyles.Add(new(SizeType.Percent, 100));
            layout.RowStyles.Add(new(SizeType.AutoSize));
            layout.Controls.Add(label, 0, 0);
            layout.Controls.Add(changes, 0, 1);
            layout.Controls.Add(buttons, 0, 2);
            review.Controls.Add(layout);
            return review.ShowDialog(this) == DialogResult.OK;
        }

        void Render()
        {
            var filter = search.Text.Trim();
            entries.BeginUpdate();
            try
            {
                entries.Items.Clear();
                foreach (var row in view.Rows.Where(row => row.Domain.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                    row.Provider.Contains(filter, StringComparison.OrdinalIgnoreCase)))
                    entries.Items.Add(new ListViewItem([row.Domain, row.Provider, string.Join(" · ", row.Sources),
                        row.LocalRule ?? "—", row.LocalLimit?.ToString() ?? "—"]) { Tag = row, ToolTipText = row.Domain });
            }
            finally { entries.EndUpdate(); }
            status.Text = view.Version is int version ? $"Version {version} · {view.Source} · {entries.Items.Count} {I18n.Get("Entries", "b46a6b65c674")}" :
                $"{I18n.Get("Provided domains and current account checks ·", "0f83a9afc5ba")} {entries.Items.Count} {I18n.Get("Entries", "b46a6b65c674")}";
            rollback.Enabled = view.PreviousVersion is not null;
            rollback.Text = view.PreviousVersion switch { 0 => I18n.Get("Reset file catalog", "f3beeda26cd4"), int prior => $"Version {prior} wiederherstellen", _ => I18n.Get("Previous version", "d9c1b0ed9e9e") };
            choose.Enabled = entries.SelectedItems.Count > 0;
        }

        void SelectDomain()
        {
            if (entries.SelectedItems.Count == 0 || entries.SelectedItems[0].Tag is not HosterCatalogRow row) return;
            SelectedDomain = row.Domain;
            DialogResult = DialogResult.OK;
        }

        void Run(Action operation)
        {
            try { operation(); }
            catch (Exception error) when (error is FormatException or ArgumentException or IOException or UnauthorizedAccessException)
            { MessageBox.Show(this, I18n.Display(error.Message), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }
    }
}
