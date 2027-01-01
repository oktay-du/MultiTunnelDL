using System.IO.Compression;
using System.Text;
using MultiTunnelDL.Core;

internal static class GopeedStoreChecks
{
    internal static async Task Run()
    {
        var bundled = Engine.BundledCommunityStore();
        Check(bundled.Length == 38 && bundled.All(entry => entry.IsCommunity && entry.UpdatedAt.HasValue) &&
            bundled.Select(entry => entry.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() == bundled.Length,
            "The bundled snapshot exposes every distinct third-party catalog entry");
        const string commit = "0123456789abcdef0123456789abcdef01234567";
        var (entries, more) = Engine.ParseGopeedStore(Encoding.UTF8.GetBytes($$"""
            {"data":[
              {"id":"local@sample","title":"Fixture","version":"1.0.0","repoFullName":"local/repo","directory":"add-on",
               "commitSha":"{{commit}}","installCount":8,"stars":4},
              {"id":"local@root","title":"Root","version":"1.0.0","repoFullName":"local/repo","directory":null,"commitSha":"{{commit}}"},
              {"id":"local@bad","title":"Unsafe","version":"1.0.0","repoFullName":"local/repo","directory":"../add-on","commitSha":"{{commit}}"},
              {"id":"local@bad2","title":"Unsafe","version":"1.0.0","repoFullName":"local/repo","directory":true,"commitSha":"{{commit}}"},
              {"id":"local@bad3","title":"Unsafe","version":"1.0.0","repoFullName":"local/repo?ref=main","commitSha":"{{commit}}"}
            ],"pagination":{"hasNext":true} }
            """));
        Check(more && entries is [{ Id: "local@sample", InstallCount: 8, Stars: 4 }, { Id: "local@root", Directory: "" }],
            "The catalog accepts pinned root and subdirectory records and ignores unsafe metadata");
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write($"repo-{commit}/add-on/manifest.json", """
                {"name":"sample","author":"local","title":"Fixture","version":"1.0.0",
                 "scripts":[{"event":"onResolve","match":{"urls":["https://example.test/*"]},"entry":"index.js"}]}
                """);
            Write($"repo-{commit}/add-on/index.js", "throw Error('fixture only');");
            Write($"repo-{commit}/other/manifest.json", "intentionally invalid");
            Write($"repo-{commit}/add-on/unused.js", "throw Error('unused');");

            void Write(string name, string contents)
            {
                using var output = new StreamWriter(zip.CreateEntry(name).Open());
                output.Write(contents);
            }
        }
        var (manifest, package) = await Engine.ReadStorePackage(entries[0], buffer.ToArray(), default);
        Check(manifest is { Enabled: false, PackageKey: not null, Repository: "https://github.com/local/repo", StoreDirectory: "add-on" },
            "New installations contain an inactive reduced package");
        using var installed = new ZipArchive(new MemoryStream(package));
        Check(installed.Entries.Select(item => item.FullName).SequenceEqual(["manifest.json", "index.js"]),
            "Only the selected manifest and its declared script are imported");
        await Reject(entries[0] with { Version = "2.0.0" });
        await Reject(entries[0] with { Id = "local@different" });
        await Reject(entries[0] with { Directory = ".." });
        Console.WriteLine("Gopeed catalog validation and pinned package selection verified.");

        async Task Reject(GopeedStoreEntry entry)
        {
            try { await Engine.ReadStorePackage(entry, buffer.ToArray(), default); }
            catch (Exception error) when (error is IOException or FormatException) { return; }
            throw new InvalidOperationException("The selected Store metadata must match the package.");
        }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
    }
}
