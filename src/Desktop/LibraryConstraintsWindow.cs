using System.Globalization;
using MultiTunnelDL.Core;

internal sealed class LibraryConstraintsWindow : Form
{
    internal LibraryConstraints? Selection { get; private set; }

    internal LibraryConstraintsWindow(LibraryQuery query)
    {
        var initial = query.Constraints ?? new();
        ServicesWindow.Style(this, I18n.Get("Further library filters", "90442171d735"), new Size(650, 445));
        var grid = ServicesWindow.Grid(this, 11);
        var tags = MainWindow.Editor(string.Join(", ", initial.Tags ?? []));
        tags.PlaceholderText = I18n.Get("Separate tags with comma", "8824277bce80");
        tags.MaxLength = 820;
        var mode = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
        mode.Items.AddRange([I18n.Get("All selected tags", "5b24954090e7"), I18n.Get("At least one of the selected tags", "4e4913ae7835"), I18n.Get("Without tags", "1ae65f5ddde3")]);
        mode.SelectedIndex = initial.OnlyWithoutTags ? 2 : initial.TagMatch == "any" ? 1 : 0;
        tags.Enabled = mode.SelectedIndex != 2;
        mode.SelectedIndexChanged += (_, _) => tags.Enabled = mode.SelectedIndex != 2;
        var folder = MainWindow.Editor(initial.Folder ?? "");
        folder.PlaceholderText = @"Vollständiger Pfad, z. B. C:\Downloads";
        var start = TimeInput(initial.CompletedFrom);
        var end = TimeInput(initial.CompletedBefore);
        var min = MainWindow.Editor(initial.MinBytes?.ToString(CultureInfo.InvariantCulture) ?? "");
        var max = MainWindow.Editor(initial.MaxBytes?.ToString(CultureInfo.InvariantCulture) ?? "");
        ServicesWindow.Row(grid, "Tags", tags, 0);
        ServicesWindow.Row(grid, I18n.Get("Day reconciliation", "e0620514b368"), mode, 1);
        ServicesWindow.Row(grid, I18n.Get("Memory folders", "b7667dc1bc5c"), folder, 2);
        ServicesWindow.Row(grid, I18n.Get("Finished off", "a62e76032897"), start, 3);
        ServicesWindow.Row(grid, I18n.Get("Prepared", "ea61ace1ead5"), end, 4);
        ServicesWindow.Row(grid, I18n.Get("Minimum (bytes)", "269d2ecddf68"), min, 5);
        ServicesWindow.Row(grid, I18n.Get("Not more than (bytes)", "f9e9d15d0d80"), max, 6);
        var fileTypes = ContentFileTypes.Options();
        var fileType = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
        fileType.Items.AddRange([I18n.Get("All file types", "1d962938b4b6"), .. fileTypes.Select(type => type.Label)]);
        fileType.SelectedIndex = Array.FindIndex(fileTypes, type => type.Code == initial.FileType) + 1;
        ServicesWindow.Row(grid, I18n.Get("File type", "6f1810fe7d81"), fileType, 7);
        var hint = MainWindow.MakeLabel(I18n.Get("Empty fields do not limit the search. Dates without time are valid from midnight.", "8e663524ce23"), DesktopAppearance.Current.Text);
        grid.Controls.Add(hint, 0, 8);
        grid.SetColumnSpan(hint, 2);
        var status = MainWindow.MakeLabel("", DesktopAppearance.Current.Text);
        grid.Controls.Add(status, 0, 9);
        grid.SetColumnSpan(status, 2);
        var buttons = MainWindow.Toolbar(FlowDirection.RightToLeft);
        var apply = MainWindow.Button(I18n.Get("Apply", "53a7eab117f2"), true);
        var cancel = MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        cancel.DialogResult = DialogResult.Cancel;
        var reset = MainWindow.Button(I18n.Get("Remove filters", "2fb0556b006f"));
        reset.Click += (_, _) => { Selection = null; DialogResult = DialogResult.OK; };
        buttons.Controls.AddRange([apply, cancel, reset]);
        grid.Controls.Add(buttons, 0, 10);
        grid.SetColumnSpan(buttons, 2);
        AcceptButton = apply;
        CancelButton = cancel;
        apply.Click += (_, _) =>
        {
            try
            {
                bool without = mode.SelectedIndex == 2;
                string[] chosen = without ? [] : tags.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var value = new LibraryConstraints(chosen.Length > 0 ? chosen : null,
                    chosen.Length > 1 && mode.SelectedIndex == 1 ? "any" : null, without,
                    string.IsNullOrWhiteSpace(folder.Text) ? null : folder.Text.Trim(), ReadTime(start.Text), ReadTime(end.Text),
                    ReadSize(min.Text), ReadSize(max.Text))
                { FileType = fileType.SelectedIndex > 0 ? fileTypes[fileType.SelectedIndex - 1].Code : null };
                Selection = value == new LibraryConstraints() ? null : value;
                _ = Engine.FilterLibraryDownloads([], query with { Constraints = Selection, Tag = without ? null : query.Tag });
                DialogResult = DialogResult.OK;
            }
            catch (FormatException error) { status.Text = I18n.Display(error.Message); }
        };
    }

    private static TextBox TimeInput(DateTimeOffset? value)
    {
        var input = MainWindow.Editor(value?.ToLocalTime().ToString("O", CultureInfo.InvariantCulture) ?? "");
        input.PlaceholderText = I18n.Get("YYYY-MM-DD or ISO 8601 with time", "4f5c6a6e732a");
        input.MaxLength = 40;
        return input;
    }

    private static DateTimeOffset? ReadTime(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string[] formats = ["yyyy-MM-dd", "yyyy-MM-ddTHH:mmK", "yyyy-MM-ddTHH:mm:ssK", "yyyy-MM-ddTHH:mm:ss.FFFFFFFK"];
        if (DateTimeOffset.TryParseExact(value.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var time))
            return time;
        throw new FormatException(I18n.Get("Enter the date as YYYY-MM-DD or a time in ISO 8601 format.", "1c1a71cce04a"));
    }

    private static long? ReadSize(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (long.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long result)) return result;
        throw new FormatException(I18n.Get("Enter the size as a whole number of bytes.", "d830e2a0cc3c"));
    }
}
