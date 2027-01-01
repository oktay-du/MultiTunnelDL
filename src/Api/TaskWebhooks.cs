using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MultiTunnelDL.Core;

internal static class TaskWebhooks
{
    private static readonly HashSet<string> Events = new(StringComparer.Ordinal)
    {
        "created", "queued", "started", "paused", "finished", "failed", "removed", "skipped", "conflict",
        "archive-finished", "archive-failed", "archive-cancelled", "archive-password",
        "missing-source","vpn-lost","match","shared","imported"
    };
    private static readonly JsonSerializerOptions Json = new(Storage.Json) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private sealed record Config(string? Url, string? Secret, string[]? Events = null, bool Replay = false, string? Route = null);
    internal sealed record Hook(Uri Url, byte[] Secret, string[] Events, bool Replay, string Checkpoint, string? Route);

    public static async Task<Hook[]> Read(string? file, int apiPort, CancellationToken token)
    {
        if (file is null) return [];
        using var stream = File.OpenRead(file);
        if (stream.Length is <= 0 or > 16384) throw new FormatException(I18n.Diagnostic("The webhook file can be up to 16 KiB in size.", "9ac0b04a3dba"));
        var configured = await JsonSerializer.DeserializeAsync<Config[]>(stream, Json, token);
        if (configured is not { Length: > 0 and <= 8 }) throw new FormatException(I18n.Diagnostic("Give 1 to 8 webhooks.", "9086a221fc41"));
        List<Hook> hooks = [];
        foreach (var item in configured)
        {
            if (item is null || !Uri.TryCreate(item.Url, UriKind.Absolute, out var url) ||
                url.Scheme is not ("http" or "https") || url.UserInfo.Length != 0 || url.Fragment.Length != 0 ||
                item.Secret is not { Length: >= 32 and <= 256 } secret || secret.Any(character => character < 33 || character > 126))
                throw new FormatException(I18n.Diagnostic("Each webhook needs a valid HTTP address and a secret from 32 visible ASCII characters.", "881fd058308d"));
            bool local = url.Host is "127.0.0.1" or "[::1]";
            string? route = string.IsNullOrWhiteSpace(item.Route) ? null : item.Route.Trim();
            if (local ? url.Port == apiPort || route is not null :
                url.Scheme != "https" || route is null || route == Engine.DirectRoute || route.Length > 120 || route.Any(char.IsControl))
                throw new FormatException(I18n.Diagnostic("Local webhooks require a separate port. External webhooks require HTTPS and a fixed protected route.", "cb433759ee53"));
            var filters = (item.Events ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            if (filters.Any(name => name is null || !Events.Contains(name)))
                throw new FormatException(I18n.Diagnostic("The Webhook file contains an unknown event filter.", "23cf0c817c73"));
            var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url.AbsoluteUri + "\n" + route + "\n" + string.Join(',', filters))))[..24];
            if (hooks.Any(hook => hook.Url == url)) throw new FormatException(I18n.Diagnostic("Each webhook address must only occur once.", "1001e368f927"));
            var checkpoint = Path.Combine(Storage.Root, $"webhook-{fingerprint}.cursor");
            hooks.Add(new(url, Encoding.UTF8.GetBytes(secret), filters, item.Replay, checkpoint, route));
        }
        return [.. hooks];
    }

    public static async Task Deliver(Hook[] hooks, Engine engine, CancellationToken token)
    {
        if (hooks.Length == 0) return;
        OfflineTestGuard.RequireLive();
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(3) };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8) };
        await Task.WhenAll(hooks.Select(hook => SendEvents(hook, engine, client, token)));
    }

    private static async Task SendEvents(Hook hook, Engine engine, HttpClient client, CancellationToken token)
    {
        long? cursor = null;
        int retrySeconds = 1;
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (cursor is null)
                    {
                        long latest = engine.TaskEvents(0, 1).Latest;
                        cursor = ReadCursor(hook, latest);
                        SaveCursor(hook, cursor.Value);
                    }
                    var page = engine.TaskEvents(cursor.Value, 50);
                    if (page.HistoryGap)
                        Console.Error.WriteLine("The local webhook missed older events outside of the stored history.");
                    foreach (var item in page.Events)
                    {
                        if (hook.Events.Length == 0 || hook.Events.Contains(item.Event, StringComparer.Ordinal))
                            await Post(hook, engine, client, item, token);
                        SaveCursor(hook, item.Sequence);
                        cursor = item.Sequence;
                    }
                    retrySeconds = 1;
                    if (page.Events.Length == 0) await Task.Delay(750, token);
                }
                catch (Exception error) when (!token.IsCancellationRequested &&
                    error is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException or FormatException)
                {
                    Console.Error.WriteLine($"Local webhook delivery will be in {retrySeconds} s repeatedly (){error.GetType().Name}).");
                    await Task.Delay(TimeSpan.FromSeconds(retrySeconds), token);
                    retrySeconds = Math.Min(retrySeconds * 2, 60);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private static long ReadCursor(Hook hook, long latest)
    {
        if (!File.Exists(hook.Checkpoint)) return hook.Replay ? 0 : latest;
        using var stream = File.OpenRead(hook.Checkpoint);
        if (stream.Length is < 1 or > 25) throw new IOException(I18n.Diagnostic("The stored webhook status is invalid.", "e84365e7c2a2"));
        using var reader = new StreamReader(stream, Encoding.ASCII);
        return long.TryParse(reader.ReadToEnd(), NumberStyles.None, CultureInfo.InvariantCulture, out long value) && value >= 0
            ? value <= latest ? value : 0 : throw new IOException(I18n.Diagnostic("The stored webhook status is invalid.", "e84365e7c2a2"));
    }

    private static void SaveCursor(Hook hook, long sequence)
    {
        var temp = hook.Checkpoint + ".new";
        try
        {
            File.WriteAllText(temp, sequence.ToString(CultureInfo.InvariantCulture), Encoding.ASCII);
            File.Move(temp, hook.Checkpoint, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    private static async Task Post(Hook hook, Engine engine, HttpClient client, DownloadTaskEvent item, CancellationToken token)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(item, Storage.Json);
        var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var signed = new byte[time.Length + 1 + json.Length];
        Encoding.ASCII.GetBytes(time + ".", signed);
        json.CopyTo(signed, time.Length + 1);
        string signature = Convert.ToHexStringLower(HMACSHA256.HashData(hook.Secret, signed));
        if (hook.Route is string route)
        {
            await engine.SendTaskWebhook(hook.Url.AbsoluteUri, route, item.Event, item.Sequence, time, signature, json, token);
            return;
        }
        using var request = Engine.TaskWebhookRequest(hook.Url, item.Event, item.Sequence, time, signature, json);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
    }
}
