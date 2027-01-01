using System.Buffers.Binary;

namespace MultiTunnelDL.Core;

internal static class H264AccessUnits
{
    private sealed class Bits(byte[] bytes)
    {
        private int offset;
        internal bool Bit()=>Read(1)!=0;
        internal uint Read(int count)
        {
            if(count<0||count>32||offset+count>bytes.Length*8)throw new IOException(I18n.Diagnostic("Incomplete H.264 parameters.", "9ba75509ebc4"));
            uint value=0;
            for(int i=0;i<count;i++,offset++)value=(value<<1)|(uint)((bytes[offset/8]>>(7-offset%8))&1);
            return value;
        }
        internal uint Unsigned()
        {
            int zeros=0;while(!Bit())if(++zeros>30)throw new IOException(I18n.Diagnostic("Invalid H.264-Exp-Golomb value.", "163d95e6bf64"));
            return ((1U<<zeros)-1)+Read(zeros);
        }
        internal int Signed()
        {uint code=Unsigned();return (code&1)!=0?(int)((code+1)/2):-(int)(code/2);}
    }
    internal static (int Width,int Height) Dimensions(byte[] nal)
    {
        if(nal.Length is <4 or >65535||(nal[0]&31)!=7)throw new IOException(I18n.Diagnostic("H.264 sequence parameters are missing.", "86c45dec5c0c"));
        using var rbsp=new MemoryStream();int zeros=0;
        for(int i=1;i<nal.Length;i++)
        {
            byte value=nal[i];
            if(zeros>=2&&value==3){zeros=0;continue;}
            rbsp.WriteByte(value);zeros=value==0?zeros+1:0;
        }
        var bits=new Bits(rbsp.ToArray());
        uint profile=bits.Read(8);_=bits.Read(16);_=bits.Unsigned();
        uint chroma=1;bool separate=false;
        if(profile is 44 or 83 or 86 or 100 or 110 or 118 or 122 or 128 or 134 or 135 or 138 or 139 or 144 or 244)
        {
            chroma=bits.Unsigned();if(chroma>3)throw new IOException(I18n.Diagnostic("Invalid H.264 colour format.", "578d67c1dd6a"));
            if(chroma==3)separate=bits.Bit();
            if(bits.Unsigned()>6||bits.Unsigned()>6)throw new IOException(I18n.Diagnostic("H.264 color depth is not supported.", "1b9599f15eaa"));
            _=bits.Bit();
            if(bits.Bit())
            {
                for(int list=0;list<(chroma==3?12:8);list++)
                {
                    if(!bits.Bit())continue;
                    int last=8,next=8,count=list<6?16:64;
                    for(int i=0;i<count;i++)
                    {
                        if(next!=0)next=(int)(((long)last+bits.Signed()+256)%256+256)%256;
                        last=next==0?last:next;
                    }
                }
            }
        }
        if(bits.Unsigned()>12)throw new IOException(I18n.Diagnostic("Invalid H.264 image number range.", "eab6f1de27c9"));
        uint poc=bits.Unsigned();
        if(poc==0){if(bits.Unsigned()>12)throw new IOException(I18n.Diagnostic("Invalid H.264-POC area.", "47c1bb8f9a59"));}
        else if(poc==1)
        {
            _=bits.Bit();_=bits.Signed();_=bits.Signed();uint count=bits.Unsigned();
            if(count>256)throw new IOException(I18n.Diagnostic("Invalid H.264-POC table.", "a0b688bf3873"));
            for(int i=0;i<count;i++)_=bits.Signed();
        }
        else if(poc!=2)throw new IOException(I18n.Diagnostic("Invalid H.264-POC variant.", "8793a4221cd5"));
        _=bits.Unsigned();_=bits.Bit();
        uint macroWidth=bits.Unsigned()+1,macroHeight=bits.Unsigned()+1;
        bool frameOnly=bits.Bit();if(!frameOnly)_=bits.Bit();_=bits.Bit();
        uint left=0,right=0,top=0,bottom=0;
        if(bits.Bit()){left=bits.Unsigned();right=bits.Unsigned();top=bits.Unsigned();bottom=bits.Unsigned();}
        uint chromaArray=separate?0:chroma;int subWidth=chromaArray is 1 or 2?2:1,subHeight=chromaArray==1?2:1;
        int fields=frameOnly?1:2;
        long width=macroWidth*16L-((long)left+right)*subWidth,height=macroHeight*16L*fields-((long)top+bottom)*subHeight*fields;
        if(width is <1 or >8192||height is <1 or >8192)throw new IOException(I18n.Diagnostic("H.264 image size is not supported.", "c473e2431236"));
        return ((int)width,(int)height);
    }
    private static int Start(byte[] data,int offset,out int marker)
    {
        for(int index=offset;index<data.Length-2;index++)
        {
            if(data[index]!=0||data[index+1]!=0)continue;
            if(data[index+2]==1){marker=3;return index;}
            if(index+3<data.Length&&data[index+2]==0&&data[index+3]==1){marker=4;return index;}
        }
        marker=0;return -1;
    }
    internal static byte[][] AnnexB(byte[] data)
    {
        if(data.Length is <4 or >16*1024*1024)throw new IOException(I18n.Diagnostic("Invalid H.264 image size.", "2313d7ca20d7"));
        int start=Start(data,0,out int marker);
        if(start<0||data.AsSpan(0,start).IndexOfAnyExcept((byte)0)>=0)throw new IOException(I18n.Diagnostic("H.264 take-off identifier missing.", "88b6227d25d9"));
        var result=new List<byte[]>();
        while(start>=0)
        {
            int payload=start+marker,next=Start(data,payload,out int nextMarker),end=next<0?data.Length:next;
            while(end>payload+1&&data[end-1]==0)end--;
            if(end<=payload||result.Count>=4096||(data[payload]&128)!=0)throw new IOException(I18n.Diagnostic("Invalid H.264-NAL unit.", "21e29d70185e"));
            result.Add(data[payload..end]);start=next;marker=nextMarker;
        }
        return result.ToArray();
    }
    internal static byte[] Avcc(byte[][] nals)
    {
        using var stream=new MemoryStream();Span<byte> length=stackalloc byte[4];
        foreach(byte[] nal in nals)
        {
            BinaryPrimitives.WriteUInt32BigEndian(length,(uint)nal.Length);stream.Write(length);stream.Write(nal);
        }
        return stream.ToArray();
    }
    internal static AirPlayAvcConfig Config(byte[] sps,byte[] pps)
    {
        if(pps.Length is <2 or >65535||(pps[0]&31)!=8)throw new IOException(I18n.Diagnostic("H.264 image parameters are missing.", "2b2ad950edbf"));
        var size=Dimensions(sps);
        using var stream=new MemoryStream();stream.Write([1,sps[1],sps[2],sps[3],0xff,0xe1]);
        Span<byte> length=stackalloc byte[2];BinaryPrimitives.WriteUInt16BigEndian(length,(ushort)sps.Length);stream.Write(length);stream.Write(sps);
        stream.WriteByte(1);BinaryPrimitives.WriteUInt16BigEndian(length,(ushort)pps.Length);stream.Write(length);stream.Write(pps);
        return new(stream.ToArray(),4,size.Width,size.Height,[sps,pps]);
    }
    internal static AirPlayAvcConfig Config(byte[] avcc)
    {
        if(avcc.Length is <8 or >65536||avcc[0]!=1||(avcc[4]&3)!=3)throw new IOException(I18n.Diagnostic("H.264 decoder configuration is not supported.", "1f6cc82ec392"));
        int offset=6;var sets=new List<byte[]>();
        void Read(int count,int type)
        {
            for(int index=0;index<count;index++)
            {
                if(avcc.Length-offset<2)throw new IOException(I18n.Diagnostic("H.264 decoder configuration is incomplete.", "6bf6870f6bbb"));
                int length=BinaryPrimitives.ReadUInt16BigEndian(avcc.AsSpan(offset));offset+=2;
                if(length==0||length>avcc.Length-offset||(avcc[offset]&31)!=type)throw new IOException(I18n.Diagnostic("Invalid H.264 parametric set.", "d78f77ce1648"));
                sets.Add(avcc.AsSpan(offset,length).ToArray());offset+=length;
            }
        }
        Read(avcc[5]&31,7);if(offset>=avcc.Length)throw new IOException(I18n.Diagnostic("H.264 image parameters are missing.", "2b2ad950edbf"));
        Read(avcc[offset++],8);
        var sps=sets.FirstOrDefault(nal=>(nal[0]&31)==7)??throw new IOException(I18n.Diagnostic("H.264 sequence parameters are missing.", "86c45dec5c0c"));
        if(!sets.Any(nal=>(nal[0]&31)==8))throw new IOException(I18n.Diagnostic("H.264 image parameters are missing.", "2b2ad950edbf"));
        var dimensions=Dimensions(sps);
        return new(avcc,4,dimensions.Width,dimensions.Height,sets.ToArray());
    }
    internal static bool KeyFrame(byte[] avcc)
    {
        int offset=0;bool key=false;
        while(offset<avcc.Length)
        {
            if(avcc.Length-offset<4)throw new IOException(I18n.Diagnostic("H.264 image package is incomplete.", "970f60342b0b"));
            int length=checked((int)BinaryPrimitives.ReadUInt32BigEndian(avcc.AsSpan(offset)));offset+=4;
            if(length<1||length>avcc.Length-offset)throw new IOException(I18n.Diagnostic("Invalid H.264-NAL length.", "192075a279ea"));
            key|=(avcc[offset]&31)==5;offset+=length;
        }
        return key;
    }
}
