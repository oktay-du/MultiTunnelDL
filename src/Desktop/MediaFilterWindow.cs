using System.Globalization;
using MultiTunnelDL.Core;

internal sealed class MediaFilterWindow : Form
{
    internal SearchMediaFilter Filter { get; private set; }

    internal MediaFilterWindow(SearchMediaFilter filter, IEnumerable<SearchMedia> available)
    {
        Filter = filter;
        ServicesWindow.Style(this, "Medienfilter", new Size(590, 574));
        var fields = ServicesWindow.Grid(this, 14);
        var media = available.ToArray();
        var language = Choice(SearchMedia.KnownLanguages, filter.Language, I18n.Get("All languages", "fd4f0b09277f"));
        var heights = media.Select(item => item.Height).OfType<int>().Concat([360, 480, 576, 720, 1080, 1440, 2160, 4320])
            .Distinct().Order().Select(value => value.ToString(CultureInfo.InvariantCulture));
        var resolution = Choice(heights, NumberText(filter.Height), I18n.Get("All resolutions", "4cd37fab5698"));
        var season = NumberInput(filter.Season, I18n.Get("All squadrons", "a0a1619785ad"));
        var episode = NumberInput(filter.Episode, I18n.Get("All consequences", "edef4269c2bb"));
        var year = NumberInput(filter.Year, I18n.Get("All years", "ccaefee239e0"));
        var subtitles = Choice([SearchMediaFilter.AnySubtitle, .. SearchMedia.KnownLanguages], filter.Subtitle, I18n.Get("All", "3801a35c5182"));
        var version = Choice([SearchMediaFilter.Dubbed, SearchMediaFilter.Original, SearchMediaFilter.OriginalWithSubtitles,
            SearchMediaFilter.MultiAudio], filter.Version, "All versions");
        var platform = Choice(["Windows", "macOS", "Linux", "Android", "iOS", "FreeBSD"], filter.Platform, I18n.Get("All platforms", "030db4391284"));
        var arch = Choice(["x86", "x64", "ARM", "ARM64"], filter.Architecture, I18n.Get("All architectures", "e833254146b0"));
        var formats = media.Select(item => item.Extension).OfType<string>()
            .Concat([".mkv", ".mp4", ".mp3", ".flac", ".pdf", ".epub", ".exe", ".iso", ".zip", ".7z"])
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);
        var extension = Choice(formats, filter.Extension, I18n.Get("All file endings", "e2f37f0ad487"));
        var artist = MainWindow.Editor(filter.Artist ?? "");
        artist.MaxLength = 160;
        artist.PlaceholderText = I18n.Get("All interpreters", "0cb14d6334c4");
        var album = MainWindow.Editor(filter.Album ?? "");
        album.MaxLength = 160;
        album.PlaceholderText = I18n.Get("All albums", "8007c3288bb6");
        var bitrate = NumberInput(filter.MinimumBitrateKbps, I18n.Get("All bitrates", "89ebd38266da"));
        bitrate.MaxLength = 6;

        ServicesWindow.Row(fields, "Language", language, 0);
        ServicesWindow.Row(fields, I18n.Get("Resolution (rows)", "37a79ccf38f1"), resolution, 1);
        ServicesWindow.Row(fields, I18n.Get("Stage", "dba54607da58"), season, 2);
        ServicesWindow.Row(fields, I18n.Get("Episode", "a742ba3865c8"), episode, 3);
        ServicesWindow.Row(fields, I18n.Get("Year", "ed1ad93b8967"), year, 4);
        ServicesWindow.Row(fields, I18n.Get("Subtitles", "7618f19c5dfa"), subtitles, 5);
        ServicesWindow.Row(fields, I18n.Get("Tone-capture", "388463063dbb"), version, 6);
        ServicesWindow.Row(fields, I18n.Get("Platform", "cdf648878bc0"), platform, 7);
        ServicesWindow.Row(fields, I18n.Get("Architecture", "f00ea7eeb549"), arch, 8);
        ServicesWindow.Row(fields, I18n.Get("File content", "078167d6c796"), extension, 9);
        ServicesWindow.Row(fields, "Interpret", artist, 10);
        ServicesWindow.Row(fields, "Album", album, 11);
        ServicesWindow.Row(fields, "Mindestbitrate (kb/s)", bitrate, 12);
        var tools = MainWindow.Toolbar();
        var apply = MainWindow.Button(I18n.Get("Apply", "53a7eab117f2"), true);
        var reset = MainWindow.Button(I18n.Get("Reset filters", "5b59510b692f"));
        var close = MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        close.DialogResult = DialogResult.Cancel;
        AcceptButton = apply;
        CancelButton = close;
        tools.Controls.AddRange([apply, reset, close]);
        fields.Controls.Add(tools, 0, 13);
        fields.SetColumnSpan(tools, 2);
        reset.Click += (_, _) =>
        {
            Filter = new();
            DialogResult = DialogResult.OK;
        };
        apply.Click += (_, _) =>
        {
            try
            {
                Filter = new(Selected(language), ParseNumber(Selected(resolution), 144, 8640, I18n.Get("Dissolution", "fbe3690d7b90")),
                    ParseNumber(season.Text, 0, 999, I18n.Get("Stage", "dba54607da58")), ParseNumber(episode.Text, 0, 9999, I18n.Get("Episode", "a742ba3865c8")),
                    ParseNumber(year.Text, 1900, 2099, I18n.Get("Year", "ed1ad93b8967")), Selected(subtitles), Selected(version),
                    Selected(platform), Selected(arch), Selected(extension))
                {
                    Artist = artist.Text.Trim() is { Length: > 0 } selectedArtist ? selectedArtist : null,
                    Album = album.Text.Trim() is { Length: > 0 } selectedAlbum ? selectedAlbum : null,
                    MinimumBitrateKbps = ParseNumber(bitrate.Text, 1, 100000, "Mindestbitrate")
                };
                DialogResult = DialogResult.OK;
            }
            catch (FormatException error) { MessageBox.Show(this, I18n.Display(error.Message), "Medienfilter"); }
        };
    }

    private static ComboBox Choice(IEnumerable<string> values, string? selected, string all)
    {
        var list = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
        list.Items.Add(all);
        list.Items.AddRange(values.ToArray());
        if (selected is not null && !list.Items.Contains(selected)) list.Items.Add(selected);
        list.SelectedIndex = selected is null ? 0 : list.Items.IndexOf(selected);
        return list;
    }

    private static TextBox NumberInput(int? value, string hint)
    {
        var field = MainWindow.Editor(NumberText(value) ?? "");
        field.PlaceholderText = hint;
        field.MaxLength = 4;
        return field;
    }

    private static string? Selected(ComboBox box) => box.SelectedIndex > 0 ? box.SelectedItem as string : null;

    private static string? NumberText(int? value) => value?.ToString(CultureInfo.InvariantCulture);

    private static int? ParseNumber(string? text, int min, int max, string name)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (!int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int value) || value < min || value > max)
            throw new FormatException($"{name} {I18n.Get("must be between", "3ed0f93758e0")} {min} and {max}.");
        return value;
    }
}

internal static class MediaText
{
    internal static string Summary(SearchMedia? media)
    {
        if (media is null) return "";
        List<string> parts = [];
        if (media.Languages is { Length: > 0 } audio) parts.Add(string.Join(", ", audio));
        else if (media.MultiAudio) parts.Add(I18n.Get("Multilingualism", "1ec2fd3a29e1"));
        if (media.Height is int height) parts.Add($"{height} {I18n.Get("Lines", "767f04bc6a54")}");
        if (media.Season is int season) parts.Add($"S{season:00}");
        if (media.Episodes is { Length: > 0 } episodes)
            parts.Add(string.Join(", ", episodes.Select(span => span.From == span.To ? $"E{span.From:00}" : $"E{span.From:00}–{span.To:00}")));
        if (media.Year is int year) parts.Add(year.ToString(CultureInfo.InvariantCulture));
        if (media.OriginalAudio) parts.Add(I18n.Get("Original sound", "26f8746b78a4"));
        if (media.Dubbed) parts.Add(I18n.Get("Synchronised", "da7f91ee2818"));
        if (media.Subtitles is { Length: > 0 } subs) parts.Add("UT " + string.Join(", ", subs));
        else if (media.HasSubtitles) parts.Add(I18n.Get("Subtitles", "7618f19c5dfa"));
        if (media.Platform is { } platform) parts.Add(platform);
        if (media.Architecture is { } architecture) parts.Add(architecture);
        if (media.Artist is { } artist) parts.Add(artist);
        if (media.Album is { } album) parts.Add(album);
        if (media.BitrateKbps is int bitrate) parts.Add($"{bitrate:N0} kb/s");
        if (media.Extension is { } extension) parts.Add(extension);
        return string.Join(" · ", parts);
    }
}
