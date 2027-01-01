using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Jint;

namespace MultiTunnelDL.Core;

public sealed record GopeedResolvedFile(string Url, string? Name)
{
    public Dictionary<string, string>? Labels { get; init; }
    public long? Size { get; init; }
    public string? TransferIssue { get; init; }
    public string? RelativeFolder { get; init; }
    public string? FolderIssue { get; init; }
    public string? SelectionId { get; init; }
    public bool GeneratedLocally => GeneratedContent is not null;
    internal Dictionary<string, string>? DownloadHeaders { get; init; }
    internal byte[]? GeneratedContent { get; init; }
}

internal sealed record PluginFileResponse(string Url, string? Name, Dictionary<string, string>? Labels, long? Size, JsonElement Headers, string? Folder);
internal sealed record PluginResponse(PluginFileResponse[] Files, Dictionary<string, string>? Headers, bool Retry,
    string? TransferUrl = null, Dictionary<string, string>? Labels = null);

internal sealed record PluginScriptResult(GopeedResolvedFile[] Files, Dictionary<string, string>? Headers = null,
    bool Retry = false, string? RegistryId = null, string? ManifestHash = null, string? PackageKey = null,
    string? TransferUrl = null, Dictionary<string, string>? Labels = null)
{
    internal DateTimeOffset? ObservedAt { get; init; }
}

public static class GopeedResolver
{
    internal const int MaxScriptBytes = 1024 * 1024;
    private const int MaxBlobBytes = 65536;

    public static async Task SaveGeneratedFile(GopeedResolvedFile file, string target, CancellationToken token)
    {
        if (file.GeneratedContent is not { } data) throw new FormatException(I18n.Diagnostic("This preview does not contain a locally generated file.", "ee009a08fb11"));
        if (!Path.IsPathFullyQualified(target) || target.StartsWith(@"\\", StringComparison.Ordinal) ||
            target.StartsWith("//", StringComparison.Ordinal) ||
            new DriveInfo(Path.GetPathRoot(target)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new FormatException(I18n.Diagnostic("Select a destination on a local drive.", "73337e5862ff"));
        var temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(target))!, ".mtdl-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await File.WriteAllBytesAsync(temporary, data, token);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, target);
        }
        finally { File.Delete(temporary); }
    }

    public static Task<GopeedResolvedFile[]> Preview(string archive, string link, CancellationToken token = default) =>
        Preview(archive, link, null, token);

    internal static async Task<GopeedResolvedFile[]> Preview(string archive, string link,
        Func<Uri, HttpMethod, IReadOnlyDictionary<string, string>, CancellationToken, Task<GopeedFetchReply>>? fetch,
        CancellationToken token, Func<GopeedManifest, Dictionary<string, JsonElement>>? savedSettings = null,
        Func<GopeedManifest, string, string, PluginStorageSession?>? openStorage = null)
        => (await Execute(archive, link, fetch, token, savedSettings, openStorage)).Files;

    internal static async Task<PluginScriptResult> Execute(string archive, string link,
        Func<Uri, HttpMethod, IReadOnlyDictionary<string, string>, CancellationToken, Task<GopeedFetchReply>>? fetch,
        CancellationToken token, Func<GopeedManifest, Dictionary<string, JsonElement>>? savedSettings,
        Func<GopeedManifest, string, string, PluginStorageSession?>? openStorage,
        PluginTaskContext? task = null, bool requireInstalled = false, string? expectedArchiveSha256 = null)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var address) || link.Length > 16384 ||
            !Services.DownloadLink(link, "torrent") && !Services.DownloadLink(link, "http"))
            throw new FormatException(I18n.Diagnostic("Enter a valid download link.", "aa9f72c2a96a"));
        if (!Path.GetExtension(archive).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Select a ZIP with the built plugin script.", "0a3936777951"));
        using var stream = File.OpenRead(archive);
        if (stream.Length > 64 * 1024 * 1024) throw new IOException(I18n.Diagnostic("The plugin archive is too large.", "3b324e7998f6"));
        if (expectedArchiveSha256 is not null &&
            !string.Equals(await PackageSha256(stream, token), expectedArchiveSha256, StringComparison.OrdinalIgnoreCase))
            throw new ExtensionPackageChangedException();
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        if (zip.Entries.Count > 10000) throw new IOException(I18n.Diagnostic("The plugin archive contains too many entries.", "62d74f66935d"));
        var manifests = zip.Entries.Where(item => item.Name == "manifest.json" &&
            !item.FullName.Split('/').Any(part => part is "node_modules" or "dist" or ".git")).Take(2).ToArray();
        if (manifests.Length != 1) throw new FormatException(I18n.Diagnostic("For the execution, the ZIP needs exactly one plugin manifesto.", "5b1eaad55a84"));
        var entry = manifests[0];
        var prefix = entry.FullName[..^entry.Name.Length];
        using var metadata = entry.Open();
        var manifest = await GopeedManifest.ReadOne(metadata, name => zip.GetEntry(prefix + name) is not null, token);
        var script = manifest.Scripts.FirstOrDefault(item => item.Event == (task?.Event ?? "onResolve") &&
            (item.Urls.Any(pattern => GopeedManifest.Match(pattern, address)) ||
             task is not null && item.Labels.Any(task.Binding.Labels.ContainsKey)));
        if (task is not null && (manifest.Id != task.Binding.PluginId || manifest.Sha256 != task.Binding.ManifestHash))
            throw new FormatException(I18n.Diagnostic("The package of extensions confirmed for this contract has been modified.", "45cb52d84ebd"));
        if (task is not null && script is null) return new([]);
        if (script is null) throw new FormatException(I18n.Diagnostic("No onResolve event is registered for this address.", "cf1593959678"));
        var scriptEntries = zip.Entries.Where(item => item.FullName == prefix + script.Entry).Take(2).ToArray();
        if (scriptEntries.Length != 1) throw new FormatException(I18n.Diagnostic("The built JavaScript entry is missing or ambiguous.", "7d90ba6364ee"));
        using var input = scriptEntries[0].Open();
        var bytes = await Torrent.ReadBounded(input, MaxScriptBytes, token);
        var source = new UTF8Encoding(false, true).GetString(bytes);
        var digest = Convert.ToHexString(SHA256.HashData(bytes));
        // The audited Store bundle hardcodes hf-mirror.com even for huggingface.co links.
        var huggingFaceStoreBundle = manifest.Id == "zayn@gopeed-extention-huggingface" &&
            digest is "7E8F5D2E7DECB11040EB05716331692C58209B8C4AD06C37FA53D094762EF7A5" or
                "CD92AC239E5B175B0B3DDAA65F2DBB8E3CEA4382D8D4B79C102441FF31848532";
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(fetch is null ? 4 : 18));
        var defaults = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var setting in manifest.Settings)
            if (setting.DefaultValue is { } value && setting.Accepts(value))
                defaults.TryAdd(setting.Name, value);
        if (savedSettings is not null)
            foreach (var (name, value) in savedSettings(manifest)) defaults[name] = value;
        var storage = openStorage?.Invoke(manifest, script.Entry, digest);
        if ((task is not null || requireInstalled) && storage is null)
            throw new FormatException(I18n.Diagnostic("The script is not part of the imported extension package.", "c617e0a619f9"));
        bool githubDemo = manifest.Id == "vincent@gopeed-extension-demo" &&
            digest == "D412794B3572D4907B3805E0CCCE4D38098FB8A717C7554D71F5FBE64C60FA10";
        return (await Task.Run(() => Run(source, address, defaults, storage, huggingFaceStoreBundle, githubDemo, fetch, deadline.Token, task),
            deadline.Token)) with
        {
            RegistryId = manifest.Id, ManifestHash = manifest.Sha256, PackageKey = storage?.PackageKey,
            ObservedAt = DateTimeOffset.UtcNow
        };
    }

    internal static async Task<string> PackageSha256(Stream stream, CancellationToken token)
    {
        byte[] digest = await SHA256.HashDataAsync(stream, token);
        stream.Position = 0;
        return Convert.ToHexString(digest);
    }

    private static async Task<PluginScriptResult> Run(string source, Uri address, Dictionary<string, JsonElement> defaults,
        PluginStorageSession? storage, bool huggingFaceStoreBundle, bool githubDemo,
        Func<Uri, HttpMethod, IReadOnlyDictionary<string, string>, CancellationToken, Task<GopeedFetchReply>>? fetch,
        CancellationToken token, PluginTaskContext? task)
    {
        var js = new Jint.Engine(options =>
        {
            options.Strict = true;
            options.ExperimentalFeatures = ExperimentalFeature.TaskInterop;
            var limit = TimeSpan.FromSeconds(fetch is null ? 3 : 15);
            options.Constraints.PromiseTimeout = limit;
            options.LimitMemory(24_000_000).MaxStatements(100_000).LimitRecursion(64)
                .TimeoutInterval(limit).CancellationToken(token);
        });
        js.SetValue("inputUrl", address.OriginalString);
        js.SetValue("previewSettingDefaults", JsonSerializer.Serialize(defaults));
        js.SetValue("pluginStorageSeed", storage is null ? "{}" : JsonSerializer.Serialize(storage.Values));
        js.SetValue("pluginEvent", task?.Event ?? "onResolve");
        js.SetValue("pluginTaskSeed", JsonSerializer.Serialize(task is null ? null : new
        {
            task.Id, task.Status, task.Name, task.Size, task.Error, task.Binding.Labels, task.Binding.Headers,
            task.Binding.TransferUrl, task.Binding.SourceUrl
        }, Storage.Json));
        string? networkFailure = null;
        var blobs = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using var timers = CancellationTokenSource.CreateLinkedTokenSource(token);
        var timerToken = timers.Token;
        try
        {
            js.SetValue("__gopeedUrl", new Func<string, string, string>(ParseUrl));
            js.SetValue("__gopeedFormValue", new Func<string, bool, string>(FormValue));
            using (var reader = new StreamReader(typeof(GopeedResolver).Assembly.GetManifestResourceStream("GopeedUrl.js")!))
                js.Execute(reader.ReadToEnd());
            js.SetValue("__gopeedUtf8", new Func<string, string>(text =>
            {
                if (Encoding.UTF8.GetByteCount(text) > MaxBlobBytes) throw new FormatException(I18n.Diagnostic("Plugin text is too big.", "c58c8d90dad4"));
                return JsonSerializer.Serialize(Encoding.UTF8.GetBytes(text).Select(value => (int)value));
            }));
            js.SetValue("__gopeedText", new Func<string, bool, string>((json, fatal) =>
                (fatal ? new UTF8Encoding(false, true) : Encoding.UTF8).GetString(BlobBytes(json))));
            js.SetValue("__gopeedDelay", new Func<int, Task<bool>>(async milliseconds =>
            {
                await Task.Delay(Math.Clamp(milliseconds, 0, 1000), timerToken);
                return true;
            }));
            js.SetValue("__gopeedBlob", new Func<string, string>(json =>
            {
                byte[] data = BlobBytes(json);
                string url = "gblob://multitunneldl/" + Convert.ToHexStringLower(SHA256.HashData(data));
                if (blobs.ContainsKey(url)) return url;
                if (blobs.Count >= 8 || blobs.Values.Sum(item => item.Length) + data.Length > 4 * MaxBlobBytes)
                    throw new FormatException(I18n.Diagnostic("The plugin has generated too much data for local file preview.", "a46bba429e91"));
                blobs.Add(url, data);
                return url;
            }));
            using (var reader = new StreamReader(typeof(GopeedResolver).Assembly.GetManifestResourceStream("GopeedBlob.js")!))
                js.Execute(reader.ReadToEnd());
            if (fetch is not null)
            {
                int requests = 0;
                js.SetValue("__gopeedRead", new Func<string, string, string, string>((link, method, headers) =>
                {
                    try
                    {
                        if (++requests > 8) throw new FormatException(I18n.Diagnostic("The preview allows up to eight network queries.", "fa45ebbaf188"));
                        var target = huggingFaceStoreBundle ? HuggingFaceMetadataTarget(address, link) :
                            githubDemo && task is null ? GithubReleaseTarget(address, link) : GopeedFetch.Target(address, link);
                        var verb = method.ToUpperInvariant() switch
                        {
                            "GET" => HttpMethod.Get,
                            "HEAD" => HttpMethod.Head,
                            _ => throw new FormatException(I18n.Diagnostic("The preview allows GET and HEAD.", "3ffbe62456da"))
                        };
                        var reply = fetch(target, verb, GopeedFetch.RequestHeaders(headers), token).GetAwaiter().GetResult();
                        if (reply.Status >= 300)
                            networkFailure ??= $"The plugin request {target.IdnHost} Reports HTTP {reply.Status}.";
                        return JsonSerializer.Serialize(reply with { Binary = reply.Binary ?? Encoding.UTF8.GetBytes(reply.Body) });
                    }
                    catch (FormatException error)
                    {
                        networkFailure ??= error.Message;
                        return JsonSerializer.Serialize(new { Error = error.Message });
                    }
                    catch (Exception error) when (!token.IsCancellationRequested &&
                        error is IOException or HttpRequestException or OperationCanceledException)
                    {
                        const string message = "The retrieval via the selected app route failed.";
                        networkFailure ??= message;
                        return JsonSerializer.Serialize(new { Error = message });
                    }
                }));
                js.SetValue("__gopeedBase64", new Func<string, string>(encoded =>
                {
                    if (encoded.Length > 16384) throw new FormatException(I18n.Diagnostic("The plugin reading block is too large.", "6d0f4fc86173"));
                    return JsonSerializer.Serialize(Convert.FromBase64String(encoded).Select(value => (int)value));
                }));
                using var reader = new StreamReader(typeof(GopeedResolver).Assembly.GetManifestResourceStream("GopeedNetwork.js")!);
                js.Execute(reader.ReadToEnd());
            }
            js.Execute("""
                const handlers = Object.create(null);
                const [pluginStorage, readStorageChanges] = (() => {
                    const serialize = JSON.stringify;
                    const parse = JSON.parse;
                    const values = new Map(Object.entries(parse(pluginStorageSeed))
                        .map(([key, value]) => [key, serialize(value)]));
                    delete globalThis.pluginStorageSeed;
                    let changed = false;
                    return [Object.freeze({
                        get(key) {
                            const value = values.get(String(key));
                            return value === undefined ? undefined : parse(value);
                        },
                        set(key, value) {
                            key = String(key);
                            const json = serialize(value);
                            if (!key.length || key.length > 128 || /[\u0000-\u001f\u007f-\u009f]/.test(key) ||
                                json === undefined || json.length > 8192 || (values.size >= 128 && !values.has(key)))
                                throw new Error("Invalid plugin storage entry.");
                            if (values.get(key) !== json) {
                                values.set(key, json);
                                changed = true;
                            }
                        },
                        remove(key) { if (values.delete(String(key))) changed = true; }
                    }), () => changed ? serialize(Object.fromEntries(
                        Array.from(values, ([key, value]) => [key, parse(value)]))) : ""];
                })();
                const previewSettings = Object.assign(Object.create(null), JSON.parse(previewSettingDefaults));
                Object.defineProperty(previewSettings, "get", {
                    value: key => Object.hasOwn(previewSettings, key) && key !== "get" ? previewSettings[key] : undefined
                });
                const extension = Object.freeze({
                    events: Object.freeze({
                        onResolve(handler) { handlers.onResolve = handler; },
                        onStart(handler) { handlers.onStart = handler; },
                        onDone(handler) { handlers.onDone = handler; },
                        onError(handler) { handlers.onError = handler; }
                    }),
                    logger: Object.freeze({ debug() {}, info() {}, warn() {}, error() {} }),
                    runtime: Object.freeze({ blob: pluginBlobRuntime }),
                    settings: Object.freeze(previewSettings),
                    storage: pluginStorage
                });
                const gopeed = extension;
                """);
            js.Execute(source);
            var json = (await js.EvaluateAsync("""
                (async () => {
                    const handler = handlers[pluginEvent];
                    if (typeof handler !== "function") throw Error("Missing event handler");
                    const info = JSON.parse(pluginTaskSeed);
                    function labels(values) {
                        const entries = Object.entries(values ?? {});
                        if (entries.length > 32 || entries.some(([key, value]) =>
                            !key.length || key.length > 128 || typeof value !== "string" || value.length > 256 ||
                            /[\u0000-\u001f\u007f-\u009f]/.test(key) || /[\u0000-\u001f\u007f-\u009f]/.test(value)))
                            throw Error("Invalid plugin task labels.");
                        return Object.fromEntries(entries);
                    }
                    if (info) {
                        let retry = false;
                        const requestUrl = info.transferUrl ?? inputUrl;
                        const req = { url: requestUrl, rawUrl: info.sourceUrl ?? inputUrl,
                            labels: Object.assign(Object.create(null), info.labels ?? {}),
                            extra: { header: Object.assign(Object.create(null), info.headers ?? {}) },
                            async setUrl(value) { this.url = String(value); },
                            async setHeaders(values) {
                                this.extra.header = Object.assign(Object.create(null),
                                    globalThis.Headers && values instanceof Headers ? values.values : values ?? {});
                            },
                            async putLabel(key, value) { this.labels[String(key)] = String(value); }
                        };
                        const res = { name: info.name, size: info.size, files: [{ name: info.name, size: info.size }] };
                        await handler({ task: {
                            id: info.id, status: info.status, meta: { req, res },
                            async continue() { if (pluginEvent === "onError") retry = true; }
                        }, error: info.error ? new Error(info.error) : null });
                        if (pluginEvent === "onDone" && req.url !== requestUrl)
                            throw Error("The URL of a completed download cannot be changed.");
                        return JSON.stringify({ Files: [], Retry: retry,
                            TransferUrl: req.url === requestUrl ? null : String(req.url).slice(0, 16385),
                            Labels: labels(req.labels),
                            Headers: pluginEvent === "onDone" ? null : (req.extra?.header ?? {}) });
                    }
                    const ctx = { req: { url: inputUrl, rawUrl: inputUrl, headers: {} }, res: null };
                    await handler(ctx);
                    if (!Array.isArray(ctx.res?.files)) throw Error("No file list returned");
                    return JSON.stringify({ Files: ctx.res.files.slice(0, 100).map(file => {
                        const header = file?.req?.extra?.header ?? file?.req?.headers;
                        const headers = !header ? {} : typeof header === "object" && !Array.isArray(header)
                            ? Object.fromEntries(Object.entries(header).slice(0, 25)
                                .filter(([, value]) => value !== null && value !== undefined && value !== "")
                                .map(([key, value]) => [key.slice(0, 65), typeof value === "string" ? value.slice(0, 2049) : null]))
                            : null;
                        return {
                        Url: String(file?.req?.url ?? "").slice(0, 16385),
                        Name: typeof file?.name === "string" ? file.name.slice(0, 240) : null,
                        Folder: typeof file?.path === "string" ? file.path.slice(0, 513) : null,
                        Size: Number.isSafeInteger(file?.size) && file.size > 0 ? file.size : null,
                        Headers: headers,
                        Labels: Object.fromEntries(Object.entries(file?.req?.labels ?? {}).slice(0, 32)
                            .filter(([key, value]) => key.length <= 128 && typeof value === "string" && value.length <= 256))
                        };
                    }) });
                })()
                """, cancellationToken: token)).AsString();
            var response = JsonSerializer.Deserialize<PluginResponse>(json) ?? throw new FormatException(I18n.Diagnostic("Invalid plugin response.", "66f5dbcd4f7c"));
            var files = response.Files.Select(file => blobs.TryGetValue(file.Url, out var content)
                ? new GopeedResolvedFile(file.Url, Engine.SanitizeFileName(file.Name ?? "plugin.bin"))
                    { Size = content.Length, GeneratedContent = content, Labels = file.Labels }
                : ResolvedFile(file)).ToArray();
            if (task is null && files.Length == 0 && networkFailure is not null) throw new FormatException(networkFailure);
            if (files.Any(file => file.Url.Length > 16384 ||
                !file.GeneratedLocally && !Services.DownloadLink(file.Url, "http") && !Services.DownloadLink(file.Url, "torrent")))
                throw new FormatException(I18n.Diagnostic("The script provided an invalid download address.", "3c9ba48800d0"));
            var headers = response.Headers is null ? null : GopeedFetch.DownloadHeaders(JsonSerializer.Serialize(response.Headers));
            string? transferUrl = response.TransferUrl is null ? null : GopeedFetch.Target(address, response.TransferUrl).AbsoluteUri;
            if (storage is not null)
            {
                var changes = js.Evaluate("readStorageChanges()").AsString();
                token.ThrowIfCancellationRequested();
                if (changes.Length != 0) storage.Commit(changes);
            }
            return new(files, headers, response.Retry, TransferUrl: transferUrl, Labels: response.Labels);
        }
        catch (Exception error) when (error.GetType().Assembly == typeof(Jint.Engine).Assembly ||
            error.GetType().Assembly.GetName().Name == "Acornima")
        {
            token.ThrowIfCancellationRequested();
            throw new FormatException(networkFailure ?? I18n.Diagnostic("The plugin script could not be executed in the local preview.", "d34ef2881802"), error);
        }
        finally { await timers.CancelAsync(); }
    }

    private static byte[] BlobBytes(string json)
    {
        if (json.Length > 4 * MaxBlobBytes + 2) throw new FormatException(I18n.Diagnostic("Locally generated plugin file is too large.", "451a97df3bd5"));
        var bytes = JsonSerializer.Deserialize<int[]>(json) ?? throw new FormatException(I18n.Diagnostic("The plugin did not provide valid file data.", "ab109c8f06dc"));
        if (bytes.Length > MaxBlobBytes || bytes.Any(value => value is < 0 or > 255))
            throw new FormatException(I18n.Diagnostic("The plugin did not provide valid file data.", "ab109c8f06dc"));
        return Array.ConvertAll(bytes, value => (byte)value);
    }

    private static GopeedResolvedFile ResolvedFile(PluginFileResponse file)
    {
        var folder = RelativeFolder(file.Folder);
        var result = new GopeedResolvedFile(file.Url, file.Name)
        {
            Labels = file.Labels, Size = file.Size, RelativeFolder = folder,
            FolderIssue = string.IsNullOrEmpty(file.Folder) || folder is not null ? null : "Invalid relative extension folder."
        };
        try { return result with { DownloadHeaders = GopeedFetch.DownloadHeaders(file.Headers.GetRawText()) }; }
        catch (Exception error) when (error is FormatException or JsonException)
        {
            return result with { TransferIssue = "The extension requires invalid or blocked download headers." };
        }
    }

    private static string? RelativeFolder(string? suggestion)
    {
        if (string.IsNullOrEmpty(suggestion) || suggestion.Length > 512) return null;
        string[] parts = suggestion.Replace('\\', '/').Split('/');
        if (parts.Length > 8 || parts.Any(part => part.Length is 0 or > 100 || part.Trim() != part ||
            part.EndsWith('.') || part.IndexOfAny(['<', '>', ':', '"', '|', '?', '*']) >= 0 ||
            part.Any(char.IsControl) || Engine.SanitizeFileName(part) != part))
            return null;
        return string.Join('/', parts);
    }

    private static Uri GithubReleaseTarget(Uri origin, string reference)
    {
        var segments = origin.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (origin.Scheme == "https" && origin.IdnHost == "github.com" && origin.IsDefaultPort && origin.UserInfo.Length == 0 &&
            segments.Length >= 3 && segments[2] == "releases" &&
            Uri.TryCreate(reference, UriKind.Absolute, out var api) && api.Scheme == "https" && api.IdnHost == "api.github.com" &&
            api.IsDefaultPort && api.UserInfo.Length == 0 && api.Query.Length == 0 && api.Fragment.Length == 0 &&
            api.AbsolutePath.StartsWith($"/repos/{segments[0]}/{segments[1]}/releases/", StringComparison.Ordinal))
            return api;
        return GopeedFetch.Target(origin, reference);
    }

    private static Uri HuggingFaceMetadataTarget(Uri origin, string reference)
    {
        if (origin.Scheme == "https" && origin.IsDefaultPort && origin.UserInfo.Length == 0 &&
            origin.IdnHost is "huggingface.co" or "hf-mirror.com" or "alpha.hf-mirror.com" &&
            reference.Length <= 16384 && Uri.TryCreate(reference, UriKind.Absolute, out var mirror) &&
            mirror.Scheme == "https" && mirror.IdnHost == "hf-mirror.com" && mirror.IsDefaultPort &&
            mirror.UserInfo.Length == 0 && mirror.Query.Length == 0 && mirror.Fragment.Length == 0 &&
            (mirror.AbsolutePath.StartsWith("/api/models/", StringComparison.Ordinal) ||
             mirror.AbsolutePath.StartsWith("/api/datasets/", StringComparison.Ordinal)))
            return new UriBuilder(mirror) { Host = "huggingface.co" }.Uri;
        return GopeedFetch.Target(origin, reference);
    }

    private static string ParseUrl(string input, string fallback)
    {
        if (input.Length > 16384 || fallback.Length > 16384) return "null";
        Uri? url = null;
        var valid = fallback.Length == 0 ? Uri.TryCreate(input, UriKind.Absolute, out url) :
            Uri.TryCreate(fallback, UriKind.Absolute, out var basis) && Uri.TryCreate(basis, input, out url);
        if (!valid || url is null || url.Scheme is not ("http" or "https") || url.UserInfo.Length != 0) return "null";
        return JsonSerializer.Serialize(new
        {
            href = url.AbsoluteUri, hostname = url.IdnHost, host = url.Authority,
            protocol = url.Scheme + ":", pathname = url.AbsolutePath,
            port = url.IsDefaultPort ? "" : url.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            search = url.Query, hash = url.Fragment, origin = url.GetLeftPart(UriPartial.Authority),
            username = "", password = ""
        });
    }

    private static string FormValue(string value, bool encode)
    {
        if (value.Length > 16384) throw new FormatException(I18n.Diagnostic("The plugin search parameter is too long.", "e2446129eae8"));
        return encode ? System.Net.WebUtility.UrlEncode(value).Replace("!", "%21", StringComparison.Ordinal)
            .Replace("(", "%28", StringComparison.Ordinal).Replace(")", "%29", StringComparison.Ordinal)
            : System.Net.WebUtility.UrlDecode(value);
    }
}
