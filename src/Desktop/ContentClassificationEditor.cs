using MultiTunnelDL.Core;

internal static class ContentClassificationEditor
{
    internal static string BasisLabel(string? basis) => basis switch
    {
        "manual" => I18n.Get("Manually selected", "b38a3987af5d"), "search-result" => "Suchtreffer", "search-title" => I18n.Get("Title of the search hit", "f8407817c1d7"),
        "nzb-manifest" => I18n.Get("NZB metadata", "1da12dd102b2"), "biglybt-profile" => I18n.Get("BiglyBT profile", "1090644338d8"), "file-name" => I18n.Get("File name", "9b5378efc9fc"),
        "unclassified" => I18n.Get("Open", "64509e1af49c"), _ => I18n.Get("Saved", "5e2338e21142")
    };

    internal static ComboBox Category(Engine engine, string? current)
    {
        var input = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDown, MaxLength = 64,
            AccessibleName = "Dateikategorie" };
        input.Items.AddRange(engine.KnownContentCategories());
        input.Text = current ?? ContentCategories.Unknown;
        return input;
    }

    internal static TextBox Tags(IEnumerable<string> tags)
    {
        var input = MainWindow.Editor(string.Join(", ", tags));
        input.PlaceholderText = I18n.Get("Separate tags with comma", "8824277bce80");
        input.AccessibleName = "Tags";
        input.MaxLength = 860;
        return input;
    }

    internal static string[] ReadTags(TextBox input) => input.Text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
}
