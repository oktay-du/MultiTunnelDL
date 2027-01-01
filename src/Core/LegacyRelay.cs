using System.Net;
using System.Net.Security;
using System.Text;
using System.Threading.Channels;

namespace MultiTunnelDL.Core;

internal sealed record RelayPacket(string Id, string Text);
internal sealed record RelayInput(string Sender, string Id, string Text, string? Transaction, bool Own);

internal static class LegacyRelay
{
    internal static async Task Run(Stream transport, RelayTarget target, ChannelReader<RelayPacket> outbound,
        Action ready, Action<RelayInput> received, Action<string, string> accepted, CancellationToken token)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var connect = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
        connect.CancelAfter(TimeSpan.FromSeconds(22));
        await using var tls = target.TlsName.Length == 0 ? null : new SslStream(transport, leaveInnerStreamOpen: true);
        if (tls is not null) await tls.AuthenticateAsClientAsync(Transport.TlsOptions(target.TlsName), connect.Token);
        Stream wire = (Stream?)tls ?? transport;
        bool irc = target.Kind == "IRC";
        using var reader = irc ? new StreamReader(wire, new UTF8Encoding(false), false, 1024, leaveOpen: true) : null;
        using var writes = new SemaphoreSlim(1);
        string? pending = null;
        bool joined = false;
        bool echo = false;
        bool joining = false;
        if (irc)
        {
            await Irc("CAP LS 302", connect.Token);
            await Irc($"NICK {target.User}", connect.Token);
            await Irc($"USER {target.User} 0 * :MultiTunnelDL", connect.Token);
            while (!joined) await ReadIrc(connect.Token);
        }
        else
        {
            await OpenNapClient.Login(wire, target.User, target.Secret, connect.Token);
            await OpenNapWire.Write(wire, 400, target.Room, connect.Token);
            while (!joined) await ReadOpenNap(connect.Token);
        }
        ready();
        var readerTask = Read();
        var writerTask = Write();
        await Task.WhenAny(readerTask, writerTask);
        await session.CancelAsync();
        await Task.WhenAll(readerTask, writerTask);

        async Task Read()
        {
            while (true)
            {
                if (irc) await ReadIrc(session.Token);
                else await ReadOpenNap(session.Token);
            }
        }

        async Task Write()
        {
            await foreach (var packet in outbound.ReadAllAsync(session.Token))
            {
                Volatile.Write(ref pending, packet.Id);
                if (irc)
                {
                    await Irc($"PRIVMSG {target.Room} :{packet.Text}", session.Token);
                    if (!echo) await Irc($"PING :{packet.Id}", session.Token);
                }
                else await OpenNapWire.Write(wire, 402, target.Room + " " + packet.Text, session.Token);
            }
        }

        async Task ReadOpenNap(CancellationToken cancellation)
        {
            var frame = await OpenNapWire.Read(wire, cancellation);
            if (frame.Code == 405 && frame.Body.Equals(target.Room, StringComparison.OrdinalIgnoreCase)) joined = true;
            if (frame.Code == 404) throw new IOException(I18n.Diagnostic("The OpenNap server has refused to join or message.", "c8ee40385ff6"));
            if (frame.Code == 401 && frame.Body.Equals(target.Room, StringComparison.OrdinalIgnoreCase))
                throw new IOException(I18n.Diagnostic("The OpenNap room has been left.", "e828ef2bc612"));
            if (frame.Code != 403) return;
            var parts = frame.Body.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 3 || !parts[0].Equals(target.Room, StringComparison.OrdinalIgnoreCase)) return;
            var (body, id) = RelayText.Split(parts[2]);
            bool own = parts[1].Equals(target.User, StringComparison.OrdinalIgnoreCase);
            if (own && id is not null && id == Volatile.Read(ref pending))
                accepted(id, "opennap-echo:" + id);
            received(new(parts[1], own && id is not null ? "opennap-echo:" + id : Guid.NewGuid().ToString("N"), body, id, own));
        }

        async Task ReadIrc(CancellationToken cancellation)
        {
            string line = await Line(reader!, cancellation);
            string? messageId = null;
            string? account = null;
            if (line.StartsWith('@') && line.IndexOf(' ') is > 0 and var end)
            {
                foreach (var tag in line[1..end].Split(';'))
                {
                    if (tag.StartsWith("msgid=", StringComparison.Ordinal) && tag.Length <= 206) messageId = tag[6..];
                    if (tag.StartsWith("account=", StringComparison.Ordinal) && tag.Length <= 72) account = tag[8..];
                }
                line = line[(end + 1)..];
            }
            if (line.StartsWith("PING ", StringComparison.Ordinal))
            {
                await Irc("PONG " + line[5..], cancellation);
                return;
            }
            var words = line.Split(' ', 4, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length < 2) return;
            int start = words[0].StartsWith(':') ? 1 : 0;
            string command = words[start];
            if (command == "PONG")
            {
                string? id = Volatile.Read(ref pending);
                if (id is not null && line.EndsWith(" :" + id, StringComparison.Ordinal))
                    accepted(id, "irc-pong:" + id);
                return;
            }
            if (command == "CAP")
            {
                var parts = line.Split(' ', 6, StringSplitOptions.RemoveEmptyEntries);
                string capabilitySet = line.IndexOf(" :", StringComparison.Ordinal) is >= 0 and var listed ? line[(listed + 2)..] : "";
                if (parts.Length >= 4 && parts[3] == "LS" && (parts.Length < 5 || parts[4] != "*"))
                {
                    string[] allowed = ["echo-message", "message-tags", "account-tag"];
                    var offered = capabilitySet.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    var request = allowed.Where(capability => offered.Any(item => item.Split('=')[0] == capability)).ToArray();
                    if (request.Length > 0) await Irc("CAP REQ :" + string.Join(' ', request), cancellation);
                    else await Irc("CAP END", cancellation);
                }
                if (parts.Length >= 4 && parts[3] is "ACK" or "NAK")
                {
                    echo = parts[3] == "ACK" && capabilitySet.Split(' ').Contains("echo-message");
                    await Irc("CAP END", cancellation);
                }
                return;
            }
            if (start == 0) return;
            string user = words[0][1..].Split('!')[0];
            bool own = user.Equals(target.User, StringComparison.OrdinalIgnoreCase);
            if (command == "001") await Irc($"JOIN {target.Room}", cancellation);
            if (command == "JOIN" && own && words.Length >= 3 && words[2].TrimStart(':').Equals(target.Room, StringComparison.OrdinalIgnoreCase))
            {
                if (!target.Public) joined = true;
                else
                {
                    joining = true;
                    await Irc($"MODE {target.Room}", cancellation);
                }
            }
            if (command == "324" && target.Public && words.Length == 4)
            {
                var mode = words[3].Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                if (mode.Length >= 2 && mode[0].Equals(target.Room, StringComparison.OrdinalIgnoreCase))
                {
                    if (mode[1].Any(flag => flag is 'i' or 's' or 'p' or 'k'))
                        throw new IOException(I18n.Diagnostic("A private, secret or encrypted IRC channel remains outside the public bridge.", "cc417db8878f"));
                    if (joining) joined = true;
                }
            }
            if (command == "MODE" && target.Public && words.Length == 4 && words[2].Equals(target.Room, StringComparison.OrdinalIgnoreCase) &&
                words[3].Split(' ')[0] is { Length: > 0 } updated && updated.Contains('+') &&
                updated.Any(flag => flag is 'i' or 's' or 'p' or 'k'))
                throw new IOException(I18n.Diagnostic("The IRC channel is now restricted.", "65dd50ce5827"));
            if (command == "PART" && own || command == "KICK" && words.Length >= 4 &&
                words[3].Split(' ')[0].Equals(target.User, StringComparison.OrdinalIgnoreCase))
                throw new IOException(I18n.Diagnostic("The IRC channel was abandoned.", "347f80087082"));
            if (command == "NICK" && own) throw new IOException(I18n.Diagnostic("The IRC server has changed the active name.", "6ccaf6ebfc4b"));
            if (command is "403" or "404" or "407" or "431" or "432" or "433" or "442" or "464" or "471" or "473" or "474" or "475")
                throw new IOException($"{I18n.Diagnostic("IRC has refused to join or message (", "d8d159dbd7f3")}{command}).");
            if (command != "PRIVMSG" || words.Length != 4 || !words[2].Equals(target.Room, StringComparison.OrdinalIgnoreCase))
                return;
            var (body, idTag) = RelayText.Split(words[3].TrimStart(':'));
            string receipt = messageId ?? (own && idTag is not null ? "irc-echo:" + idTag : Guid.NewGuid().ToString("N"));
            if (own && idTag is not null && idTag == Volatile.Read(ref pending)) accepted(idTag, receipt);
            received(new(account is { Length: > 0 } and not "*" ? account : user, receipt, body, idTag, own));
        }

        async Task Irc(string text, CancellationToken cancellation)
        {
            byte[] data = Encoding.UTF8.GetBytes(text + "\r\n");
            if (data.Length > 512) throw new IOException(I18n.Diagnostic("The message exceeds the IRC limit.", "76a0d23c8ecf"));
            await writes.WaitAsync(cancellation);
            try { await wire.WriteAsync(data, cancellation); }
            finally { writes.Release(); }
        }
    }

    private static async Task<string> Line(StreamReader reader, CancellationToken token)
    {
        var line = new StringBuilder();
        char[] cell = new char[1];
        while (await reader.ReadAsync(cell.AsMemory(), token) > 0)
        {
            if (cell[0] == '\n') return line.ToString().TrimEnd('\r');
            if (line.Length >= 8192) throw new InvalidDataException(I18n.Diagnostic("The IRC line is too long.", "b497243821d9"));
            line.Append(cell[0]);
        }
        throw new EndOfStreamException(I18n.Diagnostic("IRC connection terminated.", "e86b5e61bc10"));
    }
}
