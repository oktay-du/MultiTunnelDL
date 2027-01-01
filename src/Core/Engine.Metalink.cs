using System.Globalization;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private static async Task<DownloadDraft[]> ReadMetalink(string path, CancellationToken token)
    {
        using var input = File.OpenRead(path);
        var root = Services.ReadXml(await Torrent.ReadBounded(input, 512 * 1024, token)).Root;
        if (root?.Name.LocalName != "metalink") throw new FormatException(I18n.Diagnostic("Invalid metalink document.", "f8040832c673"));
        List<DownloadDraft> drafts = [];
        foreach (var file in root.Descendants().Where(node => node.Name.LocalName == "file").Take(501))
        {
            var mirrors = file.Elements().Where(node => node.Name.LocalName == "url")
                .Concat(file.Elements().Where(node => node.Name.LocalName == "resources").SelectMany(node => node.Elements())
                    .Where(node => node.Name.LocalName == "url"));
            var source = mirrors.OrderBy(node => int.TryParse((string?)node.Attribute("priority"), NumberStyles.None,
                    CultureInfo.InvariantCulture, out int priority) ? priority : 999999)
                .ThenByDescending(node => int.TryParse((string?)node.Attribute("preference"), NumberStyles.None,
                    CultureInfo.InvariantCulture, out int preference) ? preference : 0)
                .Select(node => node.Value.Trim()).FirstOrDefault(url => url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                    Services.DownloadLink(url, "http"));
            if (source is null) continue;
            var name = SanitizeFileName((string?)file.Attribute("name") ?? "");
            var draft = await PrepareDownload(new(source, Kind: "http"), token);
            var digest = file.Elements().Where(node => node.Name.LocalName == "hash")
                .Concat(file.Elements().Where(node => node.Name.LocalName == "verification").SelectMany(node => node.Elements())
                    .Where(node => node.Name.LocalName == "hash"))
                .Select(node => ((string?)node.Attribute("type") ?? "").Replace("-", "").ToLowerInvariant() switch
                {
                    "sha256" => (Strength: 3, Label: "SHA256", Value: node.Value.Trim()),
                    "sha1" => (Strength: 2, Label: "SHA1", Value: node.Value.Trim()),
                    "md5" => (Strength: 1, Label: "MD5", Value: node.Value.Trim()),
                    _ => (Strength: 0, Label: "", Value: "")
                }).DefaultIfEmpty((Strength: 0, Label: "", Value: "")).MaxBy(hash => hash.Strength);
            if (digest.Strength > 0)
            {
                var checksum = ExpectedHash.Parse($"{digest.Label}:{digest.Value}")!;
                draft.Job.ExpectedChecksum = $"{checksum.Algorithm}:{checksum.Digest}";
            }
            if (name.Length > 0 && name.IndexOfAny(['{', '}']) < 0) draft.ImportedOptions = new(NamePattern: name);
            drafts.Add(draft);
        }
        if (drafts.Count == 0) throw new FormatException(I18n.Diagnostic("The metalink document does not contain supported HTTPS sources.", "de246e8d54a2"));
        if (drafts.Count > 500) throw new FormatException(I18n.Diagnostic("The metalink document contains too many downloads.", "4e9b1384519e"));
        return [.. drafts];
    }
}
