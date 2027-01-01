using Microsoft.AspNetCore.Http;
using System.Security.Cryptography;
using MultiTunnelDL.Core;
using System.Text;
using System.Text.Json;

internal static partial class ReviewChecks
{
    private sealed class SummaryFixture(bool ready,Func<string,string?> create):ILocalSummarizer{
        public int Calls{get;private set;}
        public bool IsReady()=>ready;
        public Task<string?> Summarize(string text,CancellationToken token){
            Calls++;return Task.FromResult(create(text));
        }
    }

    private static Engine StartNotices(params string[] labels)
    {
        var now=new DateTimeOffset(2026,12,15,12,0,0,TimeSpan.Zero).ToLocalTime();
        var state=new State
        {
            Settings=new(){Folder=Storage.Root,Parallel=1,ProbeIntervalMinutes=0,SpeedProbeIntervalMinutes=0,
                IdleServiceProbeMinutes=0,LauncherDownloadPool=false},
            TorrentTrackerDefaultsSeeded=true,TorrentTrackerExtraSourcesSeeded=true,ProbeScheduleMigrated=true,
            TaskEventSequence=labels.Length+9
        };
        int i=0;
        foreach(string label in labels)state.TaskEvents.Add(new(10+i++,"demo",label,"private-file.pdf","private-protocol",now));
        Storage.Save(state);
        return new Engine(false,false,offlineFixture:true);
    }

    internal static async Task AlertHistory(string folder)
    {
        var at=new DateTimeOffset(2026,12,15,11,0,0,TimeSpan.Zero);
        await using(var engine=StartNotices("created","queued","finished","archive-finished","failed","match","vpn-lost","missing-source","shared","imported"))
        {
            var saved=engine.ConfigureNotices(new(["queued","finished","finished","extracted","match","vpn-lost","missing-source","shared","imported"],"22:15","07:00"));
            Need(saved.Events?.Length==8,"subscriptions");
            Need(!Engine.IsQuiet(saved,at.AddHours(-4)) && Engine.IsQuiet(saved,at.AddHours(-5)) &&
                Engine.IsQuiet(saved,at.AddHours(11).AddMinutes(15)) && !Engine.IsQuiet(saved,at.AddHours(11)),"overnight quiet period");
            Need(engine.PendingNotices(7,at.AddHours(12)) is {Quiet:true,Gap:true,Cursor:19,Groups.Length:0},"quiet and gap");
            var inbox=engine.Notices(true);
            Need(inbox.Entries.Length==9 && !JsonSerializer.Serialize(inbox).Contains("private"),"redacted");
            var morning=engine.PendingNotices(19,at);
            Need(morning.Groups.Length==0,"no repeat after quiet time");
            engine.ConfigureNotices(new(saved.Events));
            var reports=engine.PendingNotices(9,at);
            Need(reports.Groups.Length==8 && reports.Groups.First().Count==1 && !reports.Gap,"group without duplication");
            Need(engine.PendingNotices(reports.Cursor,at).Groups.Length==0,"consumed once");
            try{engine.ConfigureNotices(new(["unknown"]));throw new Exception("unknown");}catch(FormatException){}
            try{engine.ConfigureNotices(new(null,"23:00","23:00"));throw new Exception("quiet");}catch(FormatException){}
        }
        await using var again=new Engine(false,false,offlineFixture:true);
        Need(again.Notices(true).Entries.Length==9,"profile restart");
        Console.WriteLine("Verified 8 subscribed groups, gap, redaction, overnight quiet windows, cursor and restart.");
    }

    internal static async Task AlertMail(string folder)
    {
        await using var engine=StartNotices("finished","finished","finished","finished");
        var account=new NoticeAccount("smtp.example.invalid","me@example.invalid","only-for-test","test-route");
        const string ok="220 welcome\r\n250-mail\r\n250 AUTH PLAIN\r\n235 accepted\r\n250 from\r\n250 to\r\n354 proceed\r\n250 queued\r\n";
        int calls=0;
        using var sent=new MemoryStream();
        Task<NoticeDelivery> Deliver(long seq,string script,bool confirm=true,NoticeAccount? overrideAccount=null)=>
            engine.DeliverNotice(new(seq,confirm),overrideAccount??account,async(a,e,t)=>{
                Interlocked.Increment(ref calls);
                using var duplex=new FeatureBatchChecks.DuplexFixture(new MemoryStream(Encoding.ASCII.GetBytes(script)),sent);
                await Engine.SubmitMail(duplex,a,e,t);
            },default);
        try{await Deliver(10,ok,false);throw new Exception("confirmation");}catch(FormatException){}
        try{await Deliver(10,ok,true,account with{Address="hi@example.invalid\r\nRCPT TO:other"});throw new Exception("address");}catch(FormatException){}
        try{await Deliver(10,ok,true,account with{Route="direct"});throw new Exception("route");}catch(FormatException){}
        Need(calls==0,"checks first");
        Need((await Deliver(10,ok)).Status=="accepted","accepted");
        var body=Encoding.ASCII.GetString(sent.ToArray());
        Need(body.Contains("Event 10 - finished") && body.Contains("RCPT TO:<me@example.invalid>") && !body.Contains("demo") &&
            !body.Contains("private") && !body.Contains(account.Secret) && body.EndsWith("\r\n.\r\n"),"redacted");
        try{await Deliver(10,ok);throw new Exception("duplicate");}catch(FormatException){}
        Need((await Deliver(11,ok.Replace("235 accepted","535 rejected"))).Status=="rejected","reject");
        Need((await Deliver(11,ok)).Status=="accepted","retry explicit rejection");
        Need((await Deliver(12,ok[..^12])).Status=="unknown","lost final receipt");
        try{await Deliver(12,ok);throw new Exception("ambiguous retry");}catch(FormatException){}
        Need((await Deliver(13,ok.Replace("AUTH PLAIN","SIZE 5000"))).Status=="rejected","no authentication");
        Need(calls==5 && engine.NoticeMail().Deliveries.Length==4 && !JsonSerializer.Serialize(engine.NoticeMail()).Contains("invalid"),"safe receipts");
        Console.WriteLine("Simulated SMTP acceptance, explicit refusal, no AUTH, interrupted DATA, duplicate protection, recipient and privacy.");
    }

    internal static async Task BridgeHistory(string folder)
    {
        string source=Path.Combine(folder,"Show.S01E01.mp4"), target=Path.Combine(folder,"verified.mp4");
        File.WriteAllBytes(source,[1,2,3,4]);
        File.WriteAllBytes(target,[1,2,3,5]);
        var job=Job("episode",source);
        var queued=Job("more",source);
        queued.Status="Waiting";
        var mapping=new MediaBridgeQuery("sonarr",folder,"/in");
        await using(var engine=Start(job,queued))
        {
            var list=engine.MediaBridge(mapping);
            Need(list.Queue.Length==1 && list.History is [{MappedFile:"/in/Show.S01E01.mp4",DeleteAllowed:false}],"queue and map");
            Need(engine.MediaBridge(new("sonarr")).History[0].MappedFile==null,"no unsolicited path");
            Need(engine.MediaBridge(new("radarr")).History.Length==0,"not a movie");
            try{engine.MediaBridge(mapping with{RemoteRoot="/out/../escape"});throw new Exception("path");}catch(FormatException){}
            try{await engine.ConfirmMediaImport("episode",new("sonarr",target,true),default);throw new Exception("corrupt");}catch(IOException){}
            try{await engine.ConfirmMediaImport("episode",new("sonarr",source,true),default);throw new Exception("same path");}catch(IOException){}
            File.Copy(source,target,true);
            for(int i=0;i<2;i++)
                Need((await engine.ConfirmMediaImport("episode",new("sonarr",target,true),default)).Status=="verified","confirm");
            Need(engine.Notices().Entries.Count(e=>e.Kind=="imported")==1,"only one receipt");
        }
        await using var again=new Engine(false,false,offlineFixture:true);
        Need(again.MediaBridge(mapping).History[0].ImportStatus=="verified","verified on restart");
        Need(again.Snapshot().Jobs.All(j=>j.MediaReceipt is null),"private receipt stays out of snapshots");
        File.AppendAllText(target,"stale");
        Need(again.MediaBridge(mapping).History[0].ImportStatus=="recheck" && File.Exists(source),"stale / no deletion");
        Console.WriteLine("Verified mapped history, pending queue, one-byte difference, restart, receipt deduplication and no deletion.");
    }

    private sealed class MediaApiHandler(Func<HttpRequestMessage,HttpResponseMessage> responder):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Need(request.Method==HttpMethod.Get && request.Options.TryGetValue(Transport.NoRedirect,out var locked) && locked,"read-only endpoint");
            return Task.FromResult(responder(request));
        }
    }
    internal static async Task ServiceDetails(string folder)
    {
        foreach(string kind in new[]{"radarr","sonarr","newznab","torznab"})
        {
            Service service=new(kind,kind,"https://example.invalid/base","key-for-guest","");
            bool index=kind.EndsWith("znab");
            using var http=new HttpClient(new MediaApiHandler(req=>{
                var uri=req.RequestUri!;
                Need(index ? uri.Query.Contains("t=caps") && uri.Query.Contains("apikey=key-for-guest") :
                    uri.AbsolutePath=="/base/api/v3/system/status" && req.Headers.GetValues("X-Api-Key").Single()=="key-for-guest","endpoint");
                string body=index?"<caps><limits max=\"500\" default=\"50\"/><searching><search available=\"yes\"/><tv-search available=\"no\"/></searching><categories><category id=\"100\"><subcat id=\"120\"/></category></categories></caps>":
                    "{\"appName\":\""+kind+"\",\"version\":\"5.1.2\",\"private\":\"hidden\"}";
                return new(System.Net.HttpStatusCode.OK){Content=new StringContent(body)};
            }));
            var result=await Services.CheckMediaService(service,http,default);
            Need(index ? result.Searches is ["search"] && result.Categories is [100,120] && result.MaxResults==500 :
                result.Version=="5.1.2","summary");
            Need(!JsonSerializer.Serialize(result).Contains("key-for-guest"),"secret");
        }
        using var quota=new HttpClient(new MediaApiHandler(_=>new(System.Net.HttpStatusCode.TooManyRequests)));
        try{await Services.CheckMediaService(new("n","torznab","https://example.invalid/api","key",""),quota,default);
            throw new Exception("rate limit");}catch(NzbIndexerException e){Need(e.Failure.HttpStatus==429,"quota");}
        Console.WriteLine("Simulated Sonarr, Radarr, Newznab, Torznab, category filtering and HTTP 429.");
    }

    internal static async Task ActionList(string folder)
    {
        string name=Path.Combine(folder,"private-name.mp4");
        File.WriteAllBytes(name,[1,2,3,4]);
        var blocked=Job("never-in-report",name);
        blocked.Status="Conflict";blocked.Error="secret-key";
        var failed=Job("sensitive-task",name);
        failed.Status="Error";
        await using var engine=Start(blocked,failed);
        var all=engine.ActionList();
        Need(all.Actions.Length==all.Actions.Select(x=>x.Id).Distinct().Count() && all.Actions.Length>=20,"unique");
        Need(all is {Conflicts:1,Failed:1,SuggestedAction:"queue"},"local hint");
        Need(all.Actions.All(a=>a.Steps.Length>=2 && a.Steps.All(s=>!string.IsNullOrWhiteSpace(s))) &&
            engine.ActionList("hidden selection").Actions is [{Id:"new"}] &&
            engine.ActionList("recovery code").Actions is [{Id:"settings"}],"workflow steps");
        Need(engine.ActionList("Rooms").Actions is [{Id:"chat"}] &&
            engine.ActionList("Notifications e-mail").Actions is [{Id:"notices"}] &&
            engine.ActionList("song_that_does_not_exist").Actions.Length==0,"search tokens");
        var serialized=JsonSerializer.Serialize(all);
        Need(!serialized.Contains("secret-key")&&!serialized.Contains("never-in-report")&&!serialized.Contains("sensitive-task")&&!serialized.Contains("private-name"),"redacted");
        Need(engine.TaskEvents(0,10).Events.Length==0,"no action");
        Console.WriteLine($"{all.Actions.Length} distinct desktop commands, German spelling, semantic status, no private values and no execution.");
    }

    internal static async Task AcceptanceMatrix(string folder)
    {
        (string Kind,string Slot)[] inputs=[("http","https"),("torrent","torrent"),("ed2k","ed2k"),("gnutella","gnutella"),
            ("opennap","opennap"),("winmx-wpn","winmx"),("ares","ares"),("usenet","usenet"),
            ("fasttrack","fasttrack"),("torrent-i2p","torrent-i2p"),("ftps","ftp")];
        var ct=CancellationToken.None;
        byte[] payload=Enumerable.Range(0,4103).Select(i=>(byte)(i*7)).ToArray();
        string key="sha256:"+Convert.ToHexStringLower(SHA256.HashData(payload));
        var jobs=inputs.Select(x=>{
            string file=Path.Combine(folder,"matrix-"+x.Slot+".bin");
            File.WriteAllBytes(file,payload);
            return Job(x.Slot,file) with{Kind=x.Kind,ContentCategory="Data sets",ContentTags=["owned-fixture"]};
        }).ToArray();
        await using(var first=Start(jobs))
        {
            foreach(var job in jobs)
            {
                var view=await first.InspectContent(new(job.Id),ct);
                Need(view.Identity.Key==key && view.Slots[0].Id==job.Id && view.Slots[0].Original,"origin "+job.Id);
            }
        }
        await using var second=new Engine(false,false,offlineFixture:true);
        foreach(var item in second.Snapshot().Jobs)
        {
            Need(jobs.Single(j=>j.Id==item.Id).File==item.File && item.ContentCategory=="Data sets","restart file "+item.Id);
            var result=await Commands.Execute(second,["content-slots",item.Id],ct);
            Need(result.Ok && result.Result is ContentView view && view.Identity.Key==key &&
                view.Slots[0].Id==item.Id && view.Category==item.ContentCategory && view.Slots.Count(x=>x.Original)==1,"CLI "+item.Id);
            if(item.Id=="torrent-i2p")Need(((ContentView)result.Result!).Slots.All(s=>s.Action==null),"private route");
        }
        int routeCount=0,refused=0;
        async Task Compare(string name,string[] command,object? body=null,int expectedStatus=200)
        {
            string auth="Bearer "+Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var ctx=new DefaultHttpContext();
            ctx.Connection.RemoteIpAddress=System.Net.IPAddress.Loopback;
            ctx.Request.Host=new HostString("127.0.0.1",12345);
            ctx.Request.Method=body==null?"GET":"POST";ctx.Request.Path="/api/v1/"+name;
            if(body!=null){
                byte[] data=JsonSerializer.SerializeToUtf8Bytes(body,Storage.Json);
                ctx.Request.Body=new MemoryStream(data,false);
                ctx.Request.ContentLength=data.Length;
                ctx.Request.ContentType="application/json";
            }
            if(expectedStatus!=401)ctx.Request.Headers.Authorization=auth;
            using var output=new MemoryStream();
            ctx.Response.Body=output;
            var began=DateTimeOffset.UtcNow;
            await LocalTaskApi.Serve(ctx,second,SHA256.HashData(Encoding.UTF8.GetBytes(auth)),ct);
            Need(ctx.Response.StatusCode==expectedStatus,"HTTP status "+name+" "+ctx.Response.StatusCode);
            if(expectedStatus!=200){
                refused++;
                Need(!Encoding.UTF8.GetString(output.ToArray()).Contains("private-fixture"),"echoed input");
                return;
            }
            var cli=await Commands.Execute(second,command,ct);
            Need(ctx.Response.StatusCode==200&&cli.Ok,"API available "+name);
            using var json=JsonDocument.Parse(output.ToArray());
            var expected=JsonSerializer.SerializeToElement(cli.Result,Storage.Json);
            if(cli.Result is ComputeResult computed){
                static ComputeResult WithoutTiming(ComputeResult r)=>r with{CpuMs=0,ModelMs=r.ModelMs.HasValue?0:null};
                var got=json.RootElement.Deserialize<ComputeResult>(Storage.Json)!;
                Need(WithoutTiming(got)==WithoutTiming(computed) && got.CpuMs>=0 && got.ModelMs is null or >=0,"compute API parity");
            }
            else if(cli.Result is ContentView){
                // Every inspection hashes the bytes again and timestamps each local finding.
                // Check those timestamps on each side before comparing the rest of the wire representation.
                var end=DateTimeOffset.UtcNow;
                JsonElement Adjust(JsonElement data){
                    var tree=System.Text.Json.Nodes.JsonNode.Parse(data.GetRawText())!;
                    void Time(System.Text.Json.Nodes.JsonNode entry,string field){
                        var stamp=entry[field]!.GetValue<DateTimeOffset>();
                        Need(stamp>=began && stamp<=end,"inspection time "+field);
                        entry[field]=began;
                    }
                    Time(tree,"checkedAt");
                    foreach(var slot in tree["slots"]!.AsArray())
                        foreach(var hit in slot!["findings"]!.AsArray())Time(hit!,"at");
                    return JsonSerializer.SerializeToElement(tree,Storage.Json);
                }
                Need(JsonElement.DeepEquals(Adjust(json.RootElement),Adjust(expected)),"API content parity "+command[1]);
            }
            else Need(JsonElement.DeepEquals(json.RootElement,expected),"API parity "+name);
            routeCount++;
        }
        foreach(var name in new[]{"actions","notices","community","network-actions","network-permissions","shortcuts","ai-features","ui-map"})
            await Compare(name,[name]);
        foreach(var area in new[]{"main","lists","search","editor","player","details","intake","files","conflict","sources","source-status","transfer","all"})
            await Compare("shortcuts/"+area,["shortcuts",area]);
        foreach(var item in second.Snapshot().Jobs)
            await Compare("content-slots",["content-slots",item.Id],new ContentRequest(item.Id));
        var routePreview=new TaskRouteRequest(jobs[0].Id);
        await Compare("task-routes",["task-routes",JsonSerializer.Serialize(routePreview,Storage.Json)],routePreview);
        const string ask="How can I reduce the speed";
        var suggest=Engine.Suggest(ask);
        Need(!suggest.Executes && suggest.Actions[0].Id=="bandwidth" && !JsonSerializer.Serialize(suggest).Contains("reduce the speed"),"offline action ranking");
        Need(Engine.Suggest("Text recognition").Actions[0].Id=="vision" && Engine.Suggest("qzxvxyqzxv").Actions.Length==0,"partial words");
        var capabilities=LocalAssistance.Features();
        Need(capabilities.Length==16 && capabilities.Select(x=>x.Id).Distinct().Count()==16,"AI feature identity");
        await Compare("assist",["assist",ask],new AssistanceRequest(ask));
        await Compare("assist",[],new AssistanceRequest("private-fixture"),401);
        await Compare("assist",[],new AssistanceRequest("private-fixture"+new string('x',160)),400);
        await Compare("shortcuts/private-fixture",[],null,400);
        await Compare("ai-features",[],null,401);
        await Compare("ai-privacy",["ai-privacy"]);
        Need(capabilities.All(x=>x.Example.Length>=60 && x.Demo.Length>0),"all local examples documented");
        const string notes="Übersicht 🎵\r\n\r\n  SHA-256 für die Überprüfung  \nSchritte\rAchtung, vorab sichern!\nSchritte";
        var lines=LocalReading.Analyze(new("find",notes,"Checksum"));
        var mark=lines.Matches.Single();
        Need(!lines.Executes && mark.Line==3 && notes.Substring(mark.Offset,mark.Length)=="SHA-256 für die Überprüfung","UTF-16 offsets");
        Need(LocalReading.Analyze(new("find",notes,"SHA-256 NICHTENTHALTEN")).Matches.Length==0,"combine terms");
        Need(LocalReading.Analyze(new("find",new string('x',100),"mehr")).Total==0,"long words");
        var excerpt=LocalReading.Analyze(new("summary",notes));
        Need(excerpt.Matches.Any(x=>x.Line==5) && excerpt.Matches.All(x=>x.Line!=6) &&
              excerpt.Matches.SequenceEqual(excerpt.Matches.OrderBy(x=>x.Line)),"traceable highlights");
        var many=LocalReading.Analyze(new("find",string.Concat(Enumerable.Repeat("Archive\n",120)),"archiv"));
        Need(many.Truncated && many.Total==120 && many.Matches.Length==50,"result limit");
        Need(!JsonSerializer.Serialize(lines).Contains("SHA-256"),"input was echoed");
        foreach(var request in new[]{new TextAnalysisRequest("summary","xxx\0xxx"),new("summary",new string('Z',LocalReading.Limit+1)),
             new("find","Exercise",""),new("summary",new string('\n',8200)+"after"),new("execute",notes)}){
            try{LocalReading.Analyze(request);throw new Exception("invalid text request succeeded");}catch(FormatException){}
        }
        try{LocalReading.Analyze(new("summary",notes),new CancellationToken(true));throw new Exception("ignored cancellation");}
        catch(OperationCanceledException){}
        string doc=Path.Combine(Storage.Root,"example-reading-"+Guid.NewGuid().ToString("N")+".md");
        try{
            File.WriteAllText(doc,notes,Encoding.Unicode);
            Need(LocalReading.ReadDocument(doc)==notes,"UTF-16 text");
            File.WriteAllBytes(doc,[0xc3,0x28]);
            try{LocalReading.ReadDocument(doc);throw new Exception("invalid UTF-8 accepted");}catch(FormatException){}
        }finally{File.Delete(doc);}
        await Compare("text-analysis",["text-analysis","find","Checksum",notes],new TextAnalysisRequest("find",notes,"Checksum"));
        await Compare("text-analysis",["text-analysis","summary",notes],new TextAnalysisRequest("summary",notes));
        const string question="How much storage space do I need?";
        var cited=LocalReading.Analyze(new("ask",LocalReading.Example,question));
        var top=cited.Matches.Single();
        Need(top.Line==3 && LocalReading.Example.Substring(top.Offset,top.Length).Contains("2 GB") && !cited.Executes,"cited line");
        Need(LocalReading.Analyze(new("ask","Version 2 loaded","What's new in version 3?")).Total==0,"do not discard numbers");
        Need(LocalReading.Analyze(new("ask","Version 3 Loaded","Version 3 not loaded")).Total==0,"do not discard negation");
        Need(LocalReading.Analyze(new("ask","Fehler\nFehler\nFehler\nFehler","What errors?")).Matches.Length==3,"question cap");
        await Compare("text-analysis",["text-analysis","ask",question,LocalReading.Example],new TextAnalysisRequest("ask",LocalReading.Example,question));
        var batch=new CollectionRequest(["Intro\r\nTitel\r","🌍\nSHA-256 für die Datei","abc\rdone\r\nSHA-256"],"Checksum");
        var marks=ReadingCollection.Find(batch,ct);
        Need(marks.Matches is [{Document:2,Line:2,Offset:3},{Document:3,Line:3,Offset:10}],"per-document UTF-16");
        Need(!JsonSerializer.Serialize(marks).Contains("SHA-256"),"collection result privacy");
        await Compare("text-collection",["text-collection",JsonSerializer.Serialize(batch,Storage.Json)],batch);
        await Compare("text-collection",[],new CollectionRequest(Enumerable.Repeat("private-fixture",13).ToArray(),"text"),400);
        await Compare("text-collection",[],batch,401);
        var cues=new TranscriptQuery("lrc","[offset:300]\n[00:01.00]ein Lied\n[00:01.50]Speicherplatz 4 GB","How much storage space?",200,true);
        var moment=MediaTranscript.Lookup(cues,ct);
        Need(!moment.Plays && moment.Hits is [{StartMs:1400,Track:1,Cue:2}],"timestamp with both offsets");
        await Compare("transcript-find",["transcript-find",JsonSerializer.Serialize(cues,Storage.Json)],cues);
        await Compare("transcript-find",[],cues with{Format="private-fixture"},400);
        await Compare("transcript-find",[],cues,401);
        await Compare("ai-compare",["ai-compare","winml"],new ComputeRequest("winml"));
        await Compare("ai-compare",[],new ComputeRequest("private-fixture"),400);
        await Compare("ai-compare",[],new ComputeRequest("winml"),401);
        try{await LocalCompute.Compare(new("winml"),new CancellationToken(true));throw new Exception("cancel");}
        catch(OperationCanceledException){}
        await Compare("text-analysis",[],new TextAnalysisRequest("invalid","private-fixture"),400);
        await Compare("text-analysis",[],new TextAnalysisRequest("summary","private-fixture"),401);
        await Compare("ocr-languages",["ocr-languages"]);
        await Compare("ocr-languages",[],null,401);
        var pixelsForOcr=new OcrFindRequest(129,40,new byte[5160],"private-fixture");
        await Compare("ocr-find",[],pixelsForOcr,401);
        foreach(var invalid in new[]{
            pixelsForOcr with{ Width=128 },pixelsForOcr with{Height=int.MaxValue},pixelsForOcr with{Query=" "},
            pixelsForOcr with{Language="file://private-fixture"},pixelsForOcr with{Gray8=null!}})
            await Compare("ocr-find",[],invalid,400);
        if((await OcrSearch.Languages(ct)).Length>0){
            await Compare("ocr-find",["ocr-find",JsonSerializer.Serialize(pixelsForOcr,Storage.Json)],pixelsForOcr);
            var series=Enumerable.Range(0,3).Select(_=>OcrSearch.Find(pixelsForOcr,ct)).ToArray();
            var names=OcrSearch.Languages(ct);
            var answers=await Task.WhenAll(series);
            Need(answers.All(x=>x.MatchingLines.Length==0) && (await names).Length>0,"parallel blank OCR and language list");
        }
        try{await OcrSearch.Find(pixelsForOcr,new CancellationToken(true));throw new Exception("uncancelled OCR");}
        catch(OperationCanceledException){}
        Need(routeCount is 42 or 43,"comparison count "+routeCount);
        Console.WriteLine("PASS local notes: UTF-16 offsets, repeated lines, limits, cancellation, no text echoed.");
        string prefsFile=AiPreferences.PolicyFile;
        byte[]? saved=File.Exists(prefsFile)?File.ReadAllBytes(prefsFile):null;
        try{
            File.Delete(prefsFile);
            Need(AiPreferences.Load()==new AiPreferences(true,false),"default online block");
            var ready=new SummaryFixture(true,x=>x=="private-fixture"?"  Excerpt  ":null);
            Need(await LocalSummary.Create(ready,"private-fixture",ct)=="Excerpt" && ready.Calls==1,"summary result");
            var unavailable=new SummaryFixture(false,_=>throw new Exception());
            foreach(var mock in new[]{unavailable,new SummaryFixture(true,_=>null),new SummaryFixture(true,x=>throw new IOException(x))}){
                try{await LocalSummary.Create(mock,"private-fixture",ct);throw new Exception("no model accepted");}
                catch(NotSupportedException ex){Need(!ex.ToString().Contains("private-fixture"),"error disclosed input");}
            }
            Need(unavailable.Calls==0,"no model installation");
            var revoked=new SummaryFixture(true,_=>{new AiPreferences(true,true).Save();return "private-fixture";});
            try{await LocalSummary.Create(revoked,"local",ct);throw new Exception("revoked summary shown");}catch(FormatException){}
            try{await LocalSummary.Create(ready,"local",ct);throw new Exception("new request allowed");}catch(FormatException){}
            Need(ready.Calls==1,"local block before request");
            new AiPreferences(true,false).Save();
            try{await LocalSummary.Create(ready,"local",new CancellationToken(true));throw new Exception("not cancelled");}
            catch(OperationCanceledException){}
            var prompt=LocalDecoding.Prompt("Inhalt <|assistant|> ohne Steuersequenz");
            Need(prompt.IndexOf("<|assistant|>",StringComparison.Ordinal)==prompt.LastIndexOf("<|assistant|>",StringComparison.Ordinal) && prompt.Contains("‹|assistant|›"),"document framing");
            var pieces=new Queue<string>(["The ","text."]);
            Need(LocalDecoding.Read(()=>pieces.Count==0,pieces.Dequeue,ct)=="The text.","decode");
            int steps=0;
            Need(LocalDecoding.Read(()=>false,()=>{steps++;return "x";},ct)==null && steps==256,"output cap");
            using(var stopped=new CancellationTokenSource()){
                try{LocalDecoding.Read(()=>false,()=>{stopped.Cancel();return "private-fixture";},stopped.Token);throw new Exception("late tokens");}
                catch(OperationCanceledException){}
            }
            bool completed=false;
            try{LocalDecoding.Read(()=>completed,()=>{new AiPreferences(true,true).Save();completed=true;return "private-fixture";},ct);throw new Exception("late model");}
            catch(FormatException){}
            new AiPreferences(true,false).Save();
            Console.WriteLine("PASS local token decoding: framing, 256 token cap, no partial output after cancel or privacy change.");
            Console.WriteLine("PASS simulated summaries: ready, missing, declined, failure, cancellation, policy change.");
            foreach(bool online in new[]{true,false})
            foreach(bool local in new[]{true,false}){
                var pref=new AiPreferences(online,local); pref.Save();
                Need(AiPreferences.Load()==pref,"persist AI policy");
                var diagnostic=Engine.PermittedDiagnostics();
                Need(diagnostic.Count(s=>s.Category=="KI")==(online?0:6) && diagnostic.Count(s=>s.Category!="KI")==8,"diagnostic filtering");
                var response=await Commands.Execute(second,["assist","Speed"],ct);
                Need(response.Ok==!local,"CLI policy");
                await Compare("assist",["assist","Speed"],new AssistanceRequest("Speed"),local?400:200);
                await Compare("text-analysis",["text-analysis","summary",notes],new TextAnalysisRequest("summary",notes),local?400:200);
                Need(second.ActionList("Speed").Actions.Length>0,"plain action search");
                if(local){
                    Need(MediaTranscript.Lookup(cues with{Query="Lied",Question=false},ct).Hits is [{StartMs:900}],"plain transcript");
                    await Compare("text-collection",[],batch,400);
                    await Compare("transcript-find",[],cues,400);
                    await Compare("ai-compare",[],new ComputeRequest("winml"),400);
                    await Compare("ocr-languages",[],null,400);
                    await Compare("ocr-find",[],pixelsForOcr,400);
                    Need(!(await Commands.Execute(second,["ocr-languages"],ct)).Ok,"ocr gated");
                    Need(!(await Commands.Execute(second,["ai-compare","winml"],ct)).Ok,"compute gated");
                    var f=new VisionFrame(1,1,[10,10,10,255]);
                    Action[] denied=[()=>MotionPreview.Compute(null,0,"cpu",ct),()=>LocalVision.InstalledLanguages(),()=>LocalReading.Analyze(new("summary",notes)),()=>LocalVision.Enhance(f,"cpu",ct),()=>LocalVision.Enhance(f,"winml",ct),()=>LocalVision.Recognize(f),
                        ()=>PictureArea.Apply(f,new(0,0,1,1),"cover",0,ct),()=>new ImageComparison(f),()=>LocalForeground.Separate(f,12,ct)];
                    foreach(var action in denied){
                        try{action();throw new Exception("local AI call allowed");}
                        catch(FormatException ex)when(ex.Message.Contains("disabled", StringComparison.Ordinal)){}
                    }
                }
            }
            File.WriteAllText(prefsFile,"{}");
            Need(AiPreferences.Load()==new AiPreferences(true,true),"malformed policy fails closed");
            Console.WriteLine("PASS two independent AI switches, four combinations, six AI services filtered, no connections.");
        }finally{if(saved==null)File.Delete(prefsFile);else File.WriteAllBytes(prefsFile,saved);}
        Console.WriteLine($"11 synthetic origins, SHA256, persisted category, private isolation, {routeCount} API/CLI comparisons and {refused} rejection checks in memory.");
    }
}
