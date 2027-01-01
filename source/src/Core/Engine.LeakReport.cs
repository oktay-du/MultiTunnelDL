using System.Diagnostics;
using System.Net;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    private static readonly Uri ExitRegionEndpoint = new("https://ipleak.net/json/");
    private static readonly (string Category, string Name, string Url)[] DiagnosticServices =
    [
        ("KI", "ChatGPT", "https://chatgpt.com/"),
        ("KI", "Claude", "https://claude.ai/"),
        ("KI", "Gemini", "https://gemini.google.com/"),
        ("KI", "Grok", "https://grok.com/"),
        ("KI", "Copilot", "https://copilot.microsoft.com/"),
        ("KI", "Antigravity", "https://antigravity.google/"),
        ("Streaming", "Netflix", "https://www.netflix.com/"),
        ("Streaming", "YouTube Premium", "https://www.youtube.com/premium"),
        ("Streaming", "Spotify", "https://open.spotify.com/"),
        ("Streaming", "Prime Video", "https://www.primevideo.com/"),
        ("Social", "TikTok", "https://www.tiktok.com/"),
        ("Web", "Google Search", "https://www.google.com/"),
        ("Web", "Wikipedia", "https://www.wikipedia.org/"),
        ("Web", "Steam Store", "https://store.steampowered.com/")
    ];

    internal static (string Category,string Name,string Url)[] PermittedDiagnostics()=>
        AiPreferences.Load().OnlineDisabled?DiagnosticServices.Where(d=>d.Category!="KI").ToArray():[..DiagnosticServices];

    public async Task<ConnectionCheck[]> CheckDiagnosticServices(string route, CancellationToken token)
    {
        RequireProtectedDiagnosticRoute(route);
        return await ThroughDiagnosticRoute(IpFour, route, async (http, _, ct) =>
        {
            var checks = new List<ConnectionCheck>();
            foreach (var batch in PermittedDiagnostics().Chunk(4))
                checks.AddRange(await Task.WhenAll(batch.Where(d=>d.Category!="KI" || !AiPreferences.Load().OnlineDisabled).Select(item =>
                    ReadService(http, $"{item.Category} · {item.Name}", new Uri(item.Url), ct))));
            return checks.ToArray();
        }, TimeSpan.FromSeconds(45), token);
    }

    private async Task<T> ThroughDiagnosticRoute<T>(Uri endpoint, string route,
        Func<HttpClient, Transport?, CancellationToken, Task<T>> action, TimeSpan timeLimit, CancellationToken token)
    {
        if (route != LauncherWindowsVpn)
            return await ThroughService(endpoint, (http, _, ct) => action(http, null, ct), token, route, timeLimit);

        lock (gate)
        {
            if (!LauncherAllows(windowsLauncher))
                throw new IOException(I18n.Diagnostic("The diagnosis must use the discontinued launcher VPN.", "6814571b4124"));
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
        deadline.CancelAfter(timeLimit);
        using var transport = Transport.OpenWindowsLauncher();
        return await action(transport.Client, transport, deadline.Token);
    }

    private static HttpRequestMessage DiagnosticRequest(Uri endpoint)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        request.Options.Set(Transport.NoRedirect, true);
        request.Headers.UserAgent.ParseAdd("MultiTunnelDL");
        return request;
    }

    private static void RequireProtectedDiagnosticRoute(string route)
    {
        if (string.IsNullOrWhiteSpace(route) || route.Equals(DirectRoute, StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Select a protected profile for diagnosis.", "91e4bb99d171"));
    }

    internal static async Task<ConnectionCheck> ReadService(HttpClient http, string label, Uri endpoint, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            using var request = DiagnosticRequest(endpoint);
            var timer = Stopwatch.StartNew();
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            var code = (int)response.StatusCode;
            var status = code switch
            {
                >= 200 and <= 299 => "Endpoint reachable",
                >= 300 and <= 399 => "Referred further",
                401 or 403 or 429 or 451 => "HTTP access restricted",
                _ => "The server responds"
            };
            return new(label, status, $"{endpoint.IdnHost} · HTTP {code} · {timer.ElapsedMilliseconds} ms");
        }
        catch (Exception error) when (error is HttpRequestException or IOException ||
            error is OperationCanceledException && !token.IsCancellationRequested)
        {
            return new(label, "No measurement", $"{endpoint.IdnHost} Did not respond about this profile.");
        }
    }

    internal static async Task<ConnectionCheck> ReadExitRegion(HttpClient http, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            using var request = DiagnosticRequest(ExitRegionEndpoint);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            using var document = JsonDocument.Parse(await Torrent.ReadBounded(stream, 8192, deadline.Token));
            var data = document.RootElement;
            if (data.ValueKind == JsonValueKind.Object && IPAddress.TryParse(Field(data, "ip"), out _) &&
                Field(data, "country_code") is { Length: 2 } country && country.All(char.IsAsciiLetterUpper))
            {
                var detail = new List<string> { "Estimation of IPLeak for connection to IPLeak." };
                Add("Land", Field(data, "country_name"));
                Add("Location", Field(data, "city_name"));
                Add("Network operators", Field(data, "isp_name"));
                Add("Network", Field(data, "as_network"));
                if (data.TryGetProperty("as_number", out var number) && number.ValueKind == JsonValueKind.Number && number.TryGetInt64(out long asn) && asn > 0)
                    Add("ASN", $"AS{asn}");
                Add("IP time zone", Field(data, "time_zone"));
                return new("Region and network", country, string.Join(Environment.NewLine, detail));

                void Add(string label, string? value)
                {
                    if (value is not null) detail.Add($"{label}: {value}");
                }
            }
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException ||
            error is OperationCanceledException && !token.IsCancellationRequested) { }
        return new("Region and network", "No measurement", "No valid information from the service.");

        static string? Field(JsonElement data, string name)
        {
            if (!data.TryGetProperty(name, out var field) || field.ValueKind != JsonValueKind.String) return null;
            var value = field.GetString()?.Trim();
            return value is { Length: > 0 and <= 140 } && !value.Any(char.IsControl) ? value : null;
        }
    }
}
