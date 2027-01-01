using System.IO.Compression;
using System.Net;
using System.Text.Json;
using MultiTunnelDL.Core;

internal static class QbitPackageChecks
{
    internal static async Task Run(string directory)
    {
        var path = Path.Combine(directory, "package.zip");
        MakeZip(path, ["Release/first.py", "Release/second.py", "Release/__init__.py"]);
        var digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
        var preview = await Engine.PreviewQbitPythonPackage(path, digest.ToUpperInvariant(), default);
        if (preview is not { ExpectedHashMatched: true, Scripts: [{ Id: "first" }, { Id: "second" }] } || preview.Sha256 != digest)
            throw new Exception("The local package preview did not identify the exact archive and its two scripts.");
        try
        {
            using var invalidHash = await QbitPythonPackage.Open(path, default, new string('0', 64));
            throw new Exception("The package was accepted despite a mismatched SHA-256.");
        }
        catch (IOException error) when (error.Message.Contains("SHA-256", StringComparison.Ordinal)) { }
        string[] staged;
        using (var package = await QbitPythonPackage.Open(path, default, digest))
        {
            staged = package.Files.ToArray();
            if (!staged.Select(Path.GetFileName).SequenceEqual(["first.py", "second.py"]) || staged.Any(file => !File.Exists(file)))
                throw new Exception("The local qBittorrent package was not staged as individual scripts.");
            using var fixture = new ClientFixture(staged);
            using var http = new HttpClient(fixture);
            var result = await Services.InstallQbitPackage(http, new Uri("http://127.0.0.1:8080"), package, default);
            if (result.Installed is not [{ Id: "first" }, { Id: "second" }] || result.Issues.Length != 0 || result.VerifiedPackageSha256 != digest)
                throw new Exception("qBittorrent did not confirm both local files with the verified archive receipt.");
            var repeated = await Services.InstallQbitPackage(http, new Uri("http://127.0.0.1:8080"), package, default);
            if (repeated.Installed.Length != 0 || repeated.Issues.Length != 2)
                throw new Exception("An existing external plugin must not be reported as freshly verified.");
            var states = Engine.ReadQbitPluginStates("""
                [{"id":"first","enabled":false},{"id":"second","enabled":true},{"id":"absent","enabled":true}]
                """u8.ToArray());
            var selection = await Services.ConfigureQbitStates(http, new Uri("http://127.0.0.1:8080"), states, default);
            if (selection.Changed is not ["first"] || selection.Missing is not ["absent"] || selection.Unconfirmed.Length != 0 ||
                selection.Plugins is not [{ Id: "first", Enabled: false }, { Id: "second", Enabled: true }])
                throw new Exception("Imported plugin states did not change just the configured installed plugin.");
            var activated = await Services.ConfigureQbitPlugin(http, new Uri("http://127.0.0.1:8080"), "first", true, default);
            if (activated is not [{ Id: "first", Enabled: true }, { Id: "second", Enabled: true }])
                throw new Exception("Enabling a disabled plugin failed or disabled a second plugin.");
        }
        if (staged.Any(File.Exists)) throw new Exception("Staging copies survived package cleanup.");
        foreach (string[] entries in new[] { new[] { "../bad.py" }, new[] { "one/clash.py", "two/CLASH.py" } })
        {
            var invalid = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".zip");
            MakeZip(invalid, entries);
            try
            {
                using var ignored = await QbitPythonPackage.Open(invalid, default);
                throw new Exception("The Python package accepted an unsafe name or a collision.");
            }
            catch (FormatException) { }
        }
        try
        {
            Engine.ReadQbitPluginStates("""[{"id":"first"}]"""u8.ToArray());
            throw new Exception("A missing state in the input defaulted to disabled.");
        }
        catch (JsonException) { }
        Console.WriteLine("Local qBittorrent Python packages and activation states confirmed using a simulated WebUI.");
    }

    private static void MakeZip(string path, string[] names)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var name in names)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write("class fixture: pass\n");
        }
    }

    private sealed class ClientFixture(string[] paths) : HttpMessageHandler
    {
        private readonly Dictionary<string, bool> installed = [];
        private bool? pending;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/installPlugin", StringComparison.Ordinal))
            {
                var form = await request.Content!.ReadAsStringAsync(token);
                if (!form.StartsWith("sources=", StringComparison.Ordinal)) throw new Exception("No source in mocked install request.");
                var file = WebUtility.UrlDecode(form["sources=".Length..]);
                if (!paths.Contains(file) || !File.Exists(file)) throw new Exception("A local qBittorrent script path was not staged.");
                installed.Add(Path.GetFileNameWithoutExtension(file), true);
                return new(HttpStatusCode.OK);
            }
            if (path.EndsWith("/enablePlugin", StringComparison.Ordinal))
            {
                var form = await request.Content!.ReadAsStringAsync(token);
                pending = form switch
                {
                    "names=first&enable=false" => false,
                    "names=first&enable=true" => true,
                    _ => throw new Exception("Unexpected plugin update.")
                };
                return new(HttpStatusCode.OK);
            }
            if (!path.EndsWith("/search/plugins", StringComparison.Ordinal)) throw new Exception("Unexpected offline qBittorrent API call.");
            var json = JsonSerializer.Serialize(installed.Select(item => new { name = item.Key, fullName = item.Key, enabled = item.Value }));
            if (pending is bool enabled)
            {
                installed["first"] = enabled;
                pending = null;
            }
            return new(HttpStatusCode.OK) { Content = new StringContent(json) };
        }
    }
}
