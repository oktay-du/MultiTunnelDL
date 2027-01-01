using System.Text.Json.Serialization;

namespace MultiTunnelDL.Core;

public sealed record InspectionResult(string Status,DateTimeOffset CheckedAt,DateTimeOffset? ReportAt=null,
    int? Malicious=null,int? Suspicious=null,int? Evaluated=null);
public sealed record FileReview(string Sha256,long Length,DateTime ModifiedUtc,FileChecksumResult Integrity,
    InspectionResult? Signature,InspectionResult? Scanner,InspectionResult? Online);
internal sealed record FileEvidence(string Sha256,InspectionResult? Signature=null,InspectionResult? Scanner=null,InspectionResult? Online=null)
{
    [JsonIgnore] internal bool Stop=>Signature?.Status is "bad-digest" or "distrusted" ||
        Scanner?.Status is "detected" or "alert-or-error" || Online?.Status is "detected" or "suspicious";
    [JsonIgnore] internal DateTimeOffset Latest=>new[]{Signature?.CheckedAt,Scanner?.CheckedAt,Online?.CheckedAt}.Max()??default;

    // Never let a missing report, timeout, cancellation or failed refresh clear a positive finding.
    internal FileEvidence With(string kind,InspectionResult observation)=>kind switch
    {
        "signature" when Signature?.Status is not ("bad-digest" or "distrusted") || observation.Status=="trusted-local"
            =>this with {Signature=observation},
        "scanner" when Scanner?.Status is not ("alert-or-error" or "detected") || observation.Status is "no-findings" or "detected"
            =>this with {Scanner=observation},
        "online" when Online?.Status is not ("detected" or "suspicious") ||
            (observation.Status is "no-findings" or "detected" or "suspicious") && observation.ReportAt>Online.ReportAt
            =>this with {Online=observation},
        "signature" or "scanner" or "online"=>this,
        _=>throw new ArgumentException(I18n.Diagnostic("Unknown test.", "d0ba67529449"))
    };
}
internal sealed record ReviewLedger
{
    public FileEvidence[] Entries {get;init;}=[];
    public bool RequireReview {get;init;}
    public DateTimeOffset? RetryAfter {get;init;}
}

public sealed partial class Engine
{
    // Separate protected files avoid including keys, paths and reputation records in task snapshots.
    private static string ReviewPath=>Path.Combine(Storage.Root,"file-review-v1.bin");
    private ReviewLedger? reviews;
    private ReviewLedger ReviewData()
        =>reviews??=ReadReviews();
    private static ReviewLedger ReadReviews()
    {
        if(new FileInfo(ReviewPath) is {Exists:true,Length:>16777216})
            throw new IOException(I18n.Diagnostic("File checks too large. Release locked.", "ea0acefc353b"));
        var data=Storage.ReadProtected<ReviewLedger>(ReviewPath)??new();
        if(data.Entries==null || data.Entries.Length>8192 ||
           data.Entries.Any(e=>e?.Sha256 is not {Length:64} || !e.Sha256.All(char.IsAsciiHexDigit)) ||
           data.Entries.DistinctBy(e=>e.Sha256,StringComparer.OrdinalIgnoreCase).Count()!=data.Entries.Length)
            throw new IOException(I18n.Diagnostic("File checks damaged. Release blocked.", "52d5053cdb7a"));
        return data;
    }

    private void SaveReviewData(ReviewLedger data)
    {
        Storage.WriteProtected(ReviewPath,data);
        reviews=data;
    }

    private FileEvidence Evidence(string hash)=>ReviewData().Entries.FirstOrDefault(
        e=>e.Sha256.Equals(hash,StringComparison.OrdinalIgnoreCase))??new(hash.ToLowerInvariant());

    private FileEvidence RecordEvidence(string hash,string kind,InspectionResult observation)
    {
        lock(gate)
        {
            var data=ReviewData();
            var entry=Evidence(hash).With(kind,observation);
            var keep=data.Entries.Where(e=>!e.Sha256.Equals(hash,StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(e=>e.Stop).ThenByDescending(e=>e.Latest).ToArray();
            if(keep.Length>=8191 && keep[8190].Stop)throw new IOException(I18n.Diagnostic("Full storage for locked files.", "f33720a41b10"));
            SaveReviewData(data with {Entries=[entry,..keep.Take(8191)]});
            return entry;
        }
    }

    public Task<FileReview> InspectFile(string id,bool signature,CancellationToken token)=>
        InspectFileCore(id,signature?AuthenticodeCheck.Verify:null,null,token);

    public Task<FileReview> ScanFile(string id,Func<string,CancellationToken,Task<string>> scanner,CancellationToken token)=>
        InspectFileCore(id,null,scanner,token);

    internal async Task<FileReview> InspectFileCore(string id,Func<FileStream,string>? verify,
        Func<string,CancellationToken,Task<string>>? scan,CancellationToken token)
    {
        var job=ContentJob(id);
        var expected=ExpectedHash.Parse(job.ExpectedChecksum);
        await using var file=LocalShareFiles.Open(job.File);
        long size=file.Length;
        var stamp=File.GetLastWriteTimeUtc(file.SafeFileHandle);
        string hash=ContentFiles.Hex(await System.Security.Cryptography.SHA256.HashDataAsync(file,token).ConfigureAwait(false));
        var integrity=expected==null || expected.Algorithm=="SHA256"?
            new FileChecksumResult("SHA256",hash.ToUpperInvariant(),expected==null?null:hash.Equals(expected.Digest,StringComparison.OrdinalIgnoreCase),DateTimeOffset.UtcNow):
            await ReadChecksum(job.File,expected,token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        string? sign=verify==null?null:await Task.Run(()=>verify(file),token).ConfigureAwait(false);
        string? outcome=null;
        if(scan!=null)
        {
            try{outcome=await scan(file.Name,token).ConfigureAwait(false);}
            catch(OperationCanceledException){outcome="cancelled";}
            catch(System.ComponentModel.Win32Exception ex)when(ex.NativeErrorCode==1223){outcome="cancelled";}
            catch(Exception e)when(e is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException){outcome="error";}
        }
        if(size!=file.Length || stamp!=File.GetLastWriteTimeUtc(file.SafeFileHandle))
            throw new IOException(I18n.Diagnostic("Changed file during the check.", "7cc802ef2c97"));
        lock(gate)
        {
            var current=CurrentContentJob(job);
            if(current.ExpectedChecksum!=job.ExpectedChecksum)throw new IOException(I18n.Diagnostic("Checksum default is changed.", "49f2cc9e9170"));
            if(sign!=null)RecordEvidence(hash,"signature",new(sign,DateTimeOffset.UtcNow));
            if(outcome!=null)RecordEvidence(hash,"scanner",new(outcome,DateTimeOffset.UtcNow));
            var saved=Evidence(hash);
            return new(hash,size,stamp,integrity,saved.Signature,saved.Scanner,saved.Online);
        }
    }

    public static object SavedReviewSummary()=>Summarize(ReadReviews());
    public object FileReviewSummary()
    {
        lock(gate)return Summarize(ReviewData());
    }
    private static object Summarize(ReviewLedger d)=>new {d.RequireReview,Records=d.Entries.Length,Blocked=d.Entries.Count(e=>e.Stop),
        Signatures=d.Entries.Count(e=>e.Signature!=null),Scans=d.Entries.Count(e=>e.Scanner!=null),
        Reports=d.Entries.Count(e=>e.Online!=null),d.RetryAfter};
}
