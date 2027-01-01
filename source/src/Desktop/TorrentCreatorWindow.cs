using MultiTunnelDL.Core;

internal sealed class TorrentCreatorWindow : Form
{
    internal CreatedTorrent? Result { get; private set; }

    internal TorrentCreatorWindow()
    {
        ServicesWindow.Style(this, I18n.Get("MultiTunnelDL · Torrent", "d5ce0505a370"), new Size(630, 295));
        var grid = ServicesWindow.Grid(this, 6);
        var source = MainWindow.Editor("");
        source.Dock = DockStyle.Fill;
        ServicesWindow.Row(grid, I18n.Get("File or folder", "f79d421d3bd6"), source, 0);
        var browse = MainWindow.Toolbar();
        var file = MainWindow.Button(I18n.Get("File …", "9cd0d32fc9e5"));
        var folder = MainWindow.Button(I18n.Get("Folder …", "779b440cbf2e"));
        browse.Controls.AddRange([file, folder]);
        ServicesWindow.Row(grid, "", browse, 1);
        var trackers = MainWindow.Editor("");
        trackers.Dock = DockStyle.Fill;
        trackers.PlaceholderText = I18n.Get("Separate tracker URLs by spaces", "c4f597de9927");
        ServicesWindow.Row(grid, "Tracker", trackers, 2);
        var isPrivate = new CheckBox { Text = I18n.Get("Private torrent", "10f611b81680"), AutoSize = true };
        ServicesWindow.Row(grid, "", isPrivate, 3);
        var status = MainWindow.MakeLabel("", Color.Silver);
        ServicesWindow.Row(grid, "", status, 4);
        var create = MainWindow.Button(I18n.Get("Save torrent …", "65a2a346616f"), true);
        ServicesWindow.Actions(this, grid, create, 5);
        var lifetime = new CancellationTokenSource();
        FormClosing += (_, _) => lifetime.Cancel();
        FormClosed += (_, _) => lifetime.Dispose();
        file.Click += (_, _) =>
        {
            using var picker = new OpenFileDialog();
            if (picker.ShowDialog(this) == DialogResult.OK) source.Text = picker.FileName;
        };
        folder.Click += (_, _) =>
        {
            using var picker = new FolderBrowserDialog();
            if (picker.ShowDialog(this) == DialogResult.OK) source.Text = picker.SelectedPath;
        };
        create.Click += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(source.Text)) { status.Text = I18n.Get("Select a source file or folder.", "4f2be8b503d6"); return; }
            using var picker = new SaveFileDialog { Filter = "BitTorrent file|*.torrent", DefaultExt = "torrent",
                FileName = Path.GetFileName(Path.TrimEndingDirectorySeparator(source.Text)) + ".torrent" };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            create.Enabled = false;
            status.Text = I18n.Get("Create torrent metadata …", "9a8ceeb1f2f8");
            try
            {
                var sourcePath = source.Text;
                var targetPath = picker.FileName;
                var trackerUrls = trackers.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                bool privateTorrent = isPrivate.Checked;
                var token = lifetime.Token;
                Result = await Task.Run(() => Engine.CreateTorrent(sourcePath, targetPath, trackerUrls, privateTorrent, token), token);
                if (!IsDisposed) DialogResult = DialogResult.OK;
            }
            catch (OperationCanceledException) when (IsDisposed) { }
            catch (Exception error) { if (!IsDisposed) status.Text = I18n.Display(error.Message); }
            finally { if (!IsDisposed) create.Enabled = true; }
        };
    }
}
