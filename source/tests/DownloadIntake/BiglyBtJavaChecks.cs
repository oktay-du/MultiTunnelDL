using System.Net;
using MultiTunnelDL.Core;

internal static class BiglyBtJavaChecks
{
    internal static async Task Run(string directory, string java)
    {
        const string digest = "0123456789abcdef0123456789abcdef01234567";
        const string input = """
            {"vuze":{"components":[{"type":1,"content":{"type":1,"name":"Java Test",
            "web.search_url_format":"https://indexer.example/search?q=%s",
            "regex.pattern":"(?<title>[a-z]++)::([0-9a-f]{40})",
            "web.maps":[{"field":1,"name":"${1,ucase}"},{"field":200,"name":"2"}]}}]}}
            """;
        var file = Path.Combine(directory, "java-template.vuze");
        await File.WriteAllTextAsync(file, input);
        await using var engine = new Engine(false, allowLocalTestProxy: false, offlineFixture: true);
        await engine.SaveBiglyBtJavaPath(java);
        var installed = await engine.ImportBiglyBtTemplates(file, default);
        if (installed is not [{ Name: "Java Test" }])
            throw new Exception("The Java-only regex template was not imported.");
        var stored = Storage.Read();
        if (stored.Settings.BiglyBtJavaPath != java)
            throw new Exception("The Java path was not saved.");
        using var http = new HttpClient(new TemplateFixture("sample::" + digest));
        var results = await Services.Search(stored.Services.Single(service => service.Name == "Java Test"),
            http, "sample", default, biglyBtJava: stored.Settings.BiglyBtJavaPath);
        if (results is not [{ Title: "SAMPLE", InfoHash: digest }])
            throw new Exception("Named Java groups, possessive quantifiers or BiglyBT mapping did not match.");
        try
        {
            await BiglyBtJavaRegex.Groups(java, ["["], default);
            throw new Exception("An invalid Java regex passed validation.");
        }
        catch (FormatException error) when (error.Message.Contains("in Java", StringComparison.Ordinal)) { }

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try
        {
            await BiglyBtJavaRegex.Groups(java, ["a"], cancelled.Token);
            throw new Exception("A cancelled Java regex operation started.");
        }
        catch (OperationCanceledException) { }
        Console.WriteLine("Java regex import, mapping and search passed using a local JDK and in-memory data.");
    }

    private sealed class TemplateFixture(string text) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request, Content = new StringContent(text) });
    }
}
