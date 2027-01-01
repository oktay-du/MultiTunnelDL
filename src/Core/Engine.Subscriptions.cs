using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    public string ExportProtected(string id, string password) => ProtectedProfile.Encrypt(Export(id, true), password);

    public ProfileExport ExportProfiles(string[] ids, string? name = null)
    {
        if (ids.Length == 0) throw new FormatException(I18n.Diagnostic("Select at least one profile.", "ac4745cd91db"));
        lock (gate)
        {
            if (ids.Length == 1) return Export(ids[0], true);
            var entries = ids.Distinct(StringComparer.Ordinal).Select(id => Export(id, true)).ToArray();
            return new(name ?? $"{entries.Length} Tunnelprofile", ".mtbundle",
                System.Text.Json.JsonSerializer.Serialize(entries, Storage.Json));
        }
    }

    public string ProtectExport(ProfileExport export, string password) => ProtectedProfile.Encrypt(export, password);

    public ImportResult ImportProtected(string text, string password)
    {
        var profile = ProtectedProfile.Decrypt(text, password);
        if (profile.Extension == ".mtbundle") return ImportProfileBundle(profile.Text, new(profile.Name, false, []));
        return Import([(profile.Text, SanitizeFileName(profile.Name) + profile.Extension)], enabled: false);
    }

    public ImportResult ImportProfileBundle(string text, ProfileImportGrouping? layout = null)
    {
        var profiles = System.Text.Json.JsonSerializer.Deserialize<ProfileExport[]>(text, Storage.Json)
            ?? throw new FormatException(I18n.Diagnostic("The profile collection is empty.", "86b86f689739"));
        if (profiles.Length is 0 or > 4000 || profiles.Any(profile => profile is null ||
            profile.Extension is not (".txt" or ".json" or ".jsonc" or ".ovpn" or ".conf" or ".wg" or ".npvt")))
            throw new FormatException(I18n.Diagnostic("The profile collection contains an invalid file format.", "447b9e6a243d"));
        return Import(profiles.Select(profile => (profile.Text, SanitizeFileName(profile.Name) + profile.Extension)),
            enabled: false, layout: layout);
    }

    public async Task<ImportResult> ImportProtectedFile(string file, string password, CancellationToken token)
    {
        await using var input = File.OpenRead(file);
        var buffer = await Torrent.ReadBounded(input, (Profiles.MaxBytes + 100) * 4 / 3 + 16, token);
        return ImportProtected(Encoding.UTF8.GetString(buffer), password);
    }

    public Task<ImportResult> ImportSubscription(string url, string route, CancellationToken token,
        string? sourceName = null) => ReadSubscription(url, route, (text, host, _) =>
        sourceName is null ? Import([(text, host + ".txt")], enabled: false, layout: new(host, false, [])) :
            ImportRememberedList(text, sourceName), token);

    private Task<T> ReadSubscription<T>(string url, string route, Func<string, string, CancellationToken, T> process, CancellationToken token)
    {
        var uri = WebUrl(url);
        if (uri.Scheme != "https" || !uri.IsDefaultPort || uri.HostNameType != UriHostNameType.Dns || Services.Local(uri) ||
            !uri.IdnHost.Contains('.') || IsOnion(uri.IdnHost) || string.IsNullOrWhiteSpace(route) || route == "direct")
            throw new FormatException(I18n.Diagnostic("Specify a public HTTPS subscription address and protected profile.", "e6da5cac3258"));
        var settings = GetSettings();
        return ThroughDiagnosticRoute(uri, route, async (http, _, ct) =>
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Options.Set(Transport.NoRedirect, true);
            request.Headers.TryAddWithoutValidation("User-Agent",
                settings.SubscriptionUserAgent.Length == 0 ? "MultiTunnelDL/0.6" : settings.SubscriptionUserAgent);
            if (settings.SubscriptionDeviceId) request.Headers.Add("x-hwid", SubscriptionId(uri.IdnHost));
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) throw new IOException($"{I18n.Diagnostic("Subscription Reports HTTP", "8e18dc067894")} {(int)response.StatusCode}.");
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            var text = await Profiles.ReadAsync(stream, ct);
            ct.ThrowIfCancellationRequested();
            return process(text, uri.IdnHost, ct);
        }, TimeSpan.FromSeconds(40), token);
    }

    public object ResetSubscriptionId()
    {
        lock (gate)
        {
            state.SubscriptionSeed = null;
            Storage.Save(state);
            return new { reset = true };
        }
    }

    private string SubscriptionId(string domain)
    {
        lock (gate)
        {
            if (state.SubscriptionSeed is null)
            {
                state.SubscriptionSeed = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
                Storage.Save(state);
            }
            var hash = HMACSHA256.HashData(Convert.FromBase64String(state.SubscriptionSeed), Encoding.ASCII.GetBytes(domain));
            return Convert.ToHexString(hash.AsSpan(0, 16)).ToLowerInvariant();
        }
    }
}
