using System.Text.Json;
using MultiTunnelDL.Core;

internal static class LegacyDiscoveryChecks
{
    private static void Need(bool ok,string hint)
    {
        if(!ok)throw new InvalidDataException("Legacy-Startziele · "+hint);
    }

    private static void Reject<T>(Action action) where T:Exception
    {
        try{action();}
        catch(T){return;}
        throw new InvalidOperationException("Invalidated input accepted.");
    }

    private sealed class Fragments(byte[] buffer):MemoryStream(buffer)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> target,CancellationToken token=default)=>
            base.ReadAsync(target[..Math.Min(3,target.Length)],token);
    }

    internal static async Task Run(string folder)
    {
        await WinMx();
        CheckAres();
        var path=Path.Combine(folder,"state.bin");
        byte[]? before=File.Exists(path)?File.ReadAllBytes(path):null;
        try
        {
            await using(var engine=new Engine(false,false,offlineFixture:true))
            {
                var settings=engine.GetWinMxWpnSettings();
                var ares=engine.GetAresSettings();
                engine.SaveDiscoverySeeds(Engine.AresDhtRole,["8.8.8.8:1234"]);
                engine.AddAresDhtContact("8.8.8.8:1234");
                engine.AddAresDhtContact("9.9.9.9:5678");
                Reject<FormatException>(()=>engine.AddAresDhtContact("192.168.1.1:7654"));
                Need(engine.GetAresSettings()==ares,"Separate supernode settings");
                var dht=engine.DiscoverySeeds(Engine.AresDhtRole);
                try {await engine.QueryAresDht(dht[0].Id,default);throw new InvalidDataException("Offline access allowed");}
                catch(InvalidOperationException){}
                engine.SaveDiscoverySeeds(Engine.WinMxCacheRole,["one.example.org","TWO.EXAMPLE.ORG","two.example.org"]);
                var entries=engine.DiscoverySeeds(Engine.WinMxCacheRole);
                Need(entries.Length==2 && entries[1].Target=="two.example.org" && settings==engine.GetWinMxWpnSettings(),"Cache selection does not change primary goals");
                Need(!JsonSerializer.Serialize(engine.DiscoverySummary(Engine.WinMxCacheRole)).Contains("example.org"),"Only identifiers");
                Reject<FormatException>(()=>engine.SaveDiscoverySeeds(Engine.WinMxCacheRole,["one.example.org","localhost"]));
                Reject<FormatException>(()=>engine.QueryWinMxCache(entries[0].Id,80,default));
                try{await engine.QueryWinMxCache("not-saved",7950,default);throw new InvalidOperationException("Lack of objective");}
                catch(FormatException){}
            }
            await using var reopened=new Engine(false,false,offlineFixture:true);
            Need(reopened.DiscoverySeeds(Engine.WinMxCacheRole).Length==2,"Reopening");
            Need(reopened.DiscoverySeeds(Engine.AresDhtRole).Length==2,"DHT selection is maintained");
            reopened.ClearDiscoverySeeds(Engine.AresDhtRole);
            reopened.ClearDiscoverySeeds(Engine.WinMxCacheRole);
            Need(reopened.DiscoverySeeds(Engine.WinMxCacheRole).Length==0,"Remove");
        }
        finally
        {
            if(before!=null)File.WriteAllBytes(path,before);
            else if(File.Exists(path))File.Delete(path);
        }
    }

    private static void CheckAres()
    {
        var query=AresDht.BootstrapRequest();
        Need(query.Length==27 && query[0]==0xe9 && query[1]==0x50 && query.Skip(18).All(n=>n==0)
            && !query.SequenceEqual(AresDht.BootstrapRequest()),"temporary ID and no own address");
        byte[] node=[..Enumerable.Repeat((byte)3,16),8,8,8,8,0xd2,4,0xe1,0x10,1];
        byte[] source2=[..node];source2[18]=9;
        byte[] invalid=[..node];invalid[16]=10;
        byte[] body=[4,0,..node,..node,..source2,..invalid];
        byte[] wire=[0xe9,0x51,..body];
        var contacts=AresDht.Bootstrap(wire);
        Need(contacts is {Received:4,Rejected:1,Duplicates:2,Nodes:[{Udp:"8.8.8.8:1234",TcpPort:4321,Kind:1}]},"Separate UDP and TCP");
        static byte[] Packed(byte[] data)
        {
            using var buffer=new MemoryStream();
            using(var z=new System.IO.Compression.ZLibStream(buffer,System.IO.Compression.CompressionMode.Compress,true))
                z.Write(data);
            return [0xea,0x51,..buffer.ToArray()];
        }
        Need(AresDht.Bootstrap(Packed(body)).Nodes.SequenceEqual(contacts.Nodes),"Compressed contact response");
        Reject<InvalidDataException>(()=>AresDht.Bootstrap(Packed(new byte[65536])));
        Reject<InvalidDataException>(()=>AresDht.Bootstrap(wire[..^1]));
        Reject<InvalidDataException>(()=>AresDht.Bootstrap([0xe9,0x51,22,0]));
        byte[] dat=[4,0,0,0,..body[2..]];
        var review=Engine.ReviewLocalSources("DHTnodes.dat",dat);
        Need(review.Format==AresDht.FileFormat && review.Addresses is ["8.8.8.8:1234"],"Own Ares-DAT import");
        Reject<FormatException>(()=>Engine.ReviewLocalSources("DHTnodes.dat",dat[..^1]));
        Reject<FormatException>(()=>Engine.ReviewLocalSources("MDHTnodes.dat",dat));
        Reject<FormatException>(()=>AresDht.ReadNodeFile([201,0,0,0]));
        byte[] digest=Enumerable.Range(1,20).Select(n=>(byte)n).ToArray();
        string hash=Convert.ToHexStringLower(digest);
        var search=AresDht.SourceRequest(hash);
        Need(search.Length==22 && search[0]==0xe9 && search[1]==0x80 && search.Skip(2).SequenceEqual(digest),"SHA-1 interrogation");
        Reject<FormatException>(()=>AresDht.SourceRequest("No SHA-1"));
        byte[] row=[9,9,9,9,12,192,168,1,1,0xe1,0x10,7,7,7,7,80,0];
        byte[] bad=[..row];bad[0]=127;
        byte[] answer=[0xe9,0x81,..digest,1,3,..row,..bad,..row];
        var parsed=AresDht.Sources(answer,hash,"Test");
        Need(parsed is {Rejected:1,Duplicates:1,Candidates:["9.9.9.9:4321"]},"No LAN or supernode indications");
        Need(!JsonSerializer.Serialize(parsed.Summary()).Contains("9.9.9.9"),"only number of results");
        Reject<InvalidDataException>(()=>AresDht.Sources(answer[..^1],hash,"Test"));
        Reject<InvalidDataException>(()=>AresDht.Sources([..answer,0],hash,"Test"));
        Reject<InvalidDataException>(()=>AresDht.Sources(answer,new string('1',40),"Test"));
        var ar=AresLink.EncodeFile("prüfung.txt",4321234567L,digest,[]);
        var updated=Engine.WithAresDhtSource(ar,parsed,parsed.Candidates[0]);
        var file=AresDownload.Describe(updated);
        Need(file.Name=="prüfung.txt" && file.Size==4321234567L && file.Sha1.Equals(hash,StringComparison.OrdinalIgnoreCase)
            && file.Peers.Single().ToString()==parsed.Candidates[0],"File identity and source");
        Reject<FormatException>(()=>Engine.WithAresDhtSource(ar,parsed,"7.7.7.7:80"));
        Reject<FormatException>(()=>Engine.WithAresDhtSource(updated,parsed,parsed.Candidates[0]));
        Reject<FormatException>(()=>Engine.WithAresDhtSource(ar,parsed with {Sha1=new string('4',40)},parsed.Candidates[0]));
        Console.WriteLine("Ares DHT: DAT, packed replies, id, source hash, LAN hints and transfer identity passed.");
    }

    private static async Task WinMx()
    {
        // Derived three-record interoperability vector, wpnp docs/spec/vectors/peer-cache.json.
        var vector=Convert.FromHexString("1c2e2bb8569d806c1251dcc9262f29bb2785ab861353fac99c23c83a295d6437a67e4961857937deb4fbb1be11a8d2e3");
        Need(WinMxPeerCache.Unchain(vector).SequenceEqual(Convert.FromHexString(
            "0a01020371182b1a01021e00c000024d71182b1a0003a00fc633640570172c1a0404ffff")),"Kettenformat");
        byte[] wire=[(byte)'8',..WinMxWpnCipher.KeyBlock(0x54),..new byte[12],..Convert.FromHexString("0808080871182b1a00015a0083f22f678fe458e7304f5870c94d460bb67b2cfc8a334cb8ad0bdb7eb7969a83137d7572")];
        using var stream=new Fragments(wire);
        var reply=await WinMxPeerCache.Read(stream,default);
        Need(reply is { Received:4, Duplicates:1, Unusable:1 } && reply.Nodes is
            [{ Primary:"8.8.8.8:6699", UdpPort:6257, AgeSeconds:10 },{ Primary:"9.9.9.9:6700" }],"TCP, UDP, Age and Duplicates");
        Reject<InvalidDataException>(()=>WinMxPeerCache.Parse(wire[..^1]));
        Reject<InvalidDataException>(()=>WinMxPeerCache.Parse([..wire,..new byte[204]]));
        Reject<InvalidDataException>(()=>WinMxPeerCache.Parse(wire[..29]));
        WinMxWpnCipher.WriteKeyBlock(wire.AsSpan(1,16),0x53);
        Reject<InvalidDataException>(()=>WinMxPeerCache.Parse(wire));
        foreach(var name in new[]{"","localhost","192.168.1.1","file:///tmp","test.example.org:7950","u@a.example.org","intranet.local","a.example.org/","a..example.org","test.onion"})
            Need(!WinMxPeerCache.ValidName(name),"Host testing");
        using var cancelled=new CancellationTokenSource();
        cancelled.Cancel();
        try{await WinMxPeerCache.Read(stream,cancelled.Token); throw new InvalidOperationException("Abortion ignored");}
        catch(OperationCanceledException){}
        Console.WriteLine("WinMX: cache chain, fragmented bytes, wrong role, invalid hosts, age and duplicate handling passed.");
    }
}

