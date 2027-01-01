using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record BiglyBtTemplateRow(int Index, string Name, string Origin, string Kind, int Fields, bool CookieRequired,
    bool CookieRetained, string Availability);
public sealed record BiglyBtTemplateReview(string FileName, string Sha256, string Revision, string RegexMode, BiglyBtTemplateRow[] Entries);
public sealed record BiglyBtTemplateImportInput(string? Path, string? ExpectedRevision, int[]? Entries);
public sealed class BiglyBtTemplateChangedException(string currentRevision) : IOException(
    "The file, navigation service assignment or RegEx setting has changed.")
{
    public string CurrentRevision { get; } = currentRevision;
}

public sealed partial class Engine
{
    private sealed record BiglyBtTemplateUpload(string FileName, string Sha256, BiglyBtTemplate[] Templates);

    public async Task<BiglyBtTemplateReview> ReviewBiglyBtTemplates(string path, CancellationToken token)
    {
        var batch = await ReadBiglyBtTemplateUpload(path, token);
        lock (gate) return DescribeBiglyBtTemplateReview(batch, state);
    }

    public async Task<ServiceView[]> ImportReviewedBiglyBtTemplates(BiglyBtTemplateImportInput input, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(input.Path) || input.ExpectedRevision is not { Length: 64 } expected || !expected.All(char.IsAsciiHexDigit))
            throw new FormatException(I18n.Diagnostic("Enter the local template file and its confirmed BiglyBT version.", "16e82694d524"));
        if (input.Entries is not { Length: >= 1 and <= 64 } indices || indices.Any(index => index < 0) ||
            indices.Distinct().Count() != indices.Length)
            throw new FormatException(I18n.Diagnostic("Choose up to 64 different BiglyBT entries from the preview.", "10aaae09a611"));
        var batch = await ReadBiglyBtTemplateUpload(input.Path, token);
        string java;
        lock (gate)
        {
            java = state.Settings.BiglyBtJavaPath;
            var reviewed = DescribeBiglyBtTemplateReview(batch, state);
            RequireBiglyBtTemplateRevision(reviewed, expected);
            if (indices.Any(index => index >= reviewed.Entries.Length || reviewed.Entries[index].Availability == "name-conflict"))
                throw new FormatException(I18n.Diagnostic("At least one selected template has a busy name or is missing from the preview.", "7943ebdd6461"));
        }
        var selected = indices.Select(index => batch.Templates[index]).ToArray();
        if (string.IsNullOrEmpty(java)) BiglyBtTemplate.ValidateGroups(selected);
        else await BiglyBtTemplate.ValidateJavaGroups(selected, java, token);
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            RequireBiglyBtTemplateRevision(DescribeBiglyBtTemplateReview(batch, state), expected);
            return CommitBiglyBtTemplates(selected);
        }
    }

    private static async Task<BiglyBtTemplateUpload> ReadBiglyBtTemplateUpload(string path, CancellationToken token)
    {
        await using var stream = LocalShareFiles.Open(path);
        var bytes = await Torrent.ReadBounded(stream, 256 * 1024, token);
        return new(Path.GetFileName(path), Convert.ToHexStringLower(SHA256.HashData(bytes)), BiglyBtTemplate.ReadStructure(bytes));
    }

    private static BiglyBtTemplateReview DescribeBiglyBtTemplateReview(BiglyBtTemplateUpload batch, State saved)
    {
        var rows = batch.Templates.Select((template, index) =>
        {
            var existing = saved.Services.FirstOrDefault(service => string.Equals(service.Name, template.Name, StringComparison.OrdinalIgnoreCase));
            string availability = existing is null ? "new" : existing.Kind == "biglybt-json" ? "replace" : "name-conflict";
            return new BiglyBtTemplateRow(index, template.Name, template.Endpoint("review").GetLeftPart(UriPartial.Authority),
                template.Pattern is null ? "json" : "regex", template.Mappings.Length, template.NeedsCookie,
                ExistingBiglyBtCookie(existing, template) is not null, availability);
        }).ToArray();
        var revision = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            batch.Sha256, batch.FileName, saved.Settings.BiglyBtJavaPath, Rows = rows,
            Existing = batch.Templates.Select(template => saved.Services.FirstOrDefault(service =>
                service.Name.Equals(template.Name, StringComparison.OrdinalIgnoreCase))).Select(service =>
                service is null ? null : new { service.Name, service.Kind, Template = ReadExistingBiglyBtTemplate(service) is { } old ? old with { Cookie = null } : null })
        }, Storage.Json)));
        return new(batch.FileName, batch.Sha256, revision, string.IsNullOrEmpty(saved.Settings.BiglyBtJavaPath) ? "dotnet" : "java", rows);
    }

    private static void RequireBiglyBtTemplateRevision(BiglyBtTemplateReview review, string expected)
    {
        if (!string.Equals(review.Revision, expected, StringComparison.OrdinalIgnoreCase))
            throw new BiglyBtTemplateChangedException(review.Revision);
    }

    private static string? ExistingBiglyBtCookie(Service? service, BiglyBtTemplate replacement)
    {
        var existing = ReadExistingBiglyBtTemplate(service);
        return replacement.NeedsCookie && existing is { Cookie.Length: > 0 } && existing.UrlFormat == replacement.UrlFormat ? existing.Cookie : null;
    }

    private static BiglyBtTemplate? ReadExistingBiglyBtTemplate(Service? service)
    {
        if (service is not { Kind: "biglybt-json" }) return null;
        try { return JsonSerializer.Deserialize<BiglyBtTemplate>(service.Secret, Storage.Json); }
        catch (JsonException) { return null; }
    }

    // The caller holds the state gate for name validation and commit.
    private ServiceView[] CommitBiglyBtTemplates(BiglyBtTemplate[] templates)
    {
        var previous = state.Services;
        var imported = templates.Select(template =>
        {
            var existing = previous.FirstOrDefault(service => service.Name.Equals(template.Name, StringComparison.OrdinalIgnoreCase));
            if (existing is not null && existing.Kind != "biglybt-json")
                throw new FormatException(I18n.Diagnostic("At least one template name already belongs to another search service.", "c435ddae7b7e"));
            string? cookie = ExistingBiglyBtCookie(existing, template);
            var builder = new UriBuilder(template.Endpoint("test")) { Query = "" };
            return (Service: new Service(template.Name, "biglybt-json", builder.Uri.AbsoluteUri,
                JsonSerializer.Serialize(template with { Cookie = cookie }, Storage.Json), ""), HasCookie: cookie is not null);
        }).ToArray();
        state.Services = [.. previous.Where(existing => imported.All(incoming =>
            !incoming.Service.Name.Equals(existing.Name, StringComparison.OrdinalIgnoreCase))), .. imported.Select(item => item.Service)];
        try { Storage.Save(state); }
        catch { state.Services = previous; throw; }
        return imported.Select(item => new ServiceView(item.Service.Name, item.Service.Kind, item.Service.Url, item.HasCookie)).ToArray();
    }
}
