using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using static MultiTunnelDL.Core.NearbyWire;

namespace MultiTunnelDL.Core;

// Sharing-layer continuation uses Google's transfer_id / attachment_hash
// and AttachmentDetails. A new unpaired transport always needs a fresh
// comparison code. The opaque attachment hash is not a remote SHA-256 proof.
internal sealed class QuickShareNativeResume
{
    internal sealed record Offer(string TransferId,QuickShareTransport.Attachment[] Files,bool Continuation);
    internal sealed record PayloadPart(long Id,long Created,long Bytes);
    internal sealed record FileState(long Hash,long Bytes,PayloadPart[] Parts);
    private readonly Dictionary<long,string> hashes=[];
    private readonly Dictionary<long,Dictionary<long,long>> sent=[];
    internal string TransferId{get;}
    internal QuickShareNativeResume(string transferId){TransferId=transferId;}
    internal QuickShareTransport.Attachment Identify(QuickShareTransport.Attachment item,ReadOnlySpan<byte> digest)
    {
        if(digest.Length!=32||item.TextType!=0)throw new FormatException(I18n.Diagnostic("Native Quick Share continuation is for files.", "2f6214d85687"));
        byte[] name=Encoding.UTF8.GetBytes(item.Name);
        byte[] identity=new byte[32+name.Length];digest.CopyTo(identity);name.CopyTo(identity,32);
        long key=BinaryPrimitives.ReadInt64BigEndian(SHA256.HashData(identity));
        if(key==0||!hashes.TryAdd(key,Convert.ToHexStringLower(digest)))throw new FormatException(I18n.Diagnostic("Double Quick Share file identity.", "43ec80d7bdfc"));
        sent.Add(key,new());
        return item with{AttachmentHash=key,AttachmentId=QuickShareTransport.NewPayloadId()};
    }
    internal string? Hash(QuickShareTransport.Attachment file)=>file.AttachmentHash is long key?hashes.GetValueOrDefault(key):null;
    internal void RecordSent(QuickShareTransport.Attachment file,long bytes)
    {
        if(file.AttachmentHash is not long key||!sent.TryGetValue(key,out var attempts)||bytes<0||bytes>file.Bytes)
            throw new FormatException(I18n.Diagnostic("Native Quick Share User Data Identifier is invalid.", "02e4bc5d3632"));
        attempts[file.Id]=Math.Max(attempts.GetValueOrDefault(file.Id),bytes);
    }
    internal static Offer? ReadOffer(NearbyWire message,QuickShareTransport.Attachment[] files)
    {
        string transfer=message.String(10,false);
        bool continuation=message.Number(11,false)==1;
        if(transfer.Length==0||files.Any(item=>item.TextType!=0||!item.AttachmentHash.HasValue||item.AttachmentHash==0))
        {
            if(continuation)throw new FormatException(I18n.Diagnostic("The native Quick Share continuation identifier is missing.", "3a67a9ae701a"));
            return null;
        }
        if(transfer.Length>128||transfer.Any(ch=>!char.IsAsciiLetterOrDigit(ch)&&ch is not ('-' or '_'))||
            files.Select(item=>item.AttachmentHash).Distinct().Count()!=files.Length)
            throw new FormatException(I18n.Diagnostic("Invalid native Quick Share file identity.", "ff835fbaddb2"));
        return new(transfer,files,continuation);
    }
    internal static bool Matches(Offer initial,Offer candidate)
    {
        if(!candidate.Continuation||initial.TransferId!=candidate.TransferId||initial.Files.Length!=candidate.Files.Length)return false;
        return initial.Files.All(file=>candidate.Files.Any(next=>next.AttachmentHash==file.AttachmentHash&&
            next.Name==file.Name&&next.Bytes==file.Bytes&&next.Mime==file.Mime));
    }
    internal static byte[] Response(IEnumerable<FileState> states)
    {
        var fields=new List<Field>{Integer(1,1)};
        foreach(var state in states)
        {
            var parts=new List<Field>{Integer(1,state.Bytes)};
            if(state.Parts.Length>0)
            {
                byte[] history=Write(state.Parts.OrderBy(item=>item.Created).Select(item=>Data(1,Write(
                    Integer(1,item.Id),Integer(2,item.Created),Integer(3,item.Bytes)))).ToArray());
                parts.Add(Data(2,Write(Integer(1,state.Hash),Data(2,history))));
            }
            byte[] details=Write(Integer(1,1),Data(2,Write(parts.ToArray())));
            fields.Add(Data(2,Write(Integer(1,state.Hash),Data(2,details))));
        }
        return Write(fields.ToArray());
    }
    internal QuickShareResume.Offset[]? ReadResponse(NearbyWire response,QuickShareTransport.Attachment[] files,
        bool continuation,Func<QuickShareTransport.Attachment,long> highestSent,Func<QuickShareTransport.Attachment,bool> acknowledged)
    {
        byte[][] entries=response.Repeated(2);
        if(entries.Length==0)return null;
        if(entries.Length!=files.Length||entries.Length>32)throw new FormatException(I18n.Diagnostic("Native Quick Share resume response does not match the file list.", "be4522bf9352"));
        var offsets=new Dictionary<long,long>();
        foreach(byte[] row in entries)
        {
            var pair=Read(row,32768);long hash=pair.Number(1);
            var file=files.FirstOrDefault(item=>item.AttachmentHash==hash)??throw new FormatException(I18n.Diagnostic("Unknown Quick Share file identity.", "497d50d7f611"));
            var detail=pair.Message(2,limit:32768);
            if(detail.Number(1)!=1)throw new FormatException(I18n.Diagnostic("Invalid native Quick Share file.", "4a984d2f7cb5"));
            var sizes=detail.Message(2,limit:32768);
            long existing=sizes.Number(1,false);
            if(existing<0||existing>file.Bytes||!continuation&&existing!=0||continuation&&existing>highestSent(file)||
                acknowledged(file)&&existing!=file.Bytes||!offsets.TryAdd(hash,existing))
                throw new IOException(I18n.Diagnostic("The native Quick Share counterpart reports an invalid file status.", "0ab498aa59f8"));
            // The optional history describes actual payloads from earlier
            // attempts, not files discovered on the other device.
            long described=0;var known=new HashSet<long>();
            foreach(var data in sizes.Repeated(2))
            {
                var history=Read(data,32768);
                if(history.Number(1)!=hash)throw new FormatException(I18n.Diagnostic("Unknown native Quick Share user data history.", "471a8114754d"));
                var payloads=history.Message(2,limit:32768).Repeated(1);
                if(payloads.Length>16)throw new FormatException(I18n.Diagnostic("Quick-share user data history too large.", "145f447bc0ca"));
                foreach(byte[] entry in payloads)
                {
                    var item=Read(entry,256);long id=item.Number(1),size=item.Number(3);
                    if(size<0||size>existing-described||item.Number(2,false)<0||!known.Add(id)||
                        !sent[hash].TryGetValue(id,out long sentBytes)||size>sentBytes)
                        throw new IOException(I18n.Diagnostic("The native Quick Share user data history does not match the confirmed transmission.", "f3f26fa8e5f3"));
                    described+=size;
                }
            }
        }
        return files.Select(file=>
        {
            long position=offsets[file.AttachmentHash!.Value];
            bool complete=continuation&&position==file.Bytes&&(file.Bytes>0||acknowledged(file));
            return new QuickShareResume.Offset(file.Id,position,complete);
        }).ToArray();
    }
}
