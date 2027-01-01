using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private static async Task<string> ReadPublicSource(HttpClient client, Uri uri, PublicProfileSource source, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Options.Set(Transport.NoRedirect, true);
        if (uri.IdnHost == "api.github.com") request.Headers.UserAgent.ParseAdd("MultiTunnelDL");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        await using var body = await response.Content.ReadAsStreamAsync(token);
        if (source.Name == "VPN Gate") return await ReadVpnGatePrefix(body, token);
        if (source.Format == PublicSourceFormat.FineProxy || source.Name == "ProxyFreeOnly")
            return Encoding.UTF8.GetString(await Torrent.ReadBounded(body, 6 * 1024 * 1024, token));
        return await Profiles.ReadAsync(body, token);
    }

    private static string ExtractPublicSource(string text, PublicSourceFormat format)
    {
        if (format == PublicSourceFormat.Feed) return text;
        if (format == PublicSourceFormat.Readme)
        {
            var links = ReadSourceMatches(text, """<td>\s*<code>\s*((?:vless|vmess|trojan|ss|hysteria2|hy2|tuic)://[^<\s]+)\s*</code>\s*</td>""")
                .Select(match => WebUtility.HtmlDecode(match.Groups[1].Value)).Distinct(StringComparer.Ordinal).ToArray();
            return links.Length > 0 ? string.Join('\n', links) : throw new IOException(I18n.Diagnostic("There are currently no importable profiles in the GitHub table.", "376bb503137f"));
        }

        if (format == PublicSourceFormat.FineProxy)
        {
            var export = ReadSourceMatches(text, """\bclass="fpb-data"[^>]*\bdata-json="([^"]+)"(?=\s|>)""").FirstOrDefault();
            if (export is not null) return WebUtility.HtmlDecode(export.Groups[1].Value);
        }
        if (format == PublicSourceFormat.IPRoyal)
        {
            var table = ReadSourceMatches(text, """<astro-island\b[^>]*\bcomponent-export="default"[^>]*>""");
            foreach (var component in table.Where(match => match.Value.Contains("/FreeProxyListTable.", StringComparison.Ordinal)))
            {
                var props = ReadSourceMatches(component.Value, """\bprops="([^"]+)"(?=\s|>)""").FirstOrDefault();
                if (props is null || JsonNode.Parse(WebUtility.HtmlDecode(props.Groups[1].Value))?["initialData"]?[1]?["records"]?[1] is not JsonArray records)
                    continue;
                var rows = new JsonArray();
                foreach (var record in records.OfType<JsonArray>())
                {
                    if (record.Count < 2 || record[1] is not JsonObject row) continue;
                    rows.Add(new JsonObject { ["ip"] = AstroValue(row, "ip"), ["port"] = AstroValue(row, "port"),
                        ["protocol"] = AstroValue(row, "protocol") });
                }
                return rows.ToJsonString();
            }
        }
        throw new IOException(I18n.Diagnostic("The provider website does not currently contain a readable proxy export.", "a02adefe323f"));
    }

    private static string? AstroValue(JsonObject row, string name) =>
        row[name] is JsonArray { Count: 2 } value ? value[1]?.ToString() : null;

    private async Task<ImportResult> ImportPublishedOpenVpn(HttpClient client, Uri uri, PublicProfileSource source, CancellationToken token)
    {
        var published = await ReadPublicSource(client, uri, source, token);
        string? login = null;
        (Uri Url, string Name)[] files;
        if (source.Format == PublicSourceFormat.VpnBook)
        {
            var credentials = ReadSourceMatches(published, """<code class="font-mono text-lg font-semibold text-gray-900">([A-Za-z0-9_-]{1,100})</code>""")
                .Select(match => match.Groups[1].Value).ToArray();
            if (credentials.Length != 2 || credentials[0] != "vpnbook")
                throw new IOException(I18n.Diagnostic("The public VPNBook login could not be clearly read.", "ef6cac502507"));
            login = $"\n<auth-user-pass>\n{credentials[0]}\n{credentials[1]}\n</auth-user-pass>\n";
            files = ReadSourceMatches(published, """\b([a-z]{2}\d{1,4}\.vpnbook\.com)\b""")
                .Select(match => match.Groups[1].Value).Distinct(StringComparer.Ordinal).Take(16)
                .Select(host => (new Uri(uri, $"/api/openvpn?hostname={host}&protocol=tcp443"), $"{host}-tcp443.ovpn"))
                .ToArray();
        }
        else
        {
            if (JsonNode.Parse(published) is not JsonArray directory)
                throw new IOException(I18n.Diagnostic("The OpenVPN directory is currently unreadable.", "c200407e503f"));
            files = directory.OfType<JsonObject>().Where(entry => entry["type"]?.ToString() == "file")
                .Select(entry => entry["name"]?.ToString()).OfType<string>()
                .Where(name => ReadSourceMatches(name, """^server_\d{1,5}_[A-Z]{2}\.ovpn$""").Any())
                .GroupBy(name => name[^7..^5], StringComparer.Ordinal)
                .SelectMany(group => group.Select((name, index) => (Name: name, Index: index)))
                .OrderBy(file => file.Index).Take(12)
                .Select(file => (new Uri("https://raw.githubusercontent.com/9xN/auto-ovpn/main/configs/" + file.Name), file.Name))
                .ToArray();
        }
        if (files.Length == 0) throw new IOException(I18n.Diagnostic("The source does not currently list OpenVPN configurations.", "ba3b35882ab0"));

        var configuration = new string?[files.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, files.Length),
            new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = token }, async (index, ct) =>
            {
                try
                {
                    var body = await ReadPublicSource(client, files[index].Url, source, ct);
                    configuration[index] = body + login;
                }
                catch (Exception error) when (error is HttpRequestException or IOException or FormatException) { }
            });
        var warnings = files.Where((_, index) => configuration[index] is null)
            .Select(file => $"{file.Name} · Profile could not be accessed.").ToList();
        return Import(files.Select((file, index) => (Data: configuration[index], file.Name))
            .Where(file => file.Data is not null).Select(file => (file.Data!, file.Name)),
            warnings, enabled: true, sourceName: source.Name);
    }

    private static IEnumerable<Match> ReadSourceMatches(string text, string pattern) =>
        Regex.Matches(text, pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2)).Cast<Match>();
}
