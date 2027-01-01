using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using MultiTunnelDL.Core;

internal static class ExtensionPackageOfflineChecks
{
    internal static Task Run(string folder) => NzbLoopbackOfflineChecks.WithEmptyStorage(folder, CheckWorkflow);

    private static async Task CheckWorkflow(string directory)
    {
        await GopeedStoreChecks.Run();
        await GopeedFetchChecks.Run();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var token = deadline.Token;
        const string address = "https://fixture.invalid/output";
        byte[] bundle = Bundle("""
            gopeed.events.onResolve(ctx => {
                ctx.res = { files: [{ name: "fixture.bin", req: { url: ctx.req.url } }] };
            });
            """);
        string digest = Convert.ToHexStringLower(SHA256.HashData(bundle));
        string path = Path.Combine(directory, digest + ".zip");
        await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            await file.WriteAsync(bundle, token);
        try
        {
            string? expected = Engine.ManagedPluginArchiveSha256(path, directory);
            if (expected != digest || Engine.ManagedPluginArchiveSha256(path, Path.GetDirectoryName(directory)!) is not null)
                throw new InvalidOperationException("Only the content-addressed bundle in the configured package directory should be pinned.");
            var manifests = await GopeedManifest.ReadArchive(new MemoryStream(bundle), token, packages: null);
            var result = await GopeedResolver.Execute(path, address, null, token, null, null, expectedArchiveSha256: expected);
            if (manifests is not [{ Scripts: [{ Event: "onResolve", ContentHash.Length: 64 }] }] ||
                result.Files is not [{ Name: "fixture.bin", Url: address }])
                throw new InvalidOperationException("The original package must declare and run its verified hook.");

            await File.WriteAllBytesAsync(path, Bundle("""
                gopeed.events.onResolve(async ctx => {
                    await fetch(ctx.req.url);
                    throw Error("An altered hook ran.");
                });
                """), token);
            bool startedRequest = false;
            try
            {
                await GopeedResolver.Execute(path, address, (_, _, _, _) =>
                {
                    startedRequest = true;
                    throw new InvalidOperationException("Unexpected script request.");
                }, token, null, null, expectedArchiveSha256: expected);
                throw new InvalidOperationException("An altered installed package was accepted.");
            }
            catch (ExtensionPackageChangedException) when (!startedRequest) { }
            Console.WriteLine("The original extension preview ran and a changed installed bundle was blocked before JavaScript execution.");
        }
        finally { File.Delete(path); }
    }

    private static byte[] Bundle(string javascript)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write("manifest.json", """
                {"name":"package-fixture","title":"Fixture","version":"1","scripts":[
                  {"event":"onResolve","entry":"index.js","match":{"urls":["https://fixture.invalid/*"]}}]}
                """);
            Write("index.js", javascript);

            void Write(string name, string text)
            {
                using var member = archive.CreateEntry(name).Open();
                member.Write(Encoding.UTF8.GetBytes(text));
            }
        }
        return output.ToArray();
    }
}
