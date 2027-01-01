using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;

namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    public async Task IrcChat(string endpoint, string tlsName, string nick, string channel,
        ChannelReader<string> messages, Action<string> show, CancellationToken token)
    {
        if (!IPEndPoint.TryParse(endpoint, out var server) || server.AddressFamily != AddressFamily.InterNetwork || server.Port == 0)
            throw new FormatException(I18n.Diagnostic("Enter IRC endpoint as IPv4:Port.", "1b7b9d8febfe"));
        if (!OpenNapWire.Atom(nick) || !OpenNapWire.Atom(channel) || channel[0] is not ('#' or '!'))
            throw new FormatException(I18n.Diagnostic("Enter IRC names and a channel with # or !.", "8ca5a71db3fe"));
        if (tlsName.Length > 0 && Uri.CheckHostName(tlsName) != UriHostNameType.Dns)
            throw new FormatException(I18n.Diagnostic("Enter the DNS name for the IRC-TLS certificate check.", "97e9343ec724"));
        using var session = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
        await UseProtectedLegacyTcp(server, Chat, session.Token);

        async Task<bool> Chat(OpenNapClient.Connect connect)
        {
            using var handshake = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
            handshake.CancelAfter(TimeSpan.FromSeconds(20));
            await using var tcp = await connect(server, handshake.Token);
            await using var tls = tlsName.Length == 0 ? null : new SslStream(tcp, leaveInnerStreamOpen: true);
            if (tls is not null)
                await tls.AuthenticateAsClientAsync(Transport.TlsOptions(tlsName), handshake.Token);
            await IrcSession.Run((Stream?)tls ?? tcp, nick, channel, messages, show, session.Token);
            return true;
        }
    }
}

internal static class IrcSession
{
    internal static async Task Run(Stream stream, string nick, string channel, ChannelReader<string> messages,
        Action<string> show, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var writes = new SemaphoreSlim(1);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reader = new StreamReader(stream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false,
            bufferSize: 1024, leaveOpen: true);
        using var register = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        register.CancelAfter(TimeSpan.FromSeconds(30));
        using var timeout = register.Token.Register(() => ready.TrySetCanceled(register.Token));
        await Send($"NICK {nick}", register.Token);
        await Send($"USER {nick} 0 * :MultiTunnelDL", register.Token);
        var receive = Receive();
        var send = SendMessages();
        await Task.WhenAny(receive, send);
        await stop.CancelAsync();
        try { await Task.WhenAll(receive, send); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested && ready.Task.IsCompletedSuccessfully) { }

        async Task Send(string line, CancellationToken cancellation)
        {
            byte[] buffer = Encoding.UTF8.GetBytes(line + "\r\n");
            if (buffer.Length > 512) throw new IOException(I18n.Diagnostic("IRC message exceeds 512 bytes.", "2018474e5535"));
            await writes.WaitAsync(cancellation);
            try { await stream.WriteAsync(buffer, cancellation); }
            finally { writes.Release(); }
        }

        async Task SendMessages()
        {
            await ready.Task;
            await foreach (var body in messages.ReadAllAsync(stop.Token))
            {
                if (body.Length == 0 || body.Any(char.IsControl) ||
                    Encoding.UTF8.GetByteCount($"PRIVMSG {channel} :{body}\r\n") > 512)
                { show("Message is too long or contains control characters."); continue; }
                await Send($"PRIVMSG {channel} :{body}", stop.Token);
                show($"<{nick}> {body}");
            }
        }

        async Task Receive()
        {
            char[] one = new char[1];
            var line = new StringBuilder();
            while (await reader.ReadAsync(one.AsMemory(), stop.Token) > 0)
            {
                if (one[0] != '\n')
                {
                    if (line.Length >= 8192) throw new IOException(I18n.Diagnostic("IRC response line is too long.", "4870a784054e"));
                    line.Append(one[0]);
                    continue;
                }
                string text = line.ToString().TrimEnd('\r');
                line.Clear();
                if (text.StartsWith("PING ", StringComparison.Ordinal))
                {
                    await Send("PONG " + text[5..], stop.Token);
                    continue;
                }
                var parts = text.Split(' ', 4, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2 || parts[0][0] != ':') continue;
                if (parts[1] == "001")
                    await Send($"JOIN {channel}", stop.Token);
                if (parts[1] == "JOIN" && parts[0][1..].Split('!')[0].Equals(nick, StringComparison.OrdinalIgnoreCase))
                {
                    ready.TrySetResult();
                    register.CancelAfter(Timeout.InfiniteTimeSpan);
                    show("Enter the Channel " + channel);
                }
                if (parts[1] is "403" or "431" or "432" or "433" or "464" or "471" or "473" or "474" or "475")
                    throw new IOException($"{I18n.Diagnostic("IRC application or channel joining rejected (", "9d7cfbb0d342")}{parts[1]}).");
                if (parts.Length >= 4 && parts[1] == "PRIVMSG" &&
                    (parts[2].Equals(channel, StringComparison.OrdinalIgnoreCase) || parts[2].Equals(nick, StringComparison.OrdinalIgnoreCase)))
                    show($"<{parts[0][1..].Split('!')[0]}> {parts[3].TrimStart(':')}");
            }
            throw new EndOfStreamException(I18n.Diagnostic("IRC connection terminated.", "e86b5e61bc10"));
        }
    }
}
