using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record DownloadLinkFilter(string Field, string Value, bool Allow = false)
{
    private static readonly ConditionalWeakTable<DownloadLinkFilter, Regex> Patterns = new();

    public override string ToString() => $"{(Allow ? "allow " : "")}{Field}: {Value}";

    internal bool Matches(string host, string url, string name) => Field switch
    {
        "host" => host.Equals(Value, StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith("." + Value, StringComparison.OrdinalIgnoreCase),
        "url" => url.Contains(Value, StringComparison.OrdinalIgnoreCase),
        "name" => name.Contains(Value, StringComparison.OrdinalIgnoreCase),
        "ext" => Path.GetExtension(name).Equals(Value, StringComparison.OrdinalIgnoreCase),
        "url-regex" => MatchesPattern(url),
        "name-regex" => MatchesPattern(name),
        _ => false
    };

    private bool MatchesPattern(string text)
    {
        try { return Pattern().IsMatch(text); }
        catch (RegexMatchTimeoutException error)
        { throw new FormatException(I18n.Diagnostic("A link filter has exceeded the time limit.", "d9bb1a637573"), error); }
    }

    internal void Validate()
    {
        if (Field is "url-regex" or "name-regex") _ = Pattern();
    }

    private Regex Pattern() => Patterns.GetValue(this, static filter => Compile(filter.Value));

    private static Regex Compile(string expression)
    {
        try
        {
            return new Regex(expression, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking,
                TimeSpan.FromMilliseconds(100));
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException)
        { throw new FormatException(I18n.Diagnostic("Invalid or unsupported regular expression in the link filter.", "a67696528870"), error); }
    }
}

public sealed record DownloadLinkFilterDecision(bool Blocked, string? Rule);

public sealed partial class Engine
{
    public DownloadLinkFilter[] DownloadLinkFilters()
    {
        lock (gate) return state.DownloadLinkFilters.ToArray();
    }

    public DownloadLinkFilter[] SaveDownloadLinkFilters(IEnumerable<string> lines)
    {
        var rules = ParseDownloadLinkFilters(lines);
        lock (gate)
        {
            var previous = state.DownloadLinkFilters;
            state.DownloadLinkFilters = rules;
            try { Storage.Save(state); }
            catch { state.DownloadLinkFilters = previous; throw; }
        }
        return rules.ToArray();
    }

    public static DownloadLinkFilterDecision PreviewDownloadLinkFilters(IEnumerable<string> lines, string address, string? fileName)
    {
        var (url, host, kind, _) = ParseDownloadLink(address);
        var rules = ParseDownloadLinkFilters(lines);
        var name = string.IsNullOrWhiteSpace(fileName) ? TaskName(new("", url, host) { Kind = kind }) : fileName.Trim();
        var match = MatchingDownloadLinkFilter(rules, host, url, name);
        return new(match is { Allow: false }, match?.ToString());
    }

    private static DownloadLinkFilter? MatchingDownloadLinkFilter(
        IEnumerable<DownloadLinkFilter> filters, string host, string url, string name)
    {
        DownloadLinkFilter? firstBlock = null;
        foreach (var filter in filters)
        {
            if (!filter.Matches(host, url, name)) continue;
            if (filter.Allow) return filter;
            firstBlock ??= filter;
        }
        return firstBlock;
    }

    private static DownloadLinkFilter[] ParseDownloadLinkFilters(IEnumerable<string> lines)
    {
        var rules = lines.Select(line => line.Trim()).Where(line => line.Length > 0 && line[0] != '#')
            .Take(101).Select(Parse).ToArray();
        if (rules.Length > 100) throw new FormatException(I18n.Diagnostic("Up to 100 link filters are possible.", "02786f1741b4"));
        return rules;

        static DownloadLinkFilter Parse(string input)
        {
            if (input.Split(':', 2, StringSplitOptions.TrimEntries) is not [var field, var value] ||
                value.Length is < 1 or > 240 || value.Any(char.IsControl))
                throw new FormatException(I18n.Diagnostic("Enter the filter in the format host: domain, url: text, name: text or ext: .endung.", "c92580ceb102"));
            field = field.ToLowerInvariant();
            bool allow = field.StartsWith("allow ", StringComparison.Ordinal);
            if (allow) field = field[6..].Trim();
            if (field is not ("host" or "url" or "name" or "ext" or "url-regex" or "name-regex") ||
                field == "host" && Uri.CheckHostName(value) != UriHostNameType.Dns ||
                field == "ext" && (value.Length < 2 || value[0] != '.' || !value.Skip(1).All(char.IsAsciiLetterOrDigit)))
                throw new FormatException(I18n.Diagnostic("Invalid filter. Examples: host: example.org or ext: .exe", "b765f492425e"));
            if (field == "host") value = new System.Globalization.IdnMapping().GetAscii(value.TrimEnd('.'));
            var rule = new DownloadLinkFilter(field, value, allow);
            rule.Validate();
            return rule;
        }
    }
}
