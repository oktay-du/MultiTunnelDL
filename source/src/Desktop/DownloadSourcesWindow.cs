using MultiTunnelDL.Core;

internal sealed class DownloadSourcesWindow : Form
{
    private static readonly string[] TrackerLists =
    [
        "trackers_all.txt", "trackers_all_http.txt", "trackers_all_https.txt", "trackers_all_ip.txt", "trackers_all_udp.txt"
    ];
    private static readonly string[] Mirrors =
    [
        "https://fastly.jsdelivr.net/gh", "https://fastgit.cc", "https://gh-proxy.com", "https://ghfast.top"
    ];
    private static readonly string[] Ed2kReferences =
    [
        "https://upd.emule-security.org/server.met", "https://upd.emule-security.org/nodes.dat",
        "45.82.80.155:5687", "176.123.5.89:4725", "85.121.5.137:4232", "176.123.5.239:4232",
        "145.239.2.134:4661", "91.208.162.87:4232", "37.15.61.236:4232"
    ];

    internal string? DownloadUrl { get; private set; }

    internal DownloadSourcesWindow(Engine engine)
    {
        ServicesWindow.Style(this, "MultiTunnelDL · Drittanbieterquellen", new Size(800, 490));
        var tabs = new TabControl { Dock = DockStyle.Fill };
        Controls.Add(tabs);

        var trackerPage = CreatePage("Torrent-Tracker");
        var mirrorPage = CreatePage(I18n.Get("GitHub mirror", "8e13dc08c920"));
        var ed2kPage = CreatePage(I18n.Get("eD2k sources", "6e99622258f8"));
        var trackers = new ListBox { Dock = DockStyle.Fill, SelectionMode = SelectionMode.MultiExtended };
        trackerPage.Controls.Add(trackers, 0, 0);
        var trackerActions = MainWindow.Toolbar();
        var add = MainWindow.Button(I18n.Get("Add choice to Tracker subscriptions", "1cb9923b13ac"), true);
        var edit = MainWindow.Button(I18n.Get("Managing Tracker Subscriptions …", "74387f1fd6ea"));
        trackerActions.Controls.AddRange([add, edit]);
        trackerPage.Controls.Add(trackerActions, 0, 1);
        var trackerStatus = MainWindow.MakeLabel("", DesktopAppearance.Current.Muted);
        trackerPage.Controls.Add(trackerStatus, 0, 2);
        const string trackerBase = "https://raw.githubusercontent.com/ngosang/trackerslist/master/";
        trackers.Items.AddRange(TrackerLists.Select(file => trackerBase + file).ToArray());
        trackerStatus.Text = I18n.Get("New subscriptions can then be retrieved via Tracker subscriptions.", "e22129d97efb");
        add.Enabled = false;
        trackers.SelectedIndexChanged += (_, _) => add.Enabled = trackers.SelectedItems.Count > 0;
        add.Click += (_, _) =>
        {
            var known = engine.TorrentTrackerSources().Select(source => source.Address).ToHashSet(StringComparer.Ordinal);
            int added = 0, existing = 0;
            try
            {
                foreach (var address in trackers.SelectedItems.Cast<string>())
                {
                    if (known.Contains(address)) { existing++; continue; }
                    engine.AddTorrentTrackerSource(address, null, automatic: false);
                    added++;
                }
                trackerStatus.Text = $"{added} {I18n.Get("added ·", "eb73de8ee585")} {existing} {I18n.Get("already stored.", "63448dc9156a")}";
            }
            catch (Exception error) when (error is IOException or FormatException or UnauthorizedAccessException)
            {
                trackerStatus.Text = $"{added} {I18n.Get("added ·", "eb73de8ee585")} {error.Message}";
            }
        };
        edit.Click += (_, _) => { using var dialog = new TorrentTrackerSourcesWindow(engine); dialog.ShowDialog(this); };

        var mirror = new ListBox { Dock = DockStyle.Fill };
        mirror.Items.AddRange(Mirrors);
        mirror.SelectedIndex = 0;
        mirrorPage.Controls.Add(mirror, 0, 0);
        var mirrorActions = MainWindow.Toolbar();
        var original = MainWindow.Editor("");
        original.Dock = DockStyle.None;
        original.Width = 375;
        original.PlaceholderText = I18n.Get("Public GitHub File Link", "ba364fec8e6c");
        original.AccessibleName = I18n.Get("Public GitHub File Link", "ba364fec8e6c");
        original.Margin = new(0, 8, 8, 0);
        var enqueue = MainWindow.Button(I18n.Get("Opening in the left-handed", "6ea59a57bef3"), true);
        mirrorActions.Controls.AddRange([original, enqueue]);
        mirrorPage.Controls.Add(mirrorActions, 0, 1);
        var mirrorStatus = MainWindow.MakeLabel(I18n.Get("The mirror applies to the individual link. extension packages continue to use their specified source.", "599d03e75dda"), DesktopAppearance.Current.Muted);
        mirrorPage.Controls.Add(mirrorStatus, 0, 2);
        enqueue.Click += (_, _) =>
        {
            try
            {
                DownloadUrl = MirrorLink((string)mirror.SelectedItem!, original.Text);
                DialogResult = DialogResult.OK;
            }
            catch (FormatException error) { mirrorStatus.Text = I18n.Display(error.Message); }
        };

        var ed2k = new ListBox { Dock = DockStyle.Fill, SelectionMode = SelectionMode.MultiExtended };
        ed2k.Items.AddRange(Ed2kReferences);
        ed2kPage.Controls.Add(ed2k, 0, 0);
        var copy = MainWindow.Button(I18n.Get("Copying the choice", "338c696f0603"));
        copy.Enabled = false;
        ed2k.SelectedIndexChanged += (_, _) => copy.Enabled = ed2k.SelectedItems.Count > 0;
        copy.Click += (_, _) => Clipboard.SetText(string.Join(Environment.NewLine, ed2k.SelectedItems.Cast<string>()));
        ed2kPage.Controls.Add(copy, 0, 1);
        ed2kPage.Controls.Add(MainWindow.MakeLabel(I18n.Get("Public server addresses can be entered under Settings › eD2k. There you can also import a local nodes.dat.", "c21205087186"), DesktopAppearance.Current.Muted), 0, 2);

        TableLayoutPanel CreatePage(string title)
        {
            var page = new TabPage(title) { BackColor = DesktopAppearance.Current.Canvas, ForeColor = DesktopAppearance.Current.Text };
            tabs.TabPages.Add(page);
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new(12) };
            grid.RowStyles.Add(new(SizeType.Percent, 100));
            grid.RowStyles.Add(new(SizeType.AutoSize));
            grid.RowStyles.Add(new(SizeType.AutoSize));
            page.Controls.Add(grid);
            return grid;
        }
    }

    private static string MirrorLink(string mirror, string original)
    {
        if (!Uri.TryCreate(original.Trim(), UriKind.Absolute, out var url) || url.Scheme != "https" ||
            !url.IsDefaultPort || url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0 ||
            url.IdnHost is not ("github.com" or "raw.githubusercontent.com"))
            throw new FormatException(I18n.Get("Enter a public HTTPS file link from GitHub without access data or query parameters.", "53de5a455517"));
        var parts = url.AbsolutePath.Trim('/').Split('/');
        if (parts.Length < 4)
            throw new FormatException(I18n.Get("The GitHub link must point to a file or release asset.", "c9ccb29a5262"));
        if (mirror == Mirrors[0])
        {
            if (url.IdnHost == "raw.githubusercontent.com")
                return $"{mirror}/{parts[0]}/{parts[1]}@{parts[2]}/{string.Join('/', parts[3..])}";
            if (parts.Length >= 5 && parts[2] is "blob" or "raw")
                return $"{mirror}/{parts[0]}/{parts[1]}@{parts[3]}/{string.Join('/', parts[4..])}";
            throw new FormatException(I18n.Get("jsDelivr supports repository files. Select an HTTPS mirror for release assets.", "fde32056bd0e"));
        }
        return $"{mirror}/{url.AbsoluteUri}";
    }
}
