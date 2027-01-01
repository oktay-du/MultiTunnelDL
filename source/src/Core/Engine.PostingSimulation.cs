using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

public sealed record PostingSimulationRequest(string Id,string ExpectedKey,string Group="alt.test",int SegmentKiB=128,
    string Permission="unknown",string Scenario="accepted",bool Fee=false,string? Revision=null,
    bool RightsConfirmed=false,bool FeeConfirmed=false,string? PackageRevision=null,bool Extracted=false);
public sealed record PostingReceipt(string Article,int Attempts,string State);
public sealed record PostingSimulationResult(string Revision,string Phase,string Reason,int Files,int Articles,long Bytes,
    PostingReceipt[] Receipts,bool IndexComplete=false,bool BytesVerified=false)
{
    public bool Simulation=>true;
    public bool Published=>false;
}

public sealed partial class Engine
{
    // Isolated model of a single synthetic account. No provider, route, password, HTTP or NNTP transport.
    // The output index only lives in memory and must never be used as an exportable content reference.
    public async Task<PostingSimulationResult> SimulatePosting(PostingSimulationRequest request,CancellationToken cancellation=default)
    {
        if(request==null || request.Permission is not ("unknown" or "denied" or "allowed") ||
            request.Scenario is not ("accepted" or "rejected" or "timeout-found" or "timeout-missing" or "timeout-unknown") ||
            request.SegmentKiB is <16 or >256 || string.IsNullOrEmpty(request.ExpectedKey))
            throw new FormatException(I18n.Diagnostic("Select test authorization, scenario and segment size between 16 and 256 KiB.", "a754d0c82ee6"));
        using var lifetimeStop=CancellationTokenSource.CreateLinkedTokenSource(cancellation,lifetime.Token);
        var token=lifetimeStop.Token;
        await contentWork.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(async ()=>
            {
                var task=ContentJob(request.Id);
                if(PrivateTarget(task,"usenet") || !CanBundle(task))throw new IOException(I18n.Diagnostic("Transfer blocked for this order.", "89b546e7f129"));
                var set=await IdentifyExport(new(request.Id,request.ExpectedKey,"manifest",request.PackageRevision,request.Extracted,true),token).ConfigureAwait(false);
                var files=set.Identity.Files;
                int chunk=request.SegmentKiB*1024;
                string revision=ContentFiles.Hex(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {
                    version=1,request.Id,request.PackageRevision,request.Extracted,request.ExpectedKey,request.Group,
                    request.SegmentKiB,request.Permission,request.Scenario,request.Fee })));
                bool fits=files.Length<=32 && files.All(f=>f.Length>0) && set.Identity.Length<=32L*1024*1024;
                int count=fits?files.Sum(f=>(int)((f.Length+chunk-1)/chunk)):0;
                var receipts=new List<PostingReceipt>();
                PostingSimulationResult Report(string phase,string reason,bool index=false,bool matched=false)=>
                    new(revision,phase,reason,files.Length,count,set.Identity.Length,receipts.ToArray(),index,matched);
                if(request.Permission!="allowed")return Report("blocked","The simulated account lacks a confirmed posting permission.");
                if(request.Group!="alt.test")return Report("blocked","The fictitious account only allows the test group alt.test.");
                if(!fits || count>2048)return Report("blocked","The local simulation allows up to 32 non-empty files, 32 MiB and 2048 segments.");
                if(request.Revision==null)
                    return Report("draft",request.Fee?"Simulated additional costs require their own confirmation.":"Draft ready. No articles created yet.");
                if(request.Revision!=revision)throw new IOException(I18n.Diagnostic("Amendment. Re-examine.", "3973899043de"));
                if(!request.RightsConfirmed || request.Fee && !request.FeeConfirmed)
                    return Report("blocked","Rights or simulated additional costs not confirmed.");
                var payload=new Dictionary<string,byte[]>(StringComparer.Ordinal);
                XNamespace ns="http://www.newzbin.com/DTD/2003/nzb";
                var index=new XElement(ns+"nzb");
                for(int fi=0;fi<files.Length;fi++)
                {
                    var file=files[fi];
                    string label=$"fixture-{fi+1:D2}.bin";
                    var segments=new XElement(ns+"segments");
                    await using var input=LocalShareFiles.Open(set.Paths[file.Name]);
                    var buffer=new byte[chunk];
                    var whole=new Crc32Accumulator();
                    for(int part=1;input.Position<file.Length;part++)
                    {
                        token.ThrowIfCancellationRequested();
                        long offset=input.Position;
                        int length=(int)Math.Min(chunk,file.Length-offset);
                        await input.ReadExactlyAsync(buffer.AsMemory(0,length),token).ConfigureAwait(false);
                        whole.Append(buffer.AsSpan(0,length));
                        string id=$"test-{revision[..32]}-{fi:D2}-{part:D4}@mtdl.invalid";
                        var body=SimulationArticle(label,file.Length,offset,part,chunk,buffer.AsSpan(0,length),whole.Value);
                        if(body.Length>chunk*2+8192)return Report("blocked","Coded article too big.");
                        string scenario=receipts.Count==0?request.Scenario:"accepted";
                        if(scenario is "rejected" or "timeout-unknown")
                        {
                            receipts.Add(new(id,1,scenario=="rejected"?"rejected":"unresolved"));
                            return Report("incomplete","Acceptance uncleared or rejected. No re-shipment and no index.");
                        }
                        // An ambiguous response requires an independent presence check before retry.
                        if(scenario!="timeout-missing")payload.Add(id,body);
                        bool present=payload.ContainsKey(id);
                        if(!present)payload.Add(id,body);
                        receipts.Add(new(id,present?1:2,scenario switch {
                            "timeout-found"=>"found", "timeout-missing"=>"accepted-after-absence", _=>"accepted" }));
                        segments.Add(new XElement(ns+"segment",new XAttribute("bytes",body.Length),new XAttribute("number",part),id));
                    }
                    index.Add(new XElement(ns+"file",new XAttribute("subject","\""+label+"\" yEnc"),
                        new XElement(ns+"groups",new XElement(ns+"group",request.Group)),segments));
                }
                if(payload.Count!=count)return Report("incomplete","Articles are missing.");
                var nzb=Encoding.UTF8.GetBytes(index.ToString(SaveOptions.DisableFormatting));
                await VerifySimulation(nzb,files,payload,token).ConfigureAwait(false);
                lock(gate)
                {
                    var current=CurrentContentJob(set.Anchor);
                    if(PrivateTarget(current,"usenet") || current.SelectedPackage!=set.Anchor.SelectedPackage ||
                       set.Members.Any(j=>!CanBundle(CurrentContentJob(j))))throw new IOException(I18n.Diagnostic("Selection or release rule changed.", "787bd244f23c"));
                }
                return Report("simulated","All simulated articles are checked byte-like via the NCB reader and yEnc decoder.",true,true);
            },token).ConfigureAwait(false);
        }
        finally{contentWork.Release();}
    }

    private static byte[] SimulationArticle(string label,long total,long offset,int part,int chunk,ReadOnlySpan<byte> bytes,uint whole)
    {
        var output=new MemoryStream();
        void Line(string value)=>output.Write(Encoding.ASCII.GetBytes(value+"\r\n"));
        bool multi=total>chunk;
        string prefix=multi?$"part={part} total={(total+chunk-1)/chunk} ":"";
        Line($"=ybegin {prefix}line=128 size={total} name={label}");
        if(multi)Line($"=ypart begin={offset+1} end={offset+bytes.Length}");
        int column=0;
        foreach(byte raw in bytes)
        {
            byte next=unchecked((byte)(raw+42));
            bool escape=next is 0 or 9 or 10 or 13 or 32 or 46 or 61;
            if(column+(escape?2:1)>128){Line("");column=0;}
            if(escape){output.WriteByte(61);next=unchecked((byte)(next+64));column++;}
            output.WriteByte(next);column++;
        }
        Line("");
        var crc=new Crc32Accumulator();crc.Append(bytes);
        string trailer=multi?$" part={part} pcrc32={crc.Value:x8}":"";
        if(offset+bytes.Length==total)trailer+=$" crc32={whole:x8}";
        Line($"=yend size={bytes.Length}"+trailer);
        Line(".");
        return output.ToArray();
    }

    internal static async Task VerifySimulation(byte[] nzb,ContentMember[] expected,IReadOnlyDictionary<string,byte[]> articles,CancellationToken token)
    {
        var files=Usenet.Parse(nzb);
        if(files.Length!=expected.Length)throw new IOException(I18n.Diagnostic("Incomplete test index.", "884096cfeef4"));
        for(int i=0;i<files.Length;i++)
        {
            var file=files[i];
            using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long written=0;
            uint crc=uint.MaxValue;
            foreach(string id in file.Articles)
            {
                token.ThrowIfCancellationRequested();
                if(!articles.TryGetValue(id,out var data))throw new IOException(I18n.Diagnostic("Unconfirmed article in the test index.", "dd406d92bde4"));
                await using var decoder=new Usenet.Session(new MemoryStream(data,false));
                var header=await decoder.Begin(file.Articles.Length>1,token).ConfigureAwait(false);
                if(header.First!=written+1 || header.Last<header.First || header.Total!=expected[i].Length || header.Name!=file.Name)
                    throw new IOException(I18n.Diagnostic("Test articles do not fit the file.", "fa8641503911"));
                using var restored=new MemoryStream();
                var result=await decoder.Decode(restored,header.Last-header.First+1,crc,token,_=>{},file.Articles.Length==1).ConfigureAwait(false);
                crc=result.FileCrc;
                written+=result.Bytes;
                digest.AppendData(restored.GetBuffer().AsSpan(0,(int)restored.Length));
                if(written==header.Total && result.ExpectedFileCrc!=~crc)throw new IOException(I18n.Diagnostic("The simulated file has an invalid CRC.", "6726ff1cded4"));
            }
            if(written!=expected[i].Length || ContentFiles.Hex(digest.GetHashAndReset())!=expected[i].Sha256)
                throw new IOException(I18n.Diagnostic("Simulated retrieval deviates from the original.", "74c4b5693bc6"));
        }
    }
}
