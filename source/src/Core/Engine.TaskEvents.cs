namespace MultiTunnelDL.Core;

public sealed record DownloadTaskEvent(long Sequence, string Id, string Event, string Status, string Protocol, DateTimeOffset At);
public sealed record DownloadTaskEventPage(long Latest, long Oldest, bool HistoryGap, DownloadTaskEvent[] Events);

public sealed partial class Engine
{
    private const int TaskEventLimit = 1024;

    public DownloadTaskEventPage TaskEvents(long after, int limit)
    {
        lock (gate) return TaskEvents(state, after, limit);
    }

    internal static DownloadTaskEventPage SavedTaskEvents(long after, int limit) => TaskEvents(Storage.Read(), after, limit);

    private static DownloadTaskEventPage TaskEvents(State state, long after, int limit)
    {
        if (after < 0 || limit is < 1 or > 250) throw new FormatException(I18n.Diagnostic("After must be at least 0, limit is between 1 and 250.", "fc51cfbb214c"));
        long oldest = state.TaskEvents.Count == 0 ? 0 : state.TaskEvents[0].Sequence;
        return new(state.TaskEventSequence, oldest, oldest > 0 && after < oldest - 1,
            state.TaskEvents.Where(item => item.Sequence > after).Take(limit).ToArray());
    }

    public async Task SendTaskWebhook(string target, string route, string eventName, long sequence, string timestamp,
        string signature, byte[] json, CancellationToken token)
    {
        var uri = WebUrl(target);
        if (uri.Scheme != "https" || Services.Local(uri) || uri.Fragment.Length != 0 ||
            string.IsNullOrWhiteSpace(route) || route == DirectRoute || json.Length is <= 0 or > 4096)
            throw new FormatException(I18n.Diagnostic("An external webhook requires HTTPS, a fixed protected route and valid event data.", "d93dad4252c6"));
        await ThroughService(uri, async (http, _, ct) =>
        {
            using var request = TaskWebhookRequest(uri, eventName, sequence, timestamp, signature, json);
            request.Options.Set(Transport.NoRedirect, true);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            return true;
        }, token, requiredRoute: route, timeLimit: TimeSpan.FromSeconds(12));
    }

    public static HttpRequestMessage TaskWebhookRequest(Uri uri, string eventName, long sequence, string timestamp, string signature,
        byte[] json)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = new ByteArrayContent(json) };
        try
        {
            request.Content.Headers.ContentType = new("application/json");
            request.Headers.Add("X-MultiTunnelDL-Event", eventName);
            request.Headers.Add("X-MultiTunnelDL-Sequence", sequence.ToString(System.Globalization.CultureInfo.InvariantCulture));
            request.Headers.Add("X-MultiTunnelDL-Timestamp", timestamp);
            request.Headers.Add("X-MultiTunnelDL-Signature", "sha256=" + signature);
            return request;
        }
        catch { request.Dispose(); throw; }
    }

    private void TaskEvent(DownloadItem job, string kind)
    {
        state.TaskEvents.Add(new(++state.TaskEventSequence, job.Id, kind, TaskStatus(job), job.Kind, DateTimeOffset.UtcNow));
        if (state.TaskEvents.Count > TaskEventLimit) state.TaskEvents.RemoveRange(0, state.TaskEvents.Count - TaskEventLimit);
    }
}
