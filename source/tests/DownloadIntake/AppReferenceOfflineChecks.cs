using System.Text.Json;
using MultiTunnelDL.Core;

internal static class AppReferenceOfflineChecks
{
    internal static async Task Run(string _)
    {
        await CheckReport();
        await HttpCertificateOfflineChecks.Run();
        CheckPackageFindings();
        CheckLocalSources();
        CheckSourceLibrary();
        var presets=AppSettingPreset.Find();
        Require(presets.Length==38 && presets.All(p=>p.Program.Length>0 && typeof(Settings).GetProperty(p.Target)!=null),
            "App templates and target fields");
        Require(AppSettingPreset.Find("Server2.Connections").Single() is { Value:4,Commented:true } &&
            AppSettingPreset.Find("ClipboardSuggestions").Count(p=>p.Value==0)==2 &&
            !presets.Any(p=>p.Target.Contains("Certificate") || p.Target.Contains("Direct")), "No implicit TLS exemption");
        var rows = AppReferenceCatalog.Find();
        Require(rows.Select(r => r.Id).SequenceEqual(Enumerable.Range(1, 52)), "IDs and order");
        Require(rows.Select(r => r.Name).Distinct().Count() == rows.Length, "Duplicate programmes");
        Require(rows.Sum(r => r.Extensions.Length) == 102 && rows[40].Extensions.Length == 17, "Plugin inventory");
        Require(AppReferenceCatalog.Find("RemoveSamples").Single().Id == 41, "Plugin search");
        Require(AppReferenceCatalog.Find("azneti2phelper").Select(r => r.Id).Order().SequenceEqual([36,37]), "Shared plugins");
        var groups = Engine.FeatureGroups().Select(x => x.Name).ToHashSet();
        foreach (var row in rows)
        {
            Require(groups.Contains(row.Group) && row.Modules.Length > 0, row.Name);
            Require(row.Extensions.Select(e => e.Name).Distinct().Count() == row.Extensions.Length &&
                row.Extensions.All(e => e.Status is "Core feature" or "Partial" or "Open" or "Classification" &&
                    e.Detail.Length > 20 && (e.Module == "–" || e.Module.EndsWith(".cs"))), "Plugin Descriptions " + row.Name);
            Require(!string.IsNullOrWhiteSpace(row.Connection) && row.Functions.Length >= 2, "Connection details " + row.Name);
            Require(new[] { row.Title, row.Scope, row.Observation, row.Available, row.Next, row.Check }
                .All(s => !string.IsNullOrWhiteSpace(s)), "Missing details " + row.Name);
            Require(row.Sources.Length > 0 || row.Id is 29 or 31 or 45 or 52, "Sources " + row.Name);
            foreach (var link in row.Sources)
            {
                var uri = new Uri(link.Url, UriKind.Absolute);
                Require(uri.Scheme == "https" && uri.UserInfo == "" && uri.Query == "" &&
                    uri.Host is "github.com" or "gitlab.torproject.org", row.Name + " Link");
                if (uri.AbsolutePath.Contains("/blob/"))
                    Require(uri.Fragment.StartsWith("#L") && uri.Segments[4].Trim('/').Length == 40, "Source version " + row.Name);
            }
        }
        Require(AppReferenceCatalog.Find("#31").Single().Name == "K-Lite", "ID");
        Require(AppReferenceCatalog.Find("kad-contacts.json").Any(x => x.Id == 24), "Local Kad import");
        Require(AppReferenceCatalog.Find("Hyperswarm").Any(x => x.Id == 29), "Modern KaZaA edition");
        Require(AppReferenceCatalog.Find("utorrent").First().Id == 40, "Writing");
        Require(AppReferenceCatalog.Find("KaZaA P2P").First().Id == 29, "KaZaA P2P");
        Require(AppReferenceCatalog.Find("FastTrackSupernode").Single().Id == 30, "FastTrack");
        Require(AppReferenceCatalog.Find("bitte_keine_fantasiequelle").Length == 0, "Empty search");
        var json = JsonSerializer.Serialize(rows);
        Require(!json.Contains(@":\\") && !json.Contains("AppData") && !json.Contains("C:/Users"), "Local data");
    }

    private static void CheckPackageFindings()
    {
        static ContentMember Member(string name, long mib, char mark) =>
            new(name, mib * 1024L * 1024, DateTime.UnixEpoch, new string(mark,64), "", "", null, "");
        ContentMember[] files = [
            Member("Serie.S01E02.mkv", 1500, 'a'), Member("Serie.S01E02.de.forced.srt", 1, 'b'),
            Member("Subs/Serie.S01E02.en.srt", 1, 'c'), Member("clip.sample.mp4", 60,'d'),
            Member("gleich.mp4", 60,'d'), Member("folder/.notidy", 0,'e'), Member("folder/Sample.mp4", 30, 'f'),
            Member("Readme.pdf.exe", 2,'0'), Member("unsampled.mp4", 3,'1'), Member("poster.jpg", 1,'2'),
            Member("NotInSelection.vtt", 1,'3'), Member("ExactEightPercent.mp4",120,'4')];
        var findings = PackageChecks.Inspect(new("x",0,true,files));
        Require(findings is { NamedSamples: 1, CompanionCount: 2, UnmatchedCompanions: 1, IdenticalCopies: 1, CautionCount: 1 },
            "Package check");
        Require(findings.Files.Single(f => f.Name == "Serie.S01E02.mkv").SortGroup == "Series and TV / Season 01", "Stage");
        Require(findings.Files.Single(f => f.Name == "folder/Sample.mp4") is { Protected:true, SampleName:false, SmallRelativeToVideo:false }, "Protection marker");
        Require(!findings.Files.Single(f => f.Name.StartsWith("ExactEight")).SmallRelativeToVideo, "Percentage limit");
        var ambiguous = PackageChecks.Inspect(new("x",0,true,
            [Member("Film.mp4",200,'a'), Member("Film.mkv",200,'b'), Member("Film.srt",1,'c')]));
        Require(ambiguous.UnmatchedCompanions == 1 && ambiguous.CompanionCount == 0, "Ambiguous subtitles");
        Require(PackageChecks.Describe(findings).Contains("Readme.pdf.exe"), "Package details");
    }

    private static async Task CheckReport()
    {
        Require(LocalAppAudit.FindOption("Server2.Level").Single().Key == "server#.level", "Server template");
        Require(LocalAppAudit.FindOption("NZBGet.ProtectedPaths").Single().Value.Contains("Priority"), "Plugin preset");
        Require(LocalAppAudit.FindOption("").Length >= 464, "Option dictionary");
        var model = new {
            version = 1, at = "offline", index = new { sample = new { kind = "PE", methods = new[] { "Test.Resolve" } } },
            files = new object[] {
                new { id = 41, path = "x.sqlite", kind = "SQLite", tables = new[] {
                    new { name = "jobs", type = "table", meaning = "Contracts", columns = new object[][] {
                        new object[] { "jobid","INTEGER",1,1,"Key" }, new object[] { "state","TEXT",0,0 } } } } },
                new { id = 41, path = "test.dll", sha256 = "sample" } },
            apps = new[] { new { id = 41, plugins = new[] { "Preview" }, roots = Array.Empty<string>(),
                shortcuts = Array.Empty<string>(), config = new[] { new { src="nzbget.conf",
                lines = new[] { new[] {"7","Server2.Level","Auskommentiert","2","Submission"},
                                  new[] {"8","Verbose","Aus","no","Details"} } } } } },
            entries = new[] { new { id = 41, host = "fixture.invalid", role = "Test" } },
            mods = new[] { new { id = 41, kind = "Local module", src = "test.py", symbols = Array.Empty<string>() } }
        };
        using var ms = new MemoryStream();
        using (var zip = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionLevel.Fastest, true))
            zip.Write(JsonSerializer.SerializeToUtf8Bytes(model));
        var block = "<script type=\"application/octet-stream\" id=\"mtdl-audit-v1\">" + Convert.ToBase64String(ms.ToArray()) + "</script>";
        using var report = await LocalAppAudit.Parse(System.Text.Encoding.UTF8.GetBytes("<script>throw 'never run'</script>" + block));
        Require(report.Counts.Single() is { Id: 41, Disabled: 1, Commented: 1, Databases: 1, Addresses: 1 }, "Reporting counters");
        Require(!JsonSerializer.Serialize(report.Counts).Contains("fixture.invalid"), "Private addresses");
        Require(report.Page(41,1,"Submission").Rows.Single().Field == "Server2.Level", "Deactivated templates");
        Require(report.Page(41,5,"jobs").Total == 3 && report.Page(41,2,"fixture").Total == 1, "Scheme and addresses");
        Require(report.Page(41,5,"Key").Rows.Single().Field == "jobs.jobid" &&
            report.Page(41,5,"jobs.state").Total == 1, "Columns and older reports");
        Require(report.Page(41,4,".NET method").Rows.Single().Field == "Test.Resolve", "Methods without DLL start");
        for (int section=0;section<LocalAppAudit.Sections.Count;section++) report.Page(41,section,null);
        foreach (var bad in new [] { "", "<script>1</script>", block + block, block[..^12] })
        {
            try { using var ignored = await LocalAppAudit.Parse(System.Text.Encoding.UTF8.GetBytes(bad)); throw new InvalidDataException("Invalid report read"); }
            catch (FormatException) { }
        }
    }

    private static void CheckLocalSources()
    {
        var kad = Engine.ReviewLocalSources("kad-contacts.json", """
            [{"host":"203.0.113.7","udp_port":4567,"tcp_port":1234},{"host":"203.0.113.7","udp_port":4567},
             {"host":"127.0.0.1","udp_port":8000},{"host":"10.1.1.1","udp_port":7},{"host":"203.0.113.8","udp_port":53},
             {"host":"203.0.113.8","udp_port":65536},{"host":"localhost","udp_port":1},
             {"host":"203.0.113.9","host":"203.0.113.8","udp_port":8888}]
            """u8.ToArray());
        Require(kad.Duplicates == 1 && kad.Rejected == 6 && kad.Addresses.SequenceEqual(["203.0.113.7:4567"]),
            "Kad borders and UDP");
        var many = Enumerable.Range(1, 22).Select(x => new { host = "203.0.113." + x, udp_port = 4662 });
        var capped = Engine.ReviewLocalSources("kad-contacts.json", JsonSerializer.SerializeToUtf8Bytes(many));
        Require(capped.Limited == 6 && capped.Addresses.Length == 16 && capped.Records == 22, "Ceiling");
        var trackers = Engine.ReviewLocalSources("trackers.txt", """
            # Test
            udp://tracker.example.org:6969/announce
            udp://tracker.example.org:6969/announce
            https://tracker.example.org/announce.php
            http://127.0.0.1:80/announce
            https://tracker.example.org/announce?passkey=hide
            https://user:pass@tracker.example.org/announce
            https://tracker.example.org/hidden/../announce
            https://tracker.example.org/token/announce
            """u8.ToArray());
        Require(trackers.Records == 8 && trackers.Rejected == 5 && trackers.Duplicates == 1 &&
            trackers.Addresses.Length == 2 && !JsonSerializer.Serialize(trackers).Contains("hide"), "Trackerfilter");
        var met = Engine.ReviewLocalSources("server.met", [0xe0, 1, 0, 0, 0, 203, 0, 113, 8, 0x36, 0x12, 0, 0, 0, 0]);
        Require(met.Addresses.SequenceEqual(["203.0.113.8:4662"]), "Server list");
        var nodes = new byte[37];
        nodes[4] = nodes[8] = 1;
        new byte[] { 8, 113, 0, 203, 0x40, 0x12, 0, 0, 8 }.CopyTo(nodes, 28);
        var dat = Engine.ReviewLocalSources("nodes.dat", nodes);
        Require(dat.Addresses.SequenceEqual(["203.0.113.8:4672"]), "Kad-DAT");
        foreach (var bad in new[] { "nodes.dat", "server.met", "kad-contacts.json", "other.zip" })
        {
            try { Engine.ReviewLocalSources(bad, [0]); throw new InvalidDataException("Accepted " + bad); }
            catch (FormatException) { }
        }
    }

    private static void CheckSourceLibrary()
    {
        static SourceEdition Edition(string path, string role, params string[] values)
        {
            var digest = LocalSourceLibrary.Hash(string.Join("\n",values));
            var id = LocalSourceLibrary.Hash($"32|{role}|{path}|{digest}")[..20];
            return new(id,32,role,path,"Test","",0,"",digest,values);
        }
        static void Reject(Action change)
        {
            try { change(); throw new InvalidDataException("Invalid choice of source accepted"); }
            catch (FormatException) { }
        }
        const string kad="Kad · Contact", a="8.8.8.8:4672", b="9.9.9.9:4672", local="127.0.0.1:7000";
        var old=Edition("nodes.old",kad,a,b);
        var current=Edition("nodes.dat",kad,b,local,"9.9.9.9:53");
        var backup=Edition("nodes.bak",kad,a,b);
        var other=Edition("server.met","eD2k-Server",a);
        var data=new[]{old,current,backup,other};
        var lib=LocalSourceLibrary.Parse(JsonSerializer.SerializeToUtf8Bytes(data));
        string[] ids=[old.Id,current.Id,backup.Id];
        var merged=lib.Compare(ids);
        Require(merged is { Lists:3, Total:7, Distinct:4, IdenticalLists:1 } &&
            merged.Entries.Count(x=>x.Usable)==2 && merged.Entries.Single(x=>x.Lists==3).Address==b,
            "Overlapping versions");
        Require(lib.Select(kad,ids,[a,b]).SequenceEqual([a,b]),"Selected nodes");
        Reject(()=>lib.Compare([old.Id,old.Id]));
        Reject(()=>lib.Compare([old.Id,other.Id]));
        Reject(()=>lib.Select(kad,ids,[b,b]));
        Reject(()=>lib.Select(kad,[current.Id],[a]));
        Reject(()=>lib.Select(kad,ids,[local]));
        Reject(()=>lib.Select("Mainline DHT",ids,[b]));
        Reject(()=>LocalSourceLibrary.Parse(JsonSerializer.SerializeToUtf8Bytes(new[]{old with { Values=[b] }})));
        Reject(()=>LocalSourceLibrary.Parse(JsonSerializer.SerializeToUtf8Bytes(new[]{old,old})));
        Require(Engine.WithMainlineSeeds([],string.Join("\n",a,b,a,local)).Length==2,"Mainline-Startknoten");
        var sites=Edition("module","Plugin · URL-Literal","https://files.example.org","https://files.example.org/sub","https://localhost");
        var hosts=LocalSourceLibrary.Parse(JsonSerializer.SerializeToUtf8Bytes(new[]{sites}));
        var domains=hosts.Select(sites.Role,[sites.Id],sites.Values[..2]);
        Require(domains.SequenceEqual(["files.example.org"]),"Host rules without paths");
        Reject(()=>hosts.Select(sites.Role,[sites.Id],[sites.Values[2]]));
        var rules=Engine.AddedHostRules(new() { ["files.example.org"]=1 },["files.example.org","new.example.org"],4);
        Require(rules["files.example.org"]==1 && rules["new.example.org"]==4,"Receive own limits");
        Reject(()=>Engine.AddedHostRules(new(),domains,33));
        Require(LocalSourceLibrary.CanApply("Tracker","udp://tracker.example.org:1234/announce") &&
            !LocalSourceLibrary.CanApply("Tracker","https://tracker.example.org/…") &&
            !LocalSourceLibrary.CanApply("Kad · Dateiport",a),"Roles and shortened URL");
    }

    private static void Require(bool condition, string name)
    {
        if (!condition) throw new InvalidDataException("App comparison · " + name);
    }
}
