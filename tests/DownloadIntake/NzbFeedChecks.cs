using MultiTunnelDL.Core;
using System.Text.Json;
using System.Text;

internal static class NzbFeedChecks
{
    private static void Require(bool ok,string check)
    {
        if(!ok)throw new InvalidDataException("NZB-Feeds · "+check);
    }
    private static void Reject(Action action)
    {
        try{action();}
        catch(FormatException){return;}
        throw new InvalidDataException("An invalid rule was adopted.");
    }

    internal static async Task Run(string folder)
    {
        var plan=NzbFeedRules.NightWindows();
        Require(plan.Length==7,"Seven night windows");
        foreach(var day in Enumerable.Range(0,7))
        {
            var start=new DateTime(2026,12,14).AddDays(day);
            foreach(var (minute,open) in new[]{(0,true),(479,true),(480,false),(1199,false),(1200,true),(1439,true)})
                Require(plan.Count(w=>w.Includes(start.AddMinutes(minute)))==(open?1:0),"Weekly limit or minute edge");
        }
        var example=NzbFeedRules.Template();
        Require(example is {Enabled:false,SkipBacklog:true,PauseNew:false,Minutes:15,Priority:0,CategoryFromFeed:false},"inactive submission");
        const string endpoint="https://feed.example.org/news?token=private-example";
        var input=example with {Url=endpoint,Include="Test Video",Exclude="Sample",Enabled=true,PauseNew=true,CategoryFromFeed=true,Priority=2};
        foreach(var url in new[]{"http://feed.example.org/","https://127.0.0.1/x","https://test.local","https://name:pass@feed.example.org/","https://test.example.org/#fragment","https://test.onion/"})
            Reject(()=>NzbFeedRules.Validate(input with {Url=url}));
        Reject(()=>NzbFeedRules.Validate(input with {Include=""}));
        Reject(()=>NzbFeedRules.Validate(input with {Indexer="also"}));
        Reject(()=>NzbFeedRules.Validate(input with {Minutes=4}));
        const string xml="""
            <rss><channel>
            <item><title>Test Video alt</title><enclosure url="/alt.nzb"/><category>2000</category></item>
            <item><title>Test Video alt</title><enclosure url="/alt.nzb"/></item>
            <item><title>Test Video Sample</title><enclosure url="/sample.nzb"/></item>
            <item><title>Test Video fremd</title><enclosure url="https://outside.example.org/out.nzb"/></item>
            <item><title>Video</title><enclosure url="/wrong.nzb"/></item>
            </channel></rss>
            """;
        var sample=Services.ParseFeed(Encoding.UTF8.GetBytes(xml),new("Fixture","newznab",endpoint,"",""),new Uri(endpoint));
        var current=sample[0] with {Title="Video TEST New",Link="https://feed.example.org/current.nzb"};
        Task<SearchHit[]> Baseline(CancellationToken t)=>Task.FromResult(sample);
        Task<SearchHit[]> Later(CancellationToken t)=>Task.FromResult(sample.Append(current).ToArray());
        var path=Path.Combine(folder,"state.bin");
        var previous=File.Exists(path)?File.ReadAllBytes(path):null;
        try
        {
            var fixture=new State {
                Profiles=[new("fixture","Simulated","https","https://203.0.113.7:8443")],
                NewsServer=new("nntp.example.org",563,"fixture","test-only","fixture")};
            Storage.Save(fixture);
            string id;
            await using(var app=new Engine(false,false,offlineFixture:true))
            {
                var saved=app.SaveNzbFeed(input);
                id=saved.Id;
                app.SimulateFeedSelection(id);
                Require(!saved.Baseline && NzbFeedRules.Due(saved,DateTimeOffset.UtcNow),"First interval");
                var preview=await app.SimulateNzbFeed(id,true,Baseline);
                Require(preview is {Matches:1,Ignored:1,Pending:0} && !app.NzbFeedStatuses().Single().Baseline,"Non-binding preview");
                await app.SimulateNzbFeed(id,false,Baseline);
                var first=app.NzbFeedStatuses().Single();
                Require(first.Baseline && first.Ignored==1 && Storage.Read().Jobs.Count==0,"Existing stock");
                Require(!NzbFeedRules.Due(first,first.Checked!.Value.AddMinutes(14))&&NzbFeedRules.Due(first,first.Checked.Value.AddMinutes(15)),"Interval");
                var batch=await app.SimulateNzbFeed(id,false,Later);
                Require(batch.Pending==1,"only new result");
                var job=Storage.Read().Jobs.Single();
                Require(job.Kind=="usenet" && job.RequiredRoute=="fixture" && job.ContentCategory=="Movies" &&
                    job.Priority==2 && job.Status=="Paused","native queue, category and route");
                Require(!JsonSerializer.Serialize(app.NzbFeedStatuses()).Contains("private-example"),"No feed URL in status");
            }
            await using(var reopened=new Engine(false,false,offlineFixture:true))
            {
                Require((await reopened.SimulateNzbFeed(id,false,Later)).Pending==0,"Reopening without duplicates");
                Require(reopened.SaveNzbFeed(input with {Minutes=20},id).Baseline,"Time change gets the course");
                Require(!reopened.SaveNzbFeed(input with {Exclude="Trailer"},id).Baseline,"Filterwechsel");
                var gate=new TaskCompletionSource<SearchHit[]>(TaskCreationOptions.RunContinuationsAsynchronously);
                var running=reopened.SimulateNzbFeed(id,false,_=>gate.Task);
                reopened.StopNzbFeed(id);
                gate.SetResult(sample);
                try{await running;throw new InvalidDataException("Then the question is not rejected.");}
                catch(OperationCanceledException){}
                Require(reopened.NzbFeedStatuses().Single() is {Enabled:false,Baseline:false},"Revocation");
                var manual=reopened.SaveNzbFeed(input with {SkipBacklog=false},id);
                var initial=await reopened.SimulateNzbFeed(id,true,Baseline);
                Require(initial.Pending==1 && initial.Ignored==0,"Authorisation of old stock");
                try{await reopened.SimulateNzbFeed(id,false,_=>throw new NzbIndexerException(new("wait",429,RetryAt:DateTimeOffset.UtcNow.AddHours(1)),"test"));throw new InvalidDataException("429");}
                catch(IOException){}
                var waiting=reopened.NzbFeedStatuses().Single();
                Require(waiting.RetryAfter!=null && !NzbFeedRules.Due(waiting,DateTimeOffset.UtcNow.AddMinutes(20)),"Retry-After");
                reopened.StopNzbFeed(id,true);
                Require(!reopened.NzbFeedStatuses().Any() && Storage.Read().Jobs.Count==1,"Remove rule gets order");
                var active=reopened.SaveNzbFeed(input);
                id=active.Id;
            }
            var replaced=Storage.Read();
            replaced.Settings.LauncherVpnProfile="fixture";
            Storage.Save(replaced);
            await using(var sameRoute=new Engine(false,false,offlineFixture:true))
                sameRoute.SimulateFeedSelection(id);
            replaced.Profiles[0]=replaced.Profiles[0] with {Data="https://203.0.113.9:8443"};
            Storage.Save(replaced);
            await using var changed=new Engine(false,false,offlineFixture:true);
            try{changed.SimulateFeedSelection(id);throw new InvalidDataException("Reused route identifier allowed");}
            catch(IOException){}
            try {await changed.SimulateNzbFeed(id,true,_=>throw new InvalidDataException("Other tunnels used"));throw new InvalidDataException("Tunnel change ignored");}
            catch(IOException){}
            Console.WriteLine("NZB feed: RSS, first run, protected paused queue, dedupe, edit, cancel, retry, route change and 42 weekly time checks passed.");
        }
        finally
        {
            if(previous!=null)File.WriteAllBytes(path,previous);
            else if(File.Exists(path))File.Delete(path);
        }
    }
}
