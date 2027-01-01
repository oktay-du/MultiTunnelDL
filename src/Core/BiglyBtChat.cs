using System.Buffers.Text;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record BiglyBtChatLink(string Network, string Channel, string ChatUri, string BiglyBtUri);
public sealed record BiglyBtChatPreview(string Network, string Channel, string ChatUri, string BiglyBtUri, int LocalPort, string Revision);
public sealed class BiglyBtChatRevisionException() : IOException(I18n.Diagnostic("Channel, chat network or local port have been changed since the preview.", "33a2b53eac8a"));

public sealed class BiglyBtChatTransferException(string code, string phase, string message, DateTimeOffset? requestSentAt = null,
    Exception? inner = null) : IOException(message, inner)
{
    public string Code { get; } = code;
    public string Phase { get; } = phase;
    public DateTimeOffset? RequestSentAt { get; } = requestSentAt;
    public string RequestState => RequestSentAt is not null ? "sent" : Phase == "send" ? "uncertain" : "not-sent";
}

public sealed record BiglyBtChatHandoff(int LocalPort, string Network, string Channel, string Detail)
{
    public string Acknowledgement { get; init; } = "start-server";
    public string? Revision { get; init; }
    public DateTimeOffset? RequestSentAt { get; init; }
    public DateTimeOffset? AcknowledgedAt { get; init; }
}

public static class BiglyBtChat
{
    public const int DefaultPort = 6880;
    private const string StartServer = "Azureus Start Server Access";
    private static readonly byte[] ReplyPrefix = Encoding.ASCII.GetBytes(StartServer + ";");
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static BiglyBtChatLink Create(string network, string channel) => Build(network, channel.Trim());

    private static BiglyBtChatLink Build(string network, string name)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl) || Utf8.GetByteCount(name) > 512)
                throw new FormatException(I18n.Diagnostic("Provide a valid BiglyBT channel name or channel key.", "1972a0379338"));
        }
        catch (EncoderFallbackException error) { throw new FormatException(I18n.Diagnostic("Invalid characters in the BiglyBT channel name.", "142fa6e2f87f"), error); }

        bool i2p = network.Trim().ToLowerInvariant() switch
        {
            "public" => false,
            "i2p" or "anon" => true,
            _ => throw new FormatException(I18n.Diagnostic("Select for BiglyBT Public or I2P.", "c9ac4f64b490"))
        };
        string raw = (i2p ? "chat:anon?" : "chat:?") + Uri.EscapeDataString(name);
        return new(i2p ? "I2P" : "Public", name, raw, "azplug:?id=azbuddy&arg=" + Uri.EscapeDataString(raw));
    }

    public static BiglyBtChatLink Parse(string input)
    {
        string text = input.Trim();
        if (text.Length is 0 or > 8192 || text.Any(char.IsControl))
            throw new FormatException(I18n.Diagnostic("Specify a valid BiglyBT chat link.", "c72cce7b8cb9"));
        if (text.StartsWith("azplug:?", StringComparison.OrdinalIgnoreCase))
        {
            string[] fields = text[8..].Split('&');
            if (fields.Length != 2 || !fields.Contains("id=azbuddy", StringComparer.OrdinalIgnoreCase) ||
                fields.FirstOrDefault(field => field.StartsWith("arg=", StringComparison.OrdinalIgnoreCase)) is not { } target)
                throw new FormatException(I18n.Diagnostic("The link must point to a BiglyBT chat channel.", "386aead9ccd6"));
            text = Decode(target[4..]);
        }
        if (text.StartsWith("chat:?", StringComparison.OrdinalIgnoreCase)) return Build("public", Channel(text[6..]));
        if (text.StartsWith("chat:anon?", StringComparison.OrdinalIgnoreCase)) return Build("i2p", Channel(text[10..]));
        if (text.StartsWith("chat:anon:?", StringComparison.OrdinalIgnoreCase)) return Build("i2p", Channel(text[11..]));
        throw new FormatException(I18n.Diagnostic("Specify a BiglyBT chat link with chat: or azplug:.", "28c0ef73a0a6"));
    }

    public static BiglyBtChatPreview Preview(string input, int localPort = DefaultPort) => Preview(Parse(input), localPort);

    public static BiglyBtChatPreview Preview(BiglyBtChatLink link, int localPort = DefaultPort)
    {
        if (localPort is < 1024 or > 65535)
            throw new FormatException(I18n.Diagnostic("Choose a local BiglyBT port between 1024 and 65535.", "f2c0a47a29d3"));
        var canonical = Build(link.Network, link.Channel);
        string key = FormattableString.Invariant($"{localPort}|{canonical.ChatUri}");
        string revision = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        return new(canonical.Network, canonical.Channel, canonical.ChatUri, canonical.BiglyBtUri, localPort, revision);
    }

    internal static BiglyBtChatPreview ConfirmPreview(BiglyBtChatLink link, int localPort, string? expectedRevision)
    {
        var preview = Preview(link, localPort);
        if (expectedRevision is not null && !preview.Revision.Equals(expectedRevision, StringComparison.OrdinalIgnoreCase))
            throw new BiglyBtChatRevisionException();
        return preview;
    }

    public static async Task<BiglyBtChatHandoff> Open(string input, int localPort, CancellationToken token, string? expectedRevision = null)
    {
        var link = Parse(input);
        if (!Engine.NetworkPermits(Storage.Read().Settings, link.Network=="I2P"?"torrent-i2p":"torrent","chat"))
            throw new IOException(I18n.Diagnostic("Chat transfer under network functions blocked.", "80c97dabc7e2"));
        var preview = ConfirmPreview(link, localPort, expectedRevision);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(6));
        OfflineTestGuard.RequireLive();
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        string phase = "connect";
        DateTimeOffset? sentAt = null;
        try
        {
            await socket.ConnectAsync(IPAddress.Loopback, localPort, deadline.Token);
            await using var stream = new NetworkStream(socket);
            phase = "send";
            await Handoff(stream, link, deadline.Token, sent =>
            { sentAt = sent; phase = "acknowledgement"; });
            return new(localPort, link.Network, link.Channel, "Channel Link Sent · The local BiglyBT launch server has responded.")
            { Revision = preview.Revision, RequestSentAt = sentAt, AcknowledgedAt = DateTimeOffset.UtcNow };
        }
        catch (OperationCanceledException error) when (token.IsCancellationRequested && phase != "connect")
        {
            throw sentAt.HasValue
                ? new BiglyBtChatTransferException("biglybt_chat_cancelled_after_send", phase,
                    "The channel link was sent. Waiting for local confirmation was canceled.", sentAt, error)
                : new BiglyBtChatTransferException("biglybt_chat_cancelled_during_send", phase,
                    "The shipment has been cancelled. The reception at the local BiglyBT service is unclear.", inner: error);
        }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
        {
            throw new BiglyBtChatTransferException("biglybt_chat_timeout", phase,
                phase switch
                {
                    "connect" => "The connection to the local BiglyBT service has reached the time limit.",
                    "send" => "The time limit was reached when the shipment took place.",
                    _ => "The local start server was not confirmed."
                }, sentAt, error);
        }
        catch (SocketException error) when (error.SocketErrorCode == SocketError.ConnectionRefused)
        {
            throw new BiglyBtChatTransferException("biglybt_chat_port_unavailable", phase,
                "At the selected local port, no running BiglyBT can be reached.", sentAt, error);
        }
        catch (Exception error) when (error is SocketException or IOException && error is not BiglyBtChatTransferException)
        {
            throw new BiglyBtChatTransferException("biglybt_chat_io_error", phase,
                "Connection to the local BiglyBT launch server has been interrupted.", sentAt, error);
        }
    }

    internal static async Task Handoff(Stream stream, BiglyBtChatLink link, CancellationToken token, Action<DateTimeOffset>? sent = null)
    {
        await stream.WriteAsync(Request(link), token);
        var sentAt = DateTimeOffset.UtcNow;
        sent?.Invoke(sentAt);
        byte[] reply = new byte[ReplyPrefix.Length];
        try { await stream.ReadExactlyAsync(reply, token); }
        catch (EndOfStreamException error)
        {
            throw new BiglyBtChatTransferException("biglybt_chat_ack_missing", "acknowledgement",
                "The local port did not send a full confirmation.", sentAt, error);
        }
        if (!reply.AsSpan().SequenceEqual(ReplyPrefix))
            throw new BiglyBtChatTransferException("biglybt_chat_ack_invalid", "acknowledgement",
                "At the chosen local port, another service responded.", sentAt);
    }

    internal static byte[] Request(BiglyBtChatLink link)
    {
        string escaped = link.BiglyBtUri.Replace("&", "&&", StringComparison.Ordinal).Replace(";", "&;", StringComparison.Ordinal);
        return Encoding.UTF8.GetBytes(StartServer + ";args;" + escaped + ";\n");
    }

    private static string Channel(string query)
    {
        var name = query.StartsWith("key=", StringComparison.OrdinalIgnoreCase) ? query[4..] : query;
        if (name.AsSpan().ContainsAny('&', '='))
            throw new FormatException(I18n.Diagnostic("Specify a BiglyBT chat link with exactly one channel key.", "05b600fabf49"));
        return Decode(name);
    }

    private static string Decode(string value)
    {
        try
        {
            byte[] bytes = Utf8.GetBytes(value);
            int length = 0;
            for (int i = 0; i < bytes.Length; i++)
            {
                byte next = bytes[i];
                if (next == '%')
                {
                    if (i + 2 >= bytes.Length || !Utf8Parser.TryParse(bytes.AsSpan(i + 1, 2), out next, out int consumed, 'X') ||
                        consumed != 2)
                        throw new FormatException(I18n.Diagnostic("The BiglyBT chat link contains an invalid URL encoding.", "d93de3615b0f"));
                    i += 2;
                }
                else if (next == '+') next = (byte)' ';
                bytes[length++] = next;
            }
            return Utf8.GetString(bytes, 0, length);
        }
        catch (Exception error) when (error is EncoderFallbackException or DecoderFallbackException)
        { throw new FormatException(I18n.Diagnostic("The BiglyBT chat link contains invalid UTF-8 characters.", "8fed041433ab"), error); }
    }
}
