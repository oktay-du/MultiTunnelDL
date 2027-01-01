using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record BrowserCapturePolicy(bool Enabled, string[] Hosts, string[] Extensions);
public sealed record BrowserCaptureUpdate(bool? Enabled, string[]? Hosts, string[]? Extensions);
public sealed record BrowserCapturePreview(bool MatchesPolicy, bool DesktopAvailable, string Reason, string Detail,
    string? Host = null, string? MatchedDomain = null, string? MatchedExtension = null, string? Kind = null);

public sealed record BrowserDownloadOrigin(string Mode, string? Host, DateTimeOffset StagedAt,
    string? MatchedDomain = null, string? MatchedExtension = null, string? CaptureId = null);

public sealed record BrowserCaptureReceipt(string CaptureId, string Status, DateTimeOffset StagedAt, DateTimeOffset UpdatedAt,
    string? Host, string? MatchedDomain, string? MatchedExtension, string? Kind, string? TaskId = null)
{
    public string? OriginalCaptureId { get; init; }
}
public sealed record BrowserCaptureDismissal(BrowserCaptureReceipt Receipt, bool Changed, bool Saved);
public sealed record BrowserCaptureHistory(bool DesktopAvailable, BrowserCaptureReceipt[] Receipts)
{
    public bool HistoryWriteFailed { get; init; }
}
internal sealed record BrowserCaptureBookmark(string LinkSha256, BrowserCaptureReceipt Receipt);
public sealed class BrowserCaptureConflictException() : IOException(I18n.Diagnostic("This browser handover identifier is already associated with another link.", "c6b9b138b6a0"));

public sealed class BrowserCaptureClosedException(string captureId) : IOException(I18n.Diagnostic("This browser transfer has since been completed or discarded.", "ac3310d5408b"))
{
    public string CaptureId { get; } = captureId;
}

public sealed partial class Engine
{
    private const int BrowserCaptureHistoryLimit = 256;
    private const int BrowserPendingCaptureLimit = 500;
    private readonly Dictionary<string, BrowserCaptureBookmark> browserCaptures = new(StringComparer.Ordinal);

    public BrowserCaptureHistory BrowserCaptureReceipts()
    {
        lock (gate)
            return ReadBrowserCaptures(state, AcceptBrowserIntake, browserCaptures.Values) with
            { HistoryWriteFailed = browserCaptures.Values.Any(item => item.Receipt.Status != "route-selection") };
    }

    internal static BrowserCaptureHistory SavedBrowserCaptureReceipts() => ReadBrowserCaptures(Storage.Read(), false, []);

    public BrowserCaptureReceipt BrowserCaptureReceiptById(string id)
    {
        ValidateBrowserCaptureId(id);
        lock (gate) return FindBrowserCapture(id)?.Receipt ?? throw new FileNotFoundException(I18n.Diagnostic("The browser transfer is not stored.", "532b639609d8"));
    }

    internal static BrowserCaptureReceipt SavedBrowserCaptureReceiptById(string id)
    {
        ValidateBrowserCaptureId(id);
        return Storage.Read().BrowserCaptureLedger.FirstOrDefault(item => item.Receipt.CaptureId == id)?.Receipt
            ?? throw new FileNotFoundException(I18n.Diagnostic("The browser transfer is not stored.", "532b639609d8"));
    }

    private BrowserCaptureBookmark? FindBrowserCapture(string id) => browserCaptures.GetValueOrDefault(id) ??
        state.BrowserCaptureLedger.FirstOrDefault(item => item.Receipt.CaptureId == id);

    private static BrowserCaptureHistory ReadBrowserCaptures(State saved, bool desktop, IEnumerable<BrowserCaptureBookmark> live) =>
        new(desktop, live.Concat(saved.BrowserCaptureLedger).Select(item => item.Receipt).DistinctBy(item => item.CaptureId)
            .OrderByDescending(item => item.UpdatedAt).ThenBy(item => item.CaptureId, StringComparer.Ordinal)
            .Take(BrowserCaptureHistoryLimit).ToArray());

    public BrowserCaptureDismissal DismissBrowserCapture(string id)
    {
        ValidateBrowserCaptureId(id);
        lock (gate)
        {
            var existing = BrowserCaptureReceiptById(id);
            if (CloseBrowserCapture(id, "cancelled") is not { } closed)
            {
                if (browserCaptures.TryGetValue(id, out var unsaved)) SaveClosedBrowserCaptures([unsaved]);
                return new(existing, false, !browserCaptures.ContainsKey(id));
            }
            if (browserIntake.Any(item => item.BrowserOrigin?.CaptureId == id))
            {
                var remaining = browserIntake.Where(item => item.BrowserOrigin?.CaptureId != id).ToArray();
                browserIntake.Clear();
                foreach (var item in remaining) browserIntake.Enqueue(item);
            }
            SaveClosedBrowserCaptures([closed]);
            return new(closed.Receipt, true, !browserCaptures.ContainsKey(id));
        }
    }

    public void CompleteBrowserIntake(IEnumerable<DownloadInput> inputs)
    {
        lock (gate)
            SaveClosedBrowserCaptures(inputs.Select(input => CloseBrowserCapture(input.BrowserOrigin?.CaptureId, "dismissed"))
                .OfType<BrowserCaptureBookmark>().DistinctBy(item => item.Receipt.CaptureId).ToArray());
    }

    private BrowserCaptureBookmark? CloseBrowserCapture(string? id, string status, string? taskId = null)
    {
        if (id is null || !browserCaptures.TryGetValue(id, out var captured) || captured.Receipt.Status != "route-selection") return null;
        return captured with { Receipt = captured.Receipt with { Status = status, UpdatedAt = DateTimeOffset.UtcNow, TaskId = taskId } };
    }

    private BrowserCaptureBookmark[] MergeBrowserCaptures(BrowserCaptureBookmark[] completed) =>
        completed.Concat(state.BrowserCaptureLedger).DistinctBy(item => item.Receipt.CaptureId)
            .OrderByDescending(item => item.Receipt.UpdatedAt).ThenBy(item => item.Receipt.CaptureId, StringComparer.Ordinal)
            .Take(BrowserCaptureHistoryLimit).ToArray();

    private void SaveClosedBrowserCaptures(BrowserCaptureBookmark[] completed)
    {
        if (completed.Length == 0) return;
        var previous = state.BrowserCaptureLedger;
        state.BrowserCaptureLedger = MergeBrowserCaptures(completed);
        try { Storage.Save(state); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            state.BrowserCaptureLedger = previous;
            foreach (var item in completed) browserCaptures[item.Receipt.CaptureId] = item;
            return;
        }
        foreach (var item in completed) browserCaptures.Remove(item.Receipt.CaptureId);
    }

    private static void ValidateBrowserCaptureId(string id)
    {
        if (id.Length is < 12 or > 64 || !id.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
            throw new FormatException(I18n.Diagnostic("Invalid browser transfer identifier.", "8ae596e5c2c8"));
    }
    public BrowserCapturePolicy BrowserDownloadCapture()
    {
        lock (gate)
        {
            var current = state.BrowserDownloadCapture;
            return new(current.Enabled && AcceptBrowserIntake, [.. current.Hosts], [.. current.Extensions]);
        }
    }

    public BrowserCapturePolicy SaveBrowserDownloadCapture(bool enabled, IEnumerable<string> hosts, IEnumerable<string> extensions)
    {
        var policy = NormalizeBrowserCapture(enabled, hosts, extensions);
        lock (gate)
        {
            var previous = state.BrowserDownloadCapture;
            state.BrowserDownloadCapture = policy;
            try { Storage.Save(state); }
            catch { state.BrowserDownloadCapture = previous; throw; }
        }
        return policy with { Hosts = [.. policy.Hosts], Extensions = [.. policy.Extensions] };
    }

    public BrowserCapturePolicy SaveBrowserDownloadCapture(BrowserCaptureUpdate update) =>
        SaveBrowserDownloadCapture(update.Enabled ?? throw new FormatException(I18n.Diagnostic("Specify the status of browser takeover.", "0e8da0a8414c")),
            update.Hosts ?? throw new FormatException(I18n.Diagnostic("Provide a list of permitted domains.", "490ca27131ca")),
            update.Extensions ?? throw new FormatException(I18n.Diagnostic("Indicate a list of permitted endings.", "a199e099f6ee")));

    private static BrowserCapturePolicy NormalizeBrowserCapture(bool enabled, IEnumerable<string> hosts, IEnumerable<string> extensions)
    {
        var domains = hosts.Select(CaptureDomain).Where(host => host.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(41).ToArray();
        var endings = extensions.Select(extension => extension.Trim().ToLowerInvariant()).Where(extension => extension.Length > 0)
            .Select(extension => extension.StartsWith('.') ? extension : "." + extension).Distinct(StringComparer.Ordinal).Take(21).ToArray();
        if (domains.Length > 40 || endings.Length > 20 || endings.Any(extension => extension.Length is < 2 or > 16 ||
            !extension[1..].All(character => char.IsAsciiLetterOrDigit(character) || character == '.')))
            throw new FormatException(I18n.Diagnostic("Enter up to 40 domains and 20 file extensions.", "019582e650a2"));
        if (enabled && domains.Length == 0)
            throw new FormatException(I18n.Diagnostic("Enter at least one domain for automatic transfer.", "0ae903e3d59a"));
        return new(enabled, domains, endings);
    }

    public BrowserCapturePolicy StoredBrowserDownloadCapture()
    {
        lock (gate)
        {
            var current = state.BrowserDownloadCapture;
            return current with { Hosts = [.. current.Hosts], Extensions = [.. current.Extensions] };
        }
    }

    public BrowserCapturePreview PreviewBrowserCapture(string link)
    {
        lock (gate) return EvaluateBrowserCapture(link, state.BrowserDownloadCapture, AcceptBrowserIntake, out _);
    }

    public BrowserCapturePreview PreviewBrowserCapture(string link, bool enabled, IEnumerable<string> hosts, IEnumerable<string> extensions) =>
        EvaluateBrowserCapture(link, NormalizeBrowserCapture(enabled, hosts, extensions), AcceptBrowserIntake, out _);

    internal static BrowserCapturePreview PreviewSavedBrowserCapture(string link) =>
        EvaluateBrowserCapture(link, Storage.Read().BrowserDownloadCapture, desktopAvailable: false, out _);

    public object StageAutomaticBrowserDownload(string input, string? captureId = null)
    {
        if (captureId is not null) ValidateBrowserCaptureId(captureId);
        lock (gate)
        {
            var outcome = EvaluateBrowserCapture(input, state.BrowserDownloadCapture, AcceptBrowserIntake, out var uri);
            if (uri is null) return new { staged = false, reason = outcome.Reason };
            string id = captureId ?? Guid.NewGuid().ToString("N");
            var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(uri.AbsoluteUri)));
            if (FindBrowserCapture(id) is { } existing)
            {
                if (existing.LinkSha256 != digest) throw new BrowserCaptureConflictException();
                return new { staged = true, requiresRouteSelection = existing.Receipt.Status == "route-selection", added = 0, receipt = existing.Receipt };
            }
            if (!outcome.MatchesPolicy || !outcome.DesktopAvailable)
                return new { staged = false, reason = outcome.Reason };
            if (browserCaptures.Count >= BrowserPendingCaptureLimit)
                return new { staged = false, reason = "browser-intake-full" };
            if (browserCaptures.Values.FirstOrDefault(item => item.LinkSha256 == digest && item.Receipt.Status == "route-selection") is { } original)
            {
                var now = DateTimeOffset.UtcNow;
                var duplicate = new BrowserCaptureReceipt(id, "already-staged", now, now, outcome.Host,
                    outcome.MatchedDomain, outcome.MatchedExtension, outcome.Kind)
                { OriginalCaptureId = original.Receipt.CaptureId };
                SaveClosedBrowserCaptures([new(digest, duplicate)]);
                return new { staged = true, requiresRouteSelection = false, added = 0, receipt = duplicate };
            }
            var at = DateTimeOffset.UtcNow;
            var staged = StageIntake([new(uri.AbsoluteUri)
            {
                BrowserOrigin = new("rule", outcome.Host, at, outcome.MatchedDomain, outcome.MatchedExtension, id)
            }]);
            var receipt = new BrowserCaptureReceipt(id, staged.Added == 0 ? "already-staged" : "route-selection",
                at, at, outcome.Host, outcome.MatchedDomain, outcome.MatchedExtension, outcome.Kind);
            var bookmark = new BrowserCaptureBookmark(digest, receipt);
            if (staged.Added > 0) browserCaptures.Add(id, bookmark);
            else SaveClosedBrowserCaptures([bookmark]);
            return new { staged.Staged, requiresRouteSelection = receipt.Status == "route-selection", staged.Added, receipt };
        }
    }

    private static BrowserCapturePreview EvaluateBrowserCapture(string input, BrowserCapturePolicy rules, bool desktopAvailable, out Uri? uri)
    {
        uri = null;
        if (input.Length > 16384 || input.Any(char.IsControl) ||
            !Uri.TryCreate(input, UriKind.Absolute, out var candidate) || candidate.Scheme != "https" ||
            candidate.UserInfo.Length != 0 || candidate.HostNameType != UriHostNameType.Dns)
            return new(false, desktopAvailable, "invalid-link", "Enter an HTTPS address with domain and without login data.");
        uri = candidate;
        string host = candidate.IdnHost.TrimEnd('.');
        if (!rules.Enabled)
            return new(false, desktopAvailable, "policy-disabled", "Automatic browser takeover is turned off.", host);
        string? domain = rules.Hosts.Where(allowed => host.Equals(allowed, StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith("." + allowed, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(allowed => allowed.Length).FirstOrDefault();
        if (domain is null)
            return new(false, desktopAvailable, "domain-not-allowed", "The domain does not fit any entry.", host);
        string? extension = rules.Extensions.Where(ending => candidate.AbsolutePath.EndsWith(ending, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(ending => ending.Length).FirstOrDefault();
        if (rules.Extensions.Length > 0 && extension is null)
            return new(false, desktopAvailable, "extension-not-allowed", "The file extension is not allowed for the takeover.", host, domain);
        string kind;
        try { kind = ParseDownloadLink(candidate.AbsoluteUri).Kind; }
        catch (FormatException) { return new(false, desktopAvailable, "invalid-link", "MultiTunnelDL could not classify the download link.", host, domain, extension); }
        return desktopAvailable
            ? new(true, true, "ready", "The link fits. In the links collector, the download route is selected.", host, domain, extension, kind)
            : new(true, false, "desktop-unavailable", "The link is suitable. The desktop must be open for the transfer.", host, domain, extension, kind);
    }

    private static string CaptureDomain(string input)
    {
        string text = input.Trim().TrimEnd('.');
        if (text.Length == 0) return "";
        if (Uri.CheckHostName(text) != UriHostNameType.Dns || !text.Contains('.') ||
            text.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) || text.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            IsOnion(text))
            throw new FormatException(I18n.Diagnostic("For browser transfer, enter a domain name without protocol or path.", "e06487f91f34"));
        try { return new System.Globalization.IdnMapping().GetAscii(text).ToLowerInvariant(); }
        catch (ArgumentException) { throw new FormatException(I18n.Diagnostic("Invalid domain for browser transfer.", "1940f2f92fde")); }
    }
}
