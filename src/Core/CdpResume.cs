using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal sealed class CdpConnectionLostException(Exception error):
    NearbyTransportInterruption("Nearby sharing transport interrupted.",error){}

// Optional private ValueSet extension. The peer's authenticated CDP device
// certificate and the original approved transfer identifier bind every
// continuation. Standard NearShare sessions exchange only their normal
// control messages when the version extension was not negotiated.
internal sealed record CdpResumeOffer(Guid Id,string[] Hashes,bool Continuation=false)
{
    private const string Version="MTDLResumeVersion",Operation="MTDLResumeOperation",Mode="MTDLResumeContinuation",
        Digests="MTDLResumeSha256",Progress="MTDLResumeOffsets",Done="MTDLResumeCompleted";
    internal const uint Accept=7,Receipt=8;
    internal sealed record Offset(uint Content,long Bytes,bool Complete);
    internal static void Advertise(Dictionary<string,object> values)=>values[Version]=1u;
    internal static bool Supports(IReadOnlyDictionary<string,object> values)=>
        values.TryGetValue(Version,out var version) && version is uint number && number==1;
    internal void Describe(Dictionary<string,object> values,bool continuation)
    {
        values[Operation]=Id;values[Mode]=continuation?1u:0u;values[Digests]=Hashes;
    }
    internal static CdpResumeOffer? Read(IReadOnlyDictionary<string,object> values,int count,bool negotiated)
    {
        if(!values.ContainsKey(Operation) && !values.ContainsKey(Mode) && !values.ContainsKey(Digests))
        {
            if(negotiated)throw new FormatException(I18n.Diagnostic("Nearby sharing continuation data is missing.", "4d5fad815046"));
            return null;
        }
        if(!negotiated || count<=0)throw new FormatException(I18n.Diagnostic("Nearby sharing continuation was not agreed.", "009ed2b85823"));
        Guid id=CdpValueSet.Get<Guid>(values,Operation);
        ulong continuation=CdpValueSet.Number(values,Mode);
        var hashes=CdpValueSet.Get<string[]>(values,Digests);
        if(id==Guid.Empty || continuation>1 || hashes.Length!=count ||
            hashes.Any(hash=>hash.Length!=64 || !hash.All(Uri.IsHexDigit)))
            throw new FormatException(I18n.Diagnostic("Invalid nearby-sharing file identity.", "e55cfc5893b1"));
        return new(id,hashes.Select(hash=>hash.ToLowerInvariant()).ToArray(),continuation==1);
    }
    internal bool Same(CdpResumeOffer other)=>Id==other.Id && Hashes.SequenceEqual(other.Hashes,StringComparer.Ordinal);
    internal Dictionary<string,object> Approval(Offset[] offsets)=>new()
    {
        ["ControlMessage"]=Accept,[Operation]=Id,["ContentIds"]=offsets.Select(item=>item.Content).ToArray(),
        [Progress]=offsets.Select(item=>(ulong)item.Bytes).ToArray(),[Done]=offsets.Select(item=>item.Complete?1u:0u).ToArray()
    };
    internal Offset[] ReadApproval(IReadOnlyDictionary<string,object> values,CdpNearShare.File[] files,bool continuation)
    {
        if(CdpValueSet.Number(values,"ControlMessage")!=Accept || CdpValueSet.Get<Guid>(values,Operation)!=Id)
            throw new CryptographicException(I18n.Diagnostic("Nearby sharing sequel has not been confirmed.", "b3e30b665fee"));
        var ids=CdpValueSet.Get<uint[]>(values,"ContentIds");
        var offsets=CdpValueSet.Get<ulong[]>(values,Progress);
        var done=CdpValueSet.Get<uint[]>(values,Done);
        if(ids.Length!=files.Length || offsets.Length!=files.Length || done.Length!=files.Length)
            throw new FormatException(I18n.Diagnostic("Nearby sharing continuation positions are missing.", "fcedd5dc108b"));
        var result=new Offset[files.Length];
        for(int i=0;i<files.Length;i++)
        {
            if(ids[i]!=files[i].Content || offsets[i]>(ulong)files[i].Bytes || done[i]>1 ||
                done[i]==1 && offsets[i]!=(ulong)files[i].Bytes || !continuation && (offsets[i]!=0 || done[i]!=0))
                throw new FormatException(I18n.Diagnostic("Nearby sharing continuation position is not true.", "766064530c4b"));
            result[i]=new(ids[i],(long)offsets[i],done[i]==1);
        }
        return result;
    }
    internal Dictionary<string,object> FinalReceipt()=>new(){["ControlMessage"]=Receipt,[Operation]=Id};
    internal void VerifyReceipt(IReadOnlyDictionary<string,object> values)
    {
        if(CdpValueSet.Number(values,"ControlMessage")!=Receipt || CdpValueSet.Get<Guid>(values,Operation)!=Id)
            throw new CryptographicException(I18n.Diagnostic("Nearby sharing is not part of the confirmed transfer.", "f75e2deed76a"));
    }
}

internal sealed class CdpResumeSendState(CdpResumeOffer offer)
{
    internal CdpResumeOffer Offer{get;}=offer;
    internal bool Approved{get;private set;}
    private CdpResumeOffer.Offset[]? confirmed;
    internal void Confirm(CdpResumeOffer.Offset[] offsets)
    {
        if(confirmed!=null&&offsets.Zip(confirmed).Any(pair=>pair.First.Content!=pair.Second.Content||
            pair.First.Bytes<pair.Second.Bytes||pair.Second.Complete&&!pair.First.Complete))
            throw new CryptographicException(I18n.Diagnostic("A confirmed nearby sharing file range is missing from the continuation.", "dc65dfac1ec8"));
        confirmed=offsets.ToArray();Approved=true;
    }
}
