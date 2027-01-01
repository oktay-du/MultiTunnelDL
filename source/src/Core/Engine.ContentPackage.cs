using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

// Only opaque choices from completed jobs are accepted. A label is never an instruction
// to enumerate a parent folder. Extracted files require a separate opt-in on the anchor.
public sealed record ContentPackageRequest(string Id, string Action = "options", bool Extracted = false,
    string[]? Choices = null, string? ExpectedRevision = null, string? Destination = null);
public sealed record ContentPackageOption(string Choice, string JobId, string Name, string Kind, bool Saved);
public sealed record ContentPackageView(string Id, ContentPackageOption[] Options, string? SavedKey,
    int SavedCount, string? SavedRevision, ContentIdentity? Preview = null, string? Revision = null,
    RelocationPreview? Relocation = null, ContentSlot[]? Slots = null, PackageReview? Review = null);
internal sealed record SavedContentPackage(string[] Choices, string Key, string Revision);

public sealed partial class Engine
{
    private sealed record PackageSource(DownloadItem Job, ContentPackageOption Option, string Path);

    private static string PackageFingerprint(object data) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(data)));

    private static bool CanBundle(DownloadItem job) => IsLibraryDownload(job) && job.OwnedOutput &&
        Protection(job) == "local";

    private static void RequireBundleAnchor(DownloadItem anchor)
    {
        if (!CanBundle(anchor))
            throw new InvalidOperationException(I18n.Diagnostic("Only complete, own and unprotected downloads can form a package.", "5228b9991f65"));
    }

    public async Task<ContentPackageView> ContentPackage(ContentPackageRequest request, CancellationToken token)
    {
        if (request.Action is not ("options" or "preview" or "save" or "forget" or "relocation-preview" or "slots"))
            throw new FormatException(I18n.Diagnostic("Select options, preview, save, forget, slots or relocation-preview as a package action.", "13b0268db729"));
        if (request.Action == "relocation-preview" ? string.IsNullOrWhiteSpace(request.Destination) : request.Destination != null)
            throw new FormatException(I18n.Diagnostic("Specify an upload folder exclusively for the moving preview.", "b957e718335a"));
        var keys = request.Choices?.ToArray() ?? [];
        bool inspect = request.Action is "preview" or "save";
        if (inspect && keys.Length is < 1 or > 200 || !inspect && keys.Length != 0 ||
            keys.Any(k => k?.Length != 64) || keys.Distinct(StringComparer.Ordinal).Count() != keys.Length)
            throw new FormatException(I18n.Diagnostic("1 to 200 different file identifiers for preview or storage.", "53496cf3dab1"));
        if (request.Action is "save" or "forget" or "relocation-preview" or "slots" && request.ExpectedRevision?.Length != 64)
            throw new FormatException(I18n.Diagnostic("The confirmed version of the package selection is missing.", "7cf7e48f5689"));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, token);
        await contentWork.WaitAsync(stop.Token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => ReviewPackage(request, keys, stop.Token), stop.Token).ConfigureAwait(false);
        }
        finally { contentWork.Release(); }
    }

    private async Task<ContentPackageView> ReviewPackage(ContentPackageRequest request, string[] keys, CancellationToken token,
        Action<ContentIdentity,PackageSource[]>? capture = null)
    {
        var anchor = ContentJob(request.Id);
        var before = anchor.SelectedPackage;
        if (request.Action == "forget")
        {
            if (before == null || before.Revision != request.ExpectedRevision)
                throw new IOException(I18n.Diagnostic("Saved package selection has changed.", "39253e110954"));
            lock (gate) StoreSelection(null);
            return new(anchor.Id, [], null, 0, null);
        }
        RequireBundleAnchor(anchor);
        bool useSaved = request.Action is "relocation-preview" or "slots";
        if (useSaved)
        {
            if (before == null || request.ExpectedRevision != before.Revision || before.Choices.Length is < 1 or > 200)
                throw new IOException(I18n.Diagnostic("The saved package selection is missing or has been changed.", "302c5cb7db0c"));
            keys = before.Choices;
        }
        DownloadItem[] jobs;
        lock (gate)
        {
            jobs = state.Jobs.Where(j => IsLibraryDownload(j) && j.OwnedOutput)
                .OrderByDescending(j => j.Id == anchor.Id)
                .ThenByDescending(j => !string.IsNullOrEmpty(anchor.Package) && j.Package == anchor.Package)
                .ThenByDescending(j => j.CompletedAt).Select(j => j with { }).ToArray();
        }
        var sources = new List<PackageSource>();
        var saved = before?.Choices.ToHashSet(StringComparer.Ordinal) ?? [];
        var wanted = keys.ToHashSet(StringComparer.Ordinal);
        void Add(DownloadItem job, string path, string name, string kind)
        {
            string choice = PackageFingerprint(new { job.Id, job.CompletedAt, job.Kind, path, memberType = kind,
                attempt = kind == "extracted" ? job.Archive?.AttemptId : null });
            if (keys.Length > 0 && !wanted.Contains(choice)) return;
            sources.Add(new(job, new(choice, job.Id, name, kind, saved.Contains(choice)), path));
        }

        if (request.Extracted)
        {
            if (anchor.Archive is not { Status: "finished", Files: > 0 and <= 2000 } archive)
                throw new IOException(I18n.Diagnostic("No completed unpack with confirmed file number.", "5e6d70bad945"));
            var roots = TaskExtractionFolders(anchor);
            if (roots.Length is < 1 or > 32) throw new IOException(I18n.Diagnostic("Unpackage dispensing folder is not clear.", "955825e8b658"));
            int count = 0;
            foreach (string selected in roots)
            {
                var root = Path.TrimEndingDirectorySeparator(LocalShareFiles.ValidatePath(selected));
                if (root.Length <= 3 || !Directory.Exists(root) ||
                    string.Equals(root, Path.GetDirectoryName(anchor.File), StringComparison.OrdinalIgnoreCase))
                    throw new IOException(I18n.Diagnostic("Only a separate unpackage dispenser is allowed.", "68fb3428a63f"));
                var names = ContentFiles.Members(root, token);
                count += names.Length;
                if (count > archive.Files) throw new IOException(I18n.Diagnostic("The unpacked file list has changed.", "0f17439a15f1"));
                foreach (var name in names)
                    Add(anchor, Path.Combine(root, name), roots.Length > 1 ? Path.GetFileName(root) + "/" + name : name, "extracted");
            }
            if (count != archive.Files) throw new IOException(I18n.Diagnostic("The unpacked file list is incomplete.", "9cdc2a7503e8"));
        }
        foreach (var job in jobs)
        {
            token.ThrowIfCancellationRequested();
            if ((job.Kind is "torrent" or "torrent-i2p" or "usenet" && job.ContentProof?.Identity.Package != false) || !CanBundle(job))
                continue;
            Add(job, job.File, Path.GetFileName(job.File), "download");
        }
        ContentPackageView View(SavedContentPackage? item, ContentIdentity? identity = null, string? revision = null) =>
            new(anchor.Id, sources.Select(x => request.Action == "save" ? x.Option with { Saved = true } : x.Option).ToArray(), item?.Key, item?.Choices.Length ?? 0,
                item?.Revision, identity, revision);
        if (request.Action == "options") return View(before);
        if (sources.Count != keys.Length || !sources.Any(s => s.Job.Id == anchor.Id) ||
            !wanted.SetEquals(sources.Select(s => s.Option.Choice)))
            throw new IOException(I18n.Diagnostic("A file is missing or the selected order is not part of the package.", "d1793458a03e"));
        var namesSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<ContentMember>();
        foreach (var source in sources)
        {
            token.ThrowIfCancellationRequested();
            string full = LocalShareFiles.ValidatePath(source.Path);
            if (!namesSeen.Add(source.Option.Name) || !paths.Add(full))
                throw new IOException(I18n.Diagnostic("Duplicate file path or same destination name. Please select only one variant.", "8508d4d36525"));
            await using var input = LocalShareFiles.Open(full);
            files.Add(await ContentFiles.Read(source.Option.Name, input, token).ConfigureAwait(false));
        }
        foreach (var name in namesSeen)
            for (int slash = name.IndexOf('/'); slash >= 0; slash = name.IndexOf('/', slash + 1))
                if (namesSeen.Contains(name[..slash]))
                    throw new IOException(I18n.Diagnostic("A filename is also selected as a directory.", "66b8432702ce"));
        var manifest = ContentFiles.Manifest(files, true);
        if (useSaved && manifest.Key != before!.Key)
            throw new IOException(I18n.Diagnostic("Package contents changed. Check and save selection again.", "cfe5e9317053"));
        ContentSlot[]? slots = request.Action == "slots" && capture==null
            ? await PackageSlots(anchor, sources, manifest, jobs, token).ConfigureAwait(false) : null;
        RelocationPreview? relocation = null;
        if (request.Action == "relocation-preview")
        {
            var pathsByName = sources.ToDictionary(s => s.Option.Name, s => s.Path, StringComparer.Ordinal);
            var dependencies = new Dictionary<string,string>(StringComparer.Ordinal);
            string[] protectedRoots;
            lock (gate)
            {
                var seeds = state.Jobs.Concat(localTorrentSeeds.Values)
                    .Where(j => torrentSeeds.ContainsKey(j.Id) || waitingTorrentSeeds.Contains(j.Id)).Select(j => j.File).ToArray();
                var shares = state.Ed2kShares.Select(s => s.Path).Concat(state.GnutellaShares.Select(s => s.Path))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var nap = openNapServer?.Status().Shares ?? [];
                protectedRoots = state.Jobs.SelectMany(j => TaskExtractionFolders(j).Append(j.File))
                    .Concat(seeds).Concat(shares).Where(p => !string.IsNullOrEmpty(p))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                foreach (var member in manifest.Files)
                {
                    string path = pathsByName[member.Name];
                    if (seeds.Any(root => ContentRelocation.Covers(root, path)))
                        dependencies[member.Name] = "Torrent Seeding Active or Pre-Metted";
                    else if (shares.Contains(path) || nap.Any(s => s.Size == member.Length &&
                        s.Hash.Equals(member.Md5, StringComparison.OrdinalIgnoreCase)))
                        dependencies[member.Name] = "Check existing release";
                }
            }
            relocation = ContentRelocation.Inspect(request.Destination!, manifest, pathsByName, dependencies, protectedRoots, token);
        }
        var analysis = request.Action == "preview" ? PackageChecks.Inspect(manifest) : null;
        var ordered = wanted.Order(StringComparer.Ordinal).ToArray();
        var revision = PackageFingerprint(new { anchor.Id, previous = before?.Revision, ordered, manifest.Key });
        lock (gate)
        {
            token.ThrowIfCancellationRequested();
            foreach (var member in sources)
            {
                var job = CurrentContentJob(member.Job);
                if (!CanBundle(job) || member.Option.Kind == "extracted" && job.Archive != anchor.Archive)
                    throw new IOException(I18n.Diagnostic("The release conditions or unpacking have changed.", "d5fecc25d9f5"));
            }
            if (CurrentContentJob(anchor).SelectedPackage != before)
                throw new IOException(I18n.Diagnostic("The package selection has been changed.", "63761c5b26cf"));
            if (useSaved)
            {
                capture?.Invoke(manifest,sources.ToArray());
                return View(before) with { Relocation = relocation, Slots = slots };
            }
            if (request.Action == "preview") return View(before, manifest, revision) with { Review = analysis };
            if (!string.Equals(request.ExpectedRevision, revision, StringComparison.Ordinal))
                throw new IOException(I18n.Diagnostic("Selection or content has changed.", "02d40a8f811f"));
            var next = new SavedContentPackage(ordered, manifest.Key, revision);
            StoreSelection(next);
            return View(next, manifest, revision);
        }

        void StoreSelection(SavedContentPackage? value)
        {
            token.ThrowIfCancellationRequested();
            var job = CurrentContentJob(anchor);
            if (job.SelectedPackage != before) throw new IOException(I18n.Diagnostic("The package has been changed in the meantime.", "cd58b00fada3"));
            job.SelectedPackage = value;
            try { Storage.Save(state); }
            catch { job.SelectedPackage = before; throw; }
        }
    }
}
