using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record RecoveryPolicy(bool Enabled=true,int Percent=5,int LimitMiB=64);
public sealed record RecoveryEstimate(bool Enabled,bool Supported,int BlockSize,int DataBlocks,int RepairBlocks,
    long ExtraBytes,long FreeBytes,int EstimatedSeconds,string Reason)
{
    public bool SpaceAvailable=>Supported && (Reused || FreeBytes>=ExtraBytes+1024*1024);
    public bool Reused {get;init;}
    public bool ReconstructionVerified {get;init;}
    public string VolumeName=>$"Contents.vol000+{RepairBlocks:000}.par2";
}

public static partial class Par2Repair
{
    private const string Creator="MultiTunnelDL   ";
    internal const string IndexName="Contents.par2";
    private sealed record PreparedFile(ContentMember File,byte[] Id,byte[] Description,int Blocks);

    private static int[] BlockPowers(int blocks)
    {
        var powers=new int[blocks];
        int exponentIndex=1;
        for(int i=0;i<powers.Length;i++)
        {
            while(Gcd(exponentIndex,65535)!=1)exponentIndex++;
            powers[i]=exponentIndex++;
        }
        return powers;
    }

    internal static void Validate(RecoveryPolicy options)
    {
        if(options==null || options.Percent is <1 or >25 || options.LimitMiB is <1 or >96)
            throw new FormatException(I18n.Diagnostic("For PAR2 1-25% and 1-96 MiB are allowed for the recovery blocks.", "df73f3b1fbe9"));
    }

    internal static RecoveryEstimate Estimate(ContentIdentity files,RecoveryPolicy policy,long free)
    {
        Validate(policy);
        RecoveryEstimate Skip(string reason)=>new(policy.Enabled,false,0,0,0,0,free,0,reason);
        if(!policy.Enabled)return Skip("Repair preparation is off.");
        if(files.Files.Length is 0 or >1024 || files.Files.Any(f=>f.Length<=0 || f.Name.Length is 0 or >240 ||
            Path.GetFileName(f.Name)!=f.Name || Engine.SanitizeFileName(f.Name)!=f.Name ||
            f.Name.EndsWith(".par2",StringComparison.OrdinalIgnoreCase)))
            return Skip("PAR2 requires 1–1024 non-empty source files without subfolders or existing PAR2 files.");
        if(files.Length>(long)MaxSlice*MaxBlocks)return Skip("Fileset exceeds the supported block number.");
        long desired=Math.Max((files.Length+1023)/1024,Math.Min(65536,(files.Length+63)/64));
        int size=(int)Math.Clamp((desired+3)&~3L,4,MaxSlice);
        int blocks=files.Files.Sum(f=>(int)((f.Length+size-1)/size));
        if(blocks>MaxBlocks)return Skip("Too many blocks of data.");
        int cap=Math.Min(MaxMissing,Math.Min(MaxRecoveryMemory,policy.LimitMiB*1024*1024)/size);
        if(cap<1)return Skip("The set memory limit is not enough for a restore block.");
        int wanted=(blocks*policy.Percent+99)/100;
        int count=Math.Min(cap,wanted);
        long index=64+12+16*files.Files.Length+64+Creator.Length+files.Files.Sum(f=>
            64+56+((Encoding.UTF8.GetByteCount(f.Name)+3)&~3)+64+16)+20L*blocks;
        long total=index+(size+68L)*count;
        // Advisory estimate. No benchmark, network or device probe is run.
        int seconds=(int)Math.Ceiling(files.Length/(64d*1024*1024)+files.Length*(count+1)/(320d*1024*1024));
        return new(true,true,size,blocks,count,total,free,Math.Max(1,seconds),
            count<wanted?"Restore quantity limited by memory or block limit.":"");
    }

    private static PreparedFile Describe(ContentMember member,string path,int blockSize)
    {
        using var file=LocalShareFiles.Open(path);
        if(file.Length!=member.Length)throw new IOException(I18n.Diagnostic("The source file has changed.", "126a9cd74a15"));
        var prefix=new byte[(int)Math.Min(member.Length,16384)];
        file.ReadExactly(prefix);
        var name=Encoding.UTF8.GetBytes(member.Name);
        var body=new byte[56+((name.Length+3)&~3)];
        Convert.FromHexString(member.Md5).CopyTo(body,16);
        MD5.HashData(prefix).CopyTo(body,32);
        BinaryPrimitives.WriteInt64LittleEndian(body.AsSpan(48),member.Length);
        name.CopyTo(body,56);
        var id=MD5.HashData(body.AsSpan(32,24+name.Length));
        id.CopyTo(body,0);
        return new(member,id,body,(int)((member.Length+blockSize-1)/blockSize));
    }

    private static void FinishPacket(Span<byte> packet,ReadOnlySpan<byte> setId,ReadOnlySpan<byte> type)
    {
        "PAR2\0PKT"u8.CopyTo(packet);
        BinaryPrimitives.WriteInt64LittleEndian(packet[8..],packet.Length);
        setId.CopyTo(packet[32..48]);
        type.CopyTo(packet[48..64]);
        MD5.HashData(packet[32..],packet[16..32]);
    }

    internal static (byte[] Index,byte[] Volume) Generate(ContentIdentity identity,IReadOnlyDictionary<string,string> paths,
        RecoveryEstimate plan,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!plan.Enabled || !plan.Supported || !plan.SpaceAvailable || plan.BlockSize is <4 or >MaxSlice ||
            plan.RepairBlocks is <1 or >MaxMissing || plan.BlockSize*(long)plan.RepairBlocks>MaxRecoveryMemory)
            throw new IOException(I18n.Diagnostic("PAR2 production is not currently possible.", "cc65130d8c93"));
        int size=plan.BlockSize;
        var sources=identity.Files.Select(f=>Describe(f,paths[f.Name],size))
            .OrderBy(p=>Convert.ToHexString(p.Id.Reverse().ToArray()),StringComparer.Ordinal).ToArray();
        if(sources.Sum(s=>s.Blocks)!=plan.DataBlocks)throw new IOException(I18n.Diagnostic("Block number changed.", "fe79577d3a23"));
        var main=new byte[12+16*sources.Length];
        BinaryPrimitives.WriteInt64LittleEndian(main,size);
        BinaryPrimitives.WriteInt32LittleEndian(main.AsSpan(8),sources.Length);
        for(int i=0;i<sources.Length;i++)sources[i].Id.CopyTo(main,12+i*16);
        byte[] setId=MD5.HashData(main);
        using var index=new MemoryStream();
        void Packet(ReadOnlySpan<byte> type,byte[] body)
        {
            var packet=new byte[64+body.Length];
            body.CopyTo(packet,64);
            FinishPacket(packet,setId,type);
            index.Write(packet);
        }
        Packet("PAR 2.0\0Main\0\0\0\0"u8,main);
        Packet("PAR 2.0\0Creator\0"u8,Encoding.ASCII.GetBytes(Creator));
        int packetSize=size+68;
        var volume=new byte[plan.RepairBlocks*packetSize];
        var powers=BlockPowers(plan.DataBlocks);
        var data=new byte[size];
        var witness=new byte[size];
        byte[]? missingHash=null;
        int position=0;
        foreach(var source in sources)
        {
            token.ThrowIfCancellationRequested();
            Packet("PAR 2.0\0FileDesc"u8,source.Description);
            byte[] checksums=new byte[16+source.Blocks*20];
            source.Id.CopyTo(checksums,0);
            using var file=LocalShareFiles.Open(paths[source.File.Name]);
            using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            for(int i=0;i<source.Blocks;i++,position++)
            {
                token.ThrowIfCancellationRequested();
                int bytes=(int)Math.Min(size,source.File.Length-(long)i*size);
                if(!ReadSlice(file,data,i,bytes))throw new IOException(I18n.Diagnostic("Incomplete source block.", "2e9c054d4f4e"));
                sha.AppendData(data.AsSpan(0,bytes));
                MD5.HashData(data,checksums.AsSpan(16+20*i,16));
                var crc=new Crc32Accumulator();
                crc.Append(data);
                BinaryPrimitives.WriteUInt32LittleEndian(checksums.AsSpan(32+20*i),crc.Value);
                for(int r=0;r<plan.RepairBlocks;r++)
                    Combine(volume.AsSpan(r*packetSize+68,size),data,Coefficient(powers[position],(ushort)r),token);
                // Retain no copy of the first block. The other blocks are the inputs for the reconstruction.
                if(position==0)missingHash=SHA256.HashData(data);
                else Combine(witness,data,1,token);
            }
            if(file.Length!=source.File.Length || !sha.GetHashAndReset().SequenceEqual(Convert.FromHexString(source.File.Sha256)))
                throw new IOException(I18n.Diagnostic("File changed during repair preparation.", "287cc69051ea"));
            Packet("PAR 2.0\0IFSC\0\0\0\0"u8,checksums);
        }
        for(int r=0;r<plan.RepairBlocks;r++)
        {
            var packet=volume.AsSpan(packetSize*r,packetSize);
            BinaryPrimitives.WriteInt32LittleEndian(packet[64..],r);
            FinishPacket(packet,setId,"PAR 2.0\0RecvSlic"u8);
        }
        Combine(witness,volume.AsSpan(68,size),1,token);
        if(missingHash==null || !SHA256.HashData(witness).SequenceEqual(missingHash) || index.Length+volume.Length!=plan.ExtraBytes)
            throw new IOException(I18n.Diagnostic("PAR2 proberedesign or size check failed.", "c589601b7269"));
        return (index.ToArray(),volume);
    }
}
