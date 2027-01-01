using MultiTunnelDL.Core;
using System.Security.Cryptography;
using System.Text.Json;

internal static partial class ReviewChecks
{
    private static void Need(bool ok,string id){if(!ok)throw new IOException(id);}
    internal static DownloadItem Job(string id,string file)=>new(id,"https://example.invalid/private-key","example.invalid")
    {
        Kind="http",File=file,OwnedOutput=true,Status="Finished",CompletedAt=DateTimeOffset.UtcNow,
        Bytes=new FileInfo(file).Length,Total=new FileInfo(file).Length
    };
    internal static Engine Start(params DownloadItem[] jobs)
    {
        Storage.Save(new State{Settings=new(){Folder=Storage.Root,Parallel=1,ProbeIntervalMinutes=0,SpeedProbeIntervalMinutes=0,
            IdleServiceProbeMinutes=0,LauncherDownloadPool=false},
            TorrentTrackerDefaultsSeeded=true,TorrentTrackerExtraSourcesSeeded=true,ProbeScheduleMigrated=true,Jobs=[..jobs]});
        return new Engine(false,allowLocalTestProxy:false,offlineFixture:true);
    }
    internal static async Task Contacts(string folder)
    {
        string[] old=["8.8.8.8:4661","1.1.1.1:4665"];
        var joined=Ed2kContactMerge.Create(string.Join('\n',old),
            [old[0],"10.1.1.1:20","127.0.0.1:4000","9.9.9.9:53","invalid","9.9.9.9:4661","9.9.9.9:4661"],true);
        Need(joined is {Added:1,Invalid:4,Duplicates:2,Excess:0} && joined.Addresses.Take(2).SequenceEqual(old),"contacts filtered");
        var full=Ed2kContactMerge.Create(old[1],Enumerable.Range(1,18).Select(i=>$"8.8.4.{i}:4661"),false);
        Need(full.Addresses.Length==16 && full.Excess==3 && full.Addresses[0]==old[1],"preserve old contacts");
        var nothing=Ed2kContactMerge.Create(string.Join('\n',full.Addresses),["9.9.9.9:4661"],false);
        Need(nothing.Added==0 && nothing.Addresses.SequenceEqual(full.Addresses),"full unchanged");
        try { Ed2kContactMerge.Create("bad input",old,false); throw new IOException("bad editor erased"); }
        catch(FormatException){}
        var calls=new List<string>();
        Task<byte[]> Read(string name)
        {
            calls.Add(name);
            using var stream=new MemoryStream();
            using var writer=new BinaryWriter(stream);
            if(name=="server.met")
            {
                writer.Write((byte)0xe0);
                writer.Write(3);
                foreach(byte ip in new byte[]{8,8,127})
                {
                    writer.Write(new byte[]{ip,8,8,8});
                    writer.Write((ushort)4661);
                    writer.Write(0);
                }
            }
            else if(name=="nodes.dat")
            {
                writer.Write(0); writer.Write(1); writer.Write(1);
                writer.Write(new byte[16]); writer.Write(new byte[]{1,1,1,1});
                writer.Write((ushort)4665); writer.Write((ushort)4662); writer.Write((byte)8);
            }
            else throw new IOException("unexpected contact format");
            return Task.FromResult(stream.ToArray());
        }
        var tcp=await Ed2kContactMerge.Load(true,false,Read);
        Need(calls.SequenceEqual(["server.met"]) && tcp.Servers.SequenceEqual([old[0]]) && tcp.Nodes.Length==0 &&
            tcp.TcpReview is {Duplicates:1,Invalid:1},"tcp only");
        calls.Clear();
        var kad=await Ed2kContactMerge.Load(false,true,Read);
        Need(calls.SequenceEqual(["nodes.dat"]) && kad.Nodes.SequenceEqual([old[1]]) && kad.Servers.Length==0,"kad only");
        try
        {
            await Ed2kContactMerge.Load(true,true,n=>n=="nodes.dat"?Task.FromResult(new byte[12]):Read(n));
            throw new IOException("damaged list accepted");
        }
        catch(FormatException){}
    }
    internal static async Task Actions(string folder)
    {
        var path=Path.Combine(folder,"test-file.bin");
        await File.WriteAllBytesAsync(path,[1,2,3,4]);
        var job=Job("slot-fixture",path);
        await using var engine=Start(job);
        var features=engine.SlotCapabilities();
        Need(features.Count==11 && features.Values.All(v=>v.Length==10 && v.Select(a=>a.Id).Distinct().Count()==10),"adapter actions");
        Need(!features["usenet"].Single(a=>a.Id=="post").Supported,"no Usenet posting");
        Need(features["ed2k"].Single(a=>a.Id=="fetch") is {Supported:true,Configured:false},"inactive downloader");
        Need(features.Values.SelectMany(s=>s).All(a=>!a.Counterparty),"no outbound proof");
        var view=await engine.InspectContent(new(job.Id),CancellationToken.None);
        Need(view.Slots.All(s=>s.Capabilities.Single(a=>a.Id=="identity").Evidence=="local"),"local proof");
        Need(view.Slots.All(s=>s.Capabilities.All(a=>!a.Counterparty)),"origin is not a connection");
        Need(!JsonSerializer.Serialize(features).Contains("private-key"),"no private references");
    }
    internal static async Task Ingress(string folder)
    {
        var now=DateTimeOffset.UtcNow;
        var down=PeerIngress.Assess("eD2k",true,true,true,false,false,null,"");
        Need(down.Status=="Download possible · Entrance missing" && !down.Listening,"outgoing only");
        var callback=PeerIngress.Assess("eD2k",true,true,true,true,true,null,"");
        Need(callback.CallbackVerified && callback.ConfirmedAt==null && !callback.Status.Contains("Receipt confirmed"),"LowID");
        var pending=PeerIngress.Assess("eD2k",true,true,false,true,false,null,"");
        Need(pending.Status.Contains("Entrance unchecked") && !pending.Transferring && pending.ConfirmedAt==null,"listening without proof");
        var direct=PeerIngress.Assess("Kad",true,true,false,true,false,now,"");
        Need(direct.ConfirmedAt==now && direct.Status.Contains("Receipt confirmed"),"direct confirmation");
        Need(PeerIngress.Assess("Kad",true,true,false,false,false,now,"").ConfirmedAt==null,"stale proof");
        Need(PeerIngress.Assess("Gnutella",true,false,true,true,false,now,"").ConfirmedAt==null,"revoked proof");
        await using var engine=Start();
        var rows=engine.PeerIngressStatus();
        Need(rows.Length==3 && rows.All(r=>r.ConfirmedAt==null && !r.Listening && !r.Transferring),"no imaginary activity");
    }
    internal static async Task Roles(string folder)
    {
        var settings=new Settings{Ed2kDownloads=true,Ed2kServers="8.8.8.8:4661",Ed2kKadNodes="1.1.1.1:4665",
            Ed2kUseHostVpn=true,Ed2kAccess=new(SearchKad:false,ResolveServers:false,Receive:false,SearchHost:false)};
        var lookup=Engine.SelectedEd2kEndpoints(settings,true);
        var file=Engine.SelectedEd2kEndpoints(settings,false);
        Need(lookup.Servers.Length==1 && lookup.Nodes.Length==0 && file.Servers.Length==0 && file.Nodes.Length==1,"split discovery");
        Need(Ed2kAccess.CanSearch(settings) && !Ed2kAccess.CanReceive(settings) && Ed2kAccess.CanDownload(settings),"split roles");
        Need(!Ed2kAccess.SearchViaHost(settings) && Ed2kAccess.ReceiveViaHost(settings),"inherited route");
        var off=settings with { Ed2kDownloads=false };
        Need(!Ed2kAccess.CanSearch(off) && !Ed2kAccess.CanReceive(off) && !Ed2kAccess.CanDownload(off),"master switch");
        var noUdp=settings with {Ed2kAccess=new(ResolveKad:false),Ed2kKadNodes="bogus"};
        Need(!Ed2kAccess.UsesKad(noUdp) && Engine.SelectedEd2kEndpoints(noUdp,false).Nodes.Length==0,"ignored disabled contacts");
        Need(Ed2kAccess.ParseRoute("app")==false && Ed2kAccess.ParseRoute("inherit")==null && Ed2kAccess.ParseRoute("host")==true,"paths");
        try { Ed2kAccess.ParseRoute("direct"); throw new IOException("unexpected direct"); } catch(FormatException){}
        await using var engine=Start();
        var state=JsonSerializer.SerializeToElement(engine.Ed2kRoles());
        Need(!state.GetProperty("listening").GetBoolean() && !state.GetProperty("enabled").GetBoolean(),"no listener");
    }
    internal static async Task Run(string folder)
    {
        var path=Path.Combine(folder,"synthetic.dat");
        byte[] data=[21,12,34,64];
        await File.WriteAllBytesAsync(path,data);
        var sha=Convert.ToHexStringLower(SHA256.HashData(data));
        using var cts=new CancellationTokenSource();
        var token=cts.Token;
        var job=Job("check",path);
        await using(var engine=Start(job))
        {
            Need(AuthenticodeCheck.Result(0)=="trusted-local" && AuthenticodeCheck.Result(unchecked((int)0x800B0100))=="unsigned" &&
                AuthenticodeCheck.Result(unchecked((int)0x80096010))=="bad-digest" && AuthenticodeCheck.Result(1)=="error","trust mapping");
            var first=await engine.InspectFile(job.Id,false,token);
            Need(first.Sha256==sha && first.Integrity.Matches==null && first.Scanner==null && first.Signature==null,"initial");
            engine.SetTaskChecksum(job.Id,"SHA256:"+sha);
            var verified=await engine.InspectFileCore(job.Id,f=>f.Length==4?"unsigned":"error",(_,_)=>Task.FromResult("unavailable"),token);
            Need(verified.Integrity.Matches==true && verified.Scanner?.Status=="unavailable" && verified.Signature?.Status=="unsigned","separate");
            var cancelled=await engine.ScanFile(job.Id,(_,_)=>throw new OperationCanceledException(),token);
            Need(cancelled.Scanner?.Status=="cancelled","cancel");
            engine.SetTaskChecksum(job.Id,"SHA1:"+Convert.ToHexString(SHA1.HashData(data)));
            var clean=await engine.ScanFile(job.Id,(_,_)=>Task.FromResult("no-findings"),token);
            Need(clean.Integrity.Matches==true && clean.Integrity.Algorithm=="SHA1" && clean.Scanner?.Status=="no-findings","SHA1");
            engine.SetTaskChecksum(job.Id,"SHA256:"+new string('a',64));
            var hit=await engine.InspectFileCore(job.Id,_=>"bad-digest",(_,_)=>Task.FromResult("alert-or-error"),token);
            Need(hit.Integrity.Matches==false,"mismatch");
            var summary=JsonSerializer.Serialize(engine.FileReviewSummary());
            Need(!summary.Contains("synthetic")&&!summary.Contains(sha)&&summary.Contains("\"Blocked\":1"),"summary");
            var same=await engine.ScanFile(job.Id,(_,_)=>throw new IOException("fixture input"),token);
            Need(same.Scanner?.Status=="alert-or-error","losing alert");
        }
        await using(var again=new Engine(false,false,offlineFixture:true))
        {
            var before=await again.InspectFile(job.Id,false,token);
            Need(before.Signature?.Status=="bad-digest" && before.Scanner?.Status=="alert-or-error","persist");
            await File.WriteAllBytesAsync(path,[21,12,34,65]);
            var changed=await again.InspectFile(job.Id,false,token);
            Need(changed.Sha256!=sha && changed.Signature==null && changed.Scanner==null,"different bytes retained previous result");
        }
        Console.WriteLine("Review: SHA-256, SHA-1, missing baseline, signature states, cancellation, unavailable, alert retention and content binding passed.");
    }
    internal static async Task Inventory(string folder)
    {
        string file=Path.Combine(folder,"sample.bin");
        await File.WriteAllBytesAsync(file,[0,1,2]);
        var job=Job("sample",file);
        var now=DateTimeOffset.UtcNow;
        job.TorrentVerificationRuns=[new(now.AddMinutes(-2),now,"ok",2,1,[]){
            WebSeeds=[new("https://cdn.invalid:8443/private-path?passkey=test","fixture",false,1,50,0,1)],
            Trackers=[new("https://tracker.invalid/hide-me","fixture",1,null,TimeSpan.FromMilliseconds(2),"response"){HttpStatus=403}]}];
        await using var engine=Start(job);
        var configured=engine.ConnectionSources(false);
        var seed=configured.Single(r=>r.Role=="Webseed");
        Need(seed.Address=="cdn.invalid" && seed.Port=="8443" && seed.Problem!=null &&
             seed.Direction=="Output" && seed.Protocol=="TCP" && seed.ConfirmedAt==null && seed.RecordedAt==now,"webseed");
        Need(configured.Any(r=>r.Problem=="HTTP 403") && configured.Any(r=>r.Direction=="Local"&&r.Role=="FFmpeg"),"status");
        Need(!configured.Any(r=>r.Reference)&&engine.ConnectionSources().Any(r=>r.Reference&&r.Direction=="Inactive"),"inactive");
        var json=JsonSerializer.Serialize(configured);
        Need(!json.Contains("hide-me")&&!json.Contains("private-path")&&!json.Contains("passkey")&&!json.Contains("private-key"),"secrets");
        Console.WriteLine("Connection inventory: redacted authorities, timestamps, directions, evidence, failures and inactive references passed.");
    }
}
