using System.Text.Json;
using MultiTunnelDL.Core;

try
{
    args=LocalUsers.SelectFromArguments(args);
    if (args.Length is < 2 or > 3 || !int.TryParse(args[0], out var port) || port is < 1024 or > 65535)
        throw new FormatException(I18n.Diagnostic("Call: multitunneldl-api <Port 1024–65535> <Tokenfile> [Webhook File]", "728aac470d56"));
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, key) => { key.Cancel = true; stop.Cancel(); };
    await LocalTaskApi.Listen(port, Path.GetFullPath(args[1]), args.Length == 3 ? Path.GetFullPath(args[2]) : null, stop.Token);
    return 0;
}
catch (Exception error)
{
    Console.WriteLine(JsonSerializer.Serialize(new Reply(false, null, error.Message), Storage.Json));
    return 1;
}
