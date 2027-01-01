using System.Globalization;
using System.IO.Compression;
using System.Net.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

public sealed record NewsServer(string Host, int Port, string User, string Password, string RouteId);
public sealed record NewsServerView(string Host, int Port, string User, string RouteId, bool Configured);
public sealed record NewsFillView(NewsServerView Server, int Connections, bool Enabled, string Id = "");
public sealed record NewsFillSettings(NewsServer Server, int Connections, bool Enabled, string Id = "");
public sealed record NzbMetadataAcquisition(string Source, string Host, string RouteId, string? RouteName, DateTimeOffset At)
{
    public string? ResponseHost { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ReusedReview { get; init; }
    public DownloadTransportHop[] OpenedPath { get; init; } = [];
    internal NzbMetadataAcquisition Copy() => this with { OpenedPath = [.. OpenedPath] };
}
public sealed record UsenetNzbManifest(int Files, int Articles, long? DeclaredBytes, DateTimeOffset? OldestPost,
    DateTimeOffset? NewestPost, string? Category)
{
    public string? ContentSha256 { get; init; }
}

public sealed record UsenetPar2FileResult(string Name, string Outcome, long Bytes);

public sealed record UsenetPar2Report(DateTimeOffset StartedAt, DateTimeOffset FinishedAt, string Outcome,
    int DamagedFiles, int ParityVolumes, int VerifiedExistingFiles, int ReconstructedFiles, long ReplacementBytes,
    string? FailureCode, UsenetPar2FileResult[] Files);

internal static partial class Usenet
{
    private const int MaxLine = 65536;
    internal const int MaxNzb = 4 * 1024 * 1024;
    internal const string NzbSizeError = "The NCB file exceeds the supported size of 4 MiB.";

    internal static bool IsNzbName(string name) => name.EndsWith(".nzb", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".nzb.gz", StringComparison.OrdinalIgnoreCase);

    internal static string UncompressedName(string name) =>
        name.EndsWith(".nzb.gz", StringComparison.OrdinalIgnoreCase) ? name[..^3] : name;

    internal static async Task<byte[]> ReadNzbPayload(Stream source, CancellationToken token) =>
        await DecodeNzb(await Torrent.ReadBounded(source, MaxNzb, token, NzbSizeError), token);

    internal static async Task<byte[]> DecodeNzb(byte[] payload, CancellationToken token)
    {
        if (payload.Length > MaxNzb) throw new IOException(NzbSizeError);
        if (payload is not [0x1f, 0x8b, ..]) return payload;
        using var bytes = new MemoryStream(payload, writable: false);
        using var gzip = new GZipStream(bytes, CompressionMode.Decompress);
        try { return await Torrent.ReadBounded(gzip, MaxNzb, token, NzbSizeError); }
        catch (InvalidDataException error) { throw new FormatException(I18n.Diagnostic("The compressed NZB could not be read.", "2edbcf73614d"), error); }
    }

    internal sealed record NzbFile(string[] Articles, string? Name = null);

    internal static NzbFile[] Parse(byte[] data) => ParseNzb(data, summarize: false).Files;

    internal static UsenetNzbManifest Inspect(byte[] data) => ParseNzb(data, summarize: true).Manifest!;

    private static (NzbFile[] Files, UsenetNzbManifest? Manifest) ParseNzb(byte[] data, bool summarize)
    {
        using var input = new MemoryStream(data, writable: false);
        using var xml = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = MaxNzb
        });
        XElement? root;
        try { root = XDocument.Load(xml).Root; }
        catch (XmlException error) { throw new FormatException(I18n.Diagnostic("The NZB file does not contain a valid XML.", "c8f68d3bf100"), error); }
        if (root?.Name.LocalName != "nzb") throw new FormatException(I18n.Diagnostic("Invalid NZB file.", "ad04f23856d5"));
        var ns = root.Name.Namespace;
        var elements = root.Elements(ns + "file").ToArray();
        var files = elements.Select(file => (Name: SubjectName((string?)file.Attribute("subject")),
            Parts: (file.Element(ns + "segments")?.Elements(ns + "segment") ?? [])
            .Select(segment => (Number: (int?)segment.Attribute("number") ?? 0, Id: segment.Value.Trim().Trim('<', '>')))
            .OrderBy(item => item.Number).ToArray())).ToArray();
        if (files.Length == 0 || files.Any(file => file.Parts.Length == 0 || file.Parts.Where((item, index) =>
            item.Number != index + 1 || item.Id.Length is 0 or > 220 || !item.Id.Contains('@') ||
            item.Id.Any(ch => ch is <= ' ' or >= '\x7f' or '<' or '>')).Any()))
            throw new FormatException(I18n.Diagnostic("The NZB file contains incomplete segments or invalid message IDs.", "74f3a944e48a"));
        var parsed = files.Select(file => new NzbFile(file.Parts.Select(item => item.Id).ToArray(), file.Name)).ToArray();
        return (parsed, summarize ? DescribeManifest(root, elements, parsed.Sum(file => file.Articles.Length)) with
        { ContentSha256 = Convert.ToHexStringLower(SHA256.HashData(data)) } : null);
    }

    private static UsenetNzbManifest DescribeManifest(XElement root, XElement[] files, int articles)
    {
        var ns = root.Name.Namespace;
        long declared = 0;
        bool knownBytes = true;
        DateTimeOffset? oldest = null, newest = null;
        foreach (var file in files)
        {
            if (long.TryParse((string?)file.Attribute("date"), NumberStyles.None, CultureInfo.InvariantCulture, out long timestamp) &&
                timestamp is > 0 and <= 253402300799L)
            {
                var posted = DateTimeOffset.FromUnixTimeSeconds(timestamp);
                if (oldest is null || posted < oldest) oldest = posted;
                if (newest is null || posted > newest) newest = posted;
            }
            if (!knownBytes) continue;
            foreach (var segment in file.Element(ns + "segments")!.Elements(ns + "segment"))
            {
                if (long.TryParse((string?)segment.Attribute("bytes"), NumberStyles.None, CultureInfo.InvariantCulture, out long bytes) &&
                    bytes > 0 && bytes <= long.MaxValue - declared) declared += bytes;
                else { knownBytes = false; break; }
            }
        }
        var categories = root.Element(ns + "head")?.Elements(ns + "meta")
            .Where(meta => string.Equals((string?)meta.Attribute("type"), "category", StringComparison.OrdinalIgnoreCase))
            .Take(20).Select(meta => meta.Value.Trim()).ToArray() ?? [];
        var codeCategory = ContentCategories.FromIndexerCodes(categories.Select(label =>
            int.TryParse(label, NumberStyles.None, CultureInfo.InvariantCulture, out int id) ? id : 0));
        var choices = categories.Select(DeclaredCategory).Append(codeCategory).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return new(files.Length, articles, knownBytes ? declared : null, oldest, newest,
            choices.Length == 1 && choices[0] != ContentCategories.Unknown ? choices[0] : null);
    }

    private static string? DeclaredCategory(string value)
    {
        if (value.Length is 0 or > 64) return null;
        return ContentCategories.BuiltIn.FirstOrDefault(item => item.Equals(value, StringComparison.OrdinalIgnoreCase)) ??
            (value.ToLowerInvariant() switch
            {
                "movie" or "movies" or "film" => ContentCategories.Movies,
                "tv" or "series" or "tv series" => ContentCategories.Television,
                "audio" or "music" => ContentCategories.Music,
                "audiobook" or "audiobooks" => ContentCategories.Audiobooks,
                "podcast" => ContentCategories.Podcasts,
                "documents" or "document" => ContentCategories.Documents,
                "ebooks" or "books" => ContentCategories.Books,
                "comics" => ContentCategories.Comics,
                "bl" or "boys love" or "boys’ love" or "boys' love" => ContentCategories.BoysLove,
                "webtoons" or "웹툰" => ContentCategories.Webtoon,
                "만화" => ContentCategories.Manhwa,
                "kdrama" or "korean drama" => ContentCategories.KDrama,
                "hentai" => ContentCategories.Hentai,
                "apps" or "applications" or "software" => ContentCategories.Software,
                "source code" => ContentCategories.SourceCode,
                "games" => ContentCategories.Games,
                "images" => ContentCategories.Images,
                "adult" or "xxx" or "porn" => ContentCategories.Adult,
                "datasets" => ContentCategories.Data,
                "misc" or "other" => ContentCategories.Other,
                _ => null
            });
    }

    private static string? SubjectName(string? subject)
    {
        if (subject is null || subject.Length > 2048) return null;
        var matches = QuotedSubjectName().Matches(subject);
        if (matches.Count != 1) return null;
        var name = matches[0].Groups[1].Value;
        return name == Engine.SanitizeFileName(name) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name is not ("." or "..")
            ? name : null;
    }

    [GeneratedRegex("""["]([^"\r\n]{1,220})["]\s+yenc(?:\s|$)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 100)]
    private static partial Regex QuotedSubjectName();

    internal static async Task<Session> Connect(Transport transport, NewsServer server, CancellationToken token,
        bool authenticate = true, DownloadPacer? pacer = null, Action? release = null, Action<string>? stage = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(25));
        stage?.Invoke("connect");
        var socket = await transport.OpenTarget(server.Host, server.Port, deadline.Token);
        var tls = new SslStream(socket, leaveInnerStreamOpen: false);
        try
        {
            stage?.Invoke("tls");
            await tls.AuthenticateAsClientAsync(Transport.TlsOptions(server.Host), deadline.Token);
            var session = new Session(tls);
            stage?.Invoke("greeting");
            int greeting = await session.Reply(deadline.Token);
            if (greeting is not (200 or 201))
                throw new NewsResponseException("greeting", greeting, I18n.Diagnostic("The news server has refused the connection.", "429c10cf60a6"));
            if (!authenticate) return session;
            stage?.Invoke("auth");
            var response = await session.Command("AUTHINFO USER " + server.User, deadline.Token);
            if (response == 381) response = await session.Command("AUTHINFO PASS " + server.Password, deadline.Token);
            if (response != 281) throw new NewsLoginException(response);
            stage?.Invoke("ready");
            session.Pacer = pacer;
            session.Release = release;
            return session;
        }
        catch (System.Security.Authentication.AuthenticationException error)
        {
            await tls.DisposeAsync();
            throw new NewsTlsException(error);
        }
        catch { await tls.DisposeAsync(); throw; }
    }

    internal static async Task CheckGreeting(Transport transport, NewsServer server, CancellationToken token)
    {
        await using var connection = await Connect(transport, server, token, authenticate: false);
    }

    internal sealed class NewsLoginException(int code) : IOException($"{I18n.Diagnostic("Newsserver registration rejected (NNTP)", "9ef27728844b")} {code}).")
    {
        internal int Code { get; } = code;
    }

    internal sealed class NewsResponseException(string stage, int code, string message) : IOException($"{message} (NNTP {code})")
    {
        internal string Stage { get; } = stage;
        internal int Code { get; } = code;
    }

    internal sealed class NewsTlsException(Exception inner) : IOException(I18n.Diagnostic("The TLS connection to the news server could not be checked.", "d78163660be4"), inner);

    internal static async Task<(string Status, string Detail)> CheckArticles(
        Session session, byte[] metadata, CancellationToken token)
    {
        var files = Parse(metadata);
        var sample = new[] { files[0].Articles[0], files[^1].Articles[^1] }.Distinct().ToArray();
        foreach (var id in sample)
        {
            var status = await session.Command("STAT <" + id + ">", token);
            if (status is 430 or 423) return ("unavailable", $"Missing a sample article (NNTP) {status}).");
            if (status is 480 or 481 or 482) return ("authentication", $"NNTP {status}");
            if (status != 223) return ("unknown", $"Item verification not confirmed (NNTP) {status}).");
        }
        return ("available", $"{sample.Length} Articles confirmed by sample.");
    }

    internal static Task<string> Save(byte[] metadata, string staging, string title, Action<long, long?> progress,
        CancellationToken token, int connections, Func<CancellationToken, Task<Session>> primary,
        bool repair = false, Action<UsenetPar2Report>? repairReport = null, IReadOnlyList<FillSource>? fills = null, Action<string>? phase = null,
        Action? primaryReceived = null, Action<UsenetNzbManifest>? manifest = null,
        Action<ArticleObservation>? observe = null, bool keepCompletion = false, Action<ServerObservation>? observeServer = null,
        Func<int, UsenetResumeOrigin>? checkpointOrigin = null)
    {
        var (files, summary) = ParseNzb(metadata, summarize: manifest is not null);
        if (summary is not null) manifest?.Invoke(summary);
        return ReceiveFiles(Math.Min(files.Length, connections), (_, ct) => primary(ct),
            files, staging, title, progress, token, repair, repairReport, fills, phase, primaryReceived, observe, keepCompletion,
            observeServer, checkpointOrigin, reconnectPrimary: true);
    }

    internal enum ArticleOutcome { Accepted, Resumed, MissingOnPrimary, MissingOnFill, Unavailable, Rejected }
    internal readonly record struct ArticleObservation(ArticleOutcome Outcome, long Bytes = 0, int Count = 1, int FillIndex = -1)
    {
        internal int FileNumber { get; init; }
        internal int SegmentNumber { get; init; }
        internal string? FileName { get; init; }
        internal int? ReplyCode { get; init; }
        internal UsenetResumeOrigin? ResumedFrom { get; init; }
    }

    internal enum ServerEvent { Connecting, Connected, BodyRequest, BodyReply, Failure, PayloadDiscarded }
    internal readonly record struct ServerObservation(int FillIndex, ServerEvent Event, int? ReplyCode = null, string? FailureCode = null,
        DownloadTransportHop[]? OpenedPath = null, long Bytes = 0);

    internal static (string Code, int? Reply) ServerFailure(Exception error) => error switch
    {
        NewsLoginException login => ("nntp-authentication", login.Code),
        NewsResponseException response => ("nntp-" + response.Stage, response.Code),
        ArticlePayloadException payload => (payload.Code, null),
        NewsTlsException => ("nntp-tls", null),
        OperationCanceledException => ("nntp-timeout", null),
        _ => ("nntp-connection", null)
    };

    internal sealed record FillSource(Func<CancellationToken, Task<Session?>> Connect, Action Recovered, Action<Exception>? Failed = null);

    internal static Task<string> Receive(Session session, byte[] metadata, string staging,
        string title, Action<long, long?> progress, CancellationToken token, bool repair = false, Action<UsenetPar2Report>? repairReport = null,
        IReadOnlyList<FillSource>? fills = null, Action<string>? phase = null, Action<ArticleObservation>? observe = null,
        Action<ServerObservation>? observeServer = null) =>
        ReceiveFiles(1, (_, _) => Task.FromResult(session), Parse(metadata), staging, title, progress, token, repair, repairReport, fills, phase,
            observe: observe, observeServer: observeServer);

    internal static Task<string> ReceiveFiles(IReadOnlyList<Session> sessions, NzbFile[] files, string staging,
        string title, Action<long, long?> progress, CancellationToken token) =>
        ReceiveFiles(sessions.Count, (index, _) => Task.FromResult(sessions[index]), files, staging, title, progress, token);

    private static async Task<string> ReceiveFiles(int count, Func<int, CancellationToken, Task<Session>> connect,
        NzbFile[] files, string staging, string title, Action<long, long?> progress, CancellationToken token,
        bool repair = false, Action<UsenetPar2Report>? repairReport = null, IReadOnlyList<FillSource>? fills = null, Action<string>? phase = null,
        Action? primaryReceived = null, Action<ArticleObservation>? observe = null, bool keepCompletion = false,
        Action<ServerObservation>? observeServer = null, Func<int, UsenetResumeOrigin>? checkpointOrigin = null,
        bool reconnectPrimary = false)
    {
        phase?.Invoke("articles");
        var sources = fills ?? [];
        var parts = PrepareCheckpoints(staging);
        var downloaded = new ReceivedFile[files.Length];
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        int next = -1;
        Exception? problem = null;
        var progressGate = new object();
        var progressByFile = new long[files.Length];
        long received = 0;
        try { await Task.WhenAll(Enumerable.Range(0, count).Select(Worker)); }
        catch
        {
            if (problem is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(problem);
            throw;
        }
        token.ThrowIfCancellationRequested();
        var finalized = PlanFinalization(staging, downloaded);
        WriteCheckpoint(Path.Combine(parts, FinalizationJournal), finalized);
        long finalBytes = 0;
        var damage = new List<string>();
        var parity = new List<string>();
        foreach (var item in finalized)
        {
            token.ThrowIfCancellationRequested();
            var file = downloaded[item.Index];
            var destination = Path.Combine(staging, item.Name);
            File.Move(file.Scratch, destination);
            finalBytes += file.Total;
            if (file.Incomplete) damage.Add(item.Name);
            else if (Path.GetExtension(item.Name).Equals(".par2", StringComparison.OrdinalIgnoreCase)) parity.Add(destination);
        }
        if (damage.Count > 0)
        {
            phase?.Invoke("par2-check");
            RepairStagedFiles(staging, parts, parity, damage, token, phase, repairReport);
            finalBytes += finalized.Where(item => downloaded[item.Index] is { Total: 0, Incomplete: true })
                .Sum(item => new FileInfo(Path.Combine(staging, item.Name)).Length);
            progress(finalBytes, finalBytes);
        }
        token.ThrowIfCancellationRequested();
        var name = Engine.SanitizeFileName(Path.GetFileNameWithoutExtension(title));
        if (keepCompletion)
        {
            phase?.Invoke("nzb-verify-output");
            await WriteCompletion(staging, name, finalized, downloaded, token);
        }
        Directory.Delete(parts, recursive: true);
        return name;

        async Task Worker(int worker)
        {
            try
            {
                int index = Interlocked.Increment(ref next);
                if (index >= files.Length) return;
                Session? session = null;
                async Task<Session> Primary(CancellationToken ct) => session ??= await connect(worker, ct);
                async ValueTask ClosePrimary()
                {
                    if (session is not { } active) return;
                    session = null;
                    await active.DisposeAsync();
                }

                try
                {
                    do
                    {
                        stop.Token.ThrowIfCancellationRequested();
                        downloaded[index] = await ReceiveFile(Primary, files[index], index + 1, Path.Combine(parts, index.ToString(CultureInfo.InvariantCulture)),
                            (bytes, total) =>
                            {
                                lock (progressGate)
                                {
                                    received += bytes - progressByFile[index];
                                    progressByFile[index] = bytes;
                                    progress(received, files.Length == 1 ? total : null);
                                }
                            }, stop.Token, repair, sources, primaryReceived, observe, observeServer, checkpointOrigin,
                            reconnectPrimary ? ClosePrimary : null);
                        index = Interlocked.Increment(ref next);
                    } while (index < files.Length);
                }
                finally { await ClosePrimary(); }
            }
            catch (Exception error)
            {
                Interlocked.CompareExchange(ref problem, error, null);
                await stop.CancelAsync();
                throw;
            }
        }
    }

    internal sealed record ReceivedFile(string Scratch, string Name, long Total, bool Incomplete, uint Crc32);

    internal static async Task<ReceivedFile> ReceiveFile(Func<CancellationToken, Task<Session>> primary, NzbFile file, int fileNumber, string partBase,
        Action<long, long> progress, CancellationToken token, bool repair, IReadOnlyList<FillSource> fills,
        Action? primaryReceived, Action<ArticleObservation>? observe, Action<ServerObservation>? observeServer,
        Func<int, UsenetResumeOrigin>? checkpointOrigin, Func<ValueTask>? closePrimary = null)
    {
        Session? backup = null;
        int backupIndex = -1;
        var unavailable = new bool[fills.Count];
        var scratch = partBase + ".part";
        var stamp = partBase + ".json";
        var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', file.Articles))));
        bool incomplete = false;
        bool gap = false;
        RejectLinkedCheckpoint(scratch);

        async Task<int> ReadBody(Session session, string command, int source, CancellationToken deadline)
        {
            observeServer?.Invoke(new(source, ServerEvent.BodyRequest));
            try
            {
                int code = await session.Command(command, deadline);
                observeServer?.Invoke(new(source, ServerEvent.BodyReply, code));
                return code;
            }
            catch (Exception error) when (!token.IsCancellationRequested && error is IOException or System.Net.Sockets.SocketException or OperationCanceledException)
            {
                var (code, reply) = ServerFailure(error);
                observeServer?.Invoke(new(source, ServerEvent.Failure, reply, code));
                throw;
            }
        }

        await using var output = new FileStream(scratch, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.Asynchronous);
        try
        {
            var saved = await ReadCheckpoint(stamp, identity, file.Articles.Length, output, token);
            var retained = CheckpointRetainedArticles(saved, file.Articles.Length, output.Length);
            if (saved is { NextArticle: 0 } && retained.Count == 0) saved = null;
            var prefix = saved;
            var segments = CheckpointSegments(saved);
            byte[]? retainedBuffer = null;
            var completed = saved?.Bytes ?? 0;
            var name = saved?.Name;
            var total = saved?.Total ?? 0;
            (string Name, long Total)? repairHint = null;
            var current = completed;
            var crc = saved?.Crc ?? uint.MaxValue;
            var declaredCrc = saved?.ExpectedCrc;
            if (saved is null) File.Delete(stamp);
            if (retained.Count == 0) output.SetLength(completed);
            output.Position = completed;
            if (saved is not null)
            {
                int unattributed = segments.Length == 0 ? saved.NextArticle : segments[0].First - 1;
                if (unattributed > 0) ObserveResumed(1, unattributed, completed - segments.Sum(entry => entry.Bytes), null);
                foreach (var entry in segments) ObserveResumed(entry.First, entry.Count, entry.Bytes, entry.Origin);
                if (completed > 0) progress(completed, total);
            }

            for (int index = saved?.NextArticle ?? 0; index < file.Articles.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                if (retained.TryGetValue(index + 1, out var cached))
                {
                    if (cached.Offset >= current && (gap || cached.Offset == current) &&
                        (declaredCrc is null || cached.ExpectedFileCrc is null || declaredCrc == cached.ExpectedFileCrc) &&
                        await ReadRetainedArticle(output, cached, crc, retainedBuffer ??= new byte[65536], token) is uint nextCrc)
                    {
                        CompleteArticle(cached, name!, total, nextCrc, source: -1, reused: true);
                        continue;
                    }
                    retained.Remove(index + 1);
                    output.Position = current;
                }
                string command = "BODY <" + file.Articles[index] + ">";
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromMinutes(3));
                var article = await primary(deadline.Token);
                var response = await ReadBody(article, command, -1, deadline.Token);
                if (response == 222)
                {
                    ArticlePayloadException? invalidBody = null;
                    try
                    {
                        if (await AcceptArticle(article, -1, index, deadline.Token)) continue;
                    }
                    catch (Exception error) when (!token.IsCancellationRequested && error is ArticlePayloadException or OperationCanceledException)
                    {
                        var (code, _) = ServerFailure(error);
                        observeServer?.Invoke(new(-1, ServerEvent.Failure, FailureCode: code));
                        if (error is not ArticlePayloadException malformed || !RejectableYenc(code)) throw;
                        ObserveRejected(-1, index);
                        if (closePrimary is null || !repair && fills.Count == 0) throw;
                        invalidBody = malformed;
                        // A format error may leave part of the NNTP body unread. Reopen the primary before the next BODY.
                        await closePrimary();
                    }
                    var replacement = await ReceiveFill(command, index);
                    if (replacement.Accepted) continue;
                    observe?.Invoke(new(ArticleOutcome.Unavailable)
                    { FileNumber = fileNumber, SegmentNumber = index + 1, FileName = name ?? file.Name });
                    if (!repair)
                    {
                        if (invalidBody is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(invalidBody);
                        throw new ArticleChecksumException();
                    }
                }
                else if (response is 423 or 430)
                {
                    observe?.Invoke(new(ArticleOutcome.MissingOnPrimary)
                    { FileNumber = fileNumber, SegmentNumber = index + 1, FileName = name ?? file.Name, ReplyCode = response });
                    var fill = await ReceiveFill(command, index);
                    if (fill.Accepted) continue;
                    observe?.Invoke(new(ArticleOutcome.Unavailable)
                    { FileNumber = fileNumber, SegmentNumber = index + 1, FileName = name ?? file.Name });
                    if (!repair)
                    {
                        if (fill.Rejected) throw new ArticleChecksumException();
                        throw PrimaryBodyFailure(response);
                    }
                }
                else throw PrimaryBodyFailure(response);

                incomplete = gap = true;
            }
            if (incomplete)
            {
                if (name is null && repairHint is { } hint) (name, total) = hint;
                name ??= file.Name ?? throw new IOException(I18n.Diagnostic("All items of an NZB file are missing. The NZB subject does not provide a unique file name for PAR2.", "3e0f8a6f3c2c"));
                CheckRepairSpace(partBase, total, output.Length);
                output.SetLength(total);
            }
            else
            {
                if (current != total)
                {
                    File.Delete(stamp);
                    throw new IOException(I18n.Diagnostic("The yEnc file is incomplete.", "742a4a5e80a6"));
                }
                if (declaredCrc is uint finalCrc && ~crc != finalCrc)
                {
                    File.Delete(stamp);
                    if (!repair) throw new IOException(I18n.Diagnostic("The yEnc checksum of the file is not correct.", "cc2789d4d1ff"));
                    incomplete = true;
                }
                output.SetLength(total);
            }
            return new(scratch, name ?? "usenet", total, incomplete, ~crc);

            void ObserveResumed(int first, int count, long bytes, UsenetResumeOrigin? origin) =>
                observe?.Invoke(new(ArticleOutcome.Resumed, bytes, count)
                { FileNumber = fileNumber, SegmentNumber = first, FileName = name ?? file.Name, ResumedFrom = origin });

            void ObserveRejected(int source, int index) =>
                observe?.Invoke(new(ArticleOutcome.Rejected, FillIndex: source)
                { FileNumber = fileNumber, SegmentNumber = index + 1, FileName = name ?? file.Name, ReplyCode = 222 });

            async Task<(bool Accepted, bool Rejected)> ReceiveFill(string command, int index)
            {
                bool rejectedArticle = false;
                for (int next = 0; next < fills.Count; next++)
                {
                    if (unavailable[next]) continue;
                    if (backupIndex != next)
                    {
                        // Release the old slot before a worker borrows another provider.
                        if (backup is not null) await backup.DisposeAsync();
                        backup = null;
                        backup = await fills[next].Connect(token);
                        backupIndex = next;
                    }
                    if (backup is null)
                    {
                        unavailable[next] = true;
                        continue;
                    }

                    using var replyDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    replyDeadline.CancelAfter(TimeSpan.FromMinutes(3));
                    try
                    {
                        var reply = await ReadBody(backup, command, next, replyDeadline.Token);
                        if (reply is 423 or 430)
                        {
                            observe?.Invoke(new(ArticleOutcome.MissingOnFill, FillIndex: next)
                            { FileNumber = fileNumber, SegmentNumber = index + 1, FileName = name ?? file.Name, ReplyCode = reply });
                            continue;
                        }
                        if (reply != 222) throw new NewsResponseException("body-response", reply, I18n.Diagnostic("The fill server refuses the article.", "34979a73d162"));
                    }
                    catch (Exception error) when (!token.IsCancellationRequested &&
                        error is IOException or System.Net.Sockets.SocketException or OperationCanceledException)
                    {
                        if (error is NewsResponseException rejected)
                            observeServer?.Invoke(new(next, ServerEvent.Failure, rejected.Code, "nntp-body-response"));
                        fills[next].Failed?.Invoke(error);
                        unavailable[next] = true;
                        await backup.DisposeAsync();
                        backup = null;
                        continue;
                    }

                    using var payloadDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    payloadDeadline.CancelAfter(TimeSpan.FromMinutes(3));
                    try
                    {
                        if (await AcceptArticle(backup, next, index, payloadDeadline.Token)) return (true, rejectedArticle);
                        rejectedArticle = true;
                    }
                    catch (Exception error) when (!token.IsCancellationRequested && error is ArticlePayloadException or OperationCanceledException)
                    {
                        var (code, _) = ServerFailure(error);
                        observeServer?.Invoke(new(next, ServerEvent.Failure, FailureCode: code));
                        if (RejectableYenc(code))
                        {
                            rejectedArticle = true;
                            ObserveRejected(next, index);
                        }
                        else
                        {
                            fills[next].Failed?.Invoke(error);
                            unavailable[next] = true;
                        }
                        await backup.DisposeAsync();
                        backup = null;
                    }
                }
                return (false, rejectedArticle);
            }

            async Task<bool> AcceptArticle(Session article, int source, int index, CancellationToken ct)
            {
                var part = await article.Begin(file.Articles.Length > 1, ct);
                long expectedTotal = name is null ? part.Total : total;
                // Reject the range before decoding so a failed write cannot damage a cached later segment.
                bool crossesRetainedRange = retained.Count > 0 && retained.Values.Any(
                    savedPart => savedPart.Number > index + 1 && savedPart.Offset < part.Last);
                if (name is not null && (part.Name != name || part.Total != total) ||
                    part.First < current + 1 || !gap && part.First != current + 1 ||
                    part.Last > expectedTotal || part.Last < part.First || crossesRetainedRange)
                {
                    throw new ArticlePayloadException("nntp-yenc-metadata", I18n.Diagnostic("The yEnc segments do not fit the file or its order.", "f5237def746e"));
                }
                long previousPosition = output.Position;
                long previousLength = output.Length;
                if (gap)
                {
                    CheckRepairSpace(partBase, expectedTotal, previousLength);
                    output.Position = part.First - 1;
                }

                long payloadStart = output.Position;
                var baseline = completed;
                var tick = System.Diagnostics.Stopwatch.StartNew();
                (long Bytes, uint FileCrc, uint? ExpectedFileCrc, uint SegmentCrc) decoded;
                try
                {
                    decoded = await article.Decode(output, part.Last - part.First + 1, crc, ct, received =>
                    {
                        if (tick.ElapsedMilliseconds < 200) return;
                        progress(baseline + received, expectedTotal);
                        tick.Restart();
                    }, fullFile: part.First == 1 && part.Last == part.Total);
                }
                catch (ArticleChecksumException)
                {
                    if (repair && name is null) repairHint ??= (part.Name, part.Total);
                    ObserveRejected(source, index);
                    RollBackPayload();
                    return false;
                }
                catch (Exception error) when (error is ArticlePayloadException or OperationCanceledException)
                {
                    RollBackPayload();
                    throw;
                }
                if (declaredCrc is uint earlier && decoded.ExpectedFileCrc is uint expected && earlier != expected)
                {
                    RollBackPayload();
                    throw new ArticlePayloadException("nntp-yenc-metadata", I18n.Diagnostic("Contradictory yEnc file checksums.", "bec228c2696d"));
                }

                CompleteArticle(new(index + 1, payloadStart, decoded.Bytes, decoded.SegmentCrc,
                    decoded.ExpectedFileCrc, checkpointOrigin?.Invoke(source)), part.Name, expectedTotal, decoded.FileCrc, source, reused: false);
                return true;

                void RollBackPayload()
                {
                    long discarded = output.Position - payloadStart;
                    output.SetLength(previousLength);
                    output.Position = previousPosition;
                    if (discarded > 0) observeServer?.Invoke(new(source, ServerEvent.PayloadDiscarded, Bytes: discarded));
                    progress(completed, total);
                }
            }

            void CompleteArticle(RetainedArticle part, string fileName, long expectedTotal, uint nextCrc, int source, bool reused)
            {
                name ??= fileName;
                total = expectedTotal;
                gap = false;
                current = part.Offset + part.Bytes;
                completed += part.Bytes;
                crc = nextCrc;
                declaredCrc = part.ExpectedFileCrc ?? declaredCrc;
                if (!incomplete)
                {
                    retained.Remove(part.Number);
                    if (segments is [.., var latest] && latest.Origin == part.Origin)
                        segments[^1] = latest with { Count = latest.Count + 1, Bytes = latest.Bytes + part.Bytes };
                    else if (part.Origin is not null || segments.Length > 0)
                        segments = [.. segments.TakeLast(CheckpointSegmentLimit - 1), new(part.Number, 1, part.Bytes, part.Origin)];
                    prefix = new(identity, part.Number, name, total, completed, crc, declaredCrc,
                        segments.Length == 0 ? null : segments);
                    SaveProgress(reused);
                }
                else if (!reused && retained.Count < RetainedArticleLimit)
                {
                    // The prefix stops at the first gap. Validate these later regions separately on the next attempt.
                    retained.Add(part.Number, part);
                    prefix ??= new(identity, 0, name, total, 0, uint.MaxValue, null);
                    SaveProgress(reused);
                }

                if (reused) ObserveResumed(part.Number, 1, part.Bytes, part.Origin);
                else
                {
                    observe?.Invoke(new(ArticleOutcome.Accepted, part.Bytes, FillIndex: source)
                    { FileNumber = fileNumber, SegmentNumber = part.Number, FileName = name, ReplyCode = 222 });
                    if (source >= 0) fills[source].Recovered();
                    else primaryReceived?.Invoke();
                }
                progress(completed, total);
            }

            void SaveProgress(bool reused)
            {
                if (!reused) output.Flush(flushToDisk: true);
                WriteCheckpoint(stamp, prefix! with
                {
                    Retained = retained.Count == 0 ? null : retained.Values.OrderBy(part => part.Number).ToArray()
                });
            }

            NewsResponseException PrimaryBodyFailure(int response)
            {
                observeServer?.Invoke(new(-1, ServerEvent.Failure, response, "nntp-body-response"));
                return new("body-response", response, "The news server did not deliver a segment.");
            }
        }
        finally
        {
            if (backup is not null) await backup.DisposeAsync();
        }
    }

    private static bool RejectableYenc(string code) => code is "nntp-yenc-format" or "nntp-yenc-metadata";

    private sealed class ArticlePayloadException(string code, string message, Exception? inner = null) : IOException(message, inner)
    {
        internal string Code { get; } = code;
    }

    private sealed class ArticleChecksumException() : IOException(I18n.Diagnostic("yEnc segment length or checksum is not correct.", "9fd8dabd981a"));

    private static void CheckRepairSpace(string staging, long total, long current)
    {
        if (total > (long)8 * 1024 * 1024 * 32768)
            throw new IOException(I18n.Diagnostic("The incomplete file exceeds the supported PAR2 scope.", "15fd3f2ecea0"));
        var drive = new DriveInfo(Path.GetPathRoot(staging)!);
        if (drive.IsReady && drive.AvailableFreeSpace < total - current)
            throw new IOException(I18n.Diagnostic("There is not enough space available for Usenet repair.", "32b92137b2d9"));
    }

    private static void RepairStagedFiles(string staging, string parts, List<string> parity, List<string> damage, CancellationToken token,
        Action<string>? phase, Action<UsenetPar2Report>? report)
    {
        var started = DateTimeOffset.UtcNow;
        string outcome = "failed";
        string? failure = "par2-missing-volumes";
        int verifiedExisting = 0, reconstructed = 0;
        long replacementBytes = 0;
        var details = new List<UsenetPar2FileResult>();
        try
        {
            if (parity.Count == 0) throw new IOException(I18n.Diagnostic("Usenet items are missing and there are no complete PAR2 files for repair.", "65e421c91070"));
            failure = "par2-verify";
            var result = Par2Repair.Repair(parity.ToArray(), token, () => phase?.Invoke("par2-repair"), outputParent: parts);
            string? repaired = result.Output;
            try
            {
                var damaged = damage.ToHashSet(StringComparer.OrdinalIgnoreCase);
                var checkedFiles = result.Verified.Concat(result.Repaired).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (!damaged.IsSubsetOf(checkedFiles))
                {
                    failure = "par2-incomplete-coverage";
                    throw new IOException(I18n.Diagnostic("The existing PAR2 files could not confirm all corrupted Usenet files.", "3eafeec1ab92"));
                }
                if (result.Repaired.Any(name => !damaged.Contains(name)))
                {
                    failure = "par2-unrelated-repair";
                    throw new IOException(I18n.Diagnostic("The PAR2 files contain repairs outside the detected incomplete NZB files.", "155e3b683f72"));
                }
                failure = "par2-output";
                foreach (var name in result.Verified.Where(damaged.Contains))
                {
                    verifiedExisting++;
                    Remember(name, "verified-existing", new FileInfo(Path.Combine(staging, name)).Length);
                }
                if (repaired is not null)
                {
                    foreach (var name in result.Repaired)
                    {
                        token.ThrowIfCancellationRequested();
                        string source = Path.Combine(repaired, name);
                        long length = new FileInfo(source).Length;
                        File.Move(source, Path.Combine(staging, name), overwrite: true);
                        reconstructed++;
                        replacementBytes += length;
                        Remember(name, "reconstructed", length);
                    }
                }
            }
            finally
            {
                if (repaired is not null) Directory.Delete(repaired, recursive: true);
            }
            outcome = "finished";
            failure = null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            outcome = "cancelled";
            failure = null;
            throw;
        }
        finally
        {
            report?.Invoke(new(started, DateTimeOffset.UtcNow, outcome, damage.Count, parity.Count, verifiedExisting,
                reconstructed, replacementBytes, failure, details.ToArray()));
        }

        void Remember(string name, string state, long bytes)
        {
            if (details.Count < 32) details.Add(new(name, state, bytes));
        }
    }

    internal sealed class Session(Stream stream) : IAsyncDisposable
    {
        private readonly byte[] buffer = new byte[32768];
        private readonly byte[] line = new byte[MaxLine];
        private readonly byte[] decoded = new byte[MaxLine];
        private int offset, available;
        public DownloadPacer? Pacer { private get; set; }

        private async Task<int> Line(CancellationToken token)
        {
            int length = 0;
            while (true)
            {
                if (offset == available)
                {
                    offset = 0;
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
                    idle.CancelAfter(TimeSpan.FromSeconds(45));
                    available = await stream.ReadAsync(buffer.AsMemory(0, Pacer?.ReadSize(buffer.Length) ?? buffer.Length), idle.Token);
                    if (available == 0) throw new EndOfStreamException(I18n.Diagnostic("The news server has terminated the connection prematurely.", "76bc97241051"));
                    if (Pacer is not null) await Pacer.Pace(available, token);
                }
                var end = Array.IndexOf(buffer, (byte)10, offset, available - offset);
                var count = (end < 0 ? available : end) - offset;
                if (length + count >= line.Length) throw new IOException(I18n.Diagnostic("One NNTP line is too long.", "b6648e0c6b9d"));
                Buffer.BlockCopy(buffer, offset, line, length, count);
                length += count;
                offset += count;
                if (end < 0) continue;
                offset++;
                if (length == 0 || line[length - 1] != 13) throw new IOException(I18n.Diagnostic("Invalid NNTP line end.", "5ffda0dc26b5"));
                return length - 1;
            }
        }

        public async Task<int> Reply(CancellationToken token)
        {
            var length = await Line(token);
            if (length < 3 || !int.TryParse(Encoding.ASCII.GetString(line, 0, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var status))
                throw new IOException(I18n.Diagnostic("Invalid response from the news server.", "3d81fed18496"));
            return status;
        }

        public async Task<int> Command(string text, CancellationToken token)
        {
            await stream.WriteAsync(Encoding.UTF8.GetBytes(text + "\r\n"), token);
            return await Reply(token);
        }

        // Preserve dot stuffing and the original 8-bit yEnc payload. No provider
        // credentials, greeting or unrelated command can cross the local boundary.
        internal async Task<int> ForwardArticle(Stream target, string verb, string id, CancellationToken token)
        {
            int status = await Command($"{verb} <{id}>", token);
            if (status is 423 or 430)
            {
                await target.WriteAsync("430 No such article\r\n"u8.ToArray(), token);
                return status;
            }
            if (status != (verb switch { "BODY" => 222, "ARTICLE" => 220, "HEAD" => 221, _ => 223 }))
                throw new NewsResponseException("bridge", status, I18n.Diagnostic("The news server rejected the request.", "4b344e19fef0"));
            await target.WriteAsync(Encoding.ASCII.GetBytes($"{status} 0 <{id}> OK\r\n"), token);
            if (status == 223) return status;
            var output = new byte[32768];
            int used = 0;
            while (true)
            {
                int size = await Line(token);
                if (used + size + 2 > output.Length)
                {
                    await target.WriteAsync(output.AsMemory(0, used), token);
                    used = 0;
                }
                if (size + 2 > output.Length) throw new IOException(I18n.Diagnostic("Too long article line.", "0050cb7ce556"));
                line.AsSpan(0, size).CopyTo(output.AsSpan(used));
                used += size;
                output[used++] = 13;
                output[used++] = 10;
                if (size == 1 && line[0] == '.') break;
            }
            await target.WriteAsync(output.AsMemory(0, used), token);
            return status;
        }

        public async Task<(string Name, long Total, long First, long Last)> Begin(bool multipart, CancellationToken token)
        {
            for (int index = 0; index < 128; index++)
            {
                var length = await PayloadLine(token);
                if (length == 1 && line[0] == '.') break;
                if (!line.AsSpan(0, length).StartsWith("=ybegin "u8)) continue;
                var header = Encoding.Latin1.GetString(line, 0, length);
                var nameIndex = header.IndexOf(" name=", StringComparison.Ordinal);
                if (nameIndex < 0 || nameIndex + 6 == header.Length) throw new ArticlePayloadException("nntp-yenc-format", I18n.Diagnostic("yEnc does not report a filename.", "235ae58d570d"));
                var size = Number(header[..nameIndex], "size");
                if (size <= 0) throw new ArticlePayloadException("nntp-yenc-format", I18n.Diagnostic("Invalid yEnc file size.", "4cf9e24da1af"));
                if (!multipart && Field(header[..nameIndex], "part") is null)
                    return (header[(nameIndex + 6)..], size, 1, size);
                length = await PayloadLine(token);
                if (!line.AsSpan(0, length).StartsWith("=ypart "u8)) throw new ArticlePayloadException("nntp-yenc-format", "yEnc does not report a segment range.");
                var part = Encoding.ASCII.GetString(line, 0, length);
                return (header[(nameIndex + 6)..], size, Number(part, "begin"), Number(part, "end"));
            }
            throw new ArticlePayloadException("nntp-yenc-format", I18n.Diagnostic("The Usenet segment does not contain supported yEnc file content.", "b0475b2a1e36"));
        }

        public async Task<(long Bytes, uint FileCrc, uint? ExpectedFileCrc, uint SegmentCrc)> Decode(Stream target, long expected, uint whole,
            CancellationToken token, Action<long> progress, bool fullFile = false)
        {
            uint segment = uint.MaxValue;
            long count = 0;
            while (true)
            {
                var length = await PayloadLine(token);
                if (length == 1 && line[0] == '.') throw new ArticlePayloadException("nntp-yenc-format", I18n.Diagnostic("yEnc end marking is missing.", "06724364af72"));
                if (line.AsSpan(0, length).StartsWith("=yend "u8))
                {
                    var footer = Encoding.ASCII.GetString(line, 0, length);
                    var fileCrc = Checksum(footer, "crc32");
                    var partCrc = Checksum(footer, "pcrc32");
                    bool valid = Number(footer, "size") == count && count == expected &&
                        (partCrc is not uint part || ~segment == part) && (!fullFile || fileCrc is not uint complete || ~segment == complete);
                    for (var trailing = 0; trailing < 128; trailing++)
                        if (await PayloadLine(token) == 1 && line[0] == '.')
                        {
                            if (!valid) throw new ArticleChecksumException();
                            return (count, whole, fileCrc, ~segment);
                        }
                    throw new ArticlePayloadException("nntp-yenc-format", I18n.Diagnostic("NNTP end marking is missing.", "d3b548b8d53f"));
                }
                var cursor = length >= 2 && line[0] == '.' && line[1] == '.' ? 1 : 0;
                int size = 0;
                while (cursor < length)
                {
                    int value = line[cursor++];
                    if (value == '=')
                    {
                        if (cursor == length) throw new ArticlePayloadException("nntp-yenc-format", I18n.Diagnostic("Incomplete yEnc-Escape sequence.", "b860640f1aae"));
                        value = line[cursor++] - 64;
                    }
                    var item = unchecked((byte)(value - 42));
                    decoded[size++] = item;
                    segment = CrcTable[(segment ^ item) & 255] ^ (segment >> 8);
                    whole = CrcTable[(whole ^ item) & 255] ^ (whole >> 8);
                }
                count += size;
                if (count > expected) throw new ArticlePayloadException("nntp-yenc-format", I18n.Diagnostic("The yEnc segment is larger than announced.", "d372e1f3d063"));
                progress(count);
                await target.WriteAsync(decoded.AsMemory(0, size), token);
            }
        }

        private static string? Field(string header, string name) => header.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(value => value.StartsWith(name + "=", StringComparison.Ordinal))?[(name.Length + 1)..];
        private static long Number(string header, string name) =>
            long.TryParse(Field(header, name), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                ? number : throw new ArticlePayloadException("nntp-yenc-format", I18n.Diagnostic("Invalid yEnc number field.", "4f2242037208"));
        private static uint? Checksum(string header, string name) => Field(header, name) is not string hex ? null :
            uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value) ? value :
                throw new ArticlePayloadException("nntp-yenc-format", I18n.Diagnostic("Invalid yEnc checksum.", "cd741321524d"));
        private async Task<int> PayloadLine(CancellationToken token)
        {
            try { return await Line(token); }
            catch (Exception error) when (error is IOException or System.Net.Sockets.SocketException)
            {
                throw new ArticlePayloadException("nntp-body-stream", error.Message, error);
            }
        }

        internal Action? Release;

        public async ValueTask DisposeAsync()
        {
            try { await stream.DisposeAsync(); }
            finally { Interlocked.Exchange(ref Release, null)?.Invoke(); }
        }
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(index =>
    {
        var crc = (uint)index;
        for (int bit = 0; bit < 8; bit++) crc = (crc & 1) == 0 ? crc >> 1 : (crc >> 1) ^ 0xedb88320u;
        return crc;
    }).ToArray();
}
