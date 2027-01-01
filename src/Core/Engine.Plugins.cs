using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record ExtensionFilePreview(string Id, string Name, string? Host, long? Size, string? RelativeFolder,
    string? FolderIssue, bool TransferReady, string? TransferIssue);
public sealed record ExtensionTransferPreview(string Extension, string ManifestSha256, string? PackageKey, string? Route,
    ExtensionFilePreview[] Files, string? PreviewId = null, DateTimeOffset? ExpiresAt = null);
public sealed record GopeedFileReview(GopeedResolvedFile[] Files, string? PreviewId);

public sealed record ExtensionQueueInput(string? Archive, string? Link, string? Route, string[]? Files,
    bool UseRelativeFolders = false, string? PreviewId = null);

internal sealed record PluginJobBinding(string Archive, string PluginId, string ManifestHash, string RouteId,
    Dictionary<string, string> Labels, string? PackageKey = null, Dictionary<string, string>? Headers = null,
    string? FileName = null, string? TransferUrl = null, string? SourceUrl = null, string? SelectionKey = null,
    string? ApprovedFolder = null);
internal sealed record PluginTaskContext(string Event, string Id, string Status, string Name, long Size, string Error,
    PluginJobBinding Binding);

public sealed partial class Engine
{
    public async Task<ExtensionTransferPreview> PreviewExtensionTransfer(string archive, string source, string? route,
        CancellationToken token, bool hold = true)
    {
        var (plugin, review) = await ReviewPluginFiles(Path.GetFullPath(archive), source, route, requireInstalled: true, hold, token);
        return new(plugin.RegistryId!, plugin.ManifestHash!, plugin.PackageKey, route, plugin.Files.Select(file =>
        {
            string? host = Uri.TryCreate(file.Url, UriKind.Absolute, out var address) && address.HostNameType == UriHostNameType.Dns
                ? address.IdnHost : null;
            string? issue = PluginTransferIssue(file);
            return new ExtensionFilePreview(file.SelectionId!, PluginFileName(file), host, file.Size, file.RelativeFolder,
                file.FolderIssue, issue is null, issue);
        }).ToArray(), review?.Id, review?.ExpiresAt);
    }

    public async Task<object> QueueExtensionTransfer(ExtensionQueueInput input, CancellationToken token)
    {
        string archive = Path.GetFullPath(input.Archive ?? throw new FormatException("Select an installed extension repository."));
        string source = input.Link ?? throw new FormatException(I18n.Diagnostic("Provide a link for the extension.", "33ffa51dabe7"));
        if (string.IsNullOrWhiteSpace(input.Route)) throw new FormatException(I18n.Diagnostic("Select a protected app route.", "0267588d061b"));
        var keys = input.Files ?? [];
        if (keys.Length is < 1 or > 100 || keys.Any(key => key is null || key.Length != 64 || !key.All(Uri.IsHexDigit)) ||
            keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != keys.Length)
            throw new FormatException(I18n.Diagnostic("1 to 100 different file identifiers from the preview.", "824270c567cf"));
        PluginFileReview? review = null;
        if (input.PreviewId is not null)
        {
            lock (gate)
            {
                RemoveExpiredPluginReviews();
                if (!pluginFileReviews.TryGetValue(input.PreviewId, out review)) throw PluginReviewExpired();
                CheckPluginReview(review, archive, source, input.Route);
            }
        }
        var plugin = review?.Result ??
            WithPluginSelectionIds(await ResolvePlugin(archive, source, input.Route, requireInstalled: true, token));
        var files = plugin.Files.GroupBy(file => file.SelectionId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var selected = keys.Select(key => files.GetValueOrDefault(key) ??
            throw new FormatException(I18n.Diagnostic("A selected file has changed.", "0bfbc3074679"))).ToArray();
        return await QueueResolvedPluginFiles(archive, source, input.Route, plugin, selected, new(StartPaused: true),
            input.UseRelativeFolders, token, review);
    }

    public async Task<object> QueuePluginFiles(string archive, string source, string routeId, int[] indices,
        DownloadBatchOptions? options, CancellationToken token, string[]? expectedUrls = null)
    {
        if (string.IsNullOrWhiteSpace(routeId) || indices.Length is < 1 or > 100 || indices.Distinct().Count() != indices.Length)
            throw new FormatException(I18n.Diagnostic("Select an app route and at least one file.", "be23d6e6cb91"));
        archive = Path.GetFullPath(archive);
        var plugin = WithPluginSelectionIds(await ResolvePlugin(archive, source, routeId, true, token));
        if (indices.Any(index => index < 0 || index >= plugin.Files.Length))
            throw new FormatException(I18n.Diagnostic("The file selection does not match the current plugin response.", "51864fad7279"));
        if (expectedUrls is not null && !indices.Select(index => plugin.Files[index].Url).SequenceEqual(expectedUrls))
            throw new FormatException(I18n.Diagnostic("The file list has changed.", "69b0e07d86e7"));
        return await QueueResolvedPluginFiles(archive, source, routeId, plugin, indices.Select(index => plugin.Files[index]).ToArray(),
            options, useRelativeFolders: false, token);
    }

    private async Task<object> QueueResolvedPluginFiles(string archive, string source, string routeId, PluginScriptResult plugin,
        GopeedResolvedFile[] files, DownloadBatchOptions? options, bool useRelativeFolders, CancellationToken token,
        PluginFileReview? review = null)
    {
        var drafts = new List<DownloadDraft>();
        foreach (var file in files)
        {
            if (PluginTransferIssue(file) is { } issue) throw new FormatException(issue);
            if (useRelativeFolders && file.FolderIssue is { } folderIssue) throw new FormatException(folderIssue);
            var draft = await PrepareDownload(new(file.Url, Kind: "http"), token);
            drafts.Add(new(draft.Job with
            {
                Total = file.Size,
                ExtensionHookRuns = plugin.ObservedAt is { } observedAt ? [new("onResolve", 1, 0, observedAt, null)
                    { LastAttemptAt = observedAt, LastOutcome = "succeeded", LastRouteId = routeId }] : null,
                Plugin = new(archive, plugin.RegistryId!, plugin.ManifestHash!, routeId, file.Labels ?? new(), plugin.PackageKey,
                    file.DownloadHeaders, string.IsNullOrWhiteSpace(file.Name) ? null : SanitizeFileName(file.Name),
                    SourceUrl: source, SelectionKey: PluginFileHash(plugin.RegistryId!, file, source: source),
                    ApprovedFolder: useRelativeFolders ? file.RelativeFolder : null)
            }, draft.Key));
        }
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            if (review is not null) CheckPluginReview(review, archive, source, routeId);
            if (!state.GopeedManifests.Any(item => item.Enabled && item.Id == plugin.RegistryId && item.Sha256 == plugin.ManifestHash &&
                item.PackageKey == plugin.PackageKey))
                throw new FormatException(I18n.Diagnostic("The extension has been changed. Preview again.", "90f426f5fe62"));
            return QueuePreparedDownloads([.. drafts], drafts.Select(_ => (string?)routeId).ToArray(), options);
        }
    }

    private static PluginScriptResult WithPluginSelectionIds(PluginScriptResult plugin) => plugin with
    {
        Files = plugin.Files.Select(file => file with
        {
            SelectionId = PluginFileHash(plugin.RegistryId ?? "", file, package: plugin.PackageKey ?? plugin.ManifestHash ?? "")
        }).ToArray()
    };

    private static string PluginFileHash(string extension, GopeedResolvedFile file, string? package = null, string? source = null)
    {
        return Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            extension, package, source, file.Url, file.Name, file.RelativeFolder, file.FolderIssue,
            labels = file.Labels?.OrderBy(item => item.Key, StringComparer.Ordinal).ToArray(),
            headers = file.DownloadHeaders?.OrderBy(item => item.Key, StringComparer.Ordinal).ToArray(),
            size = package is null ? null : file.Size
        })));
    }

    private static string PluginFileName(GopeedResolvedFile file) => SanitizeFileName(file.Name ??
        (Uri.TryCreate(file.Url, UriKind.Absolute, out var uri) ? Uri.UnescapeDataString(uri.Segments.LastOrDefault() ?? "") : ""));

    private static string? PluginTransferIssue(GopeedResolvedFile file)
    {
        if (file.GeneratedLocally) return "Locally created file. Save directly from preview.";
        if (file.TransferIssue is { } issue) return issue;
        if (!Uri.TryCreate(file.Url, UriKind.Absolute, out var url) || url.Scheme != "https" ||
            url.UserInfo.Length != 0 || url.HostNameType != UriHostNameType.Dns || Services.Local(url))
            return "Plugin jobs require public HTTPS file addresses.";
        return null;
    }

    private async Task<PluginScriptResult?> RunPluginEvent(DownloadItem job, Transfer transfer, Transport? transport,
        string eventName, string result, string? failure, CancellationToken token)
    {
        if (job.Plugin is not { } binding) return null;
        if (binding.RouteId != transfer.ProfileId)
        {
            lock (gate) RecordExtensionHook(job, eventName, "blocked", transfer.ProfileId, "plugin-route-changed");
            throw new IOException(I18n.Diagnostic("The selected plugin route has been changed.", "b5c2c23fe1fb"));
        }
        string archive;
        RetiredPluginVersion version;
        lock (gate)
        {
            if (PluginVersionForJob(binding) is not { } selected)
            {
                RecordExtensionHook(job, eventName, "blocked", transfer.ProfileId, "plugin-package-unavailable");
                throw new IOException(I18n.Diagnostic("The confirmed extension version is no longer available.", "e0d451535d62"));
            }
            version = selected;
            if (eventName == "onStart")
                RecordDecision(job, "extension-version", $"Confirmed Extension Version {version.Manifest.Version}.", transfer.ProfileId);
            if (!version.Manifest.Scripts.Any(script => script.Event == eventName &&
                (script.Labels.Any(binding.Labels.ContainsKey) || script.Urls.Any(pattern => GopeedManifest.Match(pattern, new Uri(job.Url))))))
                return null;
            archive = PluginPackagePath(version.Manifest.PackageKey) ?? binding.Archive;
        }
        var context = new PluginTaskContext(eventName, job.Id, eventName switch
        {
            "onStart" => "running", "onDone" => "done", _ => "error"
        }, Path.GetFileName(string.IsNullOrEmpty(result) ? new Uri(job.Url).AbsolutePath : result), job.Bytes, failure ?? "", binding);
        try
        {
            var handled = await GopeedResolver.Execute(archive, job.Url, transport is null ? null : (target, method, headers, ct) =>
            {
                lock (gate)
                    if (!TunnelUnderlayReady() && !(transport.UsesAppVpnFallback && AppVpnFallbackReady))
                        throw new IOException(I18n.Diagnostic("The protected VPN connection is not available.", "13ff90180777"));
                return GopeedFetch.Read(transport.Client, target, method, headers, ct);
            }, token, _ => version.Settings, (manifest, entry, hash) => OpenPluginStorage(manifest, entry, hash, binding), context,
                expectedArchiveSha256: version.Manifest.PackageKey);
            lock (gate)
            {
                token.ThrowIfCancellationRequested();
                if (handled.TransferUrl is { } updated)
                {
                    var name = binding.FileName ?? SanitizeFileName(Path.GetFileName(new Uri(updated).AbsolutePath));
                    if (MatchingDownloadLinkFilter(state.DownloadLinkFilters, job.Host, updated, name) is { Allow: false })
                        throw new FormatException(I18n.Diagnostic("The new plugin address was excluded by a link filter.", "9c466fe08e94"));
                    if (!string.Equals(updated, binding.TransferUrl ?? job.Url, StringComparison.Ordinal))
                        job.ResumeTag = null;
                }
                if (handled.Labels is not null || handled.Headers is not null || handled.TransferUrl is not null)
                {
                    job.Plugin = binding with
                    {
                        Labels = handled.Labels ?? binding.Labels,
                        Headers = handled.Headers ?? binding.Headers,
                        TransferUrl = handled.TransferUrl ?? binding.TransferUrl
                    };
                }
                RecordExtensionHook(job, eventName, "succeeded", transfer.ProfileId);
                TaskEvent(job, "extension-" + eventName);
                RecordDecision(job, "extension-" + eventName,
                    $"Extension event with version {version.Manifest.Version} executed.", transfer.ProfileId);
            }
            return handled;
        }
        catch (ExtensionPackageChangedException)
        {
            lock (gate) RecordExtensionHook(job, eventName, "blocked", transfer.ProfileId, "plugin-package-changed");
            throw;
        }
        catch (OperationCanceledException)
        {
            lock (gate) RecordExtensionHook(job, eventName, token.IsCancellationRequested ? "cancelled" : "failed",
                transfer.ProfileId, token.IsCancellationRequested ? "plugin-cancelled" : "plugin-timeout");
            throw;
        }
        catch (Exception error) when (error is IOException or FormatException or JsonException or UnauthorizedAccessException or
            HttpRequestException or System.ComponentModel.Win32Exception)
        {
            var code = error switch
            {
                DomainBlockedException => "plugin-domain-filter",
                FileNotFoundException or DirectoryNotFoundException => "plugin-package-unavailable",
                UnauthorizedAccessException => "plugin-file-access",
                HttpRequestException => "plugin-request-failed",
                FormatException or JsonException => "plugin-input-invalid",
                _ => "plugin-execution-failed"
            };
            lock (gate) RecordExtensionHook(job, eventName, "failed", transfer.ProfileId, code);
            throw;
        }
    }
}
