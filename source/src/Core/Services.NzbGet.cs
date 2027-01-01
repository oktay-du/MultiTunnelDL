using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal static partial class Services
{
    internal const string NzbGetReceiptParameter = "MultiTunnelDL-Receipt";
    internal sealed record NzbGetState(int Id, string Phase, string RawStatus, int? Progress, string? Destination, string? Category);
    internal sealed record NzbLookup<T>(T? State, string? Error = null, bool LookupFailed = false) where T : class;
    internal sealed class NzbGetRejectedException() : IOException(I18n.Diagnostic("NCBGet rejected the NZB file.", "0d2cc21ccf1a"));

    internal static async Task<int> AppendNzbGet(Service service, HttpClient http, byte[] data, string file,
        string trackingId, CancellationToken token)
    {
        var result = await NzbGetRpc(service, http, "append",
            [file, Convert.ToBase64String(data), "", 0, false, false, "", 0, "SCORE", NzbGetReceiptParameter, trackingId], token);
        if (result.ValueKind != JsonValueKind.Number || !result.TryGetInt32(out int id))
            throw new IOException(I18n.Diagnostic("NCBGet did not provide a valid order number.", "c79713cb34fb"));
        return id > 0 ? id : throw new NzbGetRejectedException();
    }

    internal static async Task<NzbGetState?> ReadNzbGetState(Service service, HttpClient http, string trackingId,
        CancellationToken token)
    {
        var result = (await ReadNzbGetStates(service, http, [trackingId], token)).GetValueOrDefault(trackingId);
        if (result?.Error is string error) throw new IOException(error);
        return result?.State;
    }

    internal static async Task<Dictionary<string, NzbLookup<NzbGetState>>> ReadNzbGetStates(
        Service service, HttpClient http, string[] trackingIds, CancellationToken token)
    {
        var pending = trackingIds.ToHashSet(StringComparer.Ordinal);
        var results = new Dictionary<string, NzbLookup<NzbGetState>>(StringComparer.Ordinal);
        if (pending.Count == 0) return results;
        Match(await NzbGetRpc(service, http, "listgroups", [0], token), history: false);
        pending.ExceptWith(results.Keys);
        await ReadRemainingNzbJobs(pending, results,
            async () => Match(await NzbGetRpc(service, http, "history", [false], token), history: true),
            "The NCBGet history could not be queried.", token);
        return results;

        void Match(JsonElement entries, bool history)
        {
            if (entries.ValueKind != JsonValueKind.Array) throw new IOException(I18n.Diagnostic("NCBGet did not provide an order list.", "be8f9b471d0c"));
            foreach (var entry in entries.EnumerateArray())
            {
                if (String(entry, "Kind") != "NZB" || !entry.TryGetProperty("Parameters", out var parameters) ||
                    parameters.ValueKind != JsonValueKind.Array) continue;
                var markers = parameters.EnumerateArray().Where(parameter => String(parameter, "Name") == NzbGetReceiptParameter)
                    .Select(parameter => String(parameter, "Value")).Distinct(StringComparer.Ordinal).ToArray();
                foreach (var marker in markers.Where(pending.Contains))
                {
                    if (results.ContainsKey(marker) || markers.Length != 1)
                        results[marker] = new(null, "NCBGet does not report a unique allocation of this handover identifier.");
                    else
                    {
                        try { results.Add(marker, new(ReadEntry(entry, history))); }
                        catch (IOException error) { results.Add(marker, new(null, error.Message)); }
                    }
                }
            }
        }
    }

    private static async Task ReadRemainingNzbJobs<T>(HashSet<string> pending, Dictionary<string, NzbLookup<T>> results,
        Func<Task> read, string failure, CancellationToken token) where T : class
    {
        if (pending.Count == 0) return;
        try { await read(); }
        catch (Exception error) when (!token.IsCancellationRequested && results.Values.Any(match => match.State is not null) &&
            error is IOException or HttpRequestException or JsonException)
        {
            foreach (var id in pending) results.TryAdd(id, new(null, failure, LookupFailed: true));
            pending.Clear();
        }
    }

    private static NzbGetState ReadEntry(JsonElement entry, bool history)
    {
        if (Number(entry, "NZBID") is not long id || id is < 1 or > int.MaxValue)
            throw new IOException(I18n.Diagnostic("NCBGet reports an order without a valid order number.", "92333a1db0dc"));
        var raw = String(entry, "Status");
        if (raw.Length > 80 || raw.Any(character => character is not (>= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '/')))
            raw = "";
        string phase = history ? raw.Split('/')[0] switch
        {
            "SUCCESS" => "finished",
            "WARNING" => "warning",
            "FAILURE" => "failed",
            "DELETED" => "deleted",
            _ => "unknown"
        } : raw switch
        {
            "QUEUED" => "queued", "PAUSED" => "paused", "DOWNLOADING" or "FETCHING" => "downloading",
            "LOADING_PARS" or "VERIFYING_SOURCES" or "VERIFYING_REPAIRED" => "verifying",
            "REPAIRING" => "repairing", "UNPACKING" => "unpacking",
            "PP_QUEUED" or "RENAMING" or "MOVING" or "POST_UNPACK_RENAMING" or "POST_DOWNLOAD_RENAMING" or
                "EXECUTING_SCRIPT" or "PP_FINISHED" => "post-processing",
            _ => "unknown"
        };
        var destination = history && phase is "finished" or "warning" ? ReadPath("FinalDir") ?? ReadPath("DestDir") : null;
        int? progress = phase == "finished" ? 100 : null;
        if (!history && ReadSize("FileSize") is > 0 and long total && ReadSize("RemainingSize") is long remaining && remaining <= total)
            progress = (int)((total - remaining) * 100m / total);
        return new((int)id, phase, raw, progress, destination, ReadExternalNzbCategory(entry, "Category"));

        string? ReadPath(string field)
        {
            var path = String(entry, field).Trim();
            return path.Length is > 0 and <= 4096 && !path.Any(char.IsControl) ? path : null;
        }

        long? ReadSize(string field) =>
            Number(entry, field + "Hi") is >= 0 and <= int.MaxValue and long high &&
            Number(entry, field + "Lo") is >= int.MinValue and <= uint.MaxValue and long low
                ? high << 32 | unchecked((uint)low) : null;
    }

    private static string? ReadExternalNzbCategory(JsonElement entry, string field)
    {
        var value = String(entry, field).Trim();
        return value.Length is > 0 and <= 100 && !value.Any(char.IsControl) ? value : null;
    }

    private static async Task<JsonElement> NzbGetRpc(Service service, HttpClient http, string method, object[] arguments,
        CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Child(Url(service.Url), "jsonrpc"));
        request.Options.Set(Transport.NoRedirect, true);
        if (service.User.Length > 0)
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes(service.User + ":" + service.Secret)));
        request.Content = new StringContent(JsonSerializer.Serialize(new { method, @params = arguments, id = 1 }),
            Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        using var answer = JsonDocument.Parse(await Body(response, token));
        var root = answer.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            root.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null ||
            !root.TryGetProperty("result", out var result))
            throw new IOException($"{I18n.Diagnostic("NCBGet has the RPC call", "eac5024876da")} {method} {I18n.Diagnostic("Not confirmed.", "2f5d6c7b17bc")}");
        return result.Clone();
    }
}
