using System.Buffers.Binary;
using System.Net;
using System.Numerics;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

// AirTunes/AirPlay 1: raw L16 or a lossless uncompressed ALAC frame.
// The optional RSA profile is for legacy AirPort hardware only.
internal sealed class RaopLegacyCodec:IDisposable
{
    private static readonly byte[] Modulus=Convert.FromHexString(
        "E7D744F2A2E2788B6C1F55A08EB70544A8FA7945AA8BE6C62CE5F51CBDD4DC68"+
        "42FE3D1083DD2EDEC1BFD4252DC02E6F398BDF0E6148EA84855E2E442DA6D626"+
        "64F674A1F304929ADE4F6893EF2DF6E711A8C77A0D91C9D980822E50D12922AF"+
        "EA40EA9F0E14C0F76938C5F3882FC0323DD9FE55155F51BB5921C201629FD733"+
        "52D5E2EFAABF9BA048D7B813A2B6767F6C3CCF1EB4CE673D037B0D2EA30C5FFF"+
        "EB06F8D08ADDE409571A9C689FEF10728855DD8CFB9A8BEF5C8943EF3B5FAA15"+
        "DDE698BEDDF3599603EB3E6F61372BB628F6559F599A78BF500687AA7F4976C0"+
        "562D412956F8989E18A6355BD81597825E0FC875343EC782117625CDBF98447B");
    private readonly Aes? aes;
    private readonly byte[]? iv;
    private readonly bool alac;
    internal byte[]? Challenge{get;}
    internal string Mode{get;}
    internal static bool Supported(string mode)=>mode is "raop1-pcm" or "raop1-alac" or "raop1-rsa";
    internal RaopLegacyCodec(string mode)
    {
        if(!Supported(mode))throw new FormatException(I18n.Diagnostic("Unknown AirPlay-1 audio format.", "dca8df268d19"));
        Mode=mode;alac=mode!="raop1-pcm";
        if(mode=="raop1-rsa")
        {
            aes=Aes.Create();aes.KeySize=128;aes.GenerateKey();iv=RandomNumberGenerator.GetBytes(16);
            Challenge=RandomNumberGenerator.GetBytes(16);
        }
    }
    private static string Base64(byte[] bytes)=>Convert.ToBase64String(bytes).TrimEnd('=');
    internal string Sdp(IPAddress local,IPAddress peer,uint session)
    {
        string format=alac?"a=rtpmap:96 AppleLossless\r\na=fmtp:96 352 0 16 40 10 14 2 255 0 0 44100\r\n":
            "a=rtpmap:96 L16/44100/2\r\n";
        if(aes!=null)
        {
            using var rsa=RSA.Create();rsa.ImportParameters(new RSAParameters{Modulus=Modulus,Exponent=[1,0,1]});
            byte[] key=aes.Key;
            try{format+="a=rsaaeskey:"+Base64(rsa.Encrypt(key,RSAEncryptionPadding.OaepSHA1))+"\r\na=aesiv:"+Base64(iv!)+"\r\n";}
            finally{CryptographicOperations.ZeroMemory(key);}
        }
        return FormattableString.Invariant($"v=0\r\no=MultiTunnelDL {session} 0 IN IP4 {local}\r\ns=MultiTunnelDL\r\nc=IN IP4 {peer}\r\nt=0 0\r\nm=audio 0 RTP/AVP 96\r\n")+format;
    }
    internal void VerifyChallenge(string? response,IPAddress peer)
    {
        if(Challenge==null)return;
        if(string.IsNullOrWhiteSpace(response)||response.Length>512)throw new IOException(I18n.Diagnostic("The RAOP-RSA response is missing.", "296eb5a116ca"));
        byte[] signature;
        try{signature=Convert.FromBase64String(response.PadRight((response.Length+3)/4*4,'='));}
        catch(FormatException){throw new IOException(I18n.Diagnostic("Invalid RAOP-RSA response.", "bfd159797885"));}
        if(signature.Length!=Modulus.Length)throw new IOException(I18n.Diagnostic("Invalid RAOP-RSA response length.", "8ccd350597a2"));
        var modulus=new BigInteger(Modulus,isUnsigned:true,isBigEndian:true);
        var signed=new BigInteger(signature,isUnsigned:true,isBigEndian:true);
        if(signed>=modulus)throw new IOException(I18n.Diagnostic("Invalid RAOP-RSA response.", "bfd159797885"));
        byte[] opened=BigInteger.ModPow(signed,65537,modulus).ToByteArray(isUnsigned:true,isBigEndian:true);
        byte[] decoded=new byte[Modulus.Length];opened.CopyTo(decoded,decoded.Length-opened.Length);
        try
        {
            if(decoded[0]!=0||decoded[1]!=1)throw new IOException(I18n.Diagnostic("RAOP-RSA response invalid.", "795ac64b3bcb"));
            int start=2;while(start<decoded.Length&&decoded[start]==255)start++;
            if(start<10||start>=decoded.Length||decoded[start++]!=0||decoded.Length-start<32||
                !CryptographicOperations.FixedTimeEquals(decoded.AsSpan(start,16),Challenge)||
                !decoded.AsSpan(start+16,4).SequenceEqual(peer.GetAddressBytes()))
                throw new IOException(I18n.Diagnostic("The RAOP-RSA response does not match the confirmed counterpart.", "3526c86789aa"));
        }
        finally{CryptographicOperations.ZeroMemory(decoded);}
    }
    internal static byte[] AlacFrame(ReadOnlySpan<byte> pcm,int frames=352,int bits=16)
    {
        if(frames is <64 or >4096||bits is not (16 or 24)||pcm.Length!=frames*2*(bits/8))throw new FormatException(I18n.Diagnostic("Invalid ALAC stereo package.", "138a055951a0"));
        byte[] payload=new byte[pcm.Length+4];int offset=0;
        void Put(uint bits,int count)
        {
            for(int index=count-1;index>=0;index--,offset++)
                if(((bits>>index)&1)!=0)payload[offset/8]|=(byte)(1<<(7-offset%8));
        }
        Put(1,3);Put(0,16);Put(0,1);Put(0,2);Put(1,1);
        for(int index=0;index<pcm.Length;index++)Put(pcm[index],8);
        Put(7,3);return payload;
    }
    internal byte[] Packet(ReadOnlySpan<byte> pcm,ushort sequence,uint time,uint ssrc,bool marker)
    {
        byte[] payload=alac?AlacFrame(pcm):pcm.ToArray();
        if(aes!=null)
        {
            int blocks=payload.Length&~15;
            byte[] encrypted=aes.EncryptCbc(payload.AsSpan(0,blocks),iv!,PaddingMode.None);
            encrypted.CopyTo(payload,0);
        }
        byte[] packet=new byte[12+payload.Length];
        packet[0]=0x80;packet[1]=marker?(byte)0xE0:(byte)0x60;
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2),sequence);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4),time);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8),ssrc);
        payload.CopyTo(packet,12);return packet;
    }
    public void Dispose()
    {
        aes?.Dispose();if(iv!=null)CryptographicOperations.ZeroMemory(iv);
        if(Challenge!=null)CryptographicOperations.ZeroMemory(Challenge);
    }
}
