using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal sealed record CrawlJob(DownloadInput[] Links, DownloadBatchOptions Options, bool OverrideRules, string? Notice,
    string[] ArchivePasswords, string? FilePassword, bool DeepAnalysis)
{
    internal int Group { get; init; } = 1;

    private static readonly string[] Priorities = ["LOWEST", "LOWER", "LOW", "DEFAULT", "HIGH", "HIGHER", "HIGHEST"];
    private static readonly string[] Unsupported = ["addOfflineLink", "setBeforePackagizerEnabled", "type"];

    private static readonly Regex DynamicVariable = new(@"<jd:([^<>]+)>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex DateFormat = new(@"\A(?:yyyy|yy|MM|dd|HH|mm|ss|[-_. ])+\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static CrawlJob[] Read(byte[] content, DateTimeOffset? at = null, Action<int, string>? reportGroupError = null)
    {
        var importedAt = at ?? DateTimeOffset.Now;
        var source = new UTF8Encoding(false, true).GetString(content).TrimStart('\uFEFF').Trim();
        if (source.StartsWith('[') || source.StartsWith('{'))
        {
            using var json = JsonDocument.Parse(source, new JsonDocumentOptions { MaxDepth = 8 });
            if (json.RootElement.ValueKind == JsonValueKind.Object) return [FromJson(json.RootElement, importedAt)];
            if (json.RootElement.GetArrayLength() is < 1 or > 100)
                throw new FormatException(I18n.Diagnostic("A crawl job file needs 1 to 100 groups.", "4140fe0be29c"));
            List<CrawlJob> jobs = [];
            int group = 0;
            foreach (var item in json.RootElement.EnumerateArray())
            {
                group++;
                try { jobs.Add(FromJson(item, importedAt) with { Group = group }); }
                catch (FormatException error) when (reportGroupError is not null) { reportGroupError(group, error.Message); }
                catch (JsonException) when (reportGroupError is not null) { reportGroupError(group, "Invalid crawljob field values."); }
            }
            return [.. jobs];
        }
        var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var text = new StringBuilder();
        bool readingLinks = false;
        foreach (var raw in source.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (raw.StartsWith('#')) continue;
            if (readingLinks && IsContinuationLink(raw))
            {
                text.AppendLine(raw);
                continue;
            }
            var pair = raw.Split('=', 2, StringSplitOptions.TrimEntries);
            if (pair.Length != 2 || pair[0].Length == 0 || !settings.TryAdd(pair[0], pair[1]))
                throw new FormatException(I18n.Diagnostic("Crawljob lines each need a unique key and value.", "76550afb7ee5"));
            readingLinks = pair[0].Equals("text", StringComparison.OrdinalIgnoreCase);
            if (readingLinks) text.AppendLine(pair[1]);
        }
        if (settings.ContainsKey("text")) settings["text"] = text.ToString();
        return [Create(settings, importedAt)];
    }

    private static string? FilenameTemplate(string name, DateTimeOffset at)
    {
        if (name.Length > 180 || name.IndexOfAny(['/', '\\', '{', '}']) >= 0 || name.Any(char.IsControl)) return null;
        var pattern = DynamicVariable.Replace(name, match =>
        {
            string variable = match.Groups[1].Value;
            return variable.ToLowerInvariant() switch
            {
                "orgfilename" => "{name}{ext}",
                "orgfilenamewithoutext" => "{name}",
                "orgfiletype" => "{type}",
                "packagename" => "{package}",
                "hoster:-1" => "{host}",
                _ => DateVariable(variable, at) ?? match.Value
            };
        });
        return pattern.Length <= 180 && pattern.IndexOfAny(['<', '>', ':']) < 0 ? pattern : null;
    }

    private static string? DateVariable(string variable, DateTimeOffset at)
    {
        const string prefix = "simpledate:";
        if (!variable.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var format = variable[prefix.Length..];
        return format.Length <= 48 && DateFormat.IsMatch(format) ? at.ToString(format, CultureInfo.InvariantCulture) : null;
    }

    private static bool IsContinuationLink(string line) => line.StartsWith("ed2k://|file|", StringComparison.OrdinalIgnoreCase) ||
        Uri.TryCreate(line, UriKind.Absolute, out var uri) &&
        uri.Scheme is "http" or "https" or "ftp" or "ftps" or "ftpes" or "ftpsi" or "magnet" or "multitunneldl" or "gopeed";

    private static CrawlJob FromJson(JsonElement item, DateTimeOffset at)
    {
        if (item.ValueKind != JsonValueKind.Object) throw new FormatException(I18n.Diagnostic("Crawljob group expected.", "227631c247d8"));
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in item.EnumerateObject())
        {
            var value = property.Value.ValueKind switch
            {
                JsonValueKind.Null => "",
                JsonValueKind.String => property.Value.GetString() ?? "",
                _ => property.Value.GetRawText()
            };
            if (!fields.TryAdd(property.Name, value))
                throw new FormatException(I18n.Diagnostic("A crawl job group contains a double key.", "4325683643a7"));
        }
        return Create(fields, at);
    }

    private static CrawlJob Create(Dictionary<string, string> fields, DateTimeOffset at)
    {
        var links = Engine.ParseIntakeText(fields.GetValueOrDefault("text") ?? "", supportedOnly: true);
        if (links.Length == 0) throw new FormatException(I18n.Diagnostic("In the crawl job, text with supported download links is missing.", "eecfa8fce17d"));
        var name = Get("filename");
        var package = Get("packageName");
        var folder = Get("downloadFolder");
        if (folder?.StartsWith(@"\\", StringComparison.Ordinal) == true)
            throw new FormatException(I18n.Diagnostic("Crawljob goals must be on a local drive.", "4c6b91494191"));
        const string packageToken = "<jd:packagename>";
        folder = folder?.TrimEnd();
        var suffix = folder?.TrimEnd('\\', '/');
        bool packageFolder = suffix is not null && suffix.EndsWith(packageToken, StringComparison.OrdinalIgnoreCase) &&
            (suffix.Length == packageToken.Length || suffix[^(packageToken.Length + 1)] is '\\' or '/');
        if (packageFolder) folder = suffix![..^packageToken.Length];
        if (folder?.Contains("<", StringComparison.Ordinal) == true)
        {
            folder = DynamicVariable.Replace(folder, match =>
            {
                string variable = match.Groups[1].Value;
                if (variable.Equals("packagename", StringComparison.OrdinalIgnoreCase) && package is not null)
                    return Engine.SanitizeFileName(package);
                return DateVariable(variable, at) ?? throw new FormatException(I18n.Diagnostic("The Crawljob destination folder contains an unsupported wildcard.", "7c946c72eb97"));
            });
            if (folder.IndexOfAny(['<', '>']) >= 0) throw new FormatException(I18n.Diagnostic("The Crawljob destination folder contains an invalid placeholder.", "b54963de88bf"));
        }
        var prefix = Get("priority");
        int priority = prefix is null ? 3 : Array.IndexOf(Priorities, prefix.ToUpperInvariant());
        if (priority < 0) throw new FormatException(I18n.Diagnostic("Crawljob priority is invalid.", "58a22aa0da87"));
        List<string> omitted = [.. Unsupported.Where(key => Get(key) is not (null or "false" or "FALSE" or "0" or "[]" or "NORMAL" or "UNSET"))];
        int? connections = null;
        if (Get("chunks") is { } chunks && chunks is not ("0" or "UNSET"))
        {
            if (int.TryParse(chunks, out int count) && count is >= 1 and <= 8) connections = count;
            else omitted.Add("chunks (support 1 to 8 connections)");
        }
        if (name is not null)
        {
            name = links.Length == 1 ? FilenameTemplate(name, at) : null;
            if (name is null) omitted.Add("filename");
        }
        if (Flag("autoStart") == true || Flag("autoConfirm") == true || Flag("forcedStart") == true)
            omitted.Add("Automatic takeover or start");
        var passwords = Get("extractPasswords") is string entries ? JsonSerializer.Deserialize<string[]>(entries) ?? [] : [];
        passwords = Engine.ValidArchivePasswords(passwords);
        var filePassword = Get("downloadPassword");
        if (filePassword is { Length: > 512 } || filePassword?.Any(char.IsControl) == true)
            throw new FormatException(I18n.Diagnostic("Crawljob file password is invalid.", "0961d8a044f6"));
        var notice = omitted.Count == 0 ? null : "Crawljob fields without acquisition: " + string.Join(", ", omitted) + ".";
        bool deepAnalysis = Get("deepAnalyseEnabled") switch
        {
            "0" => false,
            "1" => true,
            _ => Flag("deepAnalyseEnabled") == true
        };
        return new(links, new(package, folder, packageFolder, name, Get("comment"), priority - 3,
            StartPaused: Flag("enabled") == false || Flag("autoStart") == false, AutoExtractZip: Flag("extractAfterDownload"),
            HttpConnections: connections),
            Flag("overwritePackagizerEnabled") == true, notice, passwords, filePassword, deepAnalysis);

        string? Get(string key) => fields.GetValueOrDefault(key) is { Length: > 0 } value ? value : null;
        bool? Flag(string key)
        {
            var raw = Get(key);
            if (raw is null || raw.Equals("UNSET", StringComparison.OrdinalIgnoreCase)) return null;
            return bool.TryParse(raw, out var value) ? value : throw new FormatException($"{I18n.Diagnostic("Crawljob field", "a0fbbad5ab69")} {key} {I18n.Diagnostic("is invalid.", "45bf6a299eb7")}");
        }
    }
}
