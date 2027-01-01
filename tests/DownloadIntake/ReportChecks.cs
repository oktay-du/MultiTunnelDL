using MultiTunnelDL.Core;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

internal static partial class ReviewChecks
{
    private static async Task Fail(Func<Task> call,string label)
    {
        try{await call();}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidOperationException or FormatException){return;}
        throw new IOException("Unexpected success "+label);
    }
    private sealed class FakeReport(string hash,string key):HttpMessageHandler
    {
        internal int Calls,Code=200;
        internal string Mode="clean";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Calls++;
            if(request.RequestUri!.AbsoluteUri!="https://www.virustotal.com/api/v3/files/"+hash ||
               request.Method!=HttpMethod.Get || request.Content!=null ||
               !request.Options.TryGetValue(Transport.NoRedirect,out var locked)||!locked ||
               request.Headers.GetValues("x-apikey").Single()!=key || request.Headers.Any(h=>h.Key.ToLowerInvariant() is not ("accept" or "x-apikey")))
                throw new Exception("Excess data");
            var message=new HttpResponseMessage((HttpStatusCode)Code);
            if(Code==429 || Code==503)message.Headers.RetryAfter=new(TimeSpan.FromSeconds(270));
            if(Code==302)message.Headers.Location=new Uri("https://example.invalid/never");
            var stats=new{malicious=Mode=="hit"?3:0,suspicious=Mode=="warn"?2:0,undetected=Mode=="empty"?0:34,harmless=0};
            var result=new{data=new{type="file",id=Mode=="wrong"?"xx":hash,attributes=new{last_analysis_stats=stats,
                last_analysis_date=DateTimeOffset.UtcNow.AddHours(-3).ToUnixTimeSeconds()}}};
            message.Content=new StringContent(Mode=="invalid"?"{":JsonSerializer.Serialize(result));
            return Task.FromResult(message);
        }
    }

    internal static async Task Reports(string folder)
    {
        var file=Path.Combine(folder,"private-name.bin");
        byte[] bytes=[33,22,11];
        await File.WriteAllBytesAsync(file,bytes);
        var hash=Convert.ToHexStringLower(SHA256.HashData(bytes));
        string key=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var fake=new FakeReport(hash,key);
        using var client=new HttpClient(fake);
        var now=DateTimeOffset.UtcNow;
        var ct=CancellationToken.None;
        foreach(var (code,mode,expected) in new[]{(200,"clean","no-findings"),(200,"hit","detected"),(200,"warn","suspicious"),
            (200,"empty","unknown"),(200,"wrong","error"),(200,"invalid","error"),(404,"","unknown"),(401,"","denied"),
            (403,"","denied"),(302,"","error"),(500,"","error"),(429,"","limited"),(503,"","error")})
        {
            fake.Code=code;fake.Mode=mode;
            var reply=await FileReportProvider.Lookup(client,hash,key,now,ct);
            Need(reply.Result.Status==expected,"provider "+mode+" "+code);
            if(code is 429 or 503)Need(reply.RetryAfter==now.AddSeconds(270),"Retry-After");
        }
        var good=new InspectionResult("no-findings",now);
        Need(FileReportProvider.ValidUntil(good,now.AddHours(6))==null &&
             FileReportProvider.ValidUntil(good,now.AddHours(5))!=null,"TTL");
        var job=Job("report",file);
        fake.Calls=0;fake.Code=200;fake.Mode="hit";
        await using(var engine=Start(job,job with{Id="private",AccountName="fixture"}))
        {
            engine.UpdateReportKey(key);
            Need(engine.ReportKeySaved,"key");
            ReportOffer Offer()=>engine.PreviewReportCore(job.Id,hash,"fixture");
            Task<ReportLookup> Ask(ReportOffer offer,bool permits=true,string route="fixture")=>
                engine.LookupReportCore(offer,permits,client,route,ct);
            await Fail(()=>Task.FromResult(engine.PreviewReport(job.Id,hash)),"blocked route");
            await Fail(()=>Task.FromResult(engine.PreviewReportCore("private",hash,"fixture")),"restricted");
            var no=Offer();
            await Fail(()=>Ask(no,false),"consent");
            await Fail(()=>Ask(no),"spent");
            await Fail(()=>Ask(Offer(),true,"different"),"route changed");
            var expired=Offer();expired.Deadline=now.AddSeconds(-5);
            await Fail(()=>Ask(expired),"expired");
            var changed=Offer();
            await File.WriteAllBytesAsync(file,[33,22,10]);
            await Fail(()=>Ask(changed),"changed");
            await File.WriteAllBytesAsync(file,bytes);
            var previous=Offer();
            engine.UpdateReportKey(key);
            await Fail(()=>Ask(previous),"changed key");
            Need(fake.Calls==0,"sent without consent");
            var received=await Ask(Offer());
            Need(!received.Cached && received.File.Online?.Status=="detected","positive");
            var cached=await Ask(Offer(),false);
            Need(cached.Cached && fake.Calls==1,"cache miss");
            await Fail(()=>Task.FromResult(engine.PreviewReportCore(job.Id,new string('b',64),"fixture")),"rate limit");
            var report=JsonSerializer.Serialize(engine.FileReviewSummary());
            Need(!report.Contains("private")&&!report.Contains(hash)&&!report.Contains(key),"secret in summary");
        }
        await using(var again=new Engine(false,false,offlineFixture:true))
        {
            Need(again.ReportKeySaved,"credential lost");
            again.UpdateReportKey("");
            Need(!again.ReportKeySaved,"retained key");
            var preview=again.PreviewReport(job.Id,hash);
            Need(preview.CachedUntil!=null,"persisted cache");
            var restored=await again.LookupReport(preview,false,ct);
            Need(restored.File.Online?.Status=="detected" && fake.Calls==1,"unexpected transfer");
        }
        Console.WriteLine("Report policy: synthetic GET with SHA-256 path, Accept and key header only. Zero requests without consent or matching route. Cache and throttling verified.");
    }
}
