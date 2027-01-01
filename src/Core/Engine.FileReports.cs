using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

public sealed record ReportLookup(FileReview File,string Outcome,bool Cached,DateTimeOffset? RetryAt);
public sealed class ReportOffer
{
    internal ReportOffer() {}
    internal string Id="";
    internal string Profile="";
    internal string Stamp="";
    internal int Generation;
    internal int Used;
    internal DateTimeOffset Deadline;
    internal int CredentialGeneration;
    public string Sha256 {get;internal set;}="";
    public string Route {get;internal set;}="";
    public DateTimeOffset? CachedUntil {get;internal set;}
}

internal sealed class ReportCredential
{
    public string Token {get;init;}="";
}

public sealed partial class Engine
{
    private static string ReportKeyPath=>Path.Combine(Storage.Root,"report-access-v1.bin");
    private CancellationTokenSource? activeReport;
    private int reportKeyVersion;
    private static string ReportKey()=>(Storage.ReadProtected<ReportCredential>(ReportKeyPath)?.Token??"");
    public bool ReportKeySaved {get{lock(gate)return FileReportProvider.ValidKey(ReportKey());}}
    public void UpdateReportKey(string value)
    {
        var clean=value.Trim();
        if(clean.Length>0 && !FileReportProvider.ValidKey(clean))
            throw new FormatException(I18n.Diagnostic("VirusTotal requires an API key from 64 witch characters.", "5ff57cd11f04"));
        lock(gate)
        {
            Storage.WriteProtected(ReportKeyPath,new ReportCredential{Token=clean});
            reportKeyVersion++;
            CancelReport();
        }
    }

    private void CancelReport(){if(activeReport!=null)_=activeReport.CancelAsync();}

    // No route probing here. A preview is valid only for this exact launcher generation and profile.
    private (string Id,string Name,string Stamp) ReportRoute()
    {
        if(offlineFixture || !LauncherEnabled || !launcherReady)
            throw new IOException(I18n.Diagnostic("VirusTotal is waiting for an operational app VPN. There is no direct replacement path.", "f36db0e3c761"));
        var profile=LauncherProfile();
        if(profile.Id==DirectRoute || profile.Type is "tor" or "i2p")
            throw new IOException(I18n.Diagnostic("The app route is not allowed for the query.", "015c8d29930d"));
        return (profile.Id,profile.Name,FeedRouteStamp(profile));
    }

    public ReportOffer PreviewReport(string id,string sha256)=>PreviewReportCore(id,sha256,null);

    internal ReportOffer PreviewReportCore(string id,string sha256,string? simulatedRoute)
    {
        if(!FileReportProvider.ValidKey(sha256))throw new FormatException("First, calculate SHA-256.");
        if(simulatedRoute!=null && (!offlineFixture || !OfflineTestGuard.Active))throw new InvalidOperationException();
        lock(gate)
        {
            if(Protection(ContentJob(id))!="local")throw new IOException(I18n.Diagnostic("For protected or private orders, the online query is blocked.", "3300f64ffcc4"));
            var now=DateTimeOffset.UtcNow;
            var offer=new ReportOffer{Id=id,Sha256=sha256.ToLowerInvariant(),Generation=launcherGeneration,
                CredentialGeneration=reportKeyVersion,Deadline=now.AddMinutes(2),
                CachedUntil=FileReportProvider.ValidUntil(Evidence(sha256).Online,now)};
            if(offer.CachedUntil!=null)return offer;
            if(ReviewData().RetryAfter is {} whenAllowed && whenAllowed>now)
                throw new IOException($"{I18n.Diagnostic("Next question from", "7f446e117a8a")} {whenAllowed.LocalDateTime:G}.");
            if(!ReportKeySaved)throw new IOException(I18n.Diagnostic("First, store your own VirusTotal API key.", "f4f30f897ea0"));
            (offer.Profile,offer.Route,offer.Stamp)=simulatedRoute==null?ReportRoute():(simulatedRoute,"Offline",simulatedRoute);
            return offer;
        }
    }

    private void VerifyReportRoute(ReportOffer request,string? simulated)
    {
        if(request.Generation!=launcherGeneration || request.CredentialGeneration!=reportKeyVersion ||
           DateTimeOffset.UtcNow>=request.Deadline)throw new IOException(I18n.Diagnostic("Consent expired or route changed.", "6716be6fd7ab"));
        if(simulated!=null)
        {
            if(simulated!=request.Stamp || !offlineFixture || !OfflineTestGuard.Active || simulated.Length==0)
                throw new IOException(I18n.Diagnostic("Invalid simulated route.", "785e76c1d043"));
            return;
        }
        var active=ReportRoute();
        if(active.Id!=request.Profile || active.Stamp!=request.Stamp)throw new IOException(I18n.Diagnostic("Other App Route Active.", "b3ffb9aef987"));
    }

    public Task<ReportLookup> LookupReport(ReportOffer request,bool consent,CancellationToken token)
        =>LookupReportCore(request,consent,null,null,token);

    internal async Task<ReportLookup> LookupReportCore(ReportOffer request,bool consent,HttpClient? fixture,
        string? simulated,CancellationToken cancellation)
    {
        if((fixture==null)!=(simulated==null) || fixture!=null && (!offlineFixture || !OfflineTestGuard.Active))
            throw new InvalidOperationException(I18n.Diagnostic("Unauthorised test transport.", "f91da2cb9fb4"));
        if(Interlocked.Exchange(ref request.Used,1)!=0)throw new InvalidOperationException(I18n.Diagnostic("The query is already consumed.", "1245cebcbbc1"));
        if(!consent && request.CachedUntil==null)throw new UnauthorizedAccessException(I18n.Diagnostic("No consent.", "abea84ba45e8"));
        var job=ContentJob(request.Id);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);
        var token=stop.Token;
        await using var file=LocalShareFiles.Open(job.File);
        var review=await InspectFile(request.Id,false,token).ConfigureAwait(false);
        if(review.Sha256!=request.Sha256 || review.Integrity.Matches==false)
            throw new IOException(I18n.Diagnostic("File changed or checksum incorrect. Query locked.", "515df98db713"));
        string credential;
        lock(gate)
        {
            token.ThrowIfCancellationRequested();
            var now=DateTimeOffset.UtcNow;
            if(Protection(CurrentContentJob(job))!="local")throw new IOException(I18n.Diagnostic("Protected order.", "e2a886449818"));
            var saved=Evidence(review.Sha256).Online;
            if(FileReportProvider.ValidUntil(saved,now)!=null)
                return new(review with {Online=saved},saved!.Status,true,null);
            if(!consent || request.CachedUntil!=null)throw new UnauthorizedAccessException(I18n.Diagnostic("New consent is required.", "10692ebbdef1"));
            VerifyReportRoute(request,simulated);
            if(activeReport!=null || ReviewData().RetryAfter>now)throw new IOException(I18n.Diagnostic("Query limit active. Please wait.", "cc019f6917c9"));
            credential=ReportKey();
            if(!FileReportProvider.ValidKey(credential))throw new IOException(I18n.Diagnostic("Valid API key required.", "19709f000fa5"));
            SaveReviewData(ReviewData() with{RetryAfter=now.AddSeconds(16)});
            activeReport=stop;
        }
        try
        {
            Task<LookupAnswer> Send(HttpClient client,string profile,CancellationToken ct)
            {
                lock(gate)
                {
                    ct.ThrowIfCancellationRequested();
                    VerifyReportRoute(request,simulated);
                    if(profile!=request.Profile || Protection(CurrentContentJob(job))!="local")
                        throw new IOException(I18n.Diagnostic("The released route or origin has been changed.", "c58d7fdc5dd5"));
                    return FileReportProvider.Lookup(client,review.Sha256,credential,DateTimeOffset.UtcNow,ct);
                }
            }

            LookupAnswer answer;
            if(fixture!=null)answer=await Send(fixture,request.Profile,token).ConfigureAwait(false);
            else
            {
                OfflineTestGuard.RequireLive("VirusTotal");
                using var filter=UseDomainFilter(DomainFilterUse.Web);
                answer=await ThroughService(new Uri(FileReportProvider.Endpoint),Send,token,
                    requiredRoute:request.Profile,timeLimit:TimeSpan.FromSeconds(25),
                    captureConfiguration:(profile,_)=>{
                        VerifyReportRoute(request,null);
                        if(profile==null || profile.Id!=request.Profile)throw new IOException(I18n.Diagnostic("App VPN is required.", "d065c4b93da6"));
                    }).ConfigureAwait(false);
            }
            lock(gate)
            {
                token.ThrowIfCancellationRequested();
                if(answer.RetryAfter is {} retry && retry>ReviewData().RetryAfter)
                    SaveReviewData(ReviewData() with {RetryAfter=retry});
                var evidence=RecordEvidence(review.Sha256,"online",answer.Result);
                return new(review with {Online=evidence.Online},answer.Result.Status,false,answer.RetryAfter);
            }
        }
        finally
        {
            lock(gate)if(ReferenceEquals(activeReport,stop))activeReport=null;
        }
    }
}
