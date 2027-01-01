using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal sealed partial class LimeWireClient(HttpClient http, string key)
{
    public static readonly Uri Endpoint = new("https://mcp.limewire.com/mcp");
    private const int SmallFileBytes = 8 * 1024 * 1024;
    private const int MaxReplyBytes = 2 * 1024 * 1024;
    private readonly Dictionary<string, JsonElement> tools = new(StringComparer.Ordinal);
    private string version = "2025-06-18";
    private string? session;
    private int requestId;

    public async Task Initialize(CancellationToken token)
    {
        var initialized = await Rpc("initialize", new { protocolVersion = version, capabilities = new { },
            clientInfo = new { name = "MultiTunnelDL", version = typeof(LimeWireClient).Assembly.GetName().Version?.ToString(3) ?? "0.8.35" } }, token);
        if (Read(initialized, "protocolVersion") is string negotiated && negotiated is "2024-11-05" or "2025-03-26" or "2025-06-18" or "2025-11-25")
            version = negotiated;
        else throw new IOException(I18n.Diagnostic("LimeWire has reported an unknown MCP protocol version.", "a59b9a03d875"));
        await Rpc("notifications/initialized", null, token, notification: true);
        string? cursor = null;
        for (var page = 0; page < 8; page++)
        {
            var result = await Rpc("tools/list", cursor is null ? new { } : new { cursor }, token);
            foreach (var tool in Array(result, "tools"))
                if (Read(tool, "name") is string name) tools[name] = Get(tool, "inputSchema");
            cursor = Read(result, "nextCursor");
            if (string.IsNullOrWhiteSpace(cursor)) return;
        }
        throw new IOException(I18n.Diagnostic("LimeWire delivered too many MCP tool pages.", "3bcd43542a15"));
    }

    public Task<JsonElement> List(string? cursor, CancellationToken token) => Call("files_list",
        cursor is null ? [] : [(new[] { "cursor", "page_token", "pageToken" }, cursor)], token);

    public Task<JsonElement> Share(string id, CancellationToken token) => Call("files_share",
        [(new[] { "file_id", "fileId", "id" }, id), (new[] { "expires_in", "expiresIn", "ttl_seconds", "expires_in_seconds" }, 86400)], token);

    public Task<JsonElement> Delete(string id, CancellationToken token) =>
        Call("files_delete", [(new[] { "file_id", "fileId", "id" }, id)], token);

    public Task<JsonElement> Download(string id, CancellationToken token) =>
        Call("files_download", [(new[] { "file_id", "fileId", "id" }, id)], token);

    public async Task<string> Upload(string path, CancellationToken token, Action<string, long, long>? progress = null,
        LimeWireUploadCheckpoint? checkpoint = null, Action<LimeWireUploadCheckpoint>? saveCheckpoint = null,
        Action<LimeWirePartsProgress>? partsProgress = null, bool resumeOnly = false)
    {
        await using var file = LocalShareFiles.Open(path);
        return await Upload(file, Path.GetFileName(path), token, progress, checkpoint, saveCheckpoint, partsProgress, resumeOnly);
    }

    internal async Task<string> Upload(FileStream file, string fileName, CancellationToken token, Action<string, long, long>? progress = null,
        LimeWireUploadCheckpoint? checkpoint = null, Action<LimeWireUploadCheckpoint>? saveCheckpoint = null,
        Action<LimeWirePartsProgress>? partsProgress = null, bool resumeOnly = false, string? reviewedSha256 = null)
    {
        long length = file.Length;
        if (length == 0) throw new IOException(I18n.Diagnostic("Select a file with content.", "7a68b17de1ac"));
        const string media = "application/octet-stream";
        var metadata = new (string[] Keys, object Value)[]
        {
            (["filename", "file_name", "fileName", "name"], fileName),
            (["size_bytes", "sizeBytes", "filesize", "file_size", "size", "content_length", "contentLength", "length"], file.Length),
            (["content_type", "contentType", "mime_type", "mimeType", "mime"], media)
        };
        var base64Field = Base64Field();
        string? currentHash = reviewedSha256;
        if (checkpoint is not null)
        {
            progress?.Invoke("checking-resume", 0, length);
            currentHash ??= await FileHash(file, token);
            if (checkpoint.CommitStartedAt is not null && checkpoint.FinalFileId is null)
                throw new LimeWireCommitUnknownException();
            if (checkpoint.Length == length && string.Equals(checkpoint.Sha256, currentHash, StringComparison.OrdinalIgnoreCase))
            {
                if (checkpoint.FinalFileId is { } ready && ValidCloudId(ready))
                {
                    int confirmedParts = checkpoint.Mode == "multipart" ? checkpoint.Parts.Length : 1;
                    partsProgress?.Invoke(new(confirmedParts, confirmedParts, length, length));
                    progress?.Invoke("confirmed-upload", length, length);
                    return ready;
                }
                if (checkpoint.ExpiresAt > DateTimeOffset.UtcNow || checkpoint.ExpiresAt is null)
                {
                    if (checkpoint.Mode == "signed") return await CommitSigned(checkpoint);
                    if (checkpoint.Mode == "multipart")
                    {
                        var completed = await UploadParts(file, metadata, checkpoint, token, progress, saveCheckpoint, partsProgress);
                        progress?.Invoke("confirmed-upload", length, length);
                        return completed;
                    }
                }
            }
        }
        if (resumeOnly) throw new LimeWireResumeChangedException();
        if (file.Length <= SmallFileBytes && base64Field is not null)
        {
            var bytes = new byte[length];
            await file.ReadExactlyAsync(bytes, token);
            progress?.Invoke("sending-inline", 0, length);
            var inline = new LimeWireUploadCheckpoint("", length, Convert.ToHexStringLower(SHA256.HashData(bytes)), length, [], null, null)
                { Mode = "inline" };
            return await SendAndConfirm("files_upload", [..metadata, (new[] { base64Field }, Convert.ToBase64String(bytes)),
                (new[] { "encoding", "content_encoding", "contentEncoding" }, "base64")], inline);
        }
        else
        {
            if (!tools.ContainsKey("files_upload_url") || !tools.ContainsKey("files_upload_commit"))
                throw new IOException(I18n.Diagnostic("LimeWire does not report a single signed upload for this file.", "fba326911678"));
            progress?.Invoke("requesting-upload", 0, length);
            var requestFields = new List<(string[] Keys, object Value)>(metadata);
            var uploadSchema = Get(tools["files_upload_url"], "properties");
            if (length >= 16 * 1024 * 1024 && SupportsMultipart())
            {
                var field = new[] { "multipart", "use_multipart", "useMultipart" }
                    .FirstOrDefault(name => Read(Get(uploadSchema, name), "type") == "boolean");
                if (field is not null) requestFields.Add(([field], true));
            }
            var upload = await Call("files_upload_url", requestFields.ToArray(), token);
            var id = Read(upload, "upload_id", "uploadId", "upload_token", "uploadToken", "id", "file_id", "fileId") ??
                throw new IOException(I18n.Diagnostic("LimeWire does not report an upload ID.", "9df6891417ad"));
            if (IsMultipart(upload))
            {
                long? partSize = IntegerField(upload, "part_size", "partSize", "part_size_bytes", "partSizeBytes");
                if (partSize is not long size || size < 1 || !SupportsMultipart())
                    throw new IOException(I18n.Diagnostic("LimeWire reports a partial upload with an unsupported schema.", "06f4e5d0e9a6"));
                progress?.Invoke("checking-resume", 0, length);
                string sha256 = currentHash ?? await FileHash(file, token);
                var details = new LimeWireUploadCheckpoint(id, length, sha256, size, [], ReadExpiry(upload), null);
                string completed = await UploadParts(file, metadata, details, token, progress, saveCheckpoint, partsProgress);
                progress?.Invoke("confirmed-upload", length, length);
                return completed;
            }
            progress?.Invoke("checking-resume", 0, length);
            string digest = currentHash ?? await FileHash(file, token);
            progress?.Invoke("sending-bytes", 0, length);
            string? etag = await SendSignedBytes(file, upload, length, token, bytes => progress?.Invoke("sending-bytes", bytes, length));
            var signed = new LimeWireUploadCheckpoint(id, length, digest, length, [new(1, etag ?? "")], ReadExpiry(upload), null)
                { Mode = "signed" };
            saveCheckpoint?.Invoke(signed);
            return await CommitSigned(signed);
        }

        async Task<string> CommitSigned(LimeWireUploadCheckpoint signed)
        {
            if (signed.UploadId.Length is < 1 or > 512 || signed.UploadId.Any(char.IsControl) || signed.Parts is not [{ Number: 1 } proof] ||
                proof.ETag is not { Length: <= 256 } || proof.ETag.Any(char.IsControl))
                throw new IOException(I18n.Diagnostic("The LimeWire interface does not contain a suitable proof for the signed upload.", "71e082f3d480"));
            progress?.Invoke("confirming-upload", length, length);
            partsProgress?.Invoke(new(1, 1, checkpoint == signed ? length : 0, length));
            return await SendAndConfirm("files_upload_commit", [(new[] { "upload_id", "uploadId", "id", "file_id", "fileId" }, signed.UploadId),
                (new[] { "etag", "e_tag", "eTag" }, proof.ETag), ..metadata], signed);
        }

        async Task<string> SendAndConfirm(string tool, (string[] Keys, object Value)[] values, LimeWireUploadCheckpoint candidate)
        {
            bool started = false;
            try
            {
                var result = await Call(tool, values, token, beforeSend: () =>
                {
                    candidate = candidate with { CommitStartedAt = DateTimeOffset.UtcNow };
                    saveCheckpoint?.Invoke(candidate);
                    started = true;
                });
                var fileId = Read(result, "file_id", "fileId", "id");
                if (!ValidCloudId(fileId)) throw new LimeWireCommitUnknownException();
                saveCheckpoint?.Invoke(candidate with { FinalFileId = fileId });
                progress?.Invoke("confirmed-upload", length, length);
                return fileId!;
            }
            catch (LimeWireToolRejectedException) when (started)
            {
                saveCheckpoint?.Invoke(candidate with { CommitStartedAt = null });
                throw;
            }
            catch (Exception error) when (started && (error is IOException or HttpRequestException or JsonException or OperationCanceledException or
                UnauthorizedAccessException or System.ComponentModel.Win32Exception))
            {
                if (error is LimeWireCommitUnknownException) throw;
                throw new LimeWireCommitUnknownException(error);
            }
        }
    }

    private async Task<string?> SendSignedBytes(Stream file, JsonElement upload, long length, CancellationToken token, Action<long> progress)
    {
        const string media = "application/octet-stream";
        var url = SecureUrl(Read(upload, "upload_url", "uploadUrl", "presigned_url", "presignedUrl", "signed_url", "signedUrl", "url"));
        var method = Read(upload, "method", "http_method");
        if (method is not null && !method.Equals("PUT", StringComparison.OrdinalIgnoreCase))
            throw new IOException(I18n.Diagnostic("LimeWire expects a different upload method.", "7cb6719152d4"));
        using var request = new HttpRequestMessage(HttpMethod.Put, url)
        {
            Content = new UploadContent(file, length, progress)
        };
        request.Options.Set(Transport.NoRedirect, true);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(media);
        request.Content.Headers.ContentLength = length;
        var headers = Get(upload, "headers", "upload_headers", "required_headers");
        if (headers.ValueKind == JsonValueKind.Object)
        {
            foreach (var header in headers.EnumerateObject())
            {
                if (header.Value.ValueKind != JsonValueKind.String || header.Value.GetString() is not string value || value.Any(char.IsControl))
                    throw new IOException(I18n.Diagnostic("LimeWire reports an invalid upload header.", "0272dd10412c"));
                if (header.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                    request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(value);
                else if (header.Name.StartsWith("x-amz-", StringComparison.OrdinalIgnoreCase) ||
                    header.Name.StartsWith("x-goog-", StringComparison.OrdinalIgnoreCase) ||
                    header.Name.StartsWith("x-ms-", StringComparison.OrdinalIgnoreCase))
                    request.Headers.Add(header.Name, value);
                else if (!header.Name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) ||
                    value != length.ToString(CultureInfo.InvariantCulture))
                    throw new IOException(I18n.Diagnostic("LimeWire reports an unexpected upload header.", "87bb7121a100"));
            }
        }
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode) throw RemoteError(response, signed: true);
        return response.Headers.ETag is { IsWeak: false } checksum ? checksum.Tag : null;
    }

    private sealed class UploadContent(Stream source, long length, Action<long> progress) : HttpContent
    {
        private int started;
        protected override bool TryComputeLength(out long size)
        {
            size = length;
            return true;
        }
        protected override Task SerializeToStreamAsync(Stream destination, TransportContext? context) =>
            SerializeToStreamAsync(destination, context, CancellationToken.None);
        protected override async Task SerializeToStreamAsync(Stream destination, TransportContext? context, CancellationToken token)
        {
            if (Interlocked.Exchange(ref started, 1) != 0) throw new IOException(I18n.Diagnostic("The signed upload has already begun.", "305a2ad6b61d"));
            byte[] buffer = new byte[128 * 1024];
            long bytes = 0;
            while (bytes < length)
            {
                int read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, length - bytes)), token);
                if (read == 0) throw new EndOfStreamException(I18n.Diagnostic("The LimeWire file was shortened during the upload.", "b40e3cf2974b"));
                await destination.WriteAsync(buffer.AsMemory(0, read), token);
                bytes += read;
                progress(bytes);
            }
        }
    }

    private static readonly string[] Base64Fields = ["content_base64", "contentBase64", "data_base64", "dataBase64", "base64", "base64_content", "file_base64", "fileBase64"];

    private string? Base64Field()
    {
        if (!tools.TryGetValue("files_upload", out var schema)) return null;
        var properties = Get(schema, "properties");
        var field = Base64Fields.FirstOrDefault(candidate => Read(Get(properties, candidate), "type") == "string");
        if (field is not null) return field;
        foreach (var candidate in new[] { "content", "data" })
        {
            var property = Get(properties, candidate);
            if (Read(property, "type") == "string" && (Read(property, "contentEncoding") == "base64" ||
                Read(property, "description")?.Contains("base64", StringComparison.OrdinalIgnoreCase) == true))
                return candidate;
        }
        return null;
    }

    private async Task<JsonElement> Call(string name, (string[] Keys, object Value)[] fields, CancellationToken token,
        Action? beforeSend = null)
    {
        if (!tools.TryGetValue(name, out var schema)) throw new IOException($"{I18n.Diagnostic("LimeWire offers", "cbbee6a04813")} {name} {I18n.Diagnostic("Not for this account.", "ef826e2380c7")}");
        var properties = Get(schema, "properties");
        var arguments = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var (keys, value) in fields)
        {
            var field = keys.FirstOrDefault(key => Get(properties, key).ValueKind == JsonValueKind.Object);
            if (field is null) continue;
            var kind = Read(Get(properties, field), "type");
            if (value is string && kind is "integer" or "number" && long.TryParse((string)value, out var number))
                arguments[field] = number;
            else if (value is not string && kind == "string")
                arguments[field] = Convert.ToString(value, CultureInfo.InvariantCulture)!;
            else arguments[field] = value;
        }
        if (Array(schema, "required").Any(field => field.ValueKind == JsonValueKind.String && !arguments.ContainsKey(field.GetString()!)))
            throw new IOException($"{I18n.Diagnostic("LimeWire is demanding for", "44245b5c19a1")} {name} {I18n.Diagnostic("Parameters that this app version does not support.", "086d326f0d10")}");
        token.ThrowIfCancellationRequested();
        beforeSend?.Invoke();
        var response = await Rpc("tools/call", new { name, arguments }, token);
        if (Get(response, "isError").ValueKind == JsonValueKind.True)
            throw new LimeWireToolRejectedException(name);
        var structured = Get(response, "structuredContent");
        if (structured.ValueKind is JsonValueKind.Object or JsonValueKind.Array) return Unwrap(structured);
        foreach (var content in Array(response, "content"))
        {
            var message = Read(content, "text");
            if (string.IsNullOrEmpty(message)) continue;
            try { using var parsed = JsonDocument.Parse(message); return Unwrap(parsed.RootElement.Clone()); }
            catch (JsonException) { }
        }
        return response;
    }

    private async Task<JsonElement> Rpc(string method, object? parameters, CancellationToken token, bool notification = false)
    {
        var id = ++requestId;
        var payload = new Dictionary<string, object> { ["jsonrpc"] = "2.0", ["method"] = method };
        if (!notification) payload["id"] = id;
        if (parameters is not null) payload["params"] = parameters;
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        request.Options.Set(Transport.NoRedirect, true);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        request.Headers.Add("MCP-Protocol-Version", version);
        if (session is not null) request.Headers.Add("Mcp-Session-Id", session);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new IOException(I18n.Diagnostic("LimeWire does not accept the agent key, and create a valid key in the LimeWire account.", "b133d8e50015"));
        if (!response.IsSuccessStatusCode) throw RemoteError(response, signed: false);
        if (session is null && response.Headers.TryGetValues("Mcp-Session-Id", out var ids)) session = ids.FirstOrDefault();
        if (notification) return default;
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        JsonElement envelope;
        if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
            envelope = await ReadEvent(stream, id, token);
        else
        {
            using var json = JsonDocument.Parse(await Torrent.ReadBounded(stream, MaxReplyBytes, token));
            envelope = json.RootElement.Clone();
        }
        if (Get(envelope, "id").ToString() != id.ToString(CultureInfo.InvariantCulture) || Get(envelope, "error").ValueKind == JsonValueKind.Object)
            throw new IOException($"{I18n.Diagnostic("The LimeWire MCP call", "f248d66b0a82")} {method} {I18n.Diagnostic("failed.", "b69551577b36")}");
        return Get(envelope, "result");
    }

    private static LimeWireRemoteException RemoteError(HttpResponseMessage response, bool signed)
    {
        var wait = response.Headers.RetryAfter;
        DateTimeOffset? retryAt = wait?.Date;
        if (wait?.Delta is { } duration) retryAt = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(duration.TotalSeconds, 0, 86400));
        return new((int)response.StatusCode, retryAt, signed);
    }

    private static async Task<JsonElement> ReadEvent(Stream stream, int id, CancellationToken token)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var data = new StringBuilder();
        var bytes = 0;
        while (await reader.ReadLineAsync(token) is string line)
        {
            bytes += Encoding.UTF8.GetByteCount(line) + 1;
            if (bytes > MaxReplyBytes) throw new IOException(I18n.Diagnostic("The LimeWire response is too big.", "3280ce2fa4ab"));
            if (line.StartsWith("data:", StringComparison.Ordinal)) data.AppendLine(line[5..].TrimStart());
            if (line.Length != 0 || data.Length == 0) continue;
            using var json = JsonDocument.Parse(data.ToString());
            if (Get(json.RootElement, "id").ToString() == id.ToString(CultureInfo.InvariantCulture)) return json.RootElement.Clone();
            data.Clear();
        }
        throw new IOException(I18n.Diagnostic("LimeWire has terminated the response stream prematurely.", "737d2c9c8827"));
    }

    private static JsonElement Unwrap(JsonElement data)
    {
        var inner = Get(data, "data", "file");
        return inner.ValueKind is JsonValueKind.Object or JsonValueKind.Array ? inner : data;
    }

    internal static Uri SecureUrl(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var url) || url.Scheme != "https" || url.UserInfo.Length != 0 ||
            url.HostNameType != UriHostNameType.Dns || Services.Local(url) || Engine.IsOnion(url.IdnHost) ||
            !url.IdnHost.Contains('.') || url.IsDefaultPort == false)
            throw new IOException(I18n.Diagnostic("LimeWire does not report a public HTTPS file destination.", "0b4191a54169"));
        return url;
    }

    internal static JsonElement Get(JsonElement value, params string[] keys)
    {
        if (value.ValueKind == JsonValueKind.Object)
            foreach (var key in keys)
                if (value.TryGetProperty(key, out var item) && item.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)) return item;
        return default;
    }

    internal static string? Read(JsonElement value, params string[] keys) => Get(value, keys) is var item &&
        item.ValueKind == JsonValueKind.String ? item.GetString() : null;

    internal static IEnumerable<JsonElement> Array(JsonElement value, string name) => Get(value, name) is var item &&
        item.ValueKind == JsonValueKind.Array ? item.EnumerateArray().ToArray() : [];
}
