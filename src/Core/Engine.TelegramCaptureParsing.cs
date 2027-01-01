using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private static readonly HashSet<string> TelegramFileTypes = new(StringComparer.OrdinalIgnoreCase)
        { ".npvt", ".npvs", ".npvo", ".npv4", ".ovpn", ".conf", ".wg", ".json", ".jsonc", ".txt" };

    private static async Task<TelegramCapture[]> FetchTelegramCaptures(HttpClient client, TelegramChannel channel,
        DateTimeOffset since, CancellationToken token)
    {
        var now = DateTimeOffset.UtcNow;
        var address = new Uri(channel.Address);
        if (channel.Page is not null)
        {
            var page = await ReadTelegramPage(client, address, token);
            var proxies = ParseTelegramProxyFeed(page, false);
            return proxies.Length == 0
                ? throw new IOException(I18n.Diagnostic("The public page does not provide directly readable Telegram proxy links in its HTML view.", "a6ed96727d60"))
                : proxies.Select(proxy => new TelegramCapture(TelegramId(proxy.Url), now, channel.Address,
                    "Telegram-Proxy", proxy.Protocol, proxy.Url)).ToArray();
        }

        Dictionary<string, TelegramCapture> items = new(StringComparer.Ordinal);
        bool visible = await ReadWindow("");
        if (!visible && channel.Handle == "AzadNet")
            foreach (string search in new[] { ".npvs", ".npvt", ".ovpn", "vless", "proxy" })
                visible |= await ReadWindow(search);
        if (!visible) throw new IOException(I18n.Diagnostic("Telegram does not provide any public contributions with date for this source.", "d2f859e2a976"));
        var result = items.Values.OrderByDescending(item => item.PostedAt).Take(1000).ToArray();
        foreach (int index in Enumerable.Range(0, result.Length).Where(i => result[i].DirectUrl is not null).Take(12))
        {
            var item = result[index];
            try
            {
                var data = await ReadTelegramAttachment(client, item.DirectUrl!, item.Name, token);
                if (data is not null) result[index] = item with { Data = data };
            }
            catch (Exception error) when (error is IOException or HttpRequestException or FormatException or DecoderFallbackException) { }
        }
        return result;

        async Task<bool> ReadWindow(string search)
        {
            int? before = null;
            for (int pageNumber = 0; pageNumber < 40; pageNumber++)
            {
                List<string> parameters = [];
                if (search.Length != 0) parameters.Add("q=" + Uri.EscapeDataString(search));
                if (before is int cursor) parameters.Add("before=" + cursor.ToString(CultureInfo.InvariantCulture));
                var uri = new UriBuilder(address) { Query = string.Join('&', parameters) }.Uri;
                var page = await ReadTelegramPage(client, uri, token);
                var (batch, oldest, next) = ParseTelegramChannelPage(page, channel.Handle, since, now);
                if (oldest == DateTimeOffset.MaxValue)
                {
                    if (pageNumber == 0) return false;
                    throw new IOException(I18n.Diagnostic("A following page of the public Telegram preview is not readable.", "137d75b628f3"));
                }
                foreach (var item in batch)
                    if (!items.TryGetValue(item.Id, out var known) || item.PostedAt > known.PostedAt) items[item.Id] = item;
                if (oldest <= since || next is null) return true;
                if (before is int prior && next >= prior)
                    throw new IOException(I18n.Diagnostic("The public Telegram preview provided the same following page again.", "1b7c34e24a5b"));
                before = next;
            }
            throw new IOException(I18n.Diagnostic("The public preview did not extend within the side limit until the beginning of the time window.", "5d381d9de7c6"));
        }
    }

    private static async Task<string> ReadTelegramPage(HttpClient client, Uri uri, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Options.Set(Transport.NoRedirect, true);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        await using var body = await response.Content.ReadAsStreamAsync(token);
        return await Profiles.ReadAsync(body, token);
    }

    internal static (TelegramCapture[] Items, DateTimeOffset Oldest, int? Next) ParseTelegramChannelPage(
        string page, string handle, DateTimeOffset since, DateTimeOffset now)
    {
        var posts = ReadSourceMatches(page, """\bdata-post="([^"]+)"[^>]*>""").ToArray();
        List<TelegramCapture> items = [];
        DateTimeOffset oldest = DateTimeOffset.MaxValue;
        for (int index = 0; index < posts.Length; index++)
        {
            var match = posts[index];
            var path = match.Groups[1].Value;
            if (!path.StartsWith(handle + "/", StringComparison.OrdinalIgnoreCase) ||
                !int.TryParse(path[(handle.Length + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int id) || id <= 0) continue;
            var end = index + 1 < posts.Length ? posts[index + 1].Index : page.Length;
            var content = page[(match.Index + match.Length)..end];
            var date = ReadSourceMatches(content, """<time\b[^>]*\bdatetime="([^"]+)\x22""").FirstOrDefault();
            if (date is null || !DateTimeOffset.TryParse(date.Groups[1].Value, CultureInfo.InvariantCulture, out var posted) ||
                posted > now.AddMinutes(5)) continue;
            if (posted < oldest) oldest = posted;
            if (posted < since) continue;
            string post = $"https://t.me/{handle}/{id}";
            var text = WebUtility.HtmlDecode(Regex.Replace(content, """<[^>]*>""", "\n",
                RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)));
            var password = ReadSourceMatches(text,
                """(?im)^[\p{Zs}\p{So}\uFE0F]{0,12}(?:password|passwort|passcode|пароль|رمز(?: عبور)?|پسورد)[\p{Zs}\t]*[:：=][\s]*([^\r\n<>]{1,80})""")
                .Select(item => item.Groups[1].Value.Trim().Trim('"', '‘', '’', '“', '”', '`'))
                .FirstOrDefault(value => value.Length > 0);

            foreach (var proxy in ParseTelegramProxyFeed(content, false))
                items.Add(new(TelegramId(proxy.Url), posted, post, "Telegram-Proxy", proxy.Protocol, proxy.Url));

            var fragments = Regex.Split(content, """(?i)</?(?:div|blockquote|pre|code|p)\b[^>]*>""",
                RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            foreach (var fragment in fragments)
            {
                var plain = TelegramText(fragment).Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
                var header = ReadSourceMatches(plain, """(?im)^[ \t]*(?<format>\[Interface\]|client|NPVO1)[ \t]*\n|(?m)^[ \t]*(?<format>NPVT1)(?=\S|[ \t]*$)""")
                    .FirstOrDefault();
                if (header is null) continue;
                string config = plain[header.Index..].Trim();
                string name = header.Groups["format"].Value.ToUpperInvariant() switch
                {
                    "[INTERFACE]" => "WireGuard.conf",
                    "CLIENT" => "OpenVPN.ovpn",
                    "NPVO1" => "NPV.npvo",
                    _ => "NPV.npvt"
                };
                if (config.Length <= 64 * 1024)
                    items.Add(new(TelegramId(config), posted, post, "Configuration", name, config, Password: password));
            }

            foreach (var link in ReadSourceMatches(text,
                """(?:vless|vmess|trojan|ss|hy2|hysteria2|tuic|anytls|ssh|socks5|socks4|nm-(?:vless|vmess|trojan|ss))://[^\s<>"'\x60]{5,4096}"""))
            {
                var value = link.Value;
                string scheme = value[..value.IndexOf("://", StringComparison.Ordinal)];
                items.Add(new(TelegramId(value), posted, post, scheme.StartsWith("nm-") ? "NetMod-Text" : "Profile link",
                    scheme + ".txt", value));
            }
            foreach (var attachment in ReadSourceMatches(content, """(?s)class="tgme_widget_message_document_title[^"]*"[^>]*>(.*?)</div>"""))
            {
                string name = TelegramText(attachment.Groups[1].Value).Trim();
                if (name.Length <= 180 && TelegramFileTypes.Contains(Path.GetExtension(name)))
                    items.Add(new(TelegramId(post + "\n" + name), posted, post, "Telegram Annex", name, Password: password));
            }
            foreach (var href in ReadSourceMatches(content, """\bhref="(https://[^"]+)\x22"""))
            {
                string url = WebUtility.HtmlDecode(href.Groups[1].Value);
                if (!TelegramDirectFile(url, out var name)) continue;
                items.Add(new(TelegramId(url), posted, post, "Dateilink", name, DirectUrl: url, Password: password));
            }
        }
        var marker = ReadSourceMatches(page, """\bdata-before="(\d+)\x22""").FirstOrDefault();
        return (items.ToArray(), oldest, marker is not null && int.TryParse(marker.Groups[1].Value, out var next) ? next : null);
    }

    private static string TelegramText(string html) => WebUtility.HtmlDecode(Regex.Replace(html,
        """(?i)<br\s*/?>|<[^>]*>""", tag => tag.Value.StartsWith("<br", StringComparison.OrdinalIgnoreCase) ? "\n" : "",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)));

    private static bool TelegramDirectFile(string value, out string name)
    {
        name = "";
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.IsDefaultPort ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 ||
            uri.IdnHost is not ("raw.githubusercontent.com" or "cdn1.telesco.pe" or "cdn2.telesco.pe" or "cdn3.telesco.pe" or "cdn4.telesco.pe"))
            return false;
        name = Uri.UnescapeDataString(uri.Segments[^1]);
        return name.Length is > 0 and <= 180 && !name.Contains('/') && !name.Contains('\\') &&
            TelegramFileTypes.Contains(Path.GetExtension(name));
    }

    private static async Task<string?> ReadTelegramAttachment(HttpClient client, string url, string name, CancellationToken token)
    {
        if (!TelegramDirectFile(url, out var file) || file != name) return null;
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Options.Set(Transport.NoRedirect, true);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        const int maximum = 256 * 1024;
        if (response.Content.Headers.ContentLength > maximum) return null;
        await using var body = await response.Content.ReadAsStreamAsync(token);
        var bytes = await Torrent.ReadBounded(body, maximum, token);
        if (bytes.AsSpan().StartsWith("MZ"u8) || bytes.AsSpan().StartsWith("PK"u8) || bytes.AsSpan().StartsWith("\u007fELF"u8)) return null;
        string extension = Path.GetExtension(name).ToLowerInvariant();
        if (extension is ".npvt" or ".npvs" or ".npvo" or ".npv4")
        {
            if (!bytes.AsSpan().StartsWith("NPVT1"u8) && !bytes.AsSpan().StartsWith("NPVO1"u8))
                return "base64:" + Convert.ToBase64String(bytes);
        }
        var text = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF').Trim();
        if (text.Length == 0 || text[0] == '<' || text.Any(character => char.IsControl(character) &&
            character is not ('\r' or '\n' or '\t'))) return null;
        return text;
    }
}
