using MultiTunnelDL.Core;

internal sealed class NewDownloadWindow : Form
{
    internal DownloadInput[] Inputs { get; private set; } = [];
    internal DownloadBatchOptions Options { get; private set; } = new(StartPaused: true);
    internal bool CheckLinks { get; private set; }
    internal bool SaveFolder { get; private set; }

    internal NewDownloadWindow(string clipboard, string defaultFolder, Engine engine)
    {
        ServicesWindow.Style(this, I18n.Get("New task", "947c8a65c89b"), new Size(740, 412));
        var grid = ServicesWindow.Grid(this, 7);
        grid.RowStyles[0] = new(SizeType.Absolute, 114);
        grid.RowStyles[2] = new(SizeType.Absolute, 43);
        grid.RowStyles[3] = new(SizeType.Absolute, 47);
        grid.RowStyles[4] = new(SizeType.Absolute, 41);
        string initialPlaylist = Engine.LooksLikePlaylist(clipboard) ? clipboard : "";
        var links = MainWindow.Editor(initialPlaylist.Length>0 ? "" : clipboard, multiline: true);
        links.MaxLength = 512 * 1024;
        links.AccessibleName = "Download-Links";
        links.PlaceholderText = initialPlaylist.Length>0 ? I18n.Get("Sender list detected · \"View list\" opens the preview", "b70715a48009") : I18n.Get("One or more addresses", "6cdb0892856b");
        string ListText() => links.TextLength==0 ? initialPlaylist : links.Text;
        var rename = MainWindow.Editor("");
        rename.PlaceholderText = "Optional, z. B. {name}{ext}";
        var folder = MainWindow.Editor("");
        folder.PlaceholderText = defaultFolder;
        var folderTools = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new(0) };
        folderTools.ColumnStyles.Add(new(SizeType.Percent, 100));
        folderTools.ColumnStyles.Add(new(SizeType.Absolute, 46));
        var browse = MainWindow.Button(I18n.Get("Select the folder", "d5ef05d10fe1"));
        browse.Glyph = "\uE8B7";
        browse.IconOnly = true;
        browse.AutoSize = false;
        browse.Dock = DockStyle.Fill;
        browse.Click += (_, _) =>
        {
            using var picker = new FolderBrowserDialog
            { SelectedPath = Path.IsPathFullyQualified(folder.Text) ? folder.Text : defaultFolder };
            if (picker.ShowDialog(this) == DialogResult.OK) folder.Text = picker.SelectedPath;
        };
        folderTools.Controls.Add(folder, 0, 0);
        folderTools.Controls.Add(browse, 1, 0);
        var categories = MainWindow.Toolbar();
        foreach (var category in new[] { I18n.Get("Music", "8ff931605795"), "Videos", I18n.Get("Documents", "36f250abd259"), "Programme" })
        {
            var button = MainWindow.Button(category);
            button.Click += (_, _) => folder.Text = Path.Combine(defaultFolder, category);
            categories.Controls.Add(button);
        }
        var saveFolder = new CheckBox { Text = I18n.Get("Save as a standard folder", "68819ba7ef50"), AutoSize = true, Dock = DockStyle.Fill };
        var verify = new CheckBox { Text = I18n.Get("Check the links in the link collector", "17b2c5e7ca02"), Checked = true, AutoSize = true, Dock = DockStyle.Fill };
        var options = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        options.Controls.AddRange([verify, saveFolder]);
        var status = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
        ServicesWindow.Row(grid, "Download-Links", links, 0);
        ServicesWindow.Row(grid, I18n.Get("File name template", "eb80c1919544"), rename, 1);
        ServicesWindow.Row(grid, "Zielordner", folderTools, 2);
        ServicesWindow.Row(grid, "Schnellwahl", categories, 3);
        grid.Controls.Add(options, 1, 4);
        grid.Controls.Add(status, 1, 5);
        var next = MainWindow.Button(I18n.Get("To the left-handed", "e72e697fa5e5"), true);
        ServicesWindow.Actions(this, grid, next, 6);
        var playlist = MainWindow.Button("Senderliste …");
        ((FlowLayoutPanel)next.Parent!).Controls.Add(playlist);
        void PreviewList()
        {
            using var window = new PlaylistPreviewWindow(Engine.LooksLikePlaylist(ListText()) ? ListText() : "");
            window.ShowDialog(this);
        }
        playlist.Click += (_,_) => PreviewList();
        void UpdateAction() => next.Text = Engine.LooksLikePlaylist(ListText()) ? I18n.Get("View the list", "157fa1050d95") : I18n.Get("To the left-handed", "e72e697fa5e5");
        UpdateAction();
        links.TextChanged += (_,_) => UpdateAction();
        next.Click += (_, _) =>
        {
            try
            {
                if (links.TextLength > 512 * 1024) throw new FormatException(I18n.Get("The inserted text is larger than 512 KiB.", "40d3c5146ddc"));
                if (Engine.LooksLikePlaylist(ListText())) { PreviewList(); return; }
                var lines = links.Lines.Select(line => line.Trim()).ToArray();
                var aresLinks = lines.Where(AresLink.IsLink).ToArray();
                var fastTrackLinks = lines.Where(FastTrackLink.IsPreviewLink).ToArray();
                DownloadInput[] selectedAres = [];
                DownloadInput[] selectedFastTrack = [];
                if (aresLinks.Length != 0)
                {
                    using var preview = new AresLinksWindow(aresLinks, engine);
                    if (preview.ShowDialog(this) == DialogResult.OK) selectedAres = preview.SelectedDownloads;
                }
                if (fastTrackLinks.Length != 0)
                {
                    using var preview = new FastTrackLinksWindow(fastTrackLinks);
                    if (preview.ShowDialog(this) == DialogResult.OK) selectedFastTrack = preview.SelectedDownloads;
                }
                var ordinaryLinks = string.Join(Environment.NewLine, lines.Where(line => !AresLink.IsLink(line) && !FastTrackLink.IsPreviewLink(line)));
                DownloadInput[] inputs = [.. Engine.ParseIntakeText(ordinaryLinks), .. selectedAres, .. selectedFastTrack];
                if (inputs.Length == 0 && (aresLinks.Length != 0 || fastTrackLinks.Length != 0))
                {
                    status.Text = I18n.Get("Link Preview Opened.", "928135627f5c");
                    return;
                }
                if (inputs.Length == 0) throw new FormatException(I18n.Get("Include at least one download link.", "dd1c871ce608"));
                var path = folder.Text.Trim();
                if (path.Length > 0 && !Path.IsPathFullyQualified(path))
                    throw new FormatException(I18n.Get("Choose an absolute destination folder.", "56f480923135"));
                if (path.Length > 0) path = Path.GetFullPath(path);
                Options = new(Folder: path.Length == 0 ? null : path, NamePattern: rename.Text.Trim(), StartPaused: true);
                Inputs = inputs;
                CheckLinks = verify.Checked;
                SaveFolder = saveFolder.Checked && Options.Folder is not null;
                DialogResult = DialogResult.OK;
            }
            catch (Exception error) when (error is FormatException or ArgumentException or IOException)
            { status.Text = I18n.Display(error.Message); }
        };
        Shown += (_, _) => links.Focus();
    }
}
