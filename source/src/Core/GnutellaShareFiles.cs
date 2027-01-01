using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record GnutellaShare(string Id, string Path, string Name, long Size, string Sha1)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ShareOrigin? Approval {get;init;}
}
public sealed record GnutellaShareCheck(string Id, string Name, string Outcome, long ExpectedBytes, long? FileBytes,
    string ExpectedSha1, string? FileSha1, string? TigerRoot, DateTimeOffset CheckedAt);

internal sealed class GnutellaShareChangedException(string name, long bytes, string? sha1 = null)
    : IOException($"„{name}{I18n.Diagnostic("“ has been changed. Select file again for Gnutella.”", "aeba75a907f3")}")
{
    internal long Bytes { get; } = bytes;
    internal string? Sha1 { get; } = sha1;
}

internal sealed record OpenGnutellaShare(GnutellaShare File, uint Index, FileStream Stream, GnutellaThex HashTree) : IAsyncDisposable
{
    public ValueTask DisposeAsync() => Stream.DisposeAsync();
}

internal static class GnutellaShareFiles
{
    internal const int Maximum = 128;

    internal static async Task<GnutellaShare> Prepare(string selected, CancellationToken token)
    {
        string path = LocalShareFiles.ValidatePath(selected);
        await using var stream = LocalShareFiles.Open(path);
        string name = Engine.SanitizeFileName(Path.GetFileName(path));
        if (!Gnutella.ValidName(name) || Encoding.UTF8.GetByteCount(name) > 512)
            throw new FormatException(I18n.Diagnostic("The filename is invalid for a Gnutella share.", "a6ba39aecfbf"));
        string id = Guid.NewGuid().ToString("N");
        return new(id, path, name, stream.Length, Gnutella.EncodeSha1(await SHA1.HashDataAsync(stream, token)));
    }

    internal static async Task<OpenGnutellaShare> Open(GnutellaShare file, uint index, CancellationToken token)
    {
        var stream = LocalShareFiles.Open(file.Path, randomAccess: true);
        try
        {
            if (stream.Length != file.Size)
                throw new GnutellaShareChangedException(file.Name, stream.Length);
            using var sha1 = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
            var tree = await GnutellaThex.Build(stream, file.Size, token, sha1).ConfigureAwait(false);
            string actual = Gnutella.EncodeSha1(sha1.GetHashAndReset());
            if (actual != file.Sha1) throw new GnutellaShareChangedException(file.Name, stream.Length, actual);
            return new(file, index, stream, tree);
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }
}
