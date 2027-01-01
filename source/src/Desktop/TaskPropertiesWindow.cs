using MultiTunnelDL.Core;

internal sealed class TaskPropertiesWindow : Form
{
    public TaskPropertiesWindow(Engine engine, string id)
    {
        var original = engine.GetTaskProperties(id);
        ServicesWindow.Style(this, "Auftragseigenschaften", new Size(670, 575));
        var panel = ServicesWindow.Grid(this, 14);
        var package = MainWindow.Editor(original.Package ?? "");
        var folder = MainWindow.Editor(original.Folder ?? "");
        folder.PlaceholderText = engine.GetSettings().Folder;
        var destination = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new(0) };
        destination.ColumnStyles.Add(new(SizeType.Percent, 100));
        destination.ColumnStyles.Add(new(SizeType.Absolute, 104));
        var pick = MainWindow.Button(I18n.Get("Choose …", "ac5a663a2010"));
        destination.Controls.Add(folder, 0, 0);
        destination.Controls.Add(pick, 1, 0);
        pick.Click += (_, _) =>
        {
            using var chooser = new FolderBrowserDialog { SelectedPath = folder.TextLength == 0 ? engine.GetSettings().Folder : folder.Text };
            if (chooser.ShowDialog(this) == DialogResult.OK) folder.Text = chooser.SelectedPath;
        };
        var pattern = MainWindow.Editor(original.NamePattern ?? "");
        pattern.PlaceholderText = "{name}{ext} or new-file-name{ext}";
        var comment = MainWindow.Editor(original.Comment ?? "");
        var priority = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
        priority.Items.AddRange([I18n.Get("Lowest", "bd03332dcc6c"), I18n.Get("Lower", "123e7da2ebff"), I18n.Get("Low", "ee12538381b9"), "Normal", I18n.Get("High", "5f9d45fa2f0b"), I18n.Get("Higher", "98bfa9560cc8"), I18n.Get("Maximum", "b9470ef4b2ff")]);
        priority.SelectedIndex = original.Priority + 3;
        var limit = new NumericUpDown { Maximum = 1000000, Value = original.DownloadLimitKiB, Width = 120,
            AccessibleName = I18n.Get("Order limit in KiB/s, 0 only assumes the common limit", "8ab3f55da723") };
        var notBefore = ServicesWindow.StartTime(original.NotBefore);
        notBefore.Enabled = engine.TaskDetails(id).Task.Status is not ("finished" or "running" or "conflict");
        folder.Enabled = pick.Enabled = pattern.Enabled = original.CanChangeOutput;
        var display = MainWindow.MakeLabel("", Color.Silver);
        ServicesWindow.Row(panel, I18n.Get("Package name", "d85af98f9f0c"), package, 0);
        ServicesWindow.Row(panel, "Zielordner", destination, 1);
        ServicesWindow.Row(panel, I18n.Get("File name or template", "039efa1281c4"), pattern, 2);
        ServicesWindow.Row(panel, I18n.Get("Comments", "7284227d681d"), comment, 3);
        ServicesWindow.Row(panel, I18n.Get("Priority", "787e02f4cc65"), priority, 4);
        ServicesWindow.Row(panel, "Auftragslimit (KiB/s)", limit, 5);
        ServicesWindow.Row(panel, I18n.Get("Early start", "881f8ff4ec4d"), notBefore, 6);
        var category = ContentClassificationEditor.Category(engine, original.Category);
        var tags = ContentClassificationEditor.Tags(original.Tags ?? []);
        ServicesWindow.Row(panel, I18n.Get("Category", "52f2a87a419c"), category, 7);
        ServicesWindow.Row(panel, "Tags", tags, 8);
        var artist = MainWindow.Editor(original.Audio?.Artist ?? "");
        artist.MaxLength = 160;
        var album = MainWindow.Editor(original.Audio?.Album ?? "");
        album.MaxLength = 160;
        var bitrate = new NumericUpDown { Maximum = 100000, Value = Math.Clamp(original.Audio?.BitrateKbps ?? 0, 0, 100000), Width = 125,
            AccessibleName = I18n.Get("Bitrate in kb/s, 0 means unknown", "157caf48fc4d") };
        ServicesWindow.Row(panel, "Interpret", artist, 9);
        ServicesWindow.Row(panel, "Album", album, 10);
        ServicesWindow.Row(panel, "Bitrate (kb/s)", bitrate, 11);
        panel.Controls.Add(display, 0, 12);
        panel.SetColumnSpan(display, 2);
        var save = MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"), true);
        ServicesWindow.Actions(this, panel, save, 13);
        save.Click += (_, _) =>
        {
            try
            {
                var audioUpdate = new AudioMetadataUpdate(artist.Text == (original.Audio?.Artist ?? "") ? null : artist.Text,
                    album.Text == (original.Audio?.Album ?? "") ? null : album.Text,
                    bitrate.Value == (original.Audio?.BitrateKbps ?? 0) ? null : (int)bitrate.Value);
                engine.SaveTaskProperties(id, new(package.Text, folder.Text, pattern.Text, comment.Text, priority.SelectedIndex - 3,
                    original.CanChangeOutput, (int)limit.Value, notBefore.Enabled ? ServicesWindow.ReadStartTime(notBefore) : original.NotBefore,
                    category.Text == original.Category ? null : category.Text, ContentClassificationEditor.ReadTags(tags))
                {
                    Audio = audioUpdate is { Artist: null, Album: null, BitrateKbps: null } ? null : audioUpdate
                });
                DialogResult = DialogResult.OK;
            }
            catch (Exception error) { display.Text = I18n.Display(error.Message); }
        };
    }
}
