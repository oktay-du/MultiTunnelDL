using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record LocalAuditCount(int Id, string Name, int Configurations, int Addresses, int Modules, int Components,
    int Databases, int Disabled, int Commented);
public sealed record LocalAuditRow(string Field, string Status, string Value, string Location);
public sealed record LocalAuditPage(int Total, LocalAuditRow[] Rows);

/// <summary>Reads the embedded data block only. No WebView, script loading, links, or profile changes.</summary>
public sealed class LocalAppAudit : IDisposable
{
    private readonly JsonDocument document;
    private readonly Dictionary<int, string> names;
    public static readonly IReadOnlyList<string> Sections = Array.AsReadOnly<string>(
        ["Settings", "Disabled and commented out", "Connections", "Plugins and Functions", "DLLs and packages", "Databases", "Locations", "Source code"]);
    public LocalAuditCount[] Counts { get; }
    public string Date { get; }

    private static readonly Lazy<Dictionary<string,string>> Guide = new(() =>
    {
        using var stream = typeof(LocalAppAudit).Assembly.GetManifestResourceStream("LocalOptionGuide.json")
            ?? throw new InvalidDataException(I18n.Diagnostic("The option descriptions are missing.", "55aabd9a0163"));
        return JsonSerializer.Deserialize<Dictionary<string,string>>(stream) ?? throw new InvalidDataException(I18n.Diagnostic("Empty list of options.", "c4e043e9ae00"));
    });

    public static KeyValuePair<string,string>[] FindOption(string? term)
    {
        var text = (term ?? "").Trim().ToLowerInvariant();
        if (text.Length > 160) throw new FormatException(I18n.Diagnostic("Search term too long.", "e1ebf950d1e3"));
        text = Regex.Replace(text, @"(?<=\[)\d+(?=\])|^(server|feed|task)\d+(?=\.)", m => m.Groups[1].Value + "#");
        return Guide.Value.Where(p => p.Key.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                p.Value.Contains(text, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(p => p.Key.Equals(text,StringComparison.OrdinalIgnoreCase))
            .ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private LocalAppAudit(JsonDocument doc)
    {
        document = doc;
        var root = document.RootElement;
        if (root.GetProperty("version").GetInt32() != 1) throw new FormatException(I18n.Diagnostic("Unknown report version.", "f7a305cff185"));
        Date = S(root, "at");
        names = AppReferenceCatalog.Find().ToDictionary(r => r.Id, r => r.Name);
        var known = new HashSet<int>();
        foreach (var app in root.GetProperty("apps").EnumerateArray())
        {
            var id = Id(app);
            if (!known.Add(id) || !names.ContainsKey(id)) throw new FormatException(I18n.Diagnostic("Unknown or duplicate program number.", "778465d5ce95"));
        }
        if (known.Count == 0 || root.GetProperty("index").ValueKind != JsonValueKind.Object)
            throw new FormatException(I18n.Diagnostic("Empty report or missing component list.", "bfd5faeacbd0"));
        int[] Totals(string key, bool onlyDb = false)
        {
            var counts = new int[names.Keys.Max() + 1];
            foreach (var item in root.GetProperty(key).EnumerateArray())
            {
                var id = Id(item);
                if (!known.Contains(id)) throw new FormatException("An entry is not assigned to any program.");
                if (!onlyDb || item.TryGetProperty("tables", out _)) counts[id]++;
            }
            return counts;
        }
        var addresses = Totals("entries");
        var modules = Totals("mods");
        var files = Totals("files");
        var databases = Totals("files", true);
        Counts = root.GetProperty("apps").EnumerateArray().Select(app =>
        {
            int id = Id(app), off = 0, commented = 0;
            var configs = app.GetProperty("config");
            foreach (var c in configs.EnumerateArray())
            foreach (var row in c.GetProperty("lines").EnumerateArray())
            {
                if (row.GetArrayLength() != 5) throw new FormatException(I18n.Diagnostic("Incomplete configuration line.", "f4b25d7ea130"));
                if (row[2].GetString() is "Off" or "Aus") off++;
                if (row[2].GetString() is "Commented out" or "Auskommentiert") commented++;
            }
            return new LocalAuditCount(id, names[id], configs.GetArrayLength(), addresses[id], modules[id],
                files[id] - databases[id], databases[id], off, commented);
        }).OrderBy(x => x.Id).ToArray();
    }

    public static async Task<LocalAppAudit> Open(string path, CancellationToken token = default)
    {
        if (!Path.GetExtension(path).Equals(".html", StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Please select the local HTML report.", "038b3b4c6b90"));
        byte[] bytes = await Engine.ReadLocalSourceBytes(path, token, 16 * 1024 * 1024).ConfigureAwait(false);
        return await Parse(bytes, token).ConfigureAwait(false);
    }

    internal static async Task<LocalAppAudit> Parse(byte[] bytes, CancellationToken token = default)
    {
        const string marker = "<script type=\"application/octet-stream\" id=\"mtdl-audit-v1\">";
        if (bytes.Length > 16 * 1024 * 1024) throw new FormatException(I18n.Diagnostic("Report too big.", "b351010cf262"));
        JsonDocument? doc = null;
        try
        {
            var text = Encoding.UTF8.GetString(bytes);
            var start = text.IndexOf(marker, StringComparison.Ordinal);
            if (start < 0 || start != text.LastIndexOf(marker, StringComparison.Ordinal))
                throw new FormatException(I18n.Diagnostic("No clear data block.", "e371646a402e"));
            start += marker.Length;
            int end = text.IndexOf("</script>", start, StringComparison.Ordinal);
            if (end <= start) throw new FormatException(I18n.Diagnostic("Data block incomplete.", "b45d65634be0"));
            using var input = new MemoryStream(Convert.FromBase64String(text[start..end]), false);
            using var zipped = new GZipStream(input, CompressionMode.Decompress);
            var payload = await Torrent.ReadBounded(zipped, 48 * 1024 * 1024, token, "Data block too large.").ConfigureAwait(false);
            doc = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 32 });
            var result = new LocalAppAudit(doc);
            doc = null;
            return result;
        }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException or FormatException or JsonException or
            KeyNotFoundException or IndexOutOfRangeException or ArgumentException or OverflowException)
        { throw new FormatException(I18n.Diagnostic("The file does not contain a valid local MultiTunnelDL report.", "74fe59919982")); }
        finally { doc?.Dispose(); }
    }

    private static string S(JsonElement e, string k) => e.TryGetProperty(k, out var x) ? Short(x.ToString()) : "";
    private static int Id(JsonElement e) => e.GetProperty("id").GetInt32();
    private static string Short(string s) => s.Length <= 3072 ? s : s[..3072] + " …";
    private static string Join(JsonElement e, string k) =>
        e.TryGetProperty(k, out var x) && x.ValueKind == JsonValueKind.Array ?
        Short(string.Join(" · ", x.EnumerateArray().Take(120).Select(v => Short(v.ToString())))) : "";

    public LocalAuditPage Page(int id, int section, string? filter, int offset = 0)
    {
        var search = (filter ?? "").Trim();
        if (search.Length > 160 || section < 0 || section >= Sections.Count || !names.ContainsKey(id) || offset < 0)
            throw new FormatException(I18n.Diagnostic("Invalid selection in the report.", "f105449519c3"));
        try
        {
            var rows = new List<LocalAuditRow>();
            int matches = 0;
            foreach (var row in ReadRows(id, section))
            {
                if (search.Length != 0 && !row.Field.Contains(search, StringComparison.OrdinalIgnoreCase) &&
                    !row.Value.Contains(search, StringComparison.OrdinalIgnoreCase) && !row.Status.Contains(search, StringComparison.OrdinalIgnoreCase) &&
                    !row.Location.Contains(search, StringComparison.OrdinalIgnoreCase)) continue;
                if (matches++ >= offset && rows.Count < 200) rows.Add(row);
            }
            return new(matches, rows.ToArray());
        }
        catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException or
            ArgumentException or JsonException or OverflowException)
        { throw new FormatException(I18n.Diagnostic("This section is incomplete or damaged.", "92515f49e097")); }
    }

    private IEnumerable<LocalAuditRow> ReadRows(int id, int section)
    {
        var root = document.RootElement;
        var app = root.GetProperty("apps").EnumerateArray().First(x => Id(x) == id);
        if (section is 0 or 1)
        {
            foreach (var file in app.GetProperty("config").EnumerateArray())
            {
                var src = S(file,"src") + (S(file,"unit") == "Byte" ? " · Byte " : " · Line ");
                foreach (var row in file.GetProperty("lines").EnumerateArray())
                {
                    // Earlier audit reports stored localized labels as data.
                    var state = Short(row[2].ToString()) switch
                    {
                        "Aus" => "Off", "Auskommentiert" => "Commented out",
                        "Schalter 0" => "Switch 0", "Vorgabe · Aus" => "Default · Off",
                        var value => value
                    };
                    if (section == 1 && state is not ("Off" or "Commented out" or "Switch 0" or "Default · Off")) continue;
                    yield return new(Short(row[1].ToString()), state, (Short(row[3].ToString()) + "  " + Short(row[4].ToString())).Trim(),
                        src + Short(row[0].ToString()));
                }
            }
        }
        else if (section == 2)
        {
            foreach (var e in root.GetProperty("entries").EnumerateArray())
                if (Id(e) == id) yield return new(S(e,"host"), S(e,"transport") + " " + S(e,"port"),
                    S(e,"role") + " · " + S(e,"kind") + " " + S(e,"url"), Join(e, "sources"));
        }
        else if (section is 3 or 7)
        {
            if (section == 3)
                foreach (var package in app.GetProperty("plugins").EnumerateArray())
                    yield return new(Short(package.ToString()), "Package", "Activation not tested.", "");
            foreach (var m in root.GetProperty("mods").EnumerateArray())
            {
                if (Id(m) != id || (section == 7) != S(m,"kind").StartsWith("GitHub", StringComparison.Ordinal)) continue;
                var src = S(m,"src");
                yield return new(src, S(m,"kind"), S(m,"lines") + " Lines", S(m,"sha256") + S(m,"sha"));
                foreach (var symbol in m.GetProperty("symbols").EnumerateArray())
                    yield return new(Short(symbol[0].ToString()), "Symbol", Short(symbol[3].ToString()),
                        src + " · Line " + Short(symbol[1].ToString()));
            }
        }
        else if (section is 4 or 5)
        {
            var index = root.GetProperty("index");
            foreach (var file in root.GetProperty("files").EnumerateArray())
            {
                if (Id(file) != id) continue;
                var path = S(file, "path");
                if (file.TryGetProperty("tables",out var tables))
                {
                    if (section != 5) continue;
                    yield return new(path,S(file,"kind"),S(file,"note"), tables.GetArrayLength() + " Schemaobjekte");
                    foreach (var tab in tables.EnumerateArray())
                    {
                        var table = S(tab,"name");
                        yield return new(table, S(tab,"type"), S(tab,"meaning") + " " + Join(tab,"indexes") + " " + Join(tab,"refs"), path);
                        if (!tab.TryGetProperty("columns",out var columns)) continue;
                        foreach (var col in columns.EnumerateArray())
                        {
                            if (col.ValueKind != JsonValueKind.Array || col.GetArrayLength() < 2) continue;
                            string part(int n) => n < col.GetArrayLength() ? Short(col[n].ToString()) : "";
                            var type = part(1) + (part(2) is "" or "0" ? "" : " · PK") + (part(3) == "1" ? " · NN" : "");
                            yield return new(table + "." + part(0), "Column · " + type, part(4), path);
                        }
                    }
                }
                else if (section == 4)
                {
                    var sha = S(file,"sha256");
                    if (!index.TryGetProperty(sha, out var item)) { yield return new(path,"Open",S(file,"note"),sha); continue; }
                    yield return new(path, S(item,"kind")+" "+S(item,"arch"), Join(item,"imports")+" "+S(item,"note"),sha);
                    foreach (var key in new[] {"functions","exports","components","methods"})
                    {
                        if (!item.TryGetProperty(key, out var array)) continue;
                        foreach (var v in array.EnumerateArray())
                            yield return new(Short(v.ToString()), key switch { "exports" => "Export", "functions" => "Import",
                                "methods" => ".NET method", _ => "Paketinhalt" }, "", path);
                    }
                }
            }
        }
        else if (section == 6)
        {
            yield return new(S(app,"exe"), "Programme", S(app,"ver"), S(app,"sha256"));
            foreach (var p in app.GetProperty("roots").EnumerateArray())
                yield return new(S(p,"path"),"Folder", S(p,"count")+" Files",S(p,"note"));
            foreach (var p in app.GetProperty("shortcuts").EnumerateArray())
                yield return new(S(p,"file"),"Linking", S(p,"status"),S(p,"target"));
        }
    }
    public void Dispose() => document.Dispose();
}
