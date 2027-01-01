using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal sealed record LimeWireUploadPart(int Number, string ETag);
internal sealed record LimeWireUploadCheckpoint(string UploadId, long Length, string Sha256, long PartSize,
    LimeWireUploadPart[] Parts, DateTimeOffset? ExpiresAt, string? FinalFileId, DateTimeOffset? CommitStartedAt = null,
    DateTimeOffset? RetryAt = null)
{
    public string Mode { get; init; } = "multipart";
}

internal sealed record LimeWirePartsProgress(int Completed, int Total, long ResumedBytes, long ConfirmedBytes,
    DateTimeOffset? RetryAt = null);
internal sealed class LimeWireToolRejectedException(string tool) : IOException(
    $"LimeWire has {tool} Check key, memory limit and file status.");
internal sealed class LimeWireCommitUnknownException(Exception? cause = null) : IOException(
    "LimeWire did not clearly confirm the file after uploading it.", cause);
internal sealed class LimeWireRemoteException(int status, DateTimeOffset? retryAt, bool signed) : IOException(
    signed ? $"The LimeWire file storage reports HTTP {status}." : $"LimeWire is reporting HTTP {status}.")
{
    public int Status { get; } = status;
    public DateTimeOffset? RetryAt { get; } = retryAt;
    public bool SignedRequest { get; } = signed;
}

internal sealed partial class LimeWireClient
{
    private const int MaximumParts = 10000;
    private static readonly string[] UploadIdFields = ["upload_id", "uploadId", "upload_token", "uploadToken", "id"];
    private static readonly string[] PartNumberFields = ["part_number", "partNumber", "number"];
    private static readonly string[] EtagFields = ["etag", "e_tag", "eTag", "ETag"];

    private sealed record MultipartSchema(string UrlNumbers, bool OneNumber, string CommitParts, string Number, string ETag);

    private bool SupportsMultipart() => MultipartDescription() is not null;

    private MultipartSchema? MultipartDescription()
    {
        if (!tools.TryGetValue("files_upload_part_urls", out var urls) || !tools.TryGetValue("files_upload_commit", out var commit))
            return null;
        var urlArgs = Get(urls, "properties");
        var commitArgs = Get(commit, "properties");
        if (Field(urlArgs, UploadIdFields, "string") is null || Field(commitArgs, UploadIdFields, "string") is null) return null;
        var listField = Field(urlArgs, ["part_numbers", "partNumbers", "parts"], "array");
        var numberField = listField ?? Field(urlArgs, PartNumberFields, "integer");
        if (numberField is null) return null;
        var partsField = Field(commitArgs, ["parts", "uploaded_parts", "completedParts", "completed_parts"], "array");
        if (partsField is null) return null;
        var detail = Get(Get(Get(commitArgs, partsField), "items"), "properties");
        var part = Field(detail, PartNumberFields, "integer");
        var etag = Field(detail, EtagFields, "string");
        return part is not null && etag is not null ? new(numberField, listField is null, partsField, part, etag) : null;

        static string? Field(JsonElement properties, string[] names, string type) =>
            names.FirstOrDefault(name => Read(Get(properties, name), "type") == type);
    }

    private static bool IsMultipart(JsonElement upload) =>
        Get(upload, "multipart", "isMultipart").ValueKind == JsonValueKind.True ||
        Read(upload, "mode", "type", "strategy")?.Equals("multipart", StringComparison.OrdinalIgnoreCase) == true ||
        IntegerField(upload, "part_size", "partSize", "part_size_bytes", "partSizeBytes") > 0 &&
            Read(upload, "upload_url", "uploadUrl", "presigned_url", "url") is null;

    private async Task<string> UploadParts(FileStream file, (string[] Keys, object Value)[] metadata,
        LimeWireUploadCheckpoint checkpoint, CancellationToken token, Action<string, long, long>? progress,
        Action<LimeWireUploadCheckpoint>? save, Action<LimeWirePartsProgress>? partsProgress)
    {
        var schema = MultipartDescription() ?? throw new IOException(I18n.Diagnostic("LimeWire does not report a supported partial upload scheme.", "f8a7af46292c"));
        long length = file.Length;
        if (checkpoint.Length != length || checkpoint.PartSize < 1 || checkpoint.UploadId.Length is < 1 or > 512 ||
            checkpoint.UploadId.Any(char.IsControl))
            throw new IOException(I18n.Diagnostic("LimeWire reports invalid data for the partial upload.", "bb6562bef7fc"));
        long total = 1 + (length - 1) / checkpoint.PartSize;
        if (total > MaximumParts || checkpoint.Parts.Length > total)
            throw new IOException(I18n.Diagnostic("LimeWire reports too many file sections.", "f822761b7240"));
        var parts = checkpoint.Parts.ToList();
        for (int index = 0; index < parts.Count; index++)
            if (parts[index].Number != index + 1 || !ValidETag(parts[index].ETag))
                throw new IOException(I18n.Diagnostic("The resumable LimeWire upload contains invalid partial documents.", "6887aaf592a6"));

        long resumed = parts.Count == total ? length : parts.Count * checkpoint.PartSize;
        partsProgress?.Invoke(new(parts.Count, (int)total, resumed, resumed, checkpoint.RetryAt));
        save?.Invoke(checkpoint);
        for (int number = parts.Count + 1; number <= total; number++)
        {
            token.ThrowIfCancellationRequested();
            long offset = (number - 1L) * checkpoint.PartSize;
            long size = Math.Min(length - offset, checkpoint.PartSize);
            if (checkpoint.ExpiresAt <= DateTimeOffset.UtcNow)
                throw new IOException(I18n.Diagnostic("The LimeWire upload session has expired and a new upload is required.", "e726a6984c73"));
            if (checkpoint.RetryAt > DateTimeOffset.UtcNow)
                throw new LimeWireRemoteException(429, checkpoint.RetryAt, signed: false);
            var etag = await SendMultipartPart(file, schema, checkpoint.UploadId, number, offset, size, length, token, progress,
                retryAt =>
                {
                    checkpoint = checkpoint with { Parts = [.. parts], RetryAt = retryAt };
                    save?.Invoke(checkpoint);
                    partsProgress?.Invoke(new(parts.Count, (int)total, resumed, offset, retryAt));
                });
            parts.Add(new(number, etag));
            checkpoint = checkpoint with { Parts = [.. parts], RetryAt = null };
            save?.Invoke(checkpoint);
            partsProgress?.Invoke(new(parts.Count, (int)total, resumed, offset + size));
        }

        progress?.Invoke("confirming-upload", length, length);
        var proofs = parts.Select(part => new Dictionary<string, object>(StringComparer.Ordinal)
            { [schema.Number] = part.Number, [schema.ETag] = part.ETag }).ToArray();
        bool started = false;
        try
        {
            var final = await Call("files_upload_commit", [(UploadIdFields, checkpoint.UploadId),
                ([schema.CommitParts], proofs), ..metadata], token, beforeSend: () =>
                {
                    checkpoint = checkpoint with { Parts = [.. parts], CommitStartedAt = DateTimeOffset.UtcNow, RetryAt = null };
                    save?.Invoke(checkpoint);
                    started = true;
                });
            var id = Read(final, "file_id", "fileId", "id");
            if (!ValidCloudId(id)) throw new LimeWireCommitUnknownException();
            save?.Invoke(checkpoint with { FinalFileId = id });
            return id!;
        }
        catch (LimeWireToolRejectedException) when (started)
        {
            save?.Invoke(checkpoint with { CommitStartedAt = null });
            throw;
        }
        catch (Exception error) when (started && (error is IOException or HttpRequestException or JsonException or OperationCanceledException or
            UnauthorizedAccessException or System.ComponentModel.Win32Exception))
        {
            if (error is LimeWireCommitUnknownException) throw;
            throw new LimeWireCommitUnknownException(error);
        }
    }

    private async Task<string> SendMultipartPart(FileStream file, MultipartSchema schema, string uploadId, int number,
        long offset, long size, long length, CancellationToken token, Action<string, long, long>? progress,
        Action<DateTimeOffset> recordRetry)
    {
        const int maximumAttempts = 3;
        for (int attempt = 1; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                progress?.Invoke("requesting-upload-part", offset, length);
                var reply = await Call("files_upload_part_urls", [(UploadIdFields, uploadId),
                    ([schema.UrlNumbers], schema.OneNumber ? number : new[] { number })], token);
                var destination = ReadSignedPart(reply, number);
                file.Position = offset;
                string? etag = await SendSignedBytes(file, destination, size, token,
                    sent => progress?.Invoke("sending-upload-part", offset + sent, length));
                return ValidETag(etag) ? etag! :
                    throw new IOException(I18n.Diagnostic("The storage of a LimeWire section was confirmed without ETag.", "bbdb165b8bef"));
            }
            catch (LimeWireRemoteException error) when (!token.IsCancellationRequested &&
                (error.Status is 408 or 429 or 500 or 502 or 503 or 504 || error.SignedRequest && error.Status is (401 or 403)))
            {
                var retryAt = error.RetryAt ?? DateTimeOffset.UtcNow.AddSeconds(error.Status == 429 ? 60 : attempt);
                recordRetry(retryAt);
                var wait = retryAt - DateTimeOffset.UtcNow;
                if (attempt == maximumAttempts || wait > TimeSpan.FromSeconds(15))
                    throw new LimeWireRemoteException(error.Status, retryAt, error.SignedRequest);
                progress?.Invoke("waiting-upload-part", offset, length);
                if (wait > TimeSpan.Zero) await Task.Delay(wait, token);
            }
        }
    }

    private static JsonElement ReadSignedPart(JsonElement reply, int number)
    {
        var parts = reply.ValueKind == JsonValueKind.Array ? reply : Get(reply, "parts", "urls", "upload_urls", "part_urls", "partUrls");
        JsonElement selected = parts.ValueKind switch
        {
            JsonValueKind.Array when parts.GetArrayLength() == 1 => parts[0],
            JsonValueKind.Object => Get(parts, number.ToString(CultureInfo.InvariantCulture)),
            JsonValueKind.Undefined => reply,
            _ => default
        };
        if (selected.ValueKind == JsonValueKind.String)
            return JsonSerializer.SerializeToElement(new { url = selected.GetString() });
        if (selected.ValueKind != JsonValueKind.Object ||
            IntegerField(selected, PartNumberFields) is { } actual && actual != number)
            throw new IOException(I18n.Diagnostic("LimeWire does not report a unique address for the file section.", "1959a19bcc23"));
        return selected;
    }

    internal static bool ValidCloudId(string? value) => value is { Length: > 0 and <= 256 } && !value.Any(char.IsControl);

    private static bool ValidETag(string? value) => value is { Length: > 0 and <= 256 } && !value.Any(char.IsControl);

    private static long? IntegerField(JsonElement parent, params string[] keys)
    {
        var value = Get(parent, keys);
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number)) return number;
        return long.TryParse(value.ValueKind == JsonValueKind.String ? value.GetString() : null,
            NumberStyles.None, CultureInfo.InvariantCulture, out number) ? number : null;
    }

    internal static DateTimeOffset? ReadExpiry(JsonElement reply, DateTimeOffset? observedAt = null)
    {
        var expiry = Get(reply, "expires_at", "expiresAt", "expiry");
        if (expiry.ValueKind == JsonValueKind.Number && expiry.TryGetInt64(out var seconds) &&
            seconds is > 0 and <= 253402300799)
            return DateTimeOffset.FromUnixTimeSeconds(seconds);
        if (expiry.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(expiry.GetString(), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var date)) return date;
        long? ttl = IntegerField(reply, "expires_in", "expiresIn", "expires_in_seconds", "ttl_seconds");
        return ttl is >= 0 and <= 2592000 ? (observedAt ?? DateTimeOffset.UtcNow).AddSeconds(ttl.Value) : null;
    }

    internal async Task VerifyCloudBytes(string id, long expectedSize, string sha256, CancellationToken token)
    {
        if (!ValidCloudId(id) || expectedSize <= 0 || sha256 is not { Length: 64 } || !sha256.All(char.IsAsciiHexDigit))
            throw new FormatException(I18n.Diagnostic("A confirmable LimeWire file is required.", "db5a5d976b15"));
        var download = await Download(id, token);
        var address = SecureUrl(Read(download, "download_url", "downloadUrl", "presigned_url", "presignedUrl", "url", "link"));
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Options.Set(Transport.NoRedirect, true);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode != HttpStatusCode.OK) throw RemoteError(response, signed: true);
        if (response.Content.Headers.ContentLength is long size && size != expectedSize) throw DifferentCloudFile();
        await using var input = await response.Content.ReadAsStreamAsync(token);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long remaining = expectedSize;
        var buffer = new byte[128 * 1024];
        while (remaining > 0)
        {
            int count = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), token);
            if (count == 0) throw DifferentCloudFile();
            hash.AppendData(buffer, 0, count);
            remaining -= count;
        }
        if (await input.ReadAsync(buffer.AsMemory(0, 1), token) != 0 ||
            !string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), sha256, StringComparison.OrdinalIgnoreCase))
            throw DifferentCloudFile();
    }

    private static IOException DifferentCloudFile() =>
        new("The chosen LimeWire cloud file does not fit the size and SHA-256 of the upload intermediate.");

    private static async Task<string> FileHash(FileStream file, CancellationToken token)
    {
        file.Position = 0;
        string result = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, token));
        file.Position = 0;
        return result;
    }
}
