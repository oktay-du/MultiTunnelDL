using System.Diagnostics;
using System.Runtime.InteropServices;
using MultiTunnelDL.Core;

internal sealed class PublicationMediaWindow : Form
{
    private static readonly string[] Video = [".mp4", ".mkv", ".webm", ".mov", ".avi", ".m4v", ".mpeg", ".mpg", ".wmv", ".ts"];
    private static readonly string[] Audio = [".mp3", ".m4a", ".m4b", ".flac", ".opus", ".wav", ".ogg", ".aac", ".alac", ".wma"];

    internal PublicationMediaWindow(Engine engine, DownloadItem job)
    {
        var path = job.File;
        var linkedSidecars=engine.MediaSidecars(job.Id);
        var subtitle = linkedSidecars.Subtitle;
        var lyricsPath = linkedSidecars.Lyrics;
        ServicesWindow.Style(this, I18n.Get("Media, subtitles and Apple devices", "81e505ef853e"), new Size(865, 535));
        var layout = ServicesWindow.Grid(this, 5);
        layout.RowStyles[1] = new RowStyle(SizeType.Absolute, 175);
        layout.RowStyles[2] = new RowStyle(SizeType.Percent, 100);
        ServicesWindow.Row(layout, I18n.Get("File", "e9028a569297"), new Label { Text = Path.GetFileName(path), AutoSize = true }, 0);
        var lyrics = new TextBox { ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Fill, AccessibleName = "Lyrics-Text", Visible = false };
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, AutoScroll = true };
        string ext = Path.GetExtension(path).ToLowerInvariant();
        bool video = Video.Contains(ext);
        if (video || Audio.Contains(ext))
            Add(I18n.Get("Open in the standard player", "9b50375792f6"), () => Open(path));
        if (video)
        {
            Add(I18n.Get("Linking subtitles …", "1ff3e0d5c67a"), () => Attach("subtitle", "Untertitel|*.srt;*.vtt;*.sup;*.ass;*.ssa;*.sub;*.idx"));
            Add(I18n.Get("Remove subtitle link", "58e7832306a8"), () => Clear("subtitle"));
            if(job.HlsMedia is {VideoRevision:{Length:>0}})
                Add(I18n.Get("Selecting matching HLS subtitles automatically", "97b7173330a3"),()=>{
                    var result=engine.UpdateMediaSidecar(job.Id,new("subtitle",Automatic:true));
                    subtitle=result.Subtitle;
                    MessageBox.Show(this,result.AutomaticSubtitle?I18n.Get("Selected suitable subtitle track.", "3acd123ac863"):I18n.Get("No suitable stored subtitle track available.", "12d0abc6dde1"),
                        I18n.Get("Subtitles", "7618f19c5dfa"));
                });
            Add(I18n.Get("Open with subtitles in VLC", "5063e9333a3a"), () => PlayWithSubtitles(path, subtitle));
        }
        if (Audio.Contains(ext))
        {
            Add(I18n.Get("Lyrics linking …", "d29a7bea3e50"), () => Attach("lyrics", "Lyrics and text|*.lrc;*.txt"));
            Add(I18n.Get("Remove Lyrics Link", "2dd129f00fe4"), () => Clear("lyrics"));
            Add(I18n.Get("Reading lyrics", "51d639318c19"), ReadLyrics);
        }
        if(Artwork.Supports(path))
            Add(I18n.Get("Image and local magnification …", "c4c2f70c6af8"),()=>{using var dialog=new ArtworkViewer(path);dialog.ShowDialog(this);});
        if (video || Audio.Contains(ext))
        {
            Add(I18n.Get("Players and text tracks …", "b9b42c09e2ac"), () =>
            {
                using var player = new MediaPlayerWindow(engine,job);
                player.ShowDialog(this);
            });
            Add(I18n.Get("Finding suitable text tracks …", "d844d8f39fc2"), () =>
            {
                using var finder = new MediaMatchWindow(engine,job);
                if (finder.ShowDialog(this) != DialogResult.OK) return;
                var updated = engine.MediaSidecars(job.Id);
                subtitle = updated.Subtitle;
                lyricsPath = updated.Lyrics;
                lyrics.Clear();
            });
        }
        if(Engine.MediaType(job) is "music" or "audiobook" or "podcast" or "movie" or "episode" or "book")
        {
            var export = new Button { Text = I18n.Get("Exporting to Apple …", "6bf4f03cc031"), AutoSize = true };
            export.Click += async (_,_) =>
            {
                string group = Engine.MediaType(job) switch
                {
                    "music"=>"Apple Music", "movie"=>"Apple TV · Film", "episode"=>I18n.Get("Apple TV · Series", "4773a0f22cf7"),
                    "audiobook"=>I18n.Get("Audiobooks", "379552c9aedf"),"podcast"=>"Podcasts", _=>I18n.Get("Books · EPUB or PDF", "c7821ac1f504")
                };
                using var picker=new FolderBrowserDialog { Description=group+(" " + I18n.Get("· Select existing destination folders", "b376b036a9c0")), ShowNewFolderButton=false };
                if(picker.ShowDialog(this)!=DialogResult.OK) return;
                if(MessageBox.Show(this,$"Copy {Path.GetFileName(path)} to {picker.SelectedPath} and verify it?\nOnly the selected file will be exported.",
                    group,MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
                using var stop=new CancellationTokenSource();
                void Cancel(object? sender,FormClosedEventArgs e)=>stop.Cancel();
                FormClosed+=Cancel;
                export.Enabled=false;
                try
                {
                    var receipt=await engine.ExportMedia(job.Id,new(picker.SelectedPath,true),stop.Token);
                    if(!IsDisposed) MessageBox.Show(this,$"{I18n.Get("File exported and checked (file)", "afc0788f9543")}{receipt.Bytes:N0} Bytes).\nImport it into the target app and verify synchronization there.",group);
                }
                catch(Exception error) { if(!IsDisposed) MessageBox.Show(this,I18n.Display(error.Message),group,MessageBoxButtons.OK,MessageBoxIcon.Warning); }
                finally { FormClosed-=Cancel; if(!IsDisposed) export.Enabled=true; }
            };
            actions.Controls.Add(export);
        }
        Add(I18n.Get("Show file in the explorer", "33a612199834"), () =>
        {
            var explorer = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
            explorer.ArgumentList.Add("/select," + path);
            using var process = Process.Start(explorer);
        });
        if (ext is ".mp3" or ".m4a" or ".m4b" or ".wav" or ".aac" or ".alac" or ".mp4" or ".m4v" or ".mov")
            Add(I18n.Get("Recording in iTunes Library", "947b3a277449"), () => ImportInITunes(path));
        Add(I18n.Get("Copy path for Apple import", "61785a48b296"), () => Clipboard.SetText(path));
        Add(I18n.Get("Apple syncing", "4930a5d11fed"), () => Open("https://support.apple.com/de-de/guide/devices-windows/mchlde9a31f1/windows"));
        ServicesWindow.Row(layout, "", actions, 1);

        ServicesWindow.Row(layout, "", lyrics, 2);
        var source = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDown };
        source.Items.AddRange(engine.GetSettings().MediaSearchSources);
        ServicesWindow.Row(layout, I18n.Get("Own search source", "a15e1d05157e"), source, 3);
        var search = new Button { Text = I18n.Get("Searching in the browser", "6c63f6741446"), AutoSize = true };
        search.Click += (_, _) => Run(() =>
        {
            var address = Engine.MediaType(job) is null ?
                source.Text.Trim().Replace("{title}",Uri.EscapeDataString(Path.GetFileNameWithoutExtension(path))) :
                Engine.MediaSearchUrl(source.Text.Trim(),Engine.DescribeMedia(job),new());
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length > 0)
                throw new FormatException("Enter an HTTPS search URL. The file name replaces {title}.");
            Open(uri.AbsoluteUri);
        });
        var save = new Button { Text = I18n.Get("Store source", "e135bdd6b4eb"), AutoSize = true };
        save.Click += (_, _) => Run(() => ChangeSource(remove: false));
        var remove = new Button { Text = I18n.Get("Remove source", "441b64e49a35"), AutoSize = true };
        remove.Click += (_, _) => Run(() => ChangeSource(remove: true));
        var lookup = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true };
        lookup.Controls.AddRange([search, save, remove]);
        ServicesWindow.Row(layout, "", lookup, 4);

        void ChangeSource(bool remove)
        {
            var value = source.Text.Trim();
            if (value.Length == 0) return;
            var settings = engine.GetSettings();
            settings.MediaSearchSources = remove
                ? settings.MediaSearchSources.Where(item => item != value).ToArray()
                : settings.MediaSearchSources.Append(value).Distinct(StringComparer.Ordinal).ToArray();
            engine.Configure(settings);
            source.Items.Clear();
            source.Items.AddRange(settings.MediaSearchSources);
            source.Text = remove ? "" : value;
        }

        void Add(string label, Action action)
        {
            var button = new Button { Text = label, AutoSize = true };
            button.Click += (_, _) => Run(action);
            actions.Controls.Add(button);
        }

        void Run(Action action)
        {
            try { action(); }
            catch (Exception error) { MessageBox.Show(this, I18n.Display(error.Message), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        void ReadLyrics()
        {
            if (!File.Exists(lyricsPath)) throw new IOException("First, link a local lyrics file.");
            using var stream = File.OpenRead(lyricsPath);
            if (stream.Length > 1024 * 1024) throw new IOException(I18n.Get("Lyrics files can be up to 1 MiB in size.", "bc2b49ac0404"));
            using var reader = new StreamReader(stream);
            char[] content = new char[1024 * 1024 + 1];
            int count = reader.ReadBlock(content, 0, content.Length);
            if (count == content.Length) throw new IOException(I18n.Get("The lyrics file is too large.", "457793afe4ba"));
            lyrics.Text = new string(content, 0, count);
            lyrics.Visible = true;
        }

        void Clear(string format)
        {
            var state = engine.UpdateMediaSidecar(job.Id, new(format, Clear: true));
            subtitle = state.Subtitle;
            lyricsPath = state.Lyrics;
            if (lyricsPath is null) { lyrics.Clear(); lyrics.Visible = false; }
        }

        void Attach(string format, string filter)
        {
            using var picker = new OpenFileDialog { Filter = filter };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            engine.SetMediaSidecar(job.Id, format, picker.FileName);
            if (format == "subtitle") subtitle = picker.FileName;
            else
            {
                lyricsPath = picker.FileName;
                ReadLyrics();
            }
        }
    }

    private static void PlayWithSubtitles(string media, string? subtitle)
    {
        if (!File.Exists(subtitle)) throw new IOException("First, link a local subtitle file.");
        string? vlc = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
            .Select(folder => Path.Combine(Environment.GetFolderPath(folder), "VideoLAN", "VLC", "vlc.exe"))
            .FirstOrDefault(File.Exists);
        if (vlc is null) throw new IOException(I18n.Get("For the targeted transfer of a subtitle, an installed VLC is required.", "82004d2473ad"));
        var start = new ProcessStartInfo(vlc) { UseShellExecute = false };
        start.ArgumentList.Add("--sub-file=" + subtitle);
        start.ArgumentList.Add(media);
        using var process = Process.Start(start);
    }

    private static void Open(string target)
    {
        using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }

    private void ImportInITunes(string path)
    {
        var type = Type.GetTypeFromProgID("iTunes.Application") ??
            throw new IOException(I18n.Get("The iTunes interface is not installed. Apple Music or Apple TV can copy the file path.", "6732570a41d7"));
        object? app = null, library = null, operation = null;
        try
        {
            app = Activator.CreateInstance(type) ?? throw new IOException(I18n.Get("iTunes could not be opened.", "6ee4e0c87c9f"));
            library = ((dynamic)app).LibraryPlaylist;
            operation = ((dynamic)library!).AddFile(path);
            if (operation is null) throw new IOException(I18n.Get("iTunes did not return an import order.", "b8cb864ecd40"));
            MessageBox.Show(this, I18n.Get("The file was handed over to iTunes for import, and the finale is shown in the iTunes library.", "e85511e43e96"),
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        finally
        {
            if (operation is not null && Marshal.IsComObject(operation)) Marshal.ReleaseComObject(operation);
            if (library is not null && Marshal.IsComObject(library)) Marshal.ReleaseComObject(library);
            if (app is not null && Marshal.IsComObject(app)) Marshal.ReleaseComObject(app);
        }
    }
}
