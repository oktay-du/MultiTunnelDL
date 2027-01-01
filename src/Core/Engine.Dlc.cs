using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private static readonly Uri DlcKeyService = new("https://service.jdownloader.org/dlcrypt/service.php");

    public async Task<DownloadDraft[]> ReadDlc(string path, CancellationToken token, string? routeId = null)
    {
        using var input = File.OpenRead(path);
        var bytes = await Torrent.ReadBounded(input, 2 * 1024 * 1024, token);
        var container = string.Concat(Encoding.ASCII.GetString(bytes).Where(character => !char.IsWhiteSpace(character)));
        if (container.Length <= 88) throw new FormatException(I18n.Diagnostic("The DLC file does not contain a complete key block.", "6f7714bea387"));
        string keyBlock = container[^88..];
        byte[] payload = Convert.FromBase64String(container[..^88]);
        if (Convert.FromBase64String(keyBlock).Length != 64 || payload.Length == 0 || payload.Length % 16 != 0)
            throw new FormatException(I18n.Diagnostic("Invalid DLC key block or container contents.", "0c519b00ca27"));
        await EnsureContainerAppRoute(token);
        string route;
        lock (gate)
        {
            route = Candidates().OfType<Profile>().FirstOrDefault(profile => IsGopeedRoute(profile) &&
                (routeId is null || profile.Id == routeId))?.Id ?? throw new IOException(I18n.Diagnostic("DLC requires an app route.", "1b7ef3986035"));
        }
        // Public DLC compatibility protocol. Only the wrapped key block is sent.
        var requestUri = Services.Query(DlcKeyService, ("srcType", "dlc"), ("destType", "pylo"), ("data", keyBlock));
        byte[] answer;
        try
        {
            answer = await ThroughService(DlcKeyService, async (http, _, ct) =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
                request.Options.Set(Transport.NoRedirect, true);
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!response.IsSuccessStatusCode)
                    throw new IOException($"{I18n.Diagnostic("The DLC Key Service responded with HTTP", "357f6ae83550")} {(int)response.StatusCode}.");
                using var stream = await response.Content.ReadAsStreamAsync(ct);
                return await Torrent.ReadBounded(stream, 16 * 1024, ct);
            }, token, requiredRoute: route);
        }
        catch (HttpRequestException) { throw new IOException(I18n.Diagnostic("The DLC key service could not be safely reached via the app route.", "a0c960d4ccbd")); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && !lifetime.IsCancellationRequested)
        { throw new IOException(I18n.Diagnostic("Time limit for DLC key retrieval via the app route.", "4ec9f4e6edee")); }
        return await DecodeDlc(payload, answer, token);
    }

    internal static async Task<DownloadDraft[]> DecodeDlc(byte[] payload, byte[] answer, CancellationToken token)
    {
        var response = Encoding.ASCII.GetString(answer).Trim();
        int start = response.IndexOf("<rc>", StringComparison.Ordinal);
        int end = start < 0 ? -1 : response.IndexOf("</rc>", start + 4, StringComparison.Ordinal);
        if (end <= start + 4) throw new FormatException(I18n.Diagnostic("The DLC key service did not provide a key.", "ac0a64b180b1"));
        var wrapped = Convert.FromBase64String(response[(start + 4)..end]);
        if (wrapped.Length < 16 || wrapped.Length % 16 != 0) throw new FormatException(I18n.Diagnostic("Invalid DLC key response.", "355cd77f9906"));
        using var aes = Aes.Create();
        // This published format key and IV identify the legacy response envelope.
        aes.Key = "cb99b5cbc24db398"u8.ToArray();
        var key = aes.DecryptCbc(wrapped.AsSpan(0, 16), "9bc24cb995cb8db3"u8, PaddingMode.None);
        aes.Key = key;
        var plain = Encoding.ASCII.GetString(aes.DecryptCbc(payload, key, PaddingMode.None)).TrimEnd(
            Enumerable.Range(0, 33).Select(value => (char)value).ToArray());
        var root = Services.ReadXml(Convert.FromBase64String(plain)).Root;
        var content = root?.Element("content");
        if (root?.Name.LocalName != "dlc" || content is null) throw new FormatException(I18n.Diagnostic("Invalid decrypted DLC content.", "3594d352a896"));
        List<DownloadDraft> drafts = [];
        foreach (var package in content.Elements("package"))
        {
            var name = Decode((string?)package.Attribute("name"), 100);
            var comment = Decode((string?)package.Attribute("comment"), 500);
            var password = Decode((string?)package.Attribute("password"), 180);
            foreach (var file in package.Elements("file"))
            {
                token.ThrowIfCancellationRequested();
                if (drafts.Count >= 500) throw new FormatException(I18n.Diagnostic("The DLC file contains more than 500 links.", "7a11883eda62"));
                var link = Decode(file.Element("url")?.Value, 16384);
                if (link is null) continue;
                var draft = await PrepareDownload(new(link), token);
                var filename = Decode(file.Element("filename")?.Value, 180);
                draft.ImportedOptions = new(Package: name, Comment: comment,
                    NamePattern: filename is null ? null : SanitizeFileName(filename.Replace('{', '_').Replace('}', '_')));
                if (password is not null) draft.ImportedArchivePasswords = [password];
                drafts.Add(draft);
            }
        }
        if (drafts.Count == 0) throw new FormatException(I18n.Diagnostic("The DLC file does not contain supported download links.", "721b9c91613d"));
        return [.. drafts];

        static string? Decode(string? value, int max)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var decoded = new UTF8Encoding(false, true).GetString(Convert.FromBase64String(value)).Trim();
            if (decoded.Length > max || decoded.Any(char.IsControl)) throw new FormatException(I18n.Diagnostic("Invalid field in the DLC content.", "b2bd7a5a707e"));
            return decoded.Length == 0 ? null : decoded;
        }
    }
}
