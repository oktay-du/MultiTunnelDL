using System.Security.Cryptography;
using static MultiTunnelDL.Core.NearbyWire;

namespace MultiTunnelDL.Core;

internal sealed class QuickShareConnectionLostException(Exception error):
    NearbyTransportInterruption("Quick share transport interrupted.",error){}

// Private, opt-in extension to the encrypted Sharing introduction/response.
// Unknown protobuf fields are ignored by standard peers. This does not claim
// interoperability with Google's own AUTO_RESUME/AUTO_RECONNECT protocol.
internal sealed class QuickShareResume:IDisposable
{
    private const int Extension=50001;
    private const string Version="MultiTunnelDL.Resume.1";
    internal sealed record Entry(long Id,byte[] Hash);
    internal sealed record Offset(long Id,long Bytes,bool Complete);
    private readonly string transfer;
    private readonly Entry[] files;
    private byte[]? key;

    internal QuickShareResume(string transfer,Entry[] files)
    {
        if(!Guid.TryParseExact(transfer,"N",out _) || files.Length is <1 or >32 ||
            files.Any(file=>file.Id<=0 || file.Hash.Length!=32) || files.Select(file=>file.Id).Distinct().Count()!=files.Length)
            throw new FormatException(I18n.Diagnostic("Invalid quick share continuation data.", "e83709d4ee3c"));
        this.transfer=transfer;this.files=files;
    }
    internal void Bind(QuickShareTransport channel)
    {
        if(key!=null)throw new InvalidOperationException(I18n.Diagnostic("Quick Share is already tied to the approved session.", "c1d7d874d2f8"));
        key=channel.ResumeKey();
    }
    internal string Hash(long id)=>Convert.ToHexStringLower(files.Single(file=>file.Id==id).Hash);
    internal bool Matches(QuickShareResume other)=>transfer==other.transfer && files.Length==other.files.Length &&
        files.Zip(other.files).All(pair=>pair.First.Id==pair.Second.Id &&
            CryptographicOperations.FixedTimeEquals(pair.First.Hash,pair.Second.Hash));
    private byte[] Context(string role,Offset[]? offsets)
    {
        var data=new List<Field>{Text(1,Version),Text(2,transfer),Text(3,role)};
        foreach(var item in files)data.Add(Data(4,Write(Integer(1,item.Id),Data(2,item.Hash))));
        foreach(var item in offsets??[])data.Add(Data(5,Write(Integer(1,item.Id),Integer(2,item.Bytes),Integer(3,item.Complete?1:0))));
        return Write(data.ToArray());
    }
    private byte[] Proof(QuickShareTransport channel,string role,Offset[]? offsets=null)=>
        channel.ResumeProof(key??throw new InvalidOperationException(I18n.Diagnostic("Quick share release is missing.", "231170a9bca2")),Context(role,offsets));
    private void Verify(QuickShareTransport channel,string role,byte[] proof,Offset[]? offsets=null)
    {
        if(proof.Length!=32 || !CryptographicOperations.FixedTimeEquals(proof,Proof(channel,role,offsets)))
            throw new CryptographicException(I18n.Diagnostic("Quick share continuation is not part of the confirmed session.", "552c333bdcc1"));
    }
    internal Field Introduction(QuickShareTransport channel,bool continuation)
    {
        var data=new List<Field>{Text(1,Version),Text(2,transfer),Integer(3,continuation?1:0)};
        foreach(var file in files)data.Add(Data(4,Write(Integer(1,file.Id),Data(2,file.Hash))));
        if(continuation)data.Add(Data(5,Proof(channel,"resume-sender")));
        return Data(Extension,Write(data.ToArray()));
    }
    internal static (QuickShareResume Session,bool Continuation,byte[] Proof)? ReadOffer(NearbyWire body,
        QuickShareTransport.Attachment[] attachments)
    {
        if(!body.Has(Extension))return null;
        var extension=body.Message(Extension,limit:8192);
        if(extension.String(1,false)!=Version)return null;
        long continuation=extension.Number(3);
        if(continuation is not (0 or 1) || attachments.Any(file=>file.TextType!=0))
            throw new FormatException(I18n.Diagnostic("Quick Share Continuation only supports files.", "5de99ac12ec1"));
        var hashes=extension.Repeated(4).Select(row=>
        {
            var item=Read(row,128);
            return new Entry(item.Number(1),item.Bytes(2));
        }).ToArray();
        if(!hashes.Select(file=>file.Id).SequenceEqual(attachments.Select(file=>file.Id)))
            throw new FormatException(I18n.Diagnostic("Quick-share file identity is not true.", "e9885a0fa755"));
        byte[] proof=extension.Bytes(5,false);
        if((continuation==1 && proof.Length!=32) || (continuation==0 && proof.Length!=0))
            throw new FormatException(I18n.Diagnostic("Invalid quick share continuation proof.", "f465c6c35c1d"));
        return (new(extension.String(2),hashes),continuation==1,proof);
    }
    internal void VerifyContinuation(QuickShareTransport channel,QuickShareResume proposed,byte[] proof)
    {
        if(!Matches(proposed))throw new CryptographicException(I18n.Diagnostic("Quick-Share file identity has been changed.", "3d9255aa2ac9"));
        Verify(channel,"resume-sender",proof);
    }
    internal byte[] Response(QuickShareTransport channel,Offset[] offsets,bool continuation)
    {
        var data=new List<Field>{Text(1,Version),Text(2,transfer),Integer(3,continuation?1:0)};
        foreach(var offset in offsets)data.Add(Data(4,Write(Integer(1,offset.Id),Integer(2,offset.Bytes),Integer(3,offset.Complete?1:0))));
        data.Add(Data(5,Proof(channel,continuation?"resume-receiver":"accept-receiver",offsets)));
        return Write(Integer(1,1),Data(Extension,Write(data.ToArray())));
    }
    internal Offset[]? ReadResponse(QuickShareTransport channel,NearbyWire body,QuickShareTransport.Attachment[] attachments,bool continuation)
    {
        if(!body.Has(Extension))return null;
        var extension=body.Message(Extension,limit:8192);
        if(extension.String(1,false)!=Version)return null;
        if(extension.String(2)!=transfer || extension.Number(3)!=(continuation?1:0))
            throw new CryptographicException(I18n.Diagnostic("Quick share continuation response belongs to another session.", "cd1f691c1ae3"));
        var offsets=extension.Repeated(4).Select(row=>
        {
            var item=Read(row,128);
            long complete=item.Number(3);
            if(complete is not (0 or 1))throw new FormatException(I18n.Diagnostic("Invalid Quick Share File Status.", "8664ace2880e"));
            return new Offset(item.Number(1),item.Number(2),complete==1);
        }).ToArray();
        if(offsets.Length!=attachments.Length || offsets.Zip(attachments).Any(pair=>
            pair.First.Id!=pair.Second.Id || pair.First.Bytes<0 || pair.First.Bytes>pair.Second.Bytes ||
            pair.First.Complete && pair.First.Bytes!=pair.Second.Bytes ||
            !continuation && (pair.First.Bytes!=0 || pair.First.Complete)))
            throw new FormatException(I18n.Diagnostic("Quick share continuation position does not match the file.", "8633270a6000"));
        Verify(channel,continuation?"resume-receiver":"accept-receiver",extension.Bytes(5),offsets);
        return offsets;
    }
    public void Dispose()
    {
        if(key!=null){CryptographicOperations.ZeroMemory(key);key=null;}
    }
}
