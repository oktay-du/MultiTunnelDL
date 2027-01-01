namespace MultiTunnelDL.Core;

public sealed partial class Engine
{
    // An explicit group of loose files has no directory that can be passed to a seeder.
    // Keep its proof distinct from the anchor's single-file identity and saved network links.
    private async Task<ContentSlot[]> PackageSlots(DownloadItem anchor, List<PackageSource> sources,
        ContentIdentity package, DownloadItem[] jobs, CancellationToken token)
    {
        var origin = ContentNetwork(anchor.Kind, anchor.Url);
        var networks = ContentNetworks.ToList();
        var hits = new List<ContentFinding>();
        var members = package.Files.ToDictionary(f => f.Name, StringComparer.Ordinal);
        var byDigest = package.Files.ToLookup(f => "sha256:" + f.Sha256, StringComparer.Ordinal);
        var selected = sources.Select(s => s.Job.Id).ToHashSet(StringComparer.Ordinal);

        void Record(DownloadItem job, string name, string evidence, string? identifier = null)
        {
            string network = ContentNetwork(job.Kind, job.Url);
            if (!networks.Any(n => n.Id == network)) networks.Add((network, network.ToUpperInvariant()));
            // Never expose source URLs, local paths or article credentials as a package link.
            var link = network is "torrent" or "ed2k" or "gnutella" or "ares" && identifier != null
                ? PublicReference(job, identifier) : null;
            hits.Add(new(network, evidence switch
            {
                "member" => "Source file", "extracted" => "Unpacked file", "copy" => "Individual file",
                "verified" => "Total package", _ => "Check again"
            }, name, evidence, identifier, link, DateTimeOffset.UtcNow, job.Id));
        }

        foreach (var source in sources)
        {
            token.ThrowIfCancellationRequested();
            if (source.Option.Kind == "extracted")
            {
                Record(source.Job, source.Option.Name, "extracted");
                continue;
            }
            var single = ContentFiles.Manifest([members[source.Option.Name]], false);
            if (source.Job.ContentProof is { } proof && proof.Identity.Key != single.Key)
                throw new IOException(I18n.Diagnostic("An output file no longer corresponds to the stored file identity.", "8077a9968446"));
            string? code = await ConfirmOrigin(source.Job, single, token).ConfigureAwait(false);
            Record(source.Job, source.Option.Name, "member", code);
        }

        // Only re-open indexed, owned candidates with an exact prior match. Never infer a
        // match from a label, a filename, a size or a collection of individual sources.
        foreach (var job in jobs)
        {
            token.ThrowIfCancellationRequested();
            if (selected.Contains(job.Id) || job.ContentProof is not { } proof ||
                !string.Equals(proof.Path, job.File, StringComparison.OrdinalIgnoreCase) ||
                (proof.Identity.Package ? proof.Identity.Key != package.Key : !byDigest.Contains(proof.Identity.Key)) ||
                !CanBundle(job)) continue;
            try
            {
                if (Directory.Exists(LocalShareFiles.ValidatePath(job.File)) != proof.Identity.Package)
                    throw new IOException(I18n.Diagnostic("The type of output of the order has changed.", "998fe7043e9e"));
                var check = await ContentFiles.Identify(job, token).ConfigureAwait(false);
                if (check.Key != proof.Identity.Key) throw new IOException(I18n.Diagnostic("File contents modified.", "39ca06926992"));
                string? code = await ConfirmOrigin(job, check, token).ConfigureAwait(false);
                lock (gate)
                {
                    if (!CanBundle(CurrentContentJob(job))) throw new IOException(I18n.Diagnostic("Origin changed.", "d570803e38e2"));
                }
                if (check.Package) Record(job, QueryFor(job), "verified", code);
                else foreach (var file in byDigest[check.Key]) Record(job, file.Name, "copy", code);
            }
            catch (Exception error) when (ContentError(error))
            {
                Record(job, "Local proof obsolete", "stale");
            }
        }

        var slots=networks.OrderByDescending(n => n.Id == origin).Select(n =>
        {
            var found = hits.Where(h => h.Network == n.Id).ToArray();
            int groups = found.Count(f => f.Evidence == "verified");
            int parts = found.Where(f => f.Evidence is "member" or "copy")
                .Select(f => f.Name).Distinct(StringComparer.Ordinal).Count();
            int extracted = found.Count(f => f.Evidence == "extracted");
            int stale = found.Count(f => f.Evidence == "stale");
            string state = groups > 0 ? "verified" : parts > 0 ? "members" :
                extracted > 0 ? "extracted" : stale > 0 ? "review" : "waiting";
            var details = new List<string>();
            if (groups > 0) details.Add($"{groups} bytegleiche Paketbelege");
            if (parts > 0) details.Add($"{parts} von {package.Files.Length} as individual files");
            if (extracted > 0) details.Add($"{extracted} from an archive");
            if (stale > 0) details.Add($"{stale} veraltet");
            if (details.Count == 0) details.Add("No local proof");
            return new ContentSlot(n.Id, n.Title, n.Id == origin, state, string.Join(" · ", details),
                "unchecked", found, null);
        }).ToArray();
        lock (gate)
        {
            var searches=ConfiguredSlotSearches();
            var incoming=PeerIngressStatus();
            return slots.Select(slot=>slot with {
                Findings=NetworkPermits(state.Settings,slot.Id,"export")?slot.Findings:
                    slot.Findings.Select(f=>f with {Reference=null,NetworkId=NetworkPermits(state.Settings,slot.Id,"identity")?f.NetworkId:null}).ToArray(),
                Capabilities=SlotActions(slot,searches,incoming,true)
            }).ToArray();
        }
    }
}
