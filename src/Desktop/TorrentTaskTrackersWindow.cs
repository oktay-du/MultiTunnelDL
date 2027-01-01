using MultiTunnelDL.Core;

internal sealed class TorrentTaskTrackersWindow : Form
{
    private readonly CancellationTokenSource lifetime = new();

    internal TorrentTaskTrackersWindow(Engine engine, string id)
    {
        ServicesWindow.Style(this, I18n.Get("MultiTunnelDL · Tracker of the torrent", "d7882f549624"), new Size(750, 420));
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new(12) };
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        for (int index = 0; index < 3; index++) layout.RowStyles.Add(new(SizeType.AutoSize));
        Controls.Add(layout);
        var list = new ListBox { Dock = DockStyle.Fill, BackColor = BackColor, ForeColor = ForeColor, HorizontalScrollbar = true };
        layout.Controls.Add(list, 0, 0);
        var address = MainWindow.Editor("");
        address.PlaceholderText = "https://tracker.example/announce or udp://tracker.example:6969/announce";
        address.AccessibleName = I18n.Get("Tracker address", "a89be732855d");
        layout.Controls.Add(address, 0, 1);
        var bar = MainWindow.Toolbar();
        var add = MainWindow.Button(I18n.Get("Add", "cbb95cf02b7d"), primary: true);
        var change = MainWindow.Button(I18n.Get("Changes", "ea5e3417aabc"));
        var remove = MainWindow.Button(I18n.Get("Remove", "3828375a2d45"));
        var announce = MainWindow.Button(I18n.Get("New registration", "f5e4d56d0b60"));
        var scrape = MainWindow.Button("Schwarmstatistik");
        var reset = MainWindow.Button(I18n.Get("Restoring the original", "88f7614694a1"));
        bar.Controls.AddRange([add, change, remove, announce, scrape, reset]);
        layout.Controls.Add(bar, 0, 2);
        var status = MainWindow.MakeLabel("", Color.Silver);
        layout.Controls.Add(status, 0, 3);
        var current = engine.TaskTrackers(id);
        bool busy = false;
        Fill();
        list.SelectedIndexChanged += (_, _) =>
        {
            if (list.SelectedItem is string selected) address.Text = selected;
            Actions();
        };
        address.TextChanged += (_, _) => Actions();
        add.Click += (_, _) => Save([.. current.Addresses, address.Text]);
        change.Click += (_, _) =>
        {
            if (list.SelectedIndex < 0) return;
            var edited = current.Addresses.ToArray();
            edited[list.SelectedIndex] = address.Text;
            Save(edited);
        };
        remove.Click += (_, _) =>
        {
            if (list.SelectedIndex >= 0)
                Save(current.Addresses.Where((_, index) => index != list.SelectedIndex).ToArray());
        };
        reset.Click += (_, _) => Save(null);
        scrape.Click += async (_, _) =>
        {
            if (list.SelectedItem is not string selected) return;
            busy = true;
            Actions();
            status.Text = I18n.Get("Tracker statistics are retrieved …", "6044deef1d85");
            try
            {
                var result = await engine.ScrapeTaskTracker(id, selected, lifetime.Token);
                if (!IsDisposed) status.Text = $"{result.Seeders} Seeder · {result.Leechers} Leecher · {result.Completed} {I18n.Get("Degrees According to This Tracker", "0e5d67a151df")}";
            }
            catch (Exception error) when (error is IOException or FormatException or HttpRequestException or OperationCanceledException)
            { if (!IsDisposed) status.Text = I18n.Display(error.Message); }
            finally { busy = false; if (!IsDisposed) Actions(); }
        };
        announce.Click += async (_, _) =>
        {
            if (list.SelectedItem is not string selected) return;
            busy = true;
            Actions();
            status.Text = I18n.Get("Sign the torrent on its route to the tracker …", "37fb6bf459f4");
            try
            {
                var result = await engine.ReannounceTaskTracker(id, selected, lifetime.Token);
                if (!IsDisposed) status.Text = result.ServerRetryAt is { } until
                    ? $"{result.Status} HTTP {result.HttpStatus} {I18n.Get("· up to", "53ce79cba12a")} {until.ToLocalTime():g}."
                    : $"{result.Status} · {result.Peers} Peers.";
            }
            catch (Exception error) when (error is IOException or FormatException or HttpRequestException or OperationCanceledException)
            { if (!IsDisposed) status.Text = I18n.Display(error.Message); }
            finally
            {
                busy = false;
                if (!IsDisposed) Actions();
            }
        };
        FormClosing += (_, _) => lifetime.Cancel();
        FormClosed += (_, _) => lifetime.Dispose();

        void Save(string[]? edited)
        {
            try
            {
                current = engine.SetTaskTrackers(id, edited, current.Revision);
                address.Clear();
                Fill();
            }
            catch (TorrentTrackerRevisionException error)
            {
                current = engine.TaskTrackers(id);
                Fill();
                status.Text = error.Message + (" " + I18n.Get("The current list has been loaded.", "98eb2f51c981"));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException)
            { status.Text = I18n.Display(error.Message); }
        }

        void Fill()
        {
            list.Items.Clear();
            list.Items.AddRange(current.Addresses);
            status.Text = current.Custom ? I18n.Get("Own tracker for this torrent · saved", "ac240ad5089c") :
                current.Addresses.Length == 0 ? I18n.Get("Once metadata is available, the original trackers will appear.", "6a56a37e2dc4") : I18n.Get("Original trackers", "51ed1df76184");
            Actions();
        }

        void Actions()
        {
            add.Enabled = !busy && address.Text.Trim().Length > 0;
            change.Enabled = add.Enabled && list.SelectedIndex >= 0;
            remove.Enabled = announce.Enabled = scrape.Enabled = !busy && list.SelectedIndex >= 0;
            reset.Enabled = !busy && current.Custom;
        }
    }
}
