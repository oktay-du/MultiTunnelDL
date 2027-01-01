using MultiTunnelDL.Core;

internal sealed partial class MainWindow
{
    private Panel? torrentContents;
    private readonly TreeView torrentTree = new() { Dock = DockStyle.Fill, BackColor = Surface, ForeColor = TextColor,
        BorderStyle = BorderStyle.FixedSingle, ShowNodeToolTips = true };
    private readonly Label torrentCaption = MakeLabel("", TextColor);
    private readonly Dictionary<string, TreeNode> torrentNodes = new(StringComparer.Ordinal);
    private string? contentTask;

    private void ToggleTorrentContents(string id)
    {
        if (torrentContents is null)
        {
            torrentContents = new Panel { Height = 236, Dock = DockStyle.Bottom, BackColor = Surface, Padding = new(0, 4, 0, 0) };
            var bar = Toolbar();
            bar.Dock = DockStyle.Top;
            bar.Height = 38;
            var hide = Button(I18n.Get("Fill-in", "5503d6ae1ee4"));
            var expand = Button(I18n.Get("Folders open", "ae5280431afb"));
            var collapse = Button(I18n.Get("Folders in the folder", "e0d08a180eca"));
            hide.Click += (_, _) => { torrentContents.Hide(); contentTask = null; };
            expand.Click += (_, _) => torrentTree.ExpandAll();
            collapse.Click += (_, _) => torrentTree.CollapseAll();
            bar.Controls.AddRange([hide, expand, collapse, torrentCaption]);
            torrentContents.Controls.Add(torrentTree);
            torrentContents.Controls.Add(bar);
            downloads.Controls.Add(torrentContents);
            torrentContents.BringToFront();
        }
        if (torrentContents.Visible && contentTask == id) { torrentContents.Hide(); contentTask = null; return; }
        contentTask = id;
        torrentTree.Nodes.Clear();
        torrentNodes.Clear();
        torrentContents.Show();
        RefreshTorrentContents();
    }

    private void RefreshTorrentContents()
    {
        if (contentTask is not { } id || current?.Jobs.FirstOrDefault(job => job.Id == id) is not { } job)
        {
            torrentContents?.Hide();
            contentTask = null;
            return;
        }
        var files = engine.TorrentFileStatuses(id);
        torrentCaption.Text = files.Length == 0 ? I18n.Get("Torrent metadata is displayed after the first connection setup.", "a5961aad626e") :
            $"{Engine.TaskName(job)}  ·  {files.Count(file => file.Status == "Finished")}/{files.Length} fertig";
        foreach (var file in files)
        {
            var path = file.Path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
            if (path.Length == 0) continue;
            if (!torrentNodes.TryGetValue(file.Path, out var node))
            {
                var collection = torrentTree.Nodes;
                foreach (var part in path.SkipLast(1))
                {
                    var folder = collection[part] ?? collection.Add(part, part);
                    collection = folder.Nodes;
                }
                torrentNodes.Add(file.Path, node = collection.Add(path[^1]));
            }
            var text = $"{path[^1]}  ·  {file.Status}  ·  {file.Verified / 1024d:N0}/{file.Size / 1024d:N0} KiB";
            if (file.Peer is not null) text += $"  {I18n.Get("· Last last", "f86e0884f8d6")} {file.Peer}" + (file.Route is null ? "" : $" / {file.Route}");
            if (node.Text != text) node.Text = text;
            node.ToolTipText = file.Path;
        }
    }
}
