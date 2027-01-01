using MultiTunnelDL.Core;

internal sealed class ProfileListSelectionWindow : Form
{
    private readonly HashSet<int> selected = [];
    public int[] SelectedIndices => selected.Order().ToArray();

    public ProfileListSelectionWindow(Engine engine, ProfileListPreviewInput input, ProfileListPreview initial)
    {
        ServicesWindow.Style(this, I18n.Get("Select entries from profile list", "78d33984d93b"), new Size(740, 485));
        var lifetime = new CancellationTokenSource();
        var layout = ServicesWindow.Grid(this, 4);
        layout.RowStyles[1] = new RowStyle(SizeType.Percent, 100);
        var heading = MainWindow.MakeLabel(initial.Name, DesktopAppearance.Current.Text);
        layout.Controls.Add(heading, 0, 0);
        layout.SetColumnSpan(heading, 2);
        var entries = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, CheckBoxes = true,
            AccessibleName = I18n.Get("Entries of the local profile list", "4894277ad722")
        };
        foreach (var (label, width) in new[] { (I18n.Get("Entry", "99b9259f15b1"), 75), (I18n.Get("Profile", "e267d343821f"), 345), (I18n.Get("Protocol", "9c8cc5cff19d"), 150), ("Status", 100) })
            entries.Columns.Add(label, width);
        layout.Controls.Add(entries, 0, 1);
        layout.SetColumnSpan(entries, 2);
        var footer = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
        layout.Controls.Add(footer, 0, 2);
        layout.SetColumnSpan(footer, 2);
        var previous = MainWindow.Button(I18n.Get("Back", "548611ce58f7"));
        var next = MainWindow.Button(I18n.Get("Next", "1e14bdf34c3b"));
        var apply = MainWindow.Button(I18n.Get("Import choices", "3153a3d342c2"), true);
        var close = MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        apply.DialogResult = DialogResult.OK;
        close.DialogResult = DialogResult.Cancel;
        CancelButton = close;
        var actions = MainWindow.Toolbar(FlowDirection.RightToLeft);
        actions.Controls.AddRange([close, apply, next, previous]);
        layout.Controls.Add(actions, 0, 3);
        layout.SetColumnSpan(actions, 2);

        ProfileListPreview page = initial;
        bool working = false, rendering = false;
        ShowPage(initial);
        entries.ItemCheck += (_, changed) =>
        {
            if (rendering || entries.Items[changed.Index].Tag is not ProfileListEntry row) return;
            if (!row.New || (changed.NewValue == CheckState.Checked && selected.Count == 500))
            {
                changed.NewValue = changed.CurrentValue;
                return;
            }
            if (changed.NewValue == CheckState.Checked) selected.Add(row.Index);
            else selected.Remove(row.Index);
            UpdateFooter();
        };
        previous.Click += async (_, _) => await Navigate(Math.Max(0, page.Offset - input.Limit));
        next.Click += async (_, _) => { if (page.NextOffset is int offset) await Navigate(offset); };
        FormClosed += (_, _) => { lifetime.Cancel(); lifetime.Dispose(); };

        async Task Navigate(int offset)
        {
            if (working) return;
            working = true;
            entries.Enabled = false;
            UpdateFooter();
            try
            {
                var candidate = await engine.PreviewProfileList(input with { Offset = offset, ExpectedRevision = initial.Revision }, lifetime.Token);
                if (!IsDisposed) ShowPage(candidate);
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
            {
                if (!IsDisposed) MessageBox.Show(this, I18n.Display(error.Message), Text);
            }
            finally
            {
                working = false;
                if (!IsDisposed) { entries.Enabled = true; UpdateFooter(); }
            }
        }

        void ShowPage(ProfileListPreview value)
        {
            page = value;
            rendering = true;
            entries.BeginUpdate();
            try
            {
                entries.Items.Clear();
                foreach (var row in page.Entries)
                {
                    var item = new ListViewItem([(row.Index + 1).ToString(), row.Name, row.Kind, row.New ? I18n.Get("New", "d9b1e13f3b97") : I18n.Get("Existing", "35d918eac1e8")])
                    { Tag = row, Checked = selected.Contains(row.Index) };
                    if (!row.New) item.ForeColor = DesktopAppearance.Current.Muted;
                    entries.Items.Add(item);
                }
            }
            finally { entries.EndUpdate(); rendering = false; }
            UpdateFooter();
        }

        void UpdateFooter()
        {
            previous.Enabled = !working && page.Offset > 0;
            next.Enabled = !working && page.NextOffset is not null;
            apply.Enabled = !working && selected.Count > 0;
            footer.Text = $"{page.Offset + page.Entries.Length:N0}/{page.ParsedProfiles:N0} {I18n.Get("Entries ·", "b942623a60c6")} {selected.Count:N0} {I18n.Get("Selected", "7bb7043ccee2")}";
        }
    }
}
