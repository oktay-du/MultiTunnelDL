using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

internal sealed record BiglyBtMapping(int Field, string Name);

internal sealed record BiglyBtTemplate(string Name, string UrlFormat, string ResultPath, BiglyBtMapping[] Mappings,
    string? Pattern = null, bool NeedsCookie = false, string? Cookie = null)
{
    private static readonly Regex GroupVariable = new(@"\$\{([1-9][0-9]?)(?:,(ucase|lcase|urldecode))?\}",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static BiglyBtTemplate[] Read(byte[] bytes)
    {
        var templates = ReadStructure(bytes);
        ValidateGroups(templates);
        return templates;
    }

    internal static void ValidateGroups(BiglyBtTemplate[] templates)
    {
        foreach (var template in templates)
            if (template.Pattern is string pattern)
                ValidateGroups(template, CompilePattern(pattern).GetGroupNumbers().ToHashSet());
    }

    internal static async Task<BiglyBtTemplate[]> ReadWithJava(byte[] bytes, string java, CancellationToken token)
    {
        var templates = ReadStructure(bytes);
        await ValidateJavaGroups(templates, java, token);
        return templates;
    }

    internal static async Task ValidateJavaGroups(BiglyBtTemplate[] templates, string java, CancellationToken token)
    {
        var regex = templates.Where(template => template.Pattern is not null).ToArray();
        if (regex.Length == 0) return;
        var groups = await BiglyBtJavaRegex.Groups(java, regex.Select(template => template.Pattern!).ToArray(), token);
        for (int i = 0; i < regex.Length; i++)
            ValidateGroups(regex[i], CaptureGroups(regex[i]).Where(group => group <= groups[i]).ToHashSet());
    }

    internal static BiglyBtTemplate[] ReadStructure(byte[] bytes)
    {
        ReadOnlyMemory<byte> input = bytes;
        if (input.Span.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) input = input[3..];
        using var json = input.Span.Length > 0 && input.Span[0] == 'd'
            ? JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(Vuze(Bencode.Parse(input.ToArray()))))
            : JsonDocument.Parse(input);
        if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("vuze", out var vuze) ||
            vuze.ValueKind != JsonValueKind.Object || !vuze.TryGetProperty("components", out var components) ||
            components.ValueKind != JsonValueKind.Array || components.GetArrayLength() is < 1 or > 64)
            throw new FormatException(I18n.Diagnostic("The file does not contain a supported BiglyBT search template export.", "5696341e449f"));
        List<BiglyBtTemplate> templates = [];
        foreach (var component in components.EnumerateArray())
        {
            if (component.ValueKind != JsonValueKind.Object || !component.TryGetProperty("type", out var componentType) ||
                Integer(componentType) != 1 || !component.TryGetProperty("content", out var content)) continue;
            if (content.ValueKind != JsonValueKind.Object || !content.TryGetProperty("type", out var contentType) ||
                Integer(contentType) is not (1 or 2))
                throw new FormatException(I18n.Diagnostic("Select a declarative BiglyBT-JSON or Regex search template.", "5a48bf7487dc"));
            bool needsCookie = content.TryGetProperty("web.needs_auth", out var auth) &&
                (auth.ValueKind == JsonValueKind.True || Integer(auth) > 0);
            var name = Text(content, "name").Trim();
            var url = Text(content, "web.search_url_format");
            var path = Text(content, "json.path");
            var pattern = Integer(contentType) == 1 ? Text(content, "regex.pattern") : null;
            if (pattern is { Length: < 1 or > 4096 })
                throw new FormatException(I18n.Diagnostic("Regex search patterns need 1 to 4096 characters.", "e15026027217"));
            if (name.Length is < 1 or > 80 || name.Any(char.IsControl) || url.Length > 2048 ||
                url.IndexOf("%s", StringComparison.Ordinal) < 0 ||
                url.IndexOf("%s", StringComparison.Ordinal) != url.LastIndexOf("%s", StringComparison.Ordinal) ||
                !ValidPath(path, allowEmpty: true) || !content.TryGetProperty("web.maps", out var maps) ||
                maps.ValueKind != JsonValueKind.Array || maps.GetArrayLength() is < 1 or > 128)
                throw new FormatException(I18n.Diagnostic("Name, search address or JSON field assignment of the BiglyBT template is invalid.", "eb413eb57657"));
            var mappings = maps.EnumerateArray().Where(entry => entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("field", out _))
                .Select(entry => new BiglyBtMapping(Integer(entry.GetProperty("field")), Text(entry, "name")))
                .Where(mapping => mapping.Field is 1 or 3 or 5 or 102 or 105 or 200).ToArray();
            if ((pattern is null && mappings.Any(item => !ValidPath(item.Name))) ||
                !mappings.Any(item => item.Field == 1) ||
                !mappings.Any(item => item.Field is 102 or 105 or 200))
                throw new FormatException(I18n.Diagnostic("The template needs valid assignments for title and torrent link or infohash.", "ce88c2f14b34"));
            var template = new BiglyBtTemplate(name, url, path, mappings, pattern, needsCookie);
            _ = template.Endpoint("dns-fixture");
            _ = template.Endpoint("origin-check");
            if (template.Endpoint("dns-fixture").GetLeftPart(UriPartial.Authority) !=
                template.Endpoint("origin-check").GetLeftPart(UriPartial.Authority))
                throw new FormatException(I18n.Diagnostic("The search term must not change the target server of the template.", "c99dfc6c839b"));
            templates.Add(template);
        }
        if (templates.Count == 0) throw new FormatException(I18n.Diagnostic("No compatible BiglyBT search template found.", "235b776ee5b8"));
        if (templates.Select(item => item.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != templates.Count)
            throw new FormatException(I18n.Diagnostic("The BiglyBT file contains duplicate template names.", "a95627ea8874"));
        return templates.ToArray();
    }

    internal Uri Endpoint(string query)
    {
        var uri = Services.Url(UrlFormat.Replace("%s", Uri.EscapeDataString(query), StringComparison.Ordinal));
        if (uri.Fragment.Length > 0) throw new FormatException(I18n.Diagnostic("The search address must not contain a URL fragment.", "d3eebbcd3522"));
        return uri;
    }

    internal static async Task<SearchHit[]> Search(Service service, HttpClient http, string query, CancellationToken token, string? java = null)
    {
        var template = JsonSerializer.Deserialize<BiglyBtTemplate>(service.Secret, Storage.Json)
            ?? throw new FormatException(I18n.Diagnostic("This BiglyBT search template is not readable.", "53955e207802"));
        var endpoint = template.Endpoint(query);
        byte[] bytes;
        if (template.Cookie is { Length: > 0 } cookie)
        {
            if (endpoint.Scheme != "https") throw new FormatException(I18n.Diagnostic("A search cookie requires an HTTPS indexer.", "3bd3d7c2b505"));
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            request.Options.Set(Transport.NoRedirect, true);
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            await using var body = await response.Content.ReadAsStreamAsync(token);
            bytes = await Torrent.ReadBounded(body, 2 * 1024 * 1024, token);
        }
        else if (template.NeedsCookie) throw new FormatException(I18n.Diagnostic("For this BiglyBT template, first place the search cookie.", "dd39efd58307"));
        else bytes = await Services.Get(http, endpoint, token);
        List<SearchHit> hits = [];
        if (template.Pattern is string pattern)
        {
            if (!string.IsNullOrEmpty(java))
            {
                var groups = CaptureGroups(template);
                var matches = await BiglyBtJavaRegex.Matches(java, pattern, bytes, groups, token);
                var positions = groups.Select((group, index) => (group, index)).ToDictionary(entry => entry.group, entry => entry.index);
                foreach (var match in matches)
                    AddHit(mapping => Capture(group => match[positions[group]], mapping));
                return hits.ToArray();
            }
            var page = Encoding.UTF8.GetString(bytes);
            try
            {
                foreach (Match match in CompilePattern(pattern).Matches(page).Cast<Match>().Take(100))
                {
                    token.ThrowIfCancellationRequested();
                    AddHit(mapping => Capture(group => match.Groups[group].Value, mapping));
                }
            }
            catch (RegexMatchTimeoutException error) { throw new IOException(I18n.Diagnostic("The search pattern has exceeded its time limit.", "cd56b7913dcc"), error); }
            return hits.ToArray();
        }
        using var json = JsonDocument.Parse(bytes);
        var results = At(json.RootElement, template.ResultPath);
        if (results.ValueKind != JsonValueKind.Array)
            throw new IOException(I18n.Diagnostic("The indexer response does not contain a hit list on the configured JSON path.", "819363fe08d7"));
        foreach (var item in results.EnumerateArray().Take(100))
        {
            AddHit(field =>
            {
                var value = At(item, field);
                return value.ValueKind is JsonValueKind.String or JsonValueKind.Number ? value.ToString() : "";
            });
        }
        return hits.ToArray();

        void AddHit(Func<string, string> value)
        {
            string Field(int field) => template.Mappings.Where(entry => entry.Field == field).Select(entry => value(entry.Name))
                .FirstOrDefault(item => item.Length > 0) ?? "";
            var name = WebUtility.HtmlDecode(Field(1)).Trim();
            var hash = Field(200);
            var link = Field(102);
            if (link.Length == 0) link = Field(105);
            if (link.Length == 0 && Services.ValidHash(hash)) link = "magnet:?xt=urn:btih:" + hash;
            link = WebUtility.HtmlDecode(link).Trim();
            if (link.Length > 0 && Uri.TryCreate(endpoint, link, out var absolute)) link = absolute.AbsoluteUri;
            if (name is { Length: > 0 and <= 512 } && link.Length <= 4096 && Services.DownloadLink(link, "torrent"))
                hits.Add(new(name, service.Name, "torrent", link,
                    long.TryParse(Field(3), NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : null,
                    int.TryParse(Field(5), NumberStyles.None, CultureInfo.InvariantCulture, out var seeds) ? seeds : null,
                    Services.ValidHash(hash) ? hash : null));
        }
    }

    private static Regex CompilePattern(string pattern)
    {
        if (pattern.Length is < 1 or > 4096) throw new FormatException(I18n.Diagnostic("Regex search patterns need 1 to 4096 characters.", "e15026027217"));
        pattern = Regex.Replace(pattern, @"(?<!\\)\\Q(.*?)\\E", match => Regex.Escape(match.Groups[1].Value),
            RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        try
        {
            try { return new(pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(500)); }
            catch (NotSupportedException) { return new(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(150)); }
        }
        catch (ArgumentException error)
        { throw new FormatException(I18n.Diagnostic("The Regex search pattern uses an unsupported syntax.", "254778f9ce73"), error); }
    }

    private static bool ValidCapture(string format, HashSet<int> groups)
    {
        if (format.Length is < 1 or > 512) return false;
        if (int.TryParse(format, NumberStyles.None, CultureInfo.InvariantCulture, out var plain))
            return plain > 0 && groups.Contains(plain);
        var variables = GroupVariable.Matches(format);
        return variables.Count > 0 && variables.All(match => groups.Contains(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture))) &&
            !GroupVariable.Replace(format, "").Contains("${", StringComparison.Ordinal);
    }

    private static void ValidateGroups(BiglyBtTemplate template, HashSet<int> groups)
    {
        if (template.Mappings.Any(item => !ValidCapture(item.Name, groups)))
            throw new FormatException(I18n.Diagnostic("The BiglyBT template contains an invalid regex group assignment.", "69a857f88901"));
    }

    private static int[] CaptureGroups(BiglyBtTemplate template) => template.Mappings.SelectMany(mapping =>
        int.TryParse(mapping.Name, NumberStyles.None, CultureInfo.InvariantCulture, out int group) ? [group] :
        GroupVariable.Matches(mapping.Name).Select(match => int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)))
        .Distinct().Order().ToArray();

    private static string Capture(Func<int, string> group, string format)
    {
        if (int.TryParse(format, NumberStyles.None, CultureInfo.InvariantCulture, out var plain)) return group(plain);
        return GroupVariable.Replace(format, variable =>
        {
            var value = group(int.Parse(variable.Groups[1].Value, CultureInfo.InvariantCulture));
            return variable.Groups[2].Value switch
            {
                "ucase" => value.ToUpperInvariant(),
                "lcase" => value.ToLowerInvariant(),
                "urldecode" => WebUtility.UrlDecode(value),
                _ => value
            };
        });
    }

    private static JsonElement At(JsonElement value, string path)
    {
        foreach (var term in path.Split(['.', ','], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(term, out var next)) return default;
            value = next;
        }
        return value;
    }

    private static string Text(JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";

    private static int Integer(JsonElement item) => item.ValueKind switch
    {
        JsonValueKind.Number when item.TryGetInt32(out var number) => number,
        JsonValueKind.String when int.TryParse(item.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) => number,
        _ => -1
    };

    private static bool ValidPath(string value, bool allowEmpty = false) => value.Length == 0 ? allowEmpty :
        value.Length <= 160 && value.Split(['.', ',']).All(segment => segment.Length != 0 &&
            segment.All(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-' or ' '));

    private static JsonNode? Vuze(Bencode node) => node.Value switch
    {
        long number => JsonValue.Create(number),
        ReadOnlyMemory<byte> bytes => JsonValue.Create(Encoding.UTF8.GetString(bytes.Span)),
        List<Bencode> items => new JsonArray(items.Select(Vuze).ToArray()),
        Dictionary<string, Bencode> map => new JsonObject(map.Where(item => item.Key is not ("uid" or "icon"))
            .Select(item => KeyValuePair.Create(item.Key, Vuze(item.Value)))),
        _ => null
    };
}
