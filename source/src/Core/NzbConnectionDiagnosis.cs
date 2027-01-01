using System.ComponentModel;
using System.Net.Sockets;

namespace MultiTunnelDL.Core;

public sealed record NzbConnectionStep(string Code, string Label, string State, string Detail, DateTimeOffset StartedAt,
    long ElapsedMs, int? ServerIndex = null, int Articles = 0, int Missing = 0);
public sealed record NzbConnectionDiagnosis(string Outcome, string Summary, string Access, string Hint,
    NzbConnectionStep[] Steps);

// Only controlled labels and numeric NNTP responses reach the receipt. Never attach a command, URL or exception text.
internal sealed class NzbConnectionTracker
{
    private readonly object sync = new();
    private readonly TimeProvider clock;
    private readonly List<NzbConnectionStep> rows = [];
    private readonly int firstServer;
    private string outcome = "running", access = "unconfirmed", hint = "", summary = "";

    internal NzbConnectionTracker(bool get, NewsServer[] servers, TimeProvider? time = null)
    {
        clock = time ?? TimeProvider.System;
        var client = get ? "NZBGet" : "SABnzbd";
        Add("vpn", "VPN-Tunnel", "Wait for the bound route");
        Add("start", client + " starten", "Prozessstart");
        Add("api", "Local client API", "Wait for the local port");
        Add("submit", "Transfer of NCB", "Wait for the order number");
        firstServer = rows.Count;
        for (int i = 0; i < servers.Length; i++)
            Add("news", (i == 0 ? "Hauptserver" : $"Replacement {i}") + $" · {servers[i].Host}:{servers[i].Port}",
                "Not yet requested", i);
        Add("transfer", "Download", "Wait for client status");
        Begin("vpn");
    }

    private void Add(string code, string label, string detail, int? index = null) =>
        rows.Add(new(code, label, "pending", detail, clock.GetUtcNow(), 0, index));

    private NzbConnectionStep Timed(NzbConnectionStep row) => row.State == "running"
        ? row with { ElapsedMs = Math.Max(0, (long)(clock.GetUtcNow() - row.StartedAt).TotalMilliseconds) } : row;

    internal void Begin(string code, string? detail = null)
    {
        lock (sync)
        {
            if (outcome != "running") return;
            int i = rows.FindIndex(x => x.Code == code);
            rows[i] = rows[i] with { State = "running", StartedAt = clock.GetUtcNow(), Detail = detail ?? rows[i].Detail };
        }
    }

    internal void Ready(string code, string detail)
    {
        lock (sync)
        {
            if (outcome != "running") return;
            int i = rows.FindIndex(x => x.Code == code);
            rows[i] = Timed(rows[i]) with { State = "ok", Detail = detail };
        }
    }

    internal void Server(int index, string stage)
    {
        lock (sync)
        {
            if (outcome != "running") return;
            var row = rows[firstServer + index];
            var detail = stage switch
            {
                "slot" => "Wait for free connection space",
                "connect" => "Connection via VPN",
                "tls" => "TLS negotiation",
                "greeting" => "Wait for server greeting",
                "auth" => "Server registration",
                "ready" => "Notification confirmed",
                _ => "Artikelabruf"
            };
            rows[firstServer + index] = stage == "ready"
                ? Timed(row) with { Code = stage, Detail = detail, State = "ok" }
                : row with { Code = stage, Detail = detail, State = "running", StartedAt = clock.GetUtcNow() };
        }
    }

    internal void ClientPhase(string phase)
    {
        lock (sync)
        {
            if (outcome != "running") return;
            var label = phase switch
            {
                "queued" => "In the client queue",
                "downloading" => "Invites articles",
                "repairing" => "Repaired files",
                "unpacking" => "Unpacked files",
                _ => "Client processes the order"
            };
            if (rows[^1].Detail != label) Begin("transfer", label);
        }
    }

    internal void Reply(int index, int response)
    {
        lock (sync)
        {
            if (outcome != "running") return;
            var r = Timed(rows[firstServer + index]);
            rows[firstServer + index] = r with
            {
                Code = "ready", State = "ok", Detail = "Notification confirmed",
                Articles = r.Articles + (response is 220 or 222 ? 1 : 0),
                Missing = r.Missing + (response is 430 or 423 ? 1 : 0)
            };
        }
    }

    private static bool Denied(Exception? ex)
    {
        for (; ex != null; ex = ex.InnerException)
            if (ex is UnauthorizedAccessException or SocketException { SocketErrorCode: SocketError.AccessDenied }
                or Win32Exception { NativeErrorCode: 5 or 1260 or 10013 }) return true;
        return false;
    }

    internal void Fail(string code, Exception? error = null, int? server = null)
    {
        lock (sync)
        {
            if (outcome != "running") return;
            int i = server.HasValue ? firstServer + server.Value : rows.FindIndex(r => r.Code == code);
            var step = Timed(rows[i]);
            bool denied = Denied(error);
            bool timeout = error is OperationCanceledException or TimeoutException or SocketException { SocketErrorCode: SocketError.TimedOut };
            bool blocked = step.Code is "vpn" or "start" or "api" or "submit" or "connect";
            if (denied)
            {
                access = "denied";
                hint = "Access denied. Check permissions and Windows/AVG messages. The cause is not proven.";
            }
            else if (timeout && blocked) { access = "possible"; hint = WaitHint; }
            var (reason, detail) = error switch
            {
                Usenet.NewsLoginException login => ("auth", $"Application rejected (NNTP) {login.Code})"),
                Usenet.NewsTlsException => ("tls", "TLS test failed"),
                Usenet.NewsResponseException response => ("server", $"Server rejects request (NNTP) {response.Code})"),
                _ when denied => ("access-denied", "Access denied"),
                _ when timeout => ("timeout", "Time limit reached"),
                _ when code == "vpn" => ("vpn", "Tunnel not available"),
                _ when code == "start" => ("start", "Client could not start"),
                _ when code == "api" => ("api", "Client API not ready or process terminated"),
                _ when code == "submit" => ("submit", "Failure of delivery"),
                _ when server.HasValue => ("server", "Connection failed"),
                _ => ("transfer", "Download or completion failed")
            };
            var message = step.State == "running" && (server.HasValue || timeout) ? $"{step.Detail} · {detail}" : detail;
            rows[i] = step with { State = "failed", Detail = message };
            End(reason, $"{step.Label} · {message}");
        }
    }

    internal void End(string result, string text)
    {
        lock (sync)
        {
            if (outcome != "running") return;
            outcome = result;
            summary = text;
            for (int i = 0; i < rows.Count; i++)
            {
                var r = Timed(rows[i]);
                if (r.State == "running")
                    rows[i] = r with { State = "cancelled", Detail = r.Detail + " · Ended" };
                else if (r.State == "pending")
                    rows[i] = r with { State = "skipped", Detail = r.ServerIndex.HasValue ? "Not requested" : "Not exported" };
            }
        }
    }

    private const string WaitHint = "Check for approval. There may be a Windows or AVG dialog waiting. No lock confirmed.";

    internal NzbConnectionDiagnosis Snapshot()
    {
        lock (sync)
        {
            var steps = rows.Select(Timed).ToArray();
            var pending = steps.FirstOrDefault(r => r.State == "running" && r.Code is not ("article" or "transfer"))
                ?? steps.FirstOrDefault(r => r.State == "running");
            bool slow = pending is { ElapsedMs: >= 8000, Code: "vpn" or "start" or "api" or "submit" or "connect" };
            string title = pending == null ? summary : $"{pending.Label} · {pending.Detail} · {pending.ElapsedMs / 1000} s";
            return new(outcome, title, slow ? "possible" : access, slow ? WaitHint : hint, steps);
        }
    }
}
