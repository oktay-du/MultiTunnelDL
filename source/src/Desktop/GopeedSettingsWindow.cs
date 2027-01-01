using System.Globalization;
using System.Text.Json;
using MultiTunnelDL.Core;

internal sealed class GopeedSettingsWindow : Form
{
    internal GopeedSettingsWindow(Engine engine, GopeedManifest manifest)
    {
        ServicesWindow.Style(this, (I18n.Get("Enlargement ·", "2639638c1303") + " ") + manifest.Title, new Size(700, 430));
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        scroll.Controls.Add(BuildEditor(engine, manifest, () => DialogResult = DialogResult.OK));
        Controls.Add(scroll);
        CancelButton = new Button { DialogResult = DialogResult.Cancel };
    }

    internal static Control BuildEditor(Engine engine, GopeedManifest manifest, Action? savedInDialog = null)
    {
        var layout = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 1, RowCount = 3,
            Padding = new Padding(12), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        var rows = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 3, AutoSize = true };
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 43));
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        rows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 57));
        layout.Controls.Add(rows, 0, 0);
        var saved = engine.GopeedSettings(manifest.Id);
        var fields = new List<(GopeedManifestSetting Setting, CheckBox Override, Control Editor)>();
        foreach (var setting in manifest.Settings.Where(setting => setting.CanEdit))
        {
            var custom = saved.TryGetValue(setting.Name, out var value);
            var title = string.IsNullOrEmpty(setting.Title) ? setting.Name : setting.Title;
            var label = new Label { Text = title, AutoSize = true, Margin = new Padding(3, 7, 4, 8) };
            var useValue = new CheckBox { Checked = custom, AutoSize = true, Text = I18n.Get("Own value", "58a40368abba") };
            Control editor;
            if (setting.OptionValues.Length > 0 || setting.Type == "boolean")
            {
                var options = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
                options.Items.AddRange(setting.OptionValues.Length > 0 ? setting.Choices : [I18n.Get("Off", "f0ce94502ed9"), I18n.Get("On", "b9a637bc1f1f")]);
                options.SelectedIndex = !custom ? 0 : setting.OptionValues.Length > 0
                    ? Array.FindIndex(setting.OptionValues, item => JsonElement.DeepEquals(item, value))
                    : value.GetBoolean() ? 1 : 0;
                editor = options;
            }
            else editor = MainWindow.Editor(custom ? setting.Type == "string" ? value.GetString()! : value.GetRawText() : "");
            editor.AccessibleName = title;
            editor.Dock = DockStyle.Fill;
            editor.Enabled = custom;
            useValue.CheckedChanged += (_, _) => editor.Enabled = useValue.Checked;
            int row = fields.Count;
            rows.RowCount = row + 1;
            rows.Controls.Add(label, 0, row);
            rows.Controls.Add(useValue, 1, row);
            rows.Controls.Add(editor, 2, row);
            fields.Add((setting, useValue, editor));
        }
        var status = MainWindow.MakeLabel(I18n.Get("Without its own value, the standard of the plugin applies.", "ae8895e3da63"), Color.Silver);
        status.AutoSize = true;
        layout.Controls.Add(status, 0, 1);
        var buttons = MainWindow.Toolbar();
        var save = MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"), true);
        var reset = MainWindow.Button(I18n.Get("All on standard", "7ea7644b9222"));
        var cancel = MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        cancel.DialogResult = DialogResult.Cancel;
        buttons.Controls.AddRange([save, reset]);
        if (savedInDialog is not null) buttons.Controls.Add(cancel);
        else cancel.Dispose();
        layout.Controls.Add(buttons, 0, 2);
        reset.Click += (_, _) => { foreach (var field in fields) field.Override.Checked = false; };
        save.Click += (_, _) =>
        {
            try
            {
                var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                foreach (var (setting, useValue, editor) in fields.Where(field => field.Override.Checked))
                {
                    if (editor is ComboBox options && options.SelectedIndex >= 0)
                        values[setting.Name] = setting.OptionValues.Length > 0 ? setting.OptionValues[options.SelectedIndex] :
                            JsonSerializer.SerializeToElement(options.SelectedIndex == 1);
                    else if (setting.Type == "string" && editor is TextBox)
                        values[setting.Name] = JsonSerializer.SerializeToElement(editor.Text);
                    else if (setting.Type == "number" && (double.TryParse(editor.Text, NumberStyles.Float,
                        CultureInfo.CurrentCulture, out var number) || double.TryParse(editor.Text, NumberStyles.Float,
                        CultureInfo.InvariantCulture, out number)) && double.IsFinite(number))
                        values[setting.Name] = JsonSerializer.SerializeToElement(number);
                    else throw new FormatException($"{I18n.Get("A valid value for", "6664ae06e701")} {setting.Name} eingeben.");
                }
                engine.SetGopeedSettings(manifest.Id, values);
                status.Text = I18n.Get("Plugin settings are stored.", "03419858cb87");
                savedInDialog?.Invoke();
            }
            catch (Exception error) when (error is FormatException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                status.Text = I18n.Display(error.Message);
            }
        };
        return layout;
    }
}
