using MultiTunnelDL.Core;

internal sealed class LibraryClassificationWindow : Form
{
    internal LibraryClassificationResult? Result { get; private set; }

    internal LibraryClassificationWindow(Engine engine, IReadOnlyList<DownloadItem> jobs, string? selected)
    {
        ServicesWindow.Style(this, I18n.Get("Classify downloads", "d73933fcbe98"), new Size(780, 575));
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 6, Padding = new(12) };
        layout.ColumnStyles.Add(new(SizeType.Absolute, 147));
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        for (int row = 1; row < layout.RowCount; row++) layout.RowStyles.Add(new(SizeType.AutoSize));
        Controls.Add(layout);

        var downloads = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true, HideSelection = false,
            AccessibleName = I18n.Get("Downloads to be modified", "4ce82d78c5f2"),
            BackColor = DesktopAppearance.Current.Surface, ForeColor = DesktopAppearance.Current.Text
        };
        downloads.Columns.Add(I18n.Get("File", "e9028a569297"), 315);
        downloads.Columns.Add(I18n.Get("Category", "52f2a87a419c"), 150);
        downloads.Columns.Add("Tags", 235);
        foreach (var job in jobs)
        {
            var item = new ListViewItem(Engine.TaskName(job)) { Tag = job.Id };
            item.SubItems.Add(Engine.TaskCategory(job));
            item.SubItems.Add(string.Join(", ", job.ContentTags ?? []));
            downloads.Items.Add(item);
            item.Checked = job.Id == selected;
        }
        layout.Controls.Add(downloads, 0, 0);
        layout.SetColumnSpan(downloads, 2);
        var category = ContentClassificationEditor.Category(engine, "");
        var changeTags = new ComboBox
        {
            Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = I18n.Get("Day change", "799486db1945")
        };
        changeTags.Items.AddRange([I18n.Get("Maintained", "05efdf1385f5"), I18n.Get("Add", "cbb95cf02b7d"), I18n.Get("Remove", "3828375a2d45"), I18n.Get("Replacement", "494905e681cc")]);
        changeTags.SelectedIndex = 0;
        var tags = ContentClassificationEditor.Tags([]);
        tags.Enabled = false;
        changeTags.SelectedIndexChanged += (_, _) =>
        {
            tags.Enabled = changeTags.SelectedIndex > 0;
            tags.PlaceholderText = changeTags.SelectedIndex == 3 ? I18n.Get("Leave empty to empty tags", "acc4259c944c") : I18n.Get("Separate tags with comma", "8824277bce80");
        };
        ServicesWindow.Row(layout, I18n.Get("New category", "ac4163e9a981"), category, 1);
        ServicesWindow.Row(layout, I18n.Get("Change tags", "d996d58ae106"), changeTags, 2);
        ServicesWindow.Row(layout, "Tags", tags, 3);

        var status = MainWindow.MakeLabel("", Color.Silver);
        layout.Controls.Add(status, 0, 4);
        layout.SetColumnSpan(status, 2);
        var previewButton = MainWindow.Button(I18n.Get("Preview", "69337f6de914"), true);
        var save = MainWindow.Button(I18n.Get("Applying amendments", "7cc50cf0eb14"));
        var buttons = MainWindow.Toolbar(FlowDirection.RightToLeft);
        var cancel = MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;
        AcceptButton = previewButton;
        buttons.Controls.AddRange([save, previewButton, cancel]);
        layout.Controls.Add(buttons, 0, 5);
        layout.SetColumnSpan(buttons, 2);
        LibraryClassificationUpdate? confirmed = null;
        var shownChanges = new List<ListViewItem>();
        var previous = jobs.ToDictionary(job => job.Id, StringComparer.Ordinal);
        InvalidatePreview(downloads.CheckedItems.Count);
        category.TextChanged += (_, _) => InvalidatePreview(downloads.CheckedItems.Count);
        changeTags.SelectedIndexChanged += (_, _) => InvalidatePreview(downloads.CheckedItems.Count);
        tags.TextChanged += (_, _) => InvalidatePreview(downloads.CheckedItems.Count);
        downloads.ItemCheck += (_, change) =>
        {
            int count = downloads.CheckedItems.Count + (change.NewValue == CheckState.Checked ? 1 : -1);
            if (count > 200)
            {
                change.NewValue = change.CurrentValue;
                status.Text = I18n.Get("Select up to 200 downloads per change.", "41d52fd337c1");
                return;
            }
            InvalidatePreview(count);
        };
        previewButton.Click += (_, _) =>
        {
            InvalidatePreview(downloads.CheckedItems.Count);
            try
            {
                var ids = downloads.CheckedItems.Cast<ListViewItem>().Select(item => (string)item.Tag!).ToArray();
                string? newCategory = string.IsNullOrWhiteSpace(category.Text) ? null : category.Text;
                var request = new LibraryClassificationUpdate(ids, newCategory,
                    tags.Enabled ? ContentClassificationEditor.ReadTags(tags) : null,
                    changeTags.SelectedIndex switch { 2 => "remove", 3 => "replace", _ => "add" }, Preview: true);
                var review = engine.ClassifyLibraryDownloads(request);
                var changes = review.Changes.ToDictionary(change => change.Id, StringComparer.Ordinal);
                foreach (ListViewItem item in downloads.CheckedItems)
                {
                    if (!changes.TryGetValue((string)item.Tag!, out var change)) continue;
                    shownChanges.Add(item);
                    item.SubItems[1].Text = change.PreviousCategory != change.Category ?
                        $"{change.PreviousCategory} → {change.Category}" : change.PreviousCategoryBasis != change.CategoryBasis ?
                        $"{change.Category} · {ContentClassificationEditor.BasisLabel(change.CategoryBasis)}" : change.Category;
                    string old = DisplayTags(change.PreviousTags), next = DisplayTags(change.Tags);
                    item.SubItems[2].Text = old == next ? next : $"{old} → {next}";
                }
                status.Text = review.Changes.Length == 0 ? I18n.Get("The selection already has these categories and tags.", "3f40b54144fe") :
                    $"{review.Changes.Length} von {review.Selected} {I18n.Get("Downloads are changing.", "e5bb4b9c4913")}";
                confirmed = request with { Preview = false, ExpectedRevision = review.Revision };
                save.Enabled = review.Changes.Length != 0;
            }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
            { status.Text = I18n.Display(error.Message); }
        };
        save.Click += (_, _) =>
        {
            if (confirmed is null) return;
            try
            {
                Result = engine.ClassifyLibraryDownloads(confirmed);
                DialogResult = DialogResult.OK;
            }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
            {
                InvalidatePreview(downloads.CheckedItems.Count);
                status.Text = I18n.Display(error.Message);
            }
        };

        void InvalidatePreview(int count)
        {
            foreach (var item in shownChanges)
            {
                var job = previous[(string)item.Tag!];
                item.SubItems[1].Text = Engine.TaskCategory(job);
                item.SubItems[2].Text = DisplayTags(job.ContentTags ?? []);
            }
            shownChanges.Clear();
            confirmed = null;
            status.Text = $"{count} von {jobs.Count} {I18n.Get("Downloads selected.", "4fb3de0faac8")}";
            previewButton.Enabled = count > 0;
            save.Enabled = false;
        }

        static string DisplayTags(string[] values) => values.Length == 0 ? I18n.Get("None", "8a572015c49b") : string.Join(", ", values);
    }
}
