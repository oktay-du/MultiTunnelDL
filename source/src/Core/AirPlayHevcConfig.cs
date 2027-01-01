using System.Buffers.Binary;

namespace MultiTunnelDL.Core;

// Build the HEVCDecoderConfigurationRecord from the received parameter sets.
// The same length-prefixed access units can then enter the internal Matroska player.
internal static class AirPlayHevcConfig
{
    private sealed class Bits(byte[] data)
    {
        private int position;
        internal ulong Read(int count)
        {
            if(count<0||count>64||count>data.Length*8-position)throw new IOException(I18n.Diagnostic("HEVC PLC is incomplete.", "4c83af5d93ff"));
            ulong value=0;
            for(int i=0;i<count;i++,position++)value=(value<<1)|(uint)((data[position/8]>>(7-position%8))&1);
            return value;
        }
        internal void Skip(int count)
        {
            if(count<0||count>data.Length*8-position)throw new IOException(I18n.Diagnostic("HEVC PLC is incomplete.", "4c83af5d93ff"));
            position+=count;
        }
        internal uint ExpGolomb()
        {
            int zeroes=0;while(Read(1)==0)if(++zeroes>31)throw new IOException(I18n.Diagnostic("HEVC-SPS contains an invalid number.", "a598bbbe2c38"));
            return (uint)((1UL<<zeroes)-1+Read(zeroes));
        }
    }
    private static byte[] Rbsp(byte[] nal)
    {
        using var output=new MemoryStream(nal.Length);int zeroes=0;
        for(int i=2;i<nal.Length;i++)
        {
            byte value=nal[i];
            if(zeroes>=2&&value==3){zeroes=0;continue;}
            output.WriteByte(value);zeroes=value==0?zeroes+1:0;
        }
        return output.ToArray();
    }
    internal static AirPlayAvcConfig Build(byte[] vps,byte[] sps,byte[] pps,int width,int height)
    {
        if(vps.Length is <3 or >65535||sps.Length is <10 or >65535||pps.Length is <3 or >65535)
            throw new IOException(I18n.Diagnostic("HEVC configuration parameters are missing.", "a7a5d690b8e4"));
        var bits=new Bits(Rbsp(sps));_=bits.Read(4);
        int sublayers=(int)bits.Read(3);bool nested=bits.Read(1)==1;
        if(sublayers>6)throw new IOException(I18n.Diagnostic("HEVC-SPS contains too many time levels.", "ef17dec1ba84"));
        byte profile=(byte)bits.Read(8);uint compatibility=(uint)bits.Read(32);
        ulong constraints=bits.Read(48);byte level=(byte)bits.Read(8);
        bool[] profiles=new bool[sublayers],levels=new bool[sublayers];
        for(int i=0;i<sublayers;i++){profiles[i]=bits.Read(1)!=0;levels[i]=bits.Read(1)!=0;}
        if(sublayers>0)bits.Skip((8-sublayers)*2);
        for(int i=0;i<sublayers;i++){if(profiles[i])bits.Skip(88);if(levels[i])bits.Skip(8);}
        _=bits.ExpGolomb();uint chroma=bits.ExpGolomb();
        if(chroma>3)throw new IOException(I18n.Diagnostic("HEVC chromatic format invalid.", "512e49d7a1d6"));
        if(chroma==3)_=bits.Read(1);
        uint codedWidth=bits.ExpGolomb(),codedHeight=bits.ExpGolomb();
        if(codedWidth is <1 or >8192||codedHeight is <1 or >8192)throw new IOException(I18n.Diagnostic("HEVC PLC image size invalid.", "1bc5f2d455d4"));
        if(bits.Read(1)!=0)for(int i=0;i<4;i++)_=bits.ExpGolomb();
        uint luma=bits.ExpGolomb(),colour=bits.ExpGolomb();
        if(luma>7||colour>7)throw new IOException(I18n.Diagnostic("HEVC bit depth invalid.", "c39b6f4ef742"));
        using var output=new MemoryStream();
        output.WriteByte(1);output.WriteByte(profile);
        Span<byte> word=stackalloc byte[4];BinaryPrimitives.WriteUInt32BigEndian(word,compatibility);output.Write(word);
        for(int shift=40;shift>=0;shift-=8)output.WriteByte((byte)(constraints>>shift));
        output.Write([level,0xf0,0,0xfc,(byte)(0xfc|chroma),(byte)(0xf8|luma),(byte)(0xf8|colour),0,0,
            (byte)(((sublayers+1)<<3)|(nested?4:0)|3),3]);
        byte[][] sets=[vps,sps,pps];
        foreach(byte[] set in sets)
        {
            int type=(set[0]>>1)&63;output.WriteByte((byte)(0x80|type));output.Write([0,1]);
            BinaryPrimitives.WriteUInt16BigEndian(word,(ushort)set.Length);output.Write(word[..2]);output.Write(set);
        }
        return new(output.ToArray(),4,width,height,sets,"V_MPEGH/ISO/HEVC");
    }
}
