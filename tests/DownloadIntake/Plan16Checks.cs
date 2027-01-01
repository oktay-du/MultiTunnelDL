using MultiTunnelDL.Core;
using System.Text.Json;

internal static partial class ReviewChecks
{
    internal static async Task Permissions(string folder)
    {
        var path=Path.Combine(folder,"rules.bin");
        await File.WriteAllBytesAsync(path,[1,2,3,4,5,6]);
        var job=Job("rules",path);
        static void Invalid(Action call,string message)
        {
            try {call();}
            catch(Exception e) when(e is IOException or FormatException){return;}
            throw new Exception(message);
        }
        string revision;
        await using(var engine=Start(job))
        {
            var before=engine.NetworkActionSettings();
            Need(before.Networks.Count==11 && before.Networks.Values.All(v=>v.Length==10),"matrix");
            var view=await engine.InspectContent(new(job.Id),default);
            var permit=engine.ApproveContentTarget(job.Id,view.Identity.Key,"ed2k",true);
            Invalid(()=>engine.ChangeNetworkActions(new(before.Revision,[new("ed2k","revoke",false)])),"withdrawal locked");
            Invalid(()=>engine.ChangeNetworkActions(new(before.Revision,[new("torrent","fetch",false),new("usenet","post",true)])),"unsupported action");
            Invalid(()=>engine.ChangeNetworkActions(new(before.Revision,[new("ed2k","search",true),new("ed2k","search",false)])),"duplicate");
            Need(engine.NetworkActionSettings().Revision==before.Revision,"failed edit was atomic");
            var changed=engine.ChangeNetworkActions(new(before.Revision,[
                new("ed2k","identity",false),new("ed2k","sources",false),new("https","fetch",false),
                new("torrent","sources",false),new("torrent-i2p","receive",false),
                new("usenet","search",false),new("opennap","chat",false)]));
            revision=changed.Revision;
            Invalid(()=>engine.ChangeNetworkActions(new(before.Revision,[new("ed2k","identity",true)])),"stale edit");
            Invalid(()=>engine.ApproveContentTarget(job.Id,view.Identity.Key,"ed2k",true),"permission bypass");
            Need(engine.RevokeContentGrant(permit.Id)==0,"pending approval revoked");
            Need(revision!=before.Revision && !engine.AllowsNetworkAction("http","fetch"),"http alias");
            Need(!engine.SearchSources().Any(o=>o.Network=="Usenet"),"sources filtered");
            Need(!engine.AllowsNetworkAction("torrent","fetch") && !engine.AllowsNetworkAction("torrent-i2p","offer")
                && engine.AllowsNetworkAction("torrent-i2p","fetch"),"independent overlay");
            Need(changed.Networks["ed2k"].Single(a=>a.Id=="export") is {Allowed:true,Enabled:false},"effective permission");
            Need(engine.AllowsNetworkAction("ed2k","revoke"),"can always withdraw");
            var updated=await engine.InspectContent(new(job.Id),default);
            Need(updated.Slots.Single(s=>s.Id=="ed2k") is {Action:null} e && e.Findings.All(f=>f.Reference==null && f.NetworkId==null),"no link");
            var settings=new Settings { Ed2kDownloads=true,Ed2kServers="8.8.8.8:4661",DisabledNetworkActions=["ed2k/sources"] };
            Need(Engine.SelectedEd2kEndpoints(settings,false).Servers.Length==0,"resolution blocked");
            Need(!JsonSerializer.Serialize(changed).Contains("private-key"),"permission summary private");
        }
        await using var reopened=new Engine(false,false,offlineFixture:true);
        Need(!reopened.AllowsNetworkAction("opennap","chat") && revision==reopened.NetworkActionSettings().Revision,"restart");
        reopened.ChangeNetworkActions(new(revision,[new("ed2k","identity",true)]));
        Need(reopened.AllowsNetworkAction("ed2k","offer") && !reopened.AllowsNetworkAction("ed2k","sources"),"independent edit");
    }

    private static async Task Rejected(Func<Task> call,string message)
    {
        try{await call();}
        catch(Exception ex)when(ex is IOException or ArgumentException or FormatException or InvalidOperationException){return;}
        throw new Exception(message);
    }

    internal static async Task Exports(string folder)
    {
        var ct=CancellationToken.None;
        string source=Path.Combine(folder,"export test ü.bin"),second=Path.Combine(folder,"another.bin");
        await File.WriteAllBytesAsync(source,Enumerable.Range(1,28467).Select(i=>(byte)i).ToArray());
        await File.WriteAllBytesAsync(second,[5,6,7,8,9]);
        var a=Job("first",source);
        var b=Job("second",second);
        var c=Job("noexport",source) with {AccountName="private-login"};
        var n=Job("news",second);
        var raw=System.Text.Encoding.UTF8.GetBytes("""
            <nzb><head><meta type="password">private-key</meta></head>
            <file subject='"another.bin" yEnc' poster="private-login"><groups><group>alt.test</group></groups>
            <segments><segment number="2" bytes="2">a-2@example.invalid</segment><segment number="1" bytes="3">a-1@example.invalid</segment></segments></file></nzb>
            """);
        n=n with {Kind="usenet",NzbData=Convert.ToBase64String(raw),UsenetMetrics=new(DateTimeOffset.UtcNow,1,2,0,0,0,0,0,0,[])};
        await using var engine=Start(a,b,c,n);
        var checkedFile=await engine.InspectContent(new(a.Id),ct);
        var req=new ContentExportRequest(a.Id,checkedFile.Identity.Key);
        var meta=source+".torrent";
        await Engine.CreateTorrent(source,meta,["https://tracker.example.invalid/private-key"],false,ct);
        await engine.LinkContentTorrent(a.Id,req.ExpectedKey,meta,ct);
        var preview=await engine.ExportContent(req with {Preview=true});
        Need(preview.Preview && preview.LocalDirectory==null && !Directory.Exists(Path.Combine(Storage.Root,"Shares",preview.StableId)),"no draft in preview");
        bool rejected=false;
        try{await engine.ExportContent(req with {Target="ed2k",ExpectedPreview=preview.PreviewRevision});}
        catch(IOException e) when(e.Message.Contains("changed since the preview")){rejected=true;}
        Need(rejected && !Directory.Exists(Path.Combine(Storage.Root,"Shares",preview.StableId)),"stale preview before export");
        var approved=await engine.ExportContent(req with {Target="ed2k",Preview=true});
        var single=await engine.ExportContent(req with {Target="ed2k",ExpectedPreview=approved.PreviewRevision});
        Need(single.Files.Contains("ed2k.txt")&&!single.Files.Contains("gnutella.txt"),"single target");
        var result=await engine.ExportContent(req);
        Need(result.StableId==preview.StableId && result.Files.Contains("magnet.txt") && result.Files.Contains("Contents.torrent"),"torrent output");
        string dir=result.LocalDirectory!;
        foreach(var name in result.Files)
        {
            string text=File.ReadAllText(Path.Combine(dir,name));
            Need(!text.Contains("private-key")&&!text.Contains("tracker.example")&&!text.Contains(folder)&&!text.Contains("private-login"),"metadata privacy");
        }
        var file=checkedFile.Identity.Files[0];
        Need(Ed2kFile.Parse(File.ReadAllText(Path.Combine(dir,"ed2k.txt")).Trim()).Digest==file.Ed2k,"ed2k validated");
        Need(File.ReadAllText(Path.Combine(dir,"ares.txt")).StartsWith("Search information for"),"honest legacy hint");
        var hash=Torrent.LocalMetadata(File.ReadAllBytes(Path.Combine(dir,"Contents.torrent"))).FileList.InfoHash;
        Need(File.ReadAllText(Path.Combine(dir,"magnet.txt")).Contains(hash),"magnet identity preserved");
        var repeat=await engine.ExportContent(req);
        Need(repeat.Reused.Length==result.Files.Length && repeat.StableId==result.StableId,"idempotent export");
        Need(Directory.EnumerateFiles(dir).Count()==result.Files.Length&&!JsonSerializer.Serialize(result).Contains(dir),"only helper files");
        var checkedNews=await engine.InspectContent(new(n.Id),ct);
        var news=await engine.ExportContent(new(n.Id,checkedNews.Identity.Key,"usenet"));
        var nzb=File.ReadAllBytes(Path.Combine(news.LocalDirectory!,"Contents.nzb"));
        Need(Engine.ArticleIdentity(nzb)==Engine.ArticleIdentity(raw)&&!System.Text.Encoding.UTF8.GetString(nzb).Contains("private-"),"sanitized index");
        var options=await engine.ContentPackage(new(a.Id),ct);
        var selection=new ContentPackageRequest(a.Id,"preview",Choices:options.Options.Where(x=>x.JobId==a.Id||x.JobId==b.Id).Select(o=>o.Choice).ToArray());
        var choice=await engine.ContentPackage(selection,ct);
        var saved=await engine.ContentPackage(selection with {Action="save",ExpectedRevision=choice.Revision},ct);
        var packageReq=new ContentExportRequest(a.Id,saved.SavedKey!,"all",saved.SavedRevision);
        var package=await engine.ExportContent(packageReq);
        Need(package.StableId!=result.StableId && File.ReadAllLines(Path.Combine(package.LocalDirectory!,"checksums.sha256")).Length==2,"explicit selection");
        await Rejected(()=>engine.ExportContent(packageReq with {PackageRevision=new string('0',64)}),"stale revision");
        await Rejected(()=>engine.ExportContent(req with {Id=c.Id}),"account export");
        var auth=engine.NetworkActionSettings();
        engine.ChangeNetworkActions(new(auth.Revision,[new("ed2k","export",false)]));
        await Rejected(()=>engine.ExportContent(req with {Target="ed2k"}),"disabled export");
        foreach(string name in new[]{"../escape","a/../x","x:bad","bad\tline","C:\\secret","a//b","evil\u202efile"})
        {
            try{ContentExportFormats.ValidateName(name);throw new Exception("unsafe relative path");}catch(FormatException){}
        }
        string collision=Path.Combine(dir,"magnet.txt");
        await File.WriteAllTextAsync(collision,"do not replace");
        await Rejected(()=>engine.ExportContent(req),"foreign file overwritten");
        Need(File.ReadAllText(collision)=="do not replace","preserve edits");
        await File.WriteAllBytesAsync(source,[1,2,3]);
        await Rejected(()=>engine.ExportContent(packageReq),"changed package");
        await Rejected(()=>engine.ExportContent(req),"changed source");
        Need(!Directory.EnumerateDirectories(Path.GetDirectoryName(dir)!,".partial-*").Any(),"no partial drafts");
    }

    internal static async Task Recovery(string folder)
    {
        var payload=new byte[174097];
        new Random(723).NextBytes(payload);
        string path=Path.Combine(folder,"parity-source.bin"),other=Path.Combine(folder,"second-source.bin");
        await File.WriteAllBytesAsync(path,payload);
        await File.WriteAllBytesAsync(other,payload[..18314]);
        var first=Job("parity",path);
        var second=Job("other",other);
        var ct=CancellationToken.None;
        await using var engine=Start(first,second);
        var view=await engine.InspectContent(new(first.Id),ct);
        var req=new ContentExportRequest(first.Id,view.Identity.Key);
        var settings=engine.RecoveryOptions();
        Need(settings.Profile is {Enabled:true,Percent:5},"default recovery policy");
        var low=Par2Repair.Estimate(view.Identity,settings.Profile,128);
        Need(low is {SpaceAvailable:false,Supported:true,ExtraBytes:>0},"waiting for space");
        await Rejected(()=>Task.Run(()=>Par2Repair.Generate(view.Identity,new Dictionary<string,string>(),low,ct)),"low-space generation");
        await Rejected(()=>Task.Run(()=>engine.ChangeRecoveryOptions(new(settings.Revision,new(true,45)))),"percentage bounds");
        var plan=(await engine.ExportContent(req with {Preview=true})).Recovery!;
        Need(plan.SpaceAvailable && !plan.Reused && plan.EstimatedSeconds>=1,"estimation");
        var noRecovery=await engine.ExportContent(req with {Recovery=false});
        Need(!noRecovery.Files.Any(f=>f.EndsWith(".par2")),"one-time skip");
        var result=await engine.ExportContent(req);
        Need(result.Recovery is {Supported:true,ReconstructionVerified:true,Reused:false},"generation");
        var packets=result.Files.Where(f=>f.EndsWith(".par2")).Select(f=>Path.Combine(result.LocalDirectory!,f)).ToArray();
        Need(packets.Length==2 && packets.Sum(p=>new FileInfo(p).Length)==plan.ExtraBytes,"exact space");
        var check=Par2Repair.Repair(packets,ct,null,folder,folder);
        Need(check.Output==null && check.Verified.Length==1,"independent reader");
        var again=await engine.ExportContent(req);
        Need(again.Recovery is {Reused:true,ReconstructionVerified:true},"cached parity");
        var broken=payload.ToArray();
        broken[2]^=0x33;broken[^1]^=0x55;
        await File.WriteAllBytesAsync(path,broken);
        var repaired=Par2Repair.Repair(packets,ct,null,folder,folder);
        Need(File.ReadAllBytes(Path.Combine(repaired.Output!,Path.GetFileName(path))).SequenceEqual(payload),"multiple corrupt blocks");
        Need(File.ReadAllBytes(path).SequenceEqual(broken),"original untouched");
        await Rejected(()=>engine.ExportContent(req),"changed source with existing receipt");
        await File.WriteAllBytesAsync(path,payload);
        settings=engine.ChangeRecoveryOptions(new(settings.Revision,new(false,5,6)));
        Need((await engine.ExportContent(req)).Recovery is {Enabled:false},"profile opt out");
        var local=engine.RecoveryOptions(first.Id);
        var changed=engine.ChangeRecoveryOptions(new(local.Revision,new(true,10,4),first.Id));
        Need(!engine.RecoveryOptions(second.Id).Effective.Enabled,"job isolation");
        Need((await engine.ExportContent(req)).Recovery is {Enabled:true,ReconstructionVerified:true},"override");
        await Rejected(()=>Task.Run(()=>engine.ChangeRecoveryOptions(new(local.Revision,null,first.Id))),"stale settings");
        var selection=await engine.ContentPackage(new(first.Id),ct);
        var package=new ContentPackageRequest(first.Id,"preview",Choices:selection.Options.Select(o=>o.Choice).ToArray());
        var preview=await engine.ContentPackage(package,ct);
        var saved=await engine.ContentPackage(package with {Action="save",ExpectedRevision=preview.Revision},ct);
        var export=await engine.ExportContent(new(first.Id,saved.SavedKey!,"par2",saved.SavedRevision));
        var group=export.Files.Where(f=>f.EndsWith(".par2")).Select(f=>Path.Combine(export.LocalDirectory!,f)).ToArray();
        var damaged=payload[..18314];damaged[31]^=0x07;
        await File.WriteAllBytesAsync(other,damaged);
        var repair=Par2Repair.Repair(group,ct,null,folder,folder);
        Need(File.ReadAllBytes(Path.Combine(repair.Output!,Path.GetFileName(other))).SequenceEqual(payload[..18314]),"package reconstruction");
        Need(!engine.ChangeRecoveryOptions(new(changed.Revision,null,first.Id)).Effective.Enabled,"restore defaults");
        await File.WriteAllBytesAsync(packets.First(p=>p.Contains(".vol")),[1,2,3]);
        await Rejected(()=>engine.ExportContent(req with {Target="par2"}),"damaged volume reused");
        var cancel=new CancellationToken(true);
        try{await engine.ExportContent(req,cancel);throw new Exception("cancellation ignored");}catch(OperationCanceledException){}
    }

    internal static async Task Rules(string folder)
    {
        var ct=CancellationToken.None;
        string path=Path.Combine(folder,"rules-approval.txt");
        await File.WriteAllBytesAsync(path,Enumerable.Range(0,512).Select(i=>(byte)i).ToArray());
        var original=Job("future",path) with {ContentCategory="Documents"};
        var older=Job("prior",path) with {ContentCategory="Documents"};
        var confidential=Job("protected",path) with {ContentCategory="Documents",ContentTags=["Private"]};
        var signed=Job("signed",path) with {ContentCategory="Documents",Url="https://example.invalid/file?X-Amz-Signature=secret"};
        var keyed=Job("account-url",path) with {ContentCategory="Documents",Url="https://example.invalid/x?token=NEVER_PRINT"};
        string category="Documents";
        await using(var setup=Start(original,older,confidential,signed,keyed))
        {
            var rules=setup.SharingRules();
            Need(rules.Default=="ask"&&rules.Rules.Length==0,"initial policy asks");
            var edit=new SharingEdit(rules.Revision,"https",category,"ed2k","automatic");
            await Rejected(()=>Task.Run(()=>setup.ChangeSharingRule(edit)),"automatic without rights");
            await Rejected(()=>Task.Run(()=>setup.ChangeSharingRule(edit with {RightsConfirmed=true,Category="All files"})),"global rule");
            await Rejected(()=>Task.Run(()=>setup.ChangeSharingRule(edit with {RightsConfirmed=true,Target="usenet"})),"automatic post");
            rules=setup.ChangeSharingRule(edit with {RightsConfirmed=true});
            await Rejected(()=>Task.Run(()=>setup.ChangeSharingRule(edit with {Mode="ask"})),"obsolete rule edit");
            var old=await setup.InspectContent(new(older.Id),ct);
            Need((await setup.ApplyCompletedRulesFixture(older.Id,ct)).Length==0,"not retroactive");
            var pending=setup.ApproveContentTarget(older.Id,old.Identity.Key,"gnutella",true);
            setup.ChangeSharingRule(new(rules.Revision,"https",category,"gnutella","private"));
            Need(setup.RevokeContentGrant(pending.Id)==0,"private cancels approvals");
            await Rejected(()=>Task.Run(()=>setup.ApproveContentTarget(older.Id,old.Identity.Key,"gnutella")),"private approval");
            await Rejected(()=>setup.AddGnutellaShares([path],ct),"direct legacy dialog");
            Need((await setup.InspectContent(new(older.Id),ct)).Slots.Single(s=>s.Id=="gnutella").Action==null,"private action not shown");
            foreach(var item in new[]{confidential,signed,keyed})
            {
                var hidden=await setup.InspectContent(new(item.Id),ct);
                Need(hidden.Protection=="confidential"&&hidden.Slots.All(slot=>slot.Action==null),"private content");
                Need(!JsonSerializer.Serialize(hidden).Contains("NEVER_PRINT"),"no token exposure");
                await Rejected(()=>setup.ContentPackage(new(item.Id),ct),"protected package");
                await Rejected(()=>setup.ExportContent(new(item.Id,hidden.Identity.Key),ct),"protected export");
                await Rejected(()=>Task.Run(()=>setup.ApproveContentTarget(item.Id,hidden.Identity.Key,"ed2k")),"protected handoff");
                await Rejected(()=>setup.InspectContent(new(item.Id,hidden.Identity.Key,true),ct),"private name lookup");
            }
        }
        var state=Storage.Read();
        state.Jobs.Single(j=>j.Id==original.Id).CompletedAt=DateTimeOffset.UtcNow;
        Storage.Save(state);
        await using var live=new Engine(false,false,offlineFixture:true);
        var completed=await live.InspectContent(new(original.Id),ct);
        Need(live.SharingRules().Rules.Length==2,"persist policy");
        live.SetReleaseReview(true);
        await Rejected(()=>live.ApplyCompletedRulesFixture(original.Id,ct),"missing required review");
        live.SetReleaseReview(false);
        var first=await live.ApplyCompletedRulesFixture(original.Id,ct);
        Need(first is [{Network:"ed2k",Status:"listed",Added:1}],"explicit auto rule");
        Need(live.GnutellaShares().Length==0&&live.Ed2kShares().Length==1,"only approved target");
        var again=await live.PrepareContentShares(original.Id,completed.Identity.Key,["ed2k"],ct);
        Need(again.Single().Added==0 && live.Ed2kShares().Length==1,"no duplicate between automatic/manual");
        var rules2=live.SharingRules();
        live.ChangeSharingRule(new(rules2.Revision,"https",category,"ed2k","ask"));
        Need((await live.ApplyCompletedRulesFixture(original.Id,ct)).Length==0,"ask restored");
    }

    internal static async Task ActivityHistory(string folder)
    {
        var ct=CancellationToken.None;
        string source=Path.Combine(folder,"target-record.dat");
        await File.WriteAllBytesAsync(source,[1,2,3,4,5,6,7,8,9]);
        var job=Job("timeline",source);
        string identity,target;
        ContentMember file;
        await using(var setup=Start(job))
        {
            var view=await setup.InspectContent(new(job.Id),ct);
            identity=view.Identity.Key;file=view.Identity.Files[0];
            var start=setup.SharingStatus(job.Id);
            target=start.Single(x=>x.Target=="ed2k").Id;
            Need(start.Length==11 && start.Select(x=>x.Id).Distinct().Count()==11 && start.All(x=>x.SentBytes==0),"independent target ids");
            var grant=setup.ApproveContentTarget(job.Id,identity,"ed2k");
            Need(setup.SharingStatus(job.Id).Single(t=>t.Target=="ed2k").Phase=="prepared","approved state");
            await setup.RunContentGrant(grant.Id,ct);
            await setup.PrepareContentShares(job.Id,identity,["gnutella","opennap"],ct);
            var statuses=setup.SharingStatus(job.Id);
            Need(statuses.Single(x=>x.Target=="ed2k").Phase=="waiting" && statuses.Single(x=>x.Target=="opennap").Phase=="failed","offline states");
        }
        var state=Storage.Read();
        var now=DateTimeOffset.UtcNow;
        state.Ed2kPublications.Add(new("pub","run","kad","route","test",now,now,"ok",1,
            [new(file.Name,file.Ed2k,"kad","source-observed",now)]));
        state.Ed2kUploads.Add(new("sent",file.Name,file.Ed2k,file.Length,"kad","route",now,now,6,6,"partial"));
        state.Ed2kUploads.Add(new("old",file.Name,file.Ed2k,file.Length,"kad","route",now.AddDays(-1),now,900,6,"partial"));
        state.GnutellaUploads.Add(new(file.Name,Gnutella.EncodeSha1(Convert.FromHexString(file.Sha1)),"thex",0,9,9,"ok",now));
        Storage.Save(state);
        await using var restored=new Engine(false,false,offlineFixture:true);
        var after=restored.SharingStatus(job.Id);
        var ed=after.Single(s=>s.Target=="ed2k");
        Need(ed.Id==target && ed is {SentBytes:6,ExternalSourceObserved:true,ReceiptConfirmed:false,Phase:"transferred"},"evidence survives restart");
        Need(after.Single(s=>s.Target=="gnutella").SentBytes==0,"hash tree excluded");
        Need(!JsonSerializer.Serialize(after).Contains("private-key")&&!JsonSerializer.Serialize(after).Contains(file.Name),"no identifiers in projection");
        var result=await Commands.Execute(restored,["sharing-status",job.Id],ct);
        Need(result.Ok && result.Result is SharingActivity[] {Length:11},"cli decisions");
    }
    internal static async Task PostingFlow(string folder)
    {
        string path=Path.Combine(folder,"simulate.bin");
        var bytes=new byte[55000];new Random(74).NextBytes(bytes);
        await File.WriteAllBytesAsync(path,bytes);
        var job=Job("posting",path);
        await using var engine=Start(job);
        var info=await engine.InspectContent(new(job.Id),CancellationToken.None);
        var draft=new PostingSimulationRequest(job.Id,info.Identity.Key,SegmentKiB:16);
        Need((await engine.SimulatePosting(draft)).Phase=="blocked","read-only is not posting");
        draft=draft with {Permission="allowed"};
        Need((await engine.SimulatePosting(draft with {Group="other"})).Phase=="blocked","allowed groups");
        var fee=draft with {Fee=true};
        var quote=await engine.SimulatePosting(fee);
        Need(quote is {Phase:"draft",Articles:4,Receipts.Length:0},"fee preview");
        fee=fee with {Revision=quote.Revision,RightsConfirmed=true};
        Need((await engine.SimulatePosting(fee)).Phase=="blocked","separate fee consent");
        await Rejected(()=>engine.SimulatePosting(fee with {SegmentKiB=32,FeeConfirmed=true}),"changed draft");
        foreach(string scenario in new[]{"accepted","timeout-found","timeout-missing","timeout-unknown","rejected"})
        {
            var plan=draft with {Scenario=scenario};
            var preview=await engine.SimulatePosting(plan);
            var run=await engine.SimulatePosting(plan with {Revision=preview.Revision,RightsConfirmed=true});
            Need(run.Simulation && !run.Published && run.Receipts.Select(r=>r.Article).Distinct().Count()==run.Receipts.Length,"local, unique");
            Need(run.Receipts.First().Attempts==(scenario=="timeout-missing"?2:1),"only retry a confirmed absence");
            if(scenario is "timeout-unknown" or "rejected")
                Need(run is {Phase:"incomplete",IndexComplete:false,BytesVerified:false},"no incomplete NZB");
            else Need(run is {Phase:"simulated",BytesVerified:true,IndexComplete:true,Receipts.Length:4},"readback "+scenario);
        }
        var single=draft with {SegmentKiB=128};
        var one=await engine.SimulatePosting(single);
        Need((await engine.SimulatePosting(single with {Revision=one.Revision,RightsConfirmed=true})) is {BytesVerified:true,Articles:1},"single");
    }
    internal static async Task StopShares(string folder)
    {
        var ct=CancellationToken.None;
        string first=Path.Combine(folder,"revoke.bin"),second=Path.Combine(folder,"keep.bin");
        await File.WriteAllBytesAsync(first,[9,8,7,6,5,4,3,2,1]);
        await File.WriteAllBytesAsync(second,[91,32,45,69,2,2,1]);
        var job=Job("revoke",first);
        var other=Job("retain",second);
        string key,permit;
        long revision;
        await using(var e=Start(job,other))
        {
            key=(await e.InspectContent(new(job.Id),ct)).Identity.Key;
            string key2=(await e.InspectContent(new(other.Id),ct)).Identity.Key;
            await e.PrepareContentShares(job.Id,key,["ed2k"],ct);
            await e.PrepareContentShares(other.Id,key2,["ed2k","gnutella"],ct);
            permit=e.ApproveContentTarget(job.Id,key,"gnutella",true).Id;
            var result=e.ChangeSharingStop(new(job.Id));
            Need(result is {Stopped:true,Entries:1,Permissions:1},"listed and persisted handoff removed");
            revision=result.Revision;
            Need(e.ContentGrants(job.Id).Length==0 && e.ContentGrants(other.Id).Length==2,"only selected download");
            Need(e.SharingStatus(job.Id).All(s=>s.Phase=="stopped"),"all targets stopped");
            await Rejected(()=>e.RunContentGrant(permit,ct),"retired grant");
            await Rejected(()=>e.QueueFilePublication(first,null,ct),"no relay after stop");
        }
        await using var reader=new Engine(false,false,offlineFixture:true);
        Need(reader.SharingIsStopped(job.Id,out long saved) && saved==revision && reader.ContentGrants(job.Id).Length==0,"saved block");
        Need(reader.ContentGrants(other.Id).Length==2,"other entries remain after restart");
        await Rejected(()=>Task.FromResult(reader.ApproveContentTarget(job.Id,key,"ed2k")),"no new permit");
        await Rejected(()=>Task.FromResult(reader.ChangeSharingStop(new(job.Id,true,saved-1))),"stale unlock");
        Need(!reader.ChangeSharingStop(new(job.Id,true,saved)).Stopped && !reader.ContentGrants(job.Id).Any(),"no automatic restart");
        Need(reader.ApproveContentTarget(job.Id,key,"gnutella").Id!=permit,"fresh consent");
        var cli=await Commands.Execute(reader,["sharing-stop",JsonSerializer.Serialize(new SharingStopRequest(job.Id))],ct);
        Need(cli.Ok && cli.Result is SharingStopResult {Stopped:true,Permissions:1},"stop from CLI");
        Need(File.Exists(first) && File.Exists(second) && !reader.DeliveryRunning(),"no files removed or service started");
    }
    internal static async Task CandidateLookup(string folder)
    {
        var ct=CancellationToken.None;
        var sample=new DownloadItem("pending","https://example.invalid/public.bin","example.invalid")
            {Status="Paused",Kind="http",Total=800,Bytes=40};
        var other=sample with {Id="second",Url="https://example.invalid/new.bin",Total=null};
        var blocked=sample with {Id="private",Url="https://example.invalid/public.bin?token=private"};
        var direct=Path.Combine(folder,"public.bin");await File.WriteAllBytesAsync(direct,new byte[800]);
        var finished=Job("complete",direct);
        await using var e=Start(sample,other,blocked,finished);
        int calls=0;
        string[] active=[];
        SearchSourceOption[] providers=[new("edge","One","eD2k / Kad"),new("too-many","Two","Usenet"),
            new("not-text","Unknown","Usenet"){QueryMode="imdb"}];
        Task<SearchResults> Mock(string query,string[] ids,CancellationToken token)
        {
            calls++;active=ids;
            var status=ids.Select(id=>id=="too-many"?new SearchSourceStatus(id,"Two",SearchSourcePhase.Failed,0)
                {IndexerFailure=new("rate-limit",429,RetryAt:DateTimeOffset.UtcNow.AddMinutes(5))}:
                new SearchSourceStatus(id,"One",SearchSourcePhase.Completed,2)).ToArray();
            return Task.FromResult(new SearchResults([new(query,"One","ed2k","example",800,InfoHash:new string('d',32)),
                new(query+" other","One","ed2k","other",810)],[]){Sources=status});
        }
        e.CandidateFixture(providers,Mock);
        var preview=await e.InspectContent(new(sample.Id),ct);
        Need(preview.Query=="public.bin" && preview.Identity.Key=="" && preview.SearchRevision?.Length==64 && calls==0,"preview is local");
        await Rejected(()=>e.InspectContent(new(sample.Id,"wrong",true),ct),"wrong consent");
        Need((await e.InspectContent(new(blocked.Id),ct)).SearchRevision==null,"private blocked");
        await Rejected(()=>e.InspectContent(new(blocked.Id,preview.SearchRevision,true),ct),"cannot use other job");
        var request=new ContentRequest(sample.Id,preview.SearchRevision,true);
        var list=await Task.WhenAll(e.InspectContent(request,ct),e.InspectContent(request,ct));
        var hits=list[0].Slots.Single(s=>s.Id=="ed2k").Findings;
        Need(calls==1 && active.SequenceEqual(["edge","too-many"]),"one call for concurrent requests");
        Need(hits.Length==2 && hits.Any(h=>h.Evidence=="different") && hits.Any(h=>h.Evidence=="candidate") &&
            hits.All(h=>h.Reference==null && h.ReviewId==null),"no trust or reference");
        var another=await e.InspectContent(new(other.Id),ct);
        var unknown=await e.InspectContent(new(other.Id,another.SearchRevision,true),ct);
        Need(active.SequenceEqual(["edge"]) && unknown.Slots.Single(s=>s.Id=="ed2k").Findings.All(f=>f.Evidence=="candidate"),"independent backoff and unknown size");
        var complete=await e.InspectContent(new(finished.Id),ct);
        var searched=await e.InspectContent(new(finished.Id,complete.Identity.Key,true),ct);
        Need(searched.Identity.Files.Length==1 && searched.Slots.Single(s=>s.Id=="ed2k").Findings.All(h=>h.Evidence=="different"),"completed direct download checked by hash");
        e.CandidateFixture([providers[0] with {Revision="new"}],Mock);
        await Rejected(()=>e.InspectContent(request,ct),"old approval after sources change");
        Need(calls==3,"no extra lookups");
    }
    internal static async Task LocalRangeFlow(string folder)
    {
        var data=new byte[46011];new Random(24).NextBytes(data);var token=CancellationToken.None;
        string source=Path.Combine(folder,"shared.bin");
        await File.WriteAllBytesAsync(source,data);
        var hash=new Md4();hash.Append(data);string md4=Convert.ToHexString(hash.Finish());
        string link=$"ed2k://|file|shared.bin|{data.Length}|{md4}|p={md4}|/";
        var from=Job("other",source);
        var t=new DownloadItem("parts",link,"ed2k"){Kind="ed2k",Status="Paused"};
        await using(var e=Start(t,from))
        {
            var offers=e.LocalRanges(new(t.Id));
            Need(offers.Options.Length==1 && !offers.Attached,"eligible source");
            var next=e.LocalRanges(new(t.Id,offers.Revision,offers.Options[0].Key));
            Need(next.Attached && next.Options.Single().Selected,"explicit mapping");
            var blocked=e.ChangeSharingStop(new(from.Id));
            Need(e.LocalRanges(new(t.Id)).Options.Length==0 && blocked.Stopped,"source revoked");
        }
        var donor=new RangeDonor(source,data.Length,()=>true);
        var output=Path.Combine(folder,"target.ed2k");
        var result=await Ed2kTransfer.Save((_,_)=>throw new Exception("must not dial"),link,output,(_,_)=>{},null,token,donor:donor);
        Need(result=="shared.bin" && File.ReadAllBytes(output).SequenceEqual(data),"verified eD2k flow");
        var tree=await GnutellaThex.Build(new MemoryStream(data),data.Length,token);
        await using var target=new FileStream(Path.Combine(folder,"target.gnutella"),FileMode.Create,FileAccess.ReadWrite);
        Need(await donor.Thex(target,0,tree,"other",token)==0 && target.Length==0,"tree pin");
        Need(await donor.Thex(target,0,tree,tree.Root,token)==data.Length && target.Length==data.Length,"complete tree");
        target.SetLength(0);
        data[checked((int)(tree.RangeBytes+3))]^=8;
        await File.WriteAllBytesAsync(source,data);
        Need(await donor.Thex(target,0,tree,tree.Root,token)==tree.RangeBytes && target.Length==tree.RangeBytes,"bad second leaf never written");
        target.SetLength(0);
        Need(await donor.Ed2k(target,0,[Convert.FromHexString(md4)],token)==0 && target.Length==0,"wrong MD4");
        Need(await donor.Ed2k(target,0,[],token)==0 && target.Length==0,"no proof");
    }
    internal static async Task DecodedRanges(string folder)
    {
        var ct=CancellationToken.None;
        var bytes=new byte[10000];new Random(83).NextBytes(bytes);
        var tree=await GnutellaThex.Build(new MemoryStream(bytes),bytes.Length,ct);
        var source=Path.Combine(folder,"clean.bin");
        await File.WriteAllBytesAsync(source,bytes);
        const string xml="""
          <nzb><file subject='"clean.bin" yEnc'><groups><group>alt.test</group></groups>
          <segments><segment number="1" bytes="2000">first@test.invalid</segment>
          <segment number="2" bytes="9000">last@test.invalid</segment></segments></file></nzb>
          """;
        static string Encode(string text)=>Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text));
        var job=Job("decoded",source) with {Kind="usenet",NzbData=Encode(xml),
            UsenetMetrics=new(DateTimeOffset.UtcNow,1,2,2,bytes.Length,0,0,0,0,[])};
        var ready=Usenet.DecodedCandidate(job,"clean.bin",bytes.Length)!;
        var donor=new RangeDonor(ready.Path,bytes.Length,()=>true,ready);
        await using var target=new FileStream(Path.Combine(folder,"join.bin"),FileMode.Create,FileAccess.ReadWrite);
        Need(await donor.Thex(target,0,tree,tree.Root,ct)==bytes.Length,"decoded file consumed by another network");
        target.SetLength(0);
        Need(Usenet.DecodedCandidate(job,"clean.bin",bytes.Length-1)==null,"declared total");
        Need(Usenet.DecodedCandidate(job with {NzbData=Encode(xml.Replace("clean.bin","clean.part01.rar"))},"clean.part01.rar",bytes.Length)==null,"archive excluded");
        Need(Usenet.DecodedCandidate(job with {NzbData=Encode(xml.Replace("<nzb>","<nzb><head><meta type='password'>abc</meta></head>"))},"clean.bin",bytes.Length)==null,"encrypted");
        await File.WriteAllBytesAsync(source,"Rar!payload"u8.ToArray());
        Need(await donor.Open(ct)==null,"fake extension");
        var scratch=Path.Combine(folder,".dna-decoded.part");
        var parts=Directory.CreateDirectory(Path.Combine(scratch,".mtd-usenet-parts")).FullName;
        int available=2048;
        var crc=new Crc32Accumulator();crc.Append(bytes.AsSpan(0,available));
        string id=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("first@test.invalid\nlast@test.invalid"u8));
        var stamp=new {Identity=id,NextArticle=1,Name="clean.bin",Total=bytes.Length,Bytes=available,Crc=~crc.Value};
        await File.WriteAllTextAsync(Path.Combine(parts,"0.json"),JsonSerializer.Serialize(stamp));
        string data=Path.Combine(parts,"0.part");
        await File.WriteAllBytesAsync(data,bytes);
        var partial=job with {Status="Paused",File=scratch};
        var found=Usenet.DecodedCandidate(partial,"clean.bin",bytes.Length)!;
        var prefix=new RangeDonor(data,bytes.Length,()=>true,found);
        Need(await prefix.Thex(target,0,tree,tree.Root,ct)==available && target.Length==available,"only the checkpoint prefix even when later bytes exist");
        bytes[0]^=4;
        await File.WriteAllBytesAsync(data,bytes);
        Need(await prefix.Open(ct)==null,"damaged saved prefix rejected");
    }
    internal static async Task LegacyRanges(string folder)
    {
        var bytes=new byte[]{1,2,3,4};
        string path=Path.Combine(folder,"sample.bin");
        await File.WriteAllBytesAsync(path,bytes);
        var md4=new Md4();md4.Append(bytes);var hash=Convert.ToHexString(md4.Finish());
        string link=$"ed2k://|file|sample.bin|4|{hash}|p={hash}|/";
        var target=new DownloadItem("legacy",link,"ed2k"){Kind="ed2k",Status="Paused"};
        var now=DateTimeOffset.UtcNow;
        var sha=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        await using(var start=Start(target)){}
        var state=Storage.Read();
        state.OpenNapDownloads.Add(new("receipt",null,"test.invalid","user","src",path,now,now,"saved",4,4,
            "00000000000000000000000000000000",sha,false,null,null,null,sha,false,true));
        state.WinMxWpnHistory.Add(new("win","download","finished","test.invalid",now){Download=new(path,4,"mx",sha,true)});
        state.WinMxWpnHistory.Add(new("unknown","download","finished","test.invalid",now){Download=new(path,4,"mx",sha,false)});
        Storage.Save(state);
        await using var engine=new Engine(false,false,offlineFixture:true);
        var view=engine.LocalRanges(new(target.Id));
        Need(view.Options.Select(x=>x.Source).SequenceEqual(["opennap","winmx"]),"only verified receipts");
        Need(!JsonSerializer.Serialize(view).Contains("test.invalid"),"no endpoint leaks");
        var saved=engine.LocalRanges(new(target.Id,view.Revision,view.Options[1].Key));
        Need(saved.Options[1].Selected,"selected history");
        var donor=new RangeDonor(path,4,()=>true,Sha256:sha);
        await using(var read=await donor.Open(CancellationToken.None))Need(read?.Position==0,"verified receipt");
        await File.WriteAllBytesAsync(path,[1,2,3,5]);
        Need(await donor.Open(CancellationToken.None)==null,"replaced file");
    }
}
