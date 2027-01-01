using MultiTunnelDL.Core;

internal sealed class VideoSetupWindow : Form
{
    internal sealed record Tool(string Name, string Purpose, string Value, bool Active);
    internal static Tool[] Find(Engine engine)
    {
        var saved = engine.GetYouTubeOptions();
        var mux = engine.GetSettings().HlsFfmpegPath;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var winget = Path.Combine(local, "Microsoft", "WinGet");
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return [
            Locate("yt-dlp", I18n.Get("Determining video sources", "9b57c94013b8"), saved.Executable, "yt-dlp.yt-dlp"),
            Locate("FFmpeg", I18n.Get("Bringing together sound and image", "ff53d72acc80"), saved.FfmpegExecutable, "Gyan.FFmpeg.Shared", mux),
            Locate("Deno", I18n.Get("Execute JavaScript for yt-dlp", "30e27917d7f2"), saved.DenoExecutable, "DenoLand.Deno")
        ];

        Tool Locate(string name, string purpose, string? configured, string package, string? alternate = null)
        {
            string exe = name.ToLowerInvariant() + ".exe";
            string? candidate = Existing(configured, exe);
            bool active = candidate != null;
            candidate ??= Existing(alternate, exe);
            var folder = Path.Combine(winget, "Packages", package + "_Microsoft.Winget.Source_8wekyb3d8bbwe");
            foreach (var dir in new[] { AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory,"tools"), folder,
                Path.Combine(programs, name), Path.Combine(programs, name, "bin"), Path.Combine(local,"Programs",name),
                Path.Combine(winget,"Links") })
            {
                if (candidate != null) break;
                candidate = Existing(Path.Combine(dir, exe), exe);
            }
            if (name == "Deno") candidate ??= Existing(Path.Combine(home,".deno","bin",exe),exe);
            if (name == "FFmpeg" && candidate == null)
            {
                foreach (string id in new[] { folder, folder.Replace("FFmpeg.Shared_", "FFmpeg_") })
                {
                    try
                    {
                        if (!Directory.Exists(id) || new DirectoryInfo(id).Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                        foreach (var version in Directory.EnumerateDirectories(id, "ffmpeg-*", SearchOption.TopDirectoryOnly)
                            .Take(24).OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase))
                        {
                            candidate ??= Existing(Path.Combine(version, "bin", exe), exe);
                            if (candidate != null) break;
                        }
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
            }
            return new(name, purpose, candidate ?? "", active);
        }
    }

    // Inspect only exact local names. Never execute candidates during detection.
    internal static string? Existing(string? path, string exe)
    {
        try
        {
            for (int i = 0; i < 4 && path is { Length: > 3 and <= 1024 }; i++)
            {
                if (!char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
                    new DriveInfo(path[..3]).DriveType != DriveType.Fixed ||
                    !string.Equals(Path.GetFileName(path),exe,StringComparison.OrdinalIgnoreCase)) return null;
                var file = new FileInfo(path);
                var parents = new Stack<DirectoryInfo>();
                for (var d = file.Directory; d != null; d = d.Parent) parents.Push(d);
                if (parents.Any(d => !d.Exists || d.Attributes.HasFlag(FileAttributes.ReparsePoint))) return null;
                if (!file.Exists) return null;
                if (!file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return file.FullName;
                path = file.LinkTarget;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException) { }
        return null;
    }

    internal VideoSetupWindow(Engine engine, int selected)
    {
        ServicesWindow.Style(this, I18n.Get("Creating video helpers", "ea00be40431c"), new Size(780, 500));
        var tools = Find(engine);
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new(560,428);
        var grid = ServicesWindow.Grid(this, 12);
        grid.AutoScroll = true;
        grid.ColumnStyles[0].Width = 124;
        grid.RowStyles[0] = new(SizeType.AutoSize);
        var header = MainWindow.MakeLabel(I18n.Get("Check the suggested files, only marked paths are saved, and YouTube settings remain unchanged.", "19c189401486"), DesktopAppearance.Current.Text);
        header.MaximumSize = new(680,0);
        grid.SizeChanged += (_,_) => header.MaximumSize = new(Math.Max(325,grid.ClientSize.Width - 60),0);
        grid.Controls.Add(header,0,0);
        grid.SetColumnSpan(header,2);
        var checks = new CheckBox[3];
        var edits = new TextBox[3];
        var streams = new CheckBox { Text = I18n.Get("FFmpeg also used for HLS and DASH", "436a038b2263"), AutoSize = true,
            Checked = string.IsNullOrEmpty(engine.GetSettings().HlsFfmpegPath) };
        for (int index = 0; index < tools.Length; index++)
        {
            int i = index;
            var tool = tools[i];
            var check = checks[i] = new CheckBox { Text = tool.Name, AutoSize = true, Anchor = AnchorStyles.Left, Checked = i == selected || (selected<0 && tool.Active) };
            var edit = edits[i] = MainWindow.Editor(tool.Value);
            edit.Name = "videoPath" + i;
            check.Name = "videoChoice" + i;
            edit.AccessibleName = (I18n.Get("File path for", "02345c9710f8") + " ") + tool.Name;
            edit.PlaceholderText = (I18n.Get("Local", "ac45b8b49a09") + " ") + tool.Name.ToLowerInvariant() + I18n.Get("Choose .exe", "445d52eef25e");
            var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = Padding.Empty };
            row.ColumnStyles.Add(new(SizeType.Percent,100));
            row.ColumnStyles.Add(new(SizeType.AutoSize));
            var pick = MainWindow.Button(I18n.Get("Choose …", "ac5a663a2010"));
            pick.Name = "videoBrowse" + i;
            pick.AccessibleName = tool.Name + (" " + I18n.Get("Selection", "404f5e6aed7a"));
            pick.Click += (_,_) =>
            {
                string exe = tool.Name.ToLowerInvariant() + ".exe";
                using var dialog = new OpenFileDialog { Title = pick.AccessibleName, Filter = exe + "|" + exe, RestoreDirectory = true };
                if (dialog.ShowDialog(this) == DialogResult.OK) { edit.Text = dialog.FileName; check.Checked = true; }
            };
            edit.TextChanged += (_,_) => check.Checked = true;
            int pos = 1 + i * 2;
            grid.RowStyles[pos].Height = 44;
            grid.RowStyles[pos+1].Height = 29;
            row.Controls.Add(edit,0,0);
            row.Controls.Add(pick,1,0);
            grid.Controls.Add(check,0,pos);
            grid.Controls.Add(row,1,pos);
            grid.Controls.Add(MainWindow.MakeLabel(tool.Purpose, DesktopAppearance.Current.Muted),1,pos+1);
        }
        streams.Enabled = checks[1].Checked;
        checks[1].CheckedChanged += (_,_) => streams.Enabled = checks[1].Checked;
        grid.Controls.Add(streams,1,7);
        var select = MainWindow.Button(I18n.Get("Select all found", "e0d85ea7f1e1"));
        select.Click += (_,_) => { for(int i = 0; i < edits.Length; ++i) checks[i].Checked = edits[i].TextLength > 0; };
        grid.RowStyles[8].Height = 44;
        grid.Controls.Add(select,1,8);
        var save = MainWindow.Button(I18n.Get("Save the choice", "f721d3b8c314"), true);
        select.Name = "videoSelectFound";
        save.Name = "videoSave";
        streams.Name = "videoStreams";
        grid.RowStyles[9].Height=46;
        grid.Controls.Add(MainWindow.MakeLabel("Player", DesktopAppearance.Current.Text),0,9);
        grid.Controls.Add(PlayerGpuSetup.Entry(),1,9);
        grid.RowStyles[10].Height=46;
        grid.Controls.Add(MainWindow.MakeLabel(I18n.Get("Device release", "3808a98c04df"),DesktopAppearance.Current.Text),0,10);
        grid.Controls.Add(WebRtcWindow.DependencyEntry(),1,10);
        ServicesWindow.Actions(this,grid,save,11);
        ((Button)CancelButton!).Name = "videoCancel";
        Shown += (_,_) => edits[Math.Max(0,selected)].Focus();
        save.Click += (_,_) =>
        {
            try
            {
                string? PathFor(int i) => !checks[i].Checked ? null : Existing(edits[i].Text.Trim(), tools[i].Name + ".exe")
                    ?? throw new FormatException($"{I18n.Get("Choose an existing local", "83b5c5407188")} {tools[i].Name}.exe.");
                engine.SetVideoTools(PathFor(0), PathFor(1), PathFor(2), streams.Checked);
                if(TopLevel)DialogResult = DialogResult.OK;
                else header.Text=I18n.Get("Video tools are stored.", "1fba5a449249");
            }
            catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException or ArgumentException)
            { MessageBox.Show(this, I18n.Display(ex.Message), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };
    }
}
