using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using MultiTunnelDL.Core;

internal static class IrcChecks
{
    internal static async Task Run()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = stop.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var addr = (IPEndPoint)listener.LocalEndpoint;
        var outbound = Channel.CreateUnbounded<string>();
        var incoming = Channel.CreateUnbounded<string>();
        await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
        var running = engine.IrcChat(addr.ToString(), "", "testnick", "#example", outbound.Reader,
            line => incoming.Writer.TryWrite(line), token);
        using var session = await listener.AcceptTcpClientAsync(token);
        await using var stream = session.GetStream();
        using var input = new StreamReader(stream, leaveOpen: true);
        await using var output = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true)
            { AutoFlush = true, NewLine = "\r\n" };
        await Check("NICK testnick");
        await Check("USER testnick 0 * :MultiTunnelDL");
        await output.WriteLineAsync("PING :sample");
        await Check("PONG :sample");
        await output.WriteLineAsync(":server 001 testnick :Welcome");
        await Check("JOIN #example");
        await output.WriteLineAsync(":testnick!u@host JOIN :#example");
        await output.WriteLineAsync(":another!u@host PRIVMSG #example :hello");
        await outbound.Writer.WriteAsync("reply", token);
        await Check("PRIVMSG #example :reply");
        while (await incoming.Reader.ReadAsync(token) != "<another> hello") { }
        outbound.Writer.TryComplete();
        await running;
        Console.WriteLine("IRC registration, PING/PONG, channel join and two-way messages passed.");

        async Task Check(string expected)
        {
            if (await input.ReadLineAsync(token) != expected)
                throw new InvalidOperationException("IRC frame missing: " + expected);
        }
    }
}
