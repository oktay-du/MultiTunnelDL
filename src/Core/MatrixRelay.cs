using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;

namespace MultiTunnelDL.Core;

internal static class MatrixRelay
{
    private const string Api = "/_matrix/client/v3";

    internal static async Task Run(HttpClient http, RelayTarget target, ChannelReader<RelayPacket> outbound,
        Action ready, Action<RelayInput> received, Action<string, string> accepted, string savedCursor, Action<string> checkpoint, CancellationToken token)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
        string room = Uri.EscapeDataString(target.Room);
        using var identity = await Get("/account/whoami", session.Token);
        string localUser = GetString(identity.RootElement, "user_id");
        if (localUser.Length == 0 || (target.User.Length != 0 && localUser != target.User))
            throw new IOException(I18n.Diagnostic("The matrix access belongs to another user ID.", "4b9770e57ef1"));
        await CheckEncryption(session.Token);
        if (target.Public)
        {
            using var rules = await Get($"/rooms/{room}/state/m.room.join_rules", session.Token);
            if (GetString(rules.RootElement, "join_rule") != "public")
                throw new IOException(I18n.Diagnostic("Only publicly accessible matrix rooms can be used for the public bridge.", "56e99370fa09"));
        }

        string filter = JsonSerializer.Serialize(new
        {
            room = new
            {
                rooms = new[] { target.Room },
                timeline = new { limit = 50, types = new[] { "m.room.message", "m.room.encryption", "m.room.join_rules" } },
                state = new { limit = 20, types = new[] { "m.room.encryption", "m.room.join_rules" } },
                ephemeral = new { limit = 0 }
            },
            presence = new { limit = 0 },
            account_data = new { limit = 0 }
        });
        string since = "";
        using (var first = await Sync(""))
        {
            since = Cursor(first);
            if (!Joined(first.RootElement, out var initial)) throw new IOException(I18n.Diagnostic("First, join the target room with this Matrix account.", "00d5fe5a70de"));
            if (initial.TryGetProperty("state", out var state) && state.TryGetProperty("events", out var events)) VerifyPolicy(events);
            if (initial.TryGetProperty("timeline", out var timeline) && timeline.TryGetProperty("events", out var lines)) VerifyPolicy(lines);
        }
        since = savedCursor.Length == 0 ? since : savedCursor;
        checkpoint(since);
        ready();
        var receive = Read();
        var send = Send();
        await Task.WhenAny(receive, send);
        await session.CancelAsync();
        await Task.WhenAll(receive, send);

        async Task Read()
        {
            while (true)
            {
                using var update = await Sync(since);
                since = Cursor(update);
                if (!Joined(update.RootElement, out var current)) { checkpoint(since); continue; }
                if (current.TryGetProperty("state", out var state) && state.TryGetProperty("events", out var policyEvents))
                    VerifyPolicy(policyEvents);
                if (!current.TryGetProperty("timeline", out var timeline) || !timeline.TryGetProperty("events", out var events)) { checkpoint(since); continue; }
                VerifyPolicy(events);
                foreach (var item in events.EnumerateArray())
                {
                    string type = GetString(item, "type");
                    if (type != "m.room.message" || !item.TryGetProperty("content", out var content) ||
                        GetString(content, "msgtype") != "m.text" || content.TryGetProperty("m.relates_to", out _)) continue;
                    string id = GetString(item, "event_id");
                    string sender = GetString(item, "sender");
                    if (id.Length == 0 || sender.Length == 0) continue;
                    var (message, tag) = RelayText.Split(GetString(content, "body"));
                    string remoteTag = GetString(content, "org.multitunneldl.relay");
                    if (tag is null && Guid.TryParseExact(remoteTag, "N", out _)) tag = remoteTag.ToLowerInvariant();
                    bool own = sender == localUser;
                    string? tx = own && item.TryGetProperty("unsigned", out var extra) ? GetString(extra, "transaction_id") : null;
                    if (own && !string.IsNullOrEmpty(tx)) accepted(tx, id);
                    received(new(sender, id, message, string.IsNullOrEmpty(tx) ? tag : tx, own));
                }
                checkpoint(since);
            }
        }

        void VerifyPolicy(JsonElement events)
        {
            foreach (var item in events.EnumerateArray())
            {
                string type = GetString(item, "type");
                if (type == "m.room.encryption" || type == "m.room.join_rules" && target.Public &&
                    (!item.TryGetProperty("content", out var rules) || GetString(rules, "join_rule") != "public"))
                    throw new IOException(I18n.Diagnostic("The Matrix Space Directive has changed.", "3544605e0137"));
            }
        }

        async Task Send()
        {
            await foreach (var packet in outbound.ReadAllAsync(session.Token))
            {
                await CheckEncryption(session.Token);
                if (target.Public)
                {
                    using var rules = await Get($"/rooms/{room}/state/m.room.join_rules", session.Token);
                    if (GetString(rules.RootElement, "join_rule") != "public")
                        throw new IOException(I18n.Diagnostic("The Matrix room is now private.", "488e212f06a4"));
                }
                using var request = Request(HttpMethod.Put, $"/rooms/{room}/send/m.room.message/{packet.Id}");
                var (text, tag) = RelayText.Split(packet.Text);
                request.Content = JsonContent.Create(new Dictionary<string, string>
                {
                    ["msgtype"] = "m.text", ["body"] = text, ["org.multitunneldl.relay"] = tag ?? packet.Id
                });
                using var document = await Json(request, session.Token);
                string receipt = GetString(document.RootElement, "event_id");
                if (receipt.Length == 0) throw new IOException(I18n.Diagnostic("Matrix has not confirmed an event ID.", "6c340d3e40ba"));
                accepted(packet.Id, receipt);
            }
        }

        async Task CheckEncryption(CancellationToken ct)
        {
            using var request = Request(HttpMethod.Get, $"/rooms/{room}/state/m.room.encryption");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                using var body = await Parse(response, ct);
                if (GetString(body.RootElement, "errcode") == "M_NOT_FOUND") return;
            }
            if (response.IsSuccessStatusCode) throw new IOException(I18n.Diagnostic("End-to-end encrypted matrix spaces are locked in the bridge.", "694ce80e2aa1"));
            throw new IOException(I18n.Diagnostic("Matrix space encryption could not be checked.", "dc5df8e18289"));
        }

        Task<JsonDocument> Sync(string cursor) => Get("/sync?timeout=" + (cursor.Length == 0 ? "0" : "25000") +
            "&set_presence=offline&filter=" + Uri.EscapeDataString(filter) +
            (cursor.Length == 0 ? "" : "&since=" + Uri.EscapeDataString(cursor)), session.Token);

        bool Joined(JsonElement root, out JsonElement current)
        {
            current = default;
            return root.TryGetProperty("rooms", out var rooms) && rooms.TryGetProperty("join", out var joined) &&
                joined.TryGetProperty(target.Room, out current);
        }

        static string Cursor(JsonDocument doc) => GetString(doc.RootElement, "next_batch") is { Length: > 0 } value
            ? value : throw new IOException(I18n.Diagnostic("Matrix sync without a continuation mark.", "06a1c6aac9e0"));

        HttpRequestMessage Request(HttpMethod method, string suffix)
        {
            var request = new HttpRequestMessage(method, target.Address.TrimEnd('/') + Api + suffix);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", target.Secret);
            request.Options.Set(Transport.NoRedirect, true);
            return request;
        }

        async Task<JsonDocument> Get(string suffix, CancellationToken ct)
        {
            using var request = Request(HttpMethod.Get, suffix);
            return await Json(request, ct);
        }

        async Task<JsonDocument> Json(HttpRequestMessage request, CancellationToken ct)
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) throw new IOException($"{I18n.Diagnostic("Matrix request failed (HTTP)", "80b801d90f4a")} {(int)response.StatusCode}).");
            return await Parse(response, ct);
        }

        static async Task<JsonDocument> Parse(HttpResponseMessage response, CancellationToken ct)
        {
            await using var body = await response.Content.ReadAsStreamAsync(ct);
            return JsonDocument.Parse(await Torrent.ReadBounded(body, 1024 * 1024, ct));
        }
    }

    private static string GetString(JsonElement owner, string name) =>
        owner.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
}
