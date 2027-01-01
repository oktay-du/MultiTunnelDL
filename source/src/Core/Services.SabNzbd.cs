using System.Globalization;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal static partial class Services
{
    internal sealed record SabNzbState(string Phase, string RawStatus, int? Progress, string? Destination, string? Category)
    {
        public string? Name { get; init; }
        public DateTimeOffset? AddedAt { get; init; }
    }
    internal sealed class SabNzbRejectedException() : IOException(I18n.Diagnostic("SABnzbd rejected the NZB file.", "5d48ed870918"));

    internal static async Task<string> SubmitSabNzb(Service service, HttpClient http, byte[] data, string file, CancellationToken token)
    {
        using var request = SabRequest(service, HttpMethod.Post, "addfile");
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(data), "nzbfile", file);
        request.Content = form;
        using var reply = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        using var answer = JsonDocument.Parse(await Body(reply, token));
        var result = answer.RootElement;
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("status", out var status) ||
            status.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new IOException(I18n.Diagnostic("SABnzbd has not provided a valid handover response.", "4022b6836e69"));
        // An NZB rejected into SABnzbd's history can still have an assigned ID.
        if (result.TryGetProperty("nzo_ids", out var ids) && ids.ValueKind == JsonValueKind.Array &&
            ids.GetArrayLength() == 1 && ids[0].ValueKind == JsonValueKind.String && ids[0].GetString() is string id &&
            IsSabNzoId(id))
            return id;
        if (status.ValueKind == JsonValueKind.False &&
            (ids.ValueKind == JsonValueKind.Undefined || ids.ValueKind == JsonValueKind.Array && ids.GetArrayLength() == 0))
            throw new SabNzbRejectedException();
        throw new IOException(I18n.Diagnostic("SABnzbd did not provide a unique order number.", "eeae80582c46"));
    }

    internal static async Task<SabNzbState?> ReadSabNzbState(Service service, HttpClient http, string id, CancellationToken token)
    {
        var result = (await ReadSabNzbStates(service, http, [id], token)).GetValueOrDefault(id);
        if (result?.Error is string error) throw new IOException(error);
        return result?.State;
    }

    internal static async Task<Dictionary<string, NzbLookup<SabNzbState>>> ReadSabNzbStates(
        Service service, HttpClient http, string[] ids, CancellationToken token)
    {
        if (ids.Any(id => !IsSabNzoId(id))) throw new FormatException(I18n.Diagnostic("Invalid SABnzbd order number.", "c1092e56595b"));
        var pending = ids.ToHashSet(StringComparer.Ordinal);
        var results = new Dictionary<string, NzbLookup<SabNzbState>>(StringComparer.Ordinal);
        if (pending.Count == 0) return results;
        await ReadSlots("queue", archived: false);
        await ReadRemainingNzbJobs(pending, results, () => ReadSlots("history", archived: false),
            "The SABnzbd course could not be queried.", token);
        await ReadRemainingNzbJobs(pending, results, () => ReadSlots("history", archived: true),
            "The archived SABnzbd history could not be queried.", token);
        return results;

        async Task ReadSlots(string mode, bool archived)
        {
            string selected = string.Join(',', pending.Order(StringComparer.Ordinal));
            (string Key, string Value)[] filter = archived ? [("nzo_ids", selected), ("archive", "1")] : [("nzo_ids", selected)];
            using var request = SabRequest(service, HttpMethod.Get, mode, filter);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            using var document = JsonDocument.Parse(await Body(response, token));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(mode, out var list) ||
                list.ValueKind != JsonValueKind.Object || !list.TryGetProperty("slots", out var slots) || slots.ValueKind != JsonValueKind.Array)
                throw new IOException(I18n.Diagnostic("SABnzbd did not provide a readable order list. Check the full API key.", "474b82befdac"));
            foreach (var slot in slots.EnumerateArray())
            {
                string id = String(slot, "nzo_id");
                if (!pending.Contains(id)) continue;
                if (!results.TryAdd(id, new(ReadSabSlot(slot, history: mode == "history"))))
                    results[id] = new(null, "SABnzbd reports several orders with the same order number.");
            }
            pending.ExceptWith(results.Keys);
        }
    }

    private static SabNzbState ReadSabSlot(JsonElement slot, bool history)
    {
        var status = String(slot, "status").Trim();
        if (status.Length > 60 || status.Any(char.IsControl)) status = "";
        string phase = status.ToUpperInvariant() switch
        {
            "COMPLETED" when history => "finished",
            "FAILED" when history => "failed",
            "QUEUED" when history => "post-processing",
            "QUEUED" or "GRABBING" => "queued",
            "PAUSED" => "paused",
            "PROPAGATING" => "deferred",
            "DOWNLOADING" or "FETCHING" => "downloading",
            "CHECKING" or "QUICKCHECK" or "VERIFYING" => "verifying",
            "REPAIRING" => "repairing",
            "EXTRACTING" => "unpacking",
            "MOVING" or "RUNNING" => "post-processing",
            "DELETED" => "deleted",
            _ => "unknown"
        };
        var destination = phase == "finished" ? String(slot, "storage").Trim() : "";
        if (destination.Length > 4096 || destination.Any(char.IsControl)) destination = "";
        var progress = phase == "finished" ? 100 : history ? null : ReadSabProgress(slot);
        var category = ReadExternalNzbCategory(slot, history ? "category" : "cat");
        return new(phase, status, progress, destination.Length == 0 ? null : destination, category)
        {
            Name = ReadSabJobName(slot, history),
            AddedAt = slot.TryGetProperty("time_added", out var added) && added.ValueKind == JsonValueKind.Number &&
                added.TryGetInt64(out long seconds) && seconds is > 0 and <= 253402300799L
                ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null
        };
    }

    private static string? ReadSabJobName(JsonElement slot, bool history)
    {
        string name = String(slot, history ? "nzb_name" : "filename").Trim();
        if (history && name.Length == 0) name = String(slot, "name").Trim();
        if (name.Length is 0 or > 512 || name.Any(char.IsControl) || name.IndexOfAny(['/', '\\']) >= 0)
            return null;
        int password = name.IndexOf("{{", StringComparison.Ordinal);
        if (password >= 0) name = name[..password].TrimEnd();
        if (name.EndsWith(".nzb", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return name.Length == 0 ? null : name;
    }

    private static int? ReadSabProgress(JsonElement slot)
    {
        if (!slot.TryGetProperty("percentage", out var value)) return null;
        var text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
        return decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var percent) &&
            percent is >= 0 and <= 100 ? (int)percent : null;
    }

    internal static bool IsSabNzoId(string id) =>
        id.Length is > 0 and <= 128 && id.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');

    private static HttpRequestMessage SabRequest(Service service, HttpMethod method, string mode,
        params (string Key, string Value)[] filters)
    {
        if (string.IsNullOrWhiteSpace(service.Secret)) throw new FormatException(I18n.Diagnostic("For SABnzbd, an API key is required.", "af9c0c58941d"));
        var endpoint = Query(Child(Url(service.Url), "api"),
            [("mode", mode), ("output", "json"), ("apikey", service.Secret), .. filters]);
        var request = new HttpRequestMessage(method, endpoint);
        request.Options.Set(Transport.NoRedirect, true);
        return request;
    }
}
