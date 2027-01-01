using System.Buffers.Binary;
using System.Text.Json;
using MultiTunnelDL.Core;

internal static class BrowserBridge
{
    internal const string Origin = "chrome-extension://kdbjnlmbmmogemfpmkhjafbkgecnclpf/";
    public static async Task<int> Run(CancellationToken token)
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        byte[] header = new byte[4];
        Reply reply;
        try
        {
            await input.ReadExactlyAsync(header, token);
            var size = BinaryPrimitives.ReadInt32LittleEndian(header);
            if (size is < 2 or > 65536) throw new FormatException(I18n.Diagnostic("Invalid browser message.", "bc9cb82d001a"));
            byte[] data = new byte[size];
            await input.ReadExactlyAsync(data, token);
            using var json = JsonDocument.Parse(data);
            var operation = json.RootElement.GetProperty("action").GetString();
            var command = operation switch
            {
                "queue-batch" => new[] { "stage-browser-batch", json.RootElement.GetProperty("entries").GetRawText() },
                "downloads" => new[] { "browser-tasks" },
                "capture-policy" => new[] { "browser-download-policy" },
                "queue-auto" when json.RootElement.TryGetProperty("captureId", out var capture) && capture.ValueKind == JsonValueKind.String
                    => new[] { "stage-browser-auto", Link(), capture.GetString()! },
                "queue-auto" => new[] { "stage-browser-auto", Link() },
                "queue" when json.RootElement.TryGetProperty("kind", out var hint) &&
                    hint.ValueKind == JsonValueKind.String && hint.GetString() is "torrent" or "nzb" or "hls" or "dash"
                    => new[] { "stage-browser-link", Link(), hint.GetString()! },
                "queue" => new[] { "stage-browser-link", Link() },
                "inspect" => new[] { "inspect-link", Link() },
                _ => throw new FormatException(I18n.Diagnostic("Unknown browser command.", "bfc5949a80d4"))
            };
            reply = operation == "inspect" ? await LocalEngine.Run(command, token) : await Commands.Send(command, token);
            string Link() => json.RootElement.GetProperty("url").GetString() ?? "";
        }
        catch (Exception error) when (error is FormatException or IOException or TimeoutException or
            JsonException or InvalidOperationException or KeyNotFoundException)
        { reply = new(false, null, error.Message); }

        var result = JsonSerializer.SerializeToUtf8Bytes(reply, Storage.Json);
        BinaryPrimitives.WriteInt32LittleEndian(header, result.Length);
        await output.WriteAsync(header, token);
        await output.WriteAsync(result, token);
        return reply.Ok ? 0 : 1;
    }
}
