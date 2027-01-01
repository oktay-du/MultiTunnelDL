using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record ConnectionCheck(string Check, string State, string Detail);
public sealed record SpeedCheck(string Profile, string Name, double? DownloadBytesPerSecond, double? UploadBytesPerSecond, string? Error);

public sealed partial class Engine
{
    public static IReadOnlyList<string> RouteGoals { get; } = ["fastest", "stable", "spread", "first", "gaming", "streaming"];
    private readonly Dictionary<string, string> lastSuccessfulRoutes = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset nextAutoProbe;
    private DateTimeOffset nextAutoSpeed;
    private CancellationTokenSource? automaticChecks;
    private readonly SemaphoreSlim speedProbes = new(1);
    private Task? autoProbe;
    private static readonly Uri SpeedEndpoint = new("https://speed.cloudflare.com/");
    private static readonly Uri IpFour = new("https://api4.ipify.org/");
    private static readonly Uri IpSix = new("https://api6.ipify.org/");

    private static uint RouteHash(string host, string profile)
    {
        uint hash = 2166136261;
        foreach (var ch in host) hash = unchecked((hash ^ ch) * 16777619);
        foreach (var ch in profile) hash = unchecked((hash ^ ch) * 16777619);
        return hash;
    }

    private bool AllowsProtocol(Profile profile)
    {
        if (state.Settings.ProtocolFilter.Length == 0 || profile.Type == "tor") return true;
        if (profile.Type == Transport.ChainProfileType)
        {
            try { return Transport.ReadChain(profile).All(AllowsProtocol); }
            catch (Exception error) when (error is FormatException or JsonException) { return false; }
        }
        var protocols = state.Settings.ProtocolFilter.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var kind = profile.Type[(profile.Type.LastIndexOf('/') + 1)..];
        if (protocols.Any(protocol => protocol.Equals(kind, StringComparison.OrdinalIgnoreCase) ||
            protocol.Equals(profile.Type, StringComparison.OrdinalIgnoreCase))) return true;
        if (!profile.Type.Contains('/') || !protocols.Any(protocol => protocol.StartsWith(kind + "/", StringComparison.OrdinalIgnoreCase)))
            return false;
        try
        {
            using var data = JsonDocument.Parse(profile.Data);
            var root = data.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            var network = root.TryGetProperty("transport", out var transport) && transport.ValueKind == JsonValueKind.Object &&
                transport.TryGetProperty("type", out var type) ? type.ToString() :
                root.TryGetProperty("streamSettings", out var stream) && stream.ValueKind == JsonValueKind.Object &&
                stream.TryGetProperty("network", out var value) ? value.ToString() : "tcp";
            return protocols.Contains(kind + "/" + network, StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException) { return false; }
    }

    private void ScheduleAutomaticProbe()
    {
        if (autoProbe?.IsCompleted == false) return;
        var now = DateTimeOffset.UtcNow;
        bool ping = state.Settings.ProbeIntervalMinutes > 0 && nextAutoProbe <= now;
        bool speed = state.Settings.SpeedProbeIntervalMinutes > 0 && nextAutoSpeed <= now;
        if (!ping && !speed) return;
        if (speed) nextAutoSpeed = now.AddMinutes(state.Settings.SpeedProbeIntervalMinutes);
        if ((ping || speed) && state.Settings.ProbeIntervalMinutes > 0)
            nextAutoProbe = now.AddMinutes(state.Settings.ProbeIntervalMinutes);
        automaticChecks?.Dispose();
        automaticChecks = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var token = automaticChecks.Token;
        autoProbe = Task.Run(async () =>
        {
            try { await ProbeProfiles(null, speed: speed, activeOnly: true, cancellation: token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or FormatException or HttpRequestException) { }
        });
    }

    private void ResetProbeSchedule()
    {
        automaticChecks?.Cancel();
        var now = DateTimeOffset.UtcNow;
        nextAutoProbe = now.AddMinutes(state.Settings.ProbeIntervalMinutes);
        nextAutoSpeed = now.AddMinutes(state.Settings.SpeedProbeIntervalMinutes);
    }

    public async Task<ConnectionCheck[]> Diagnose(string route, string? knownPublicIp, CancellationToken token)
    {
        RequireProtectedDiagnosticRoute(route);
        var comparison = string.IsNullOrWhiteSpace(knownPublicIp) ? null :
            IPAddress.TryParse(knownPublicIp.Trim(), out var parsed) ? parsed : throw new FormatException(I18n.Diagnostic("The comparison IP is invalid.", "081d797992a4"));
        var options = GetSettings();
        return await ThroughDiagnosticRoute<ConnectionCheck[]>(IpFour, route, async (http, windows, ct) =>
        {
            var ipv4 = ReadAddress("IPv4", IpFour, AddressFamily.InterNetwork);
            var ipv6 = ReadAddress("IPv6", IpSix, AddressFamily.InterNetworkV6);
            var dns = TestDoh(http, ct);
            var adapterDns = windows is null ? null : TestAdapterDns(windows, ct);
            var visibility = ReadExitRegion(http, ct);
            await Task.WhenAll(ipv4, ipv6, dns, visibility);
            string resolver = string.IsNullOrWhiteSpace(options.TunnelDnsName) ? options.TunnelDnsAddress :
                $"{options.TunnelDnsName} ({options.TunnelDnsAddress})";
            return
            [
                new("Diagnostic pathway", route == LauncherWindowsVpn ? "Protected Windows VPN adapter" : "Fixed profile",
                    "The online measurements use only the selected route."),
                await ipv4, await ipv6, await visibility, await dns,
                route == LauncherWindowsVpn
                    ? await adapterDns!
                    : new("DNS specification for managed tunnels", "Configured", resolver),
                new("Actual DNS resolvers", "Not determined", "The DoH counter-sample measures Cloudflare, which does not determine the Windows resolver or the resolving server outside of MultiTunnelDL."),
                new("Equipment details", "Read locally", $"Time zone: {TimeZoneInfo.Local.DisplayName}\r\nWindows Surface Language: {System.Globalization.CultureInfo.CurrentUICulture.Name}"),
                new("WebRTC, browsers and external torrent clients", "Separate test", "The results here apply to MultiTunnelDL. Browser and peer connections can be tested separately.")
            ];

            async Task<ConnectionCheck> ReadAddress(string label, Uri endpoint, AddressFamily family)
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromSeconds(12));
                try
                {
                    using var request = DiagnosticRequest(endpoint);
                    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
                    if (!response.IsSuccessStatusCode)
                        return new(label, "No measurement", $"HTTP {(int)response.StatusCode} from the test service");
                    await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
                    var bytes = await Torrent.ReadBounded(stream, 128, limit.Token);
                    if (!IPAddress.TryParse(Encoding.ASCII.GetString(bytes).Trim(), out var address) || address.AddressFamily != family)
                        return new(label, "No measurement", "The testing service did not provide a suitable address.");
                    var status = comparison?.AddressFamily == family ? (comparison.Equals(address) ? "Attention · corresponds to your comparison IP" :
                        "Deviates from your comparison IP") : "Output measured";
                    return new(label, status, address.ToString());
                }
                catch (Exception error) when (error is HttpRequestException or IOException || error is OperationCanceledException && !ct.IsCancellationRequested)
                { return new(label, "No measurement", "Test service not available via this profile."); }
            }
        }, TimeSpan.FromSeconds(50), token);
    }

    private static async Task<ConnectionCheck> TestAdapterDns(Transport transport, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(9));
        try
        {
            if (await transport.ProbeAdapterDns(timeout.Token))
                return new("DNS am Windows-VPN-Adapter", "Successful dissolution",
                    "The DNS server of the selected adapter has resolved example.com via this adapter.");
        }
        catch (Exception error) when (error is IOException or HttpRequestException or JsonException ||
            error is OperationCanceledException && !token.IsCancellationRequested) { }
        return new("DNS am Windows-VPN-Adapter", "No measurement", "No valid answer about the selected adapter.");
    }

    private static async Task<ConnectionCheck> TestDoh(HttpClient http, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(9));
        try
        {
            using var request = DiagnosticRequest(new Uri("https://cloudflare-dns.com/dns-query?name=example.com&type=A"));
            request.Headers.Accept.ParseAdd("application/dns-json");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            using var document = JsonDocument.Parse(await Torrent.ReadBounded(stream, 32768, deadline.Token));
            var reply = document.RootElement;
            if (reply.ValueKind == JsonValueKind.Object && reply.TryGetProperty("Status", out var code) &&
                code.ValueKind == JsonValueKind.Number && code.GetInt32() == 0 &&
                reply.TryGetProperty("Answer", out var answers) && answers.ValueKind == JsonValueKind.Array && answers.GetArrayLength() > 0)
                return new("DNS over HTTPS", "Reachable", "Cloudflare has resolved example.com through this profile.");
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException ||
            error is OperationCanceledException && !token.IsCancellationRequested) { }
        return new("DNS over HTTPS", "No measurement", "No valid answer about this profile.");
    }

    public Task<ConnectionCheck> CheckService(string route, string value, CancellationToken token)
    {
        RequireProtectedDiagnosticRoute(route);
        var endpoint = WebUrl(value);
        if (endpoint.Scheme != "https" || endpoint.HostNameType != UriHostNameType.Dns || !endpoint.IsDefaultPort ||
            !endpoint.IdnHost.Contains('.') || Services.Local(endpoint) || IsOnion(endpoint.IdnHost) || endpoint.UserInfo.Length != 0)
            throw new FormatException(I18n.Diagnostic("Select a profile and public HTTPS address.", "42de27e54eef"));
        return ThroughDiagnosticRoute(endpoint, route, (http, _, ct) => ReadService(http, endpoint.IdnHost, endpoint, ct), TimeSpan.FromSeconds(25), token);
    }

    public async Task<SpeedCheck[]> MeasureSpeed(string direction, int mib, int count, string? route, CancellationToken token)
    {
        if (direction is not ("down" or "up" or "both") || mib is not (1 or 5 or 10 or 50) || count is not (1 or 5 or 10 or 20 or 50))
            throw new FormatException(I18n.Diagnostic("Direction, MiB per test or number of profiles invalid.", "0ff3d38fd97c"));
        Profile[] profiles;
        lock (gate) profiles = Candidates().OfType<Profile>().Where(profile => profile.Type != "tor" &&
            (route is null || profile.Id == route)).Take(count).ToArray();
        if (profiles.Length == 0) throw new IOException(I18n.Diagnostic("No allowed profile for the speed test.", "22841d0d5b87"));
        var bytes = mib * 1024 * 1024;
        var output = new List<SpeedCheck>();
        foreach (var profile in profiles)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var result = await ThroughService(SpeedEndpoint, async (http, _, ct) =>
                {
                    var down = direction == "up" ? (double?)null : await SpeedRequest(http, false, bytes, ct);
                    var up = direction == "down" ? (double?)null : await SpeedRequest(http, true, bytes, ct);
                    return new SpeedCheck(profile.Id, profile.Name, down, up, null);
                }, token, profile.Id, TimeSpan.FromMinutes(3));
                lock (gate)
                {
                    if (result.DownloadBytesPerSecond is double down) profile.MeasuredDownload = down;
                    if (result.UploadBytesPerSecond is double up) profile.MeasuredUpload = up;
                    Storage.Save(state);
                }
                output.Add(result);
            }
            catch (Exception error) when (error is IOException or HttpRequestException || error is OperationCanceledException && !token.IsCancellationRequested)
            { output.Add(new(profile.Id, profile.Name, null, null, "Measurement failed or time limit reached.")); }
        }
        return output.ToArray();
    }

    private static async Task<double> SpeedRequest(HttpClient http, bool upload, int bytes, CancellationToken token)
    {
        using var request = new HttpRequestMessage(upload ? HttpMethod.Post : HttpMethod.Get,
            new Uri(SpeedEndpoint, upload ? "__up" : "__down?bytes=" + bytes.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        request.Options.Set(Transport.NoRedirect, true);
        if (upload) request.Content = new ZeroContent(bytes);
        var timer = Stopwatch.StartNew();
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        if (!upload)
        {
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            var buffer = new byte[65536];
            var remaining = bytes;
            while (remaining > 0)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(remaining, buffer.Length)), token);
                if (read == 0) throw new IOException(I18n.Diagnostic("The measurement service provided too little data.", "0f29a3cd7cbb"));
                remaining -= read;
            }
        }
        return bytes / Math.Max(.001, timer.Elapsed.TotalSeconds);
    }

    public object ResetSpeed()
    {
        lock (gate)
        {
            foreach (var profile in state.Profiles) { profile.MeasuredDownload = null; profile.MeasuredUpload = null; }
            Storage.Save(state);
            return new { cleared = true };
        }
    }

    private sealed class ZeroContent(int length) : HttpContent
    {
        protected override bool TryComputeLength(out long size) { size = length; return true; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken token)
        {
            var buffer = new byte[65536];
            for (int sent = 0; sent < length;)
            {
                var count = Math.Min(length - sent, buffer.Length);
                await stream.WriteAsync(buffer.AsMemory(0, count), token);
                sent += count;
            }
        }
    }
}
