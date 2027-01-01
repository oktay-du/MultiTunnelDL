using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

// Only the interactive caller may present the warning and retry the same operation with this revision.
public sealed class ReleaseReviewNeeded:IOException
{
    public string Revision {get;}
    internal ReleaseReviewNeeded(string revision,int count,bool archive)
        :base($"For {count} The file(s) is missing a current unambiguous test result."+
            (archive?" The examination shall also include the entry archive.":"")+" Only release after checking on the desktop.")
        =>Revision=revision;
}

public sealed partial class Engine
{
    private sealed record ReleasePart(string Path,string Hash,long Length);
    private sealed class ReleaseBatch:IDisposable
    {
        public List<FileStream> Held {get;}=[];
        public List<ReleasePart> Parts {get;}=[];
        public Dictionary<string,string?> Checked {get;}=new(StringComparer.Ordinal);
        public void Dispose(){foreach(var stream in Held)stream.Dispose();}
    }

    public bool RequireReleaseReview{get{lock(gate)return ReviewData().RequireReview;}}
    public void SetReleaseReview(bool enabled)
    {
        lock(gate)
        {
            if(enabled==ReviewData().RequireReview)return;
            SaveReviewData(ReviewData() with {RequireReview=enabled});
        }
    }

    private static bool UnderFolder(string file,string? directory)
    {
        if(string.IsNullOrWhiteSpace(directory)||!Path.IsPathFullyQualified(directory))return false;
        var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        return file.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    }

    private static bool RecentClear(FileEvidence entry,DateTimeOffset now)
    {
        static bool Recent(DateTimeOffset seen,DateTimeOffset current,int days)=>seen<=current && current-seen<=TimeSpan.FromDays(days);
        return entry.Scanner is {Status:"no-findings"} scan && Recent(scan.CheckedAt,now,1) ||
            entry.Online is {Status:"no-findings",ReportAt:{} date} report &&
            Recent(report.CheckedAt,now,1) && Recent(date,now,30);
    }

    private static ReleaseBatch FromManifest(DownloadItem job,ContentIdentity identity)
    {
        var batch=new ReleaseBatch();
        foreach(var file in identity.Files)
            batch.Parts.Add(new(Path.GetFullPath(identity.Package?Path.Combine(job.File,file.Name):job.File),file.Sha256,file.Length));
        return batch;
    }

    // Run with gate held. Re-evaluate at commit: a later finding always beats an earlier approval.
    private void EnforceRelease(ReleaseBatch batch,string? accepted,bool preview=false)
    {
        var ledger=ReviewData();
        var now=DateTimeOffset.UtcNow;
        var hashes=batch.Parts.Select(f=>f.Hash).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool archive=false,missingArchive=false;
        var inputs=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var paths=batch.Parts.Select(p=>p.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var job in state.Jobs)
        {
            if(!IsLibraryDownload(job))continue;
            if(paths.Contains(job.File))
            {
                if(job.Checksum?.Matches==false)throw new IOException(I18n.Diagnostic("The last integrity check failed. Check again.", "66f5e51eaf07"));
                if(!string.IsNullOrEmpty(job.ExpectedChecksum))
                {
                    if(!preview && (!batch.Checked.TryGetValue(job.Id,out string? value)||value!=job.ExpectedChecksum))
                        throw new IOException(I18n.Diagnostic("Checksum changed or unchecked. Check again.", "4c0919fae005"));
                    if(preview && ExpectedHash.Parse(job.ExpectedChecksum) is {Algorithm:"SHA256"} expected &&
                       !batch.Parts.Any(p=>p.Path.Equals(job.File,StringComparison.OrdinalIgnoreCase) &&
                          p.Hash.Equals(expected.Digest,StringComparison.OrdinalIgnoreCase)))
                        throw new IOException(I18n.Diagnostic("SHA-256 is not true.", "789cdd2abc16"));
                }
            }
            if(job.Archive==null && job.ArchiveHistory==null)continue;
            foreach(var status in (job.ArchiveHistory??[]).Append(job.Archive))
            {
                if(status==null)continue;
                var relevant=status.InputReceipts.Where(r=>r.Outcome=="finished" && paths.Any(p=>UnderFolder(p,r.OutputFolder))).ToArray();
                if(relevant.Length==0 && !paths.Any(p=>UnderFolder(p,status.Folder) ||
                    status.OutputFolders?.Any(d=>UnderFolder(p,d))==true))continue;
                archive=true;
                if(job.Checksum?.Matches==false)throw new IOException(I18n.Diagnostic("Archive with faulty integrity.", "4fe3a771fce5"));
                if(status.EarlierInputReceipts>0||relevant.Length==0)missingArchive=true;
                foreach(var receipt in relevant)
                {
                    if(receipt.SourceDigests is {Length:>0})inputs.UnionWith(receipt.SourceDigests);
                    else missingArchive=true;
                }
                if(job.ContentProof is {} proof)inputs.UnionWith(proof.Identity.Files.Select(f=>f.Sha256));
                if(job.Checksum is {Algorithm:"SHA256"} original)inputs.Add(original.Digest);
                if(job.ExpectedChecksum is {} raw && ExpectedHash.Parse(raw) is {Algorithm:"SHA256"} source)
                {
                    if(relevant.Length==1 && relevant[0].SourceDigests is {Length:1} observed &&
                       !source.Digest.Equals(observed[0],StringComparison.OrdinalIgnoreCase))
                        throw new IOException(I18n.Diagnostic("Checksum of the entry archive is not correct.", "906d19d42afa"));
                    inputs.Add(source.Digest);
                }
            }
        }
        hashes.UnionWith(inputs);
        var records=ledger.Entries.Where(e=>hashes.Contains(e.Sha256)).ToArray();
        if(records.Any(e=>e.Stop))throw new IOException(archive?
            "Warning for archive or output file.":"Data for the file.");
        if(!ledger.RequireReview)return;
        var unknown=hashes.Except(records.Where(e=>RecentClear(e,now)).Select(e=>e.Sha256),StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        if(!missingArchive && unknown.Length==0)return;
        // Bind any exceptional decision to the checked file set and the precise unresolved items.
        string stamp=string.Join("|",hashes.Order(StringComparer.OrdinalIgnoreCase))+"#"+missingArchive+"#"+string.Join("|",unknown);
        string revision=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(stamp)));
        if(revision!=accepted)throw new ReleaseReviewNeeded(revision,unknown.Length+(missingArchive?1:0),archive);
    }

    private async Task CheckReleaseIntegrity(ReleaseBatch batch,CancellationToken token)
    {
        var paths=batch.Parts.Select(p=>p.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        DownloadItem[] jobs;
        lock(gate)jobs=state.Jobs.Where(j=>IsLibraryDownload(j) && paths.Contains(j.File) && j.ExpectedChecksum!=null)
            .Select(j=>j with{}).ToArray();
        foreach(var job in jobs)
        {
            var expected=ExpectedHash.Parse(job.ExpectedChecksum);
            var actual=batch.Parts.First(p=>p.Path.Equals(job.File,StringComparison.OrdinalIgnoreCase));
            bool ok=expected is {Algorithm:"SHA256"}?actual.Hash.Equals(expected.Digest,StringComparison.OrdinalIgnoreCase):
                (await ReadChecksum(job.File,expected,token).ConfigureAwait(false)).Matches==true;
            if(!ok)throw new IOException(I18n.Diagnostic("Integrity check failed. Disclosure blocked.", "b1b5217089fd"));
            batch.Checked[job.Id]=job.ExpectedChecksum;
        }
    }

    // Explicit files only. For torrents these are the names covered by the metainfo (no adjacent files).
    private async Task<ReleaseBatch?> BeforeSeed(Torrent.SeedSource source,string path,string? accepted,CancellationToken token)
    {
        lock(gate)
        {
            var data=ReviewData();
            if(!data.RequireReview && !data.Entries.Any(e=>e.Stop) &&
               !state.Jobs.Any(j=>j.ExpectedChecksum!=null||j.Checksum?.Matches==false))return null;
        }
        return await BeforeRelease(source.ReviewPaths(path),accepted,token).ConfigureAwait(false);
    }

    private async Task<ReleaseBatch> BeforeRelease(IEnumerable<string> paths,string? accepted,CancellationToken token)
    {
        var batch=new ReleaseBatch();
        try
        {
            foreach(var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                if(batch.Parts.Count>=2000)throw new IOException(I18n.Diagnostic("Check at most 2000 files at once.", "7f4e3456c831"));
                var stream=LocalShareFiles.Open(path);
                batch.Held.Add(stream);
                string hash=ContentFiles.Hex(await SHA256.HashDataAsync(stream,token).ConfigureAwait(false));
                batch.Parts.Add(new(stream.Name,hash,stream.Length));
            }
            await CheckReleaseIntegrity(batch,token).ConfigureAwait(false);
            lock(gate)EnforceRelease(batch,accepted);
            return batch;
        }
        catch{batch.Dispose();throw;}
    }
}
