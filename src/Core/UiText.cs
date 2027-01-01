using System.Text.Json;

namespace MultiTunnelDL.Core;

/// <summary>Use the caller's English source text if no translation exists.
/// The active language is fixed before the first view is constructed.</summary>
public static class UiText
{
    public static string Language { get; } = Resolve();
    public static bool IsArabic => Language == "ar";
    private static readonly Lazy<Dictionary<string,string>> Catalog = new(() => ReadCatalog(Language));
    private static string Preferences => Path.Combine(LocalUsers.Home, "ui-language.txt");
    private static bool Known(string? language) => language is "en" or "de" or "tr" or "ar";

    private static string Resolve()
    {
        string? language = Environment.GetEnvironmentVariable("MULTITUNNELDL_UI_LANGUAGE");
        if (Known(language)) return language!;
        try
        {
            if (File.Exists(Preferences) && new FileInfo(Preferences).Length <= 16)
            {
                string saved = File.ReadAllText(Preferences).Trim();
                if (Known(saved)) return saved;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return "en";
    }

    public static void SavePreference(string code)
    {
        if (!Known(code)) throw new ArgumentOutOfRangeException(nameof(code));
        Directory.CreateDirectory(LocalUsers.Home);
        var temp = Preferences + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, code);
            File.Move(temp, Preferences, true);
        }
        finally { File.Delete(temp); }
    }

    private static Dictionary<string,string> ReadCatalog(string language)
    {
        using var data = typeof(UiText).Assembly.GetManifestResourceStream($"MultiTunnelDL.Ui.{language}.json");
        return data == null ? new() : JsonSerializer.Deserialize<Dictionary<string,string>>(data) ?? new();
    }

    // Keep exception matching invariant. Translate messages only at the UI boundary.
    // Old saved messages may still use the original German wording.
    private static readonly Lazy<Dictionary<string,string>> Legacy = new(() => ReadCatalog("de"));
    private static readonly Lazy<Dictionary<string,string>> English = new(() => ReadCatalog("en"));
    private static readonly Lazy<Dictionary<string,string>> DisplayMap = new(() =>
    {
        var map = new Dictionary<string,string>(StringComparer.Ordinal);
        foreach (var source in new[] { English.Value, Legacy.Value })
            foreach (var (id, text) in source)
                if (Catalog.Value.TryGetValue(id, out var localized)) map.TryAdd(text, localized);
        return map;
    });

    public static string Diagnostic(string english, string key) => english;
    public static string Display(string value) => DisplayMap.Value.GetValueOrDefault(value, value);
    internal static string LegacyLabel(string key) => Legacy.Value[key];

    public static string Get(string english, string key) =>
        Language != "en" && Catalog.Value.TryGetValue(key, out string? text) && text.Length != 0 ? text : english;
}
