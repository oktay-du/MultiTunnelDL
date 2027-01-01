using System.Buffers.Binary;
using System.IO.Compression;

namespace MultiTunnelDL.Core;

internal sealed record CaptionBitmap(string Png,string Fingerprint,int CanvasWidth,int CanvasHeight,int X,int Y,int Width,int Height,bool Forced=false)
{
    public override int GetHashCode()=>HashCode.Combine(Fingerprint,CanvasWidth,CanvasHeight,X,Y,Width,Height,Forced);
}
internal sealed record CaptionRaster(int Width,int Height,byte[] Rgba);

// A bounded PNG reader for IMSC bitmap subtitles. Decodes only PNG sample
// data and never invokes a browser, a URL resolver or an external program.
internal static class CaptionPng
{
    private static readonly byte[] Signature=[137,80,78,71,13,10,26,10];
    private static readonly uint[] CrcTable=Enumerable.Range(0,256).Select(value=>
    {
        uint crc=(uint)value;
        for(int bit=0;bit<8;bit++)crc=(crc>>1)^((crc&1)!=0?0xedb88320u:0);
        return crc;
    }).ToArray();
    private static FormatException Invalid()=>new("Invalid or unsupported PNG subtitle image.");
    private static uint Crc(ReadOnlySpan<byte> data)
    {
        uint value=uint.MaxValue;
        foreach(byte item in data)value=(value>>8)^CrcTable[(value^item)&255];
        return ~value;
    }
    internal static (int Width,int Height) Dimensions(ReadOnlySpan<byte> data)
    {
        if(data.Length is <33 or >4*1024*1024||!data[..8].SequenceEqual(Signature)||!data.Slice(12,4).SequenceEqual("IHDR"u8)||
            BinaryPrimitives.ReadUInt32BigEndian(data[8..])!=13)throw Invalid();
        uint width=BinaryPrimitives.ReadUInt32BigEndian(data[16..]),height=BinaryPrimitives.ReadUInt32BigEndian(data[20..]);
        if(width is <1 or >4096||height is <1 or >4096||(ulong)width*height>8388608)throw Invalid();
        return ((int)width,(int)height);
    }
    internal static CaptionRaster Decode(byte[] data)
    {
        var (width,height)=Dimensions(data);
        int depth=data[24],color=data[25],interlace=data[28];
        int channels=color switch{0=>1,2=>3,3=>1,4=>2,6=>4,_=>throw Invalid()};
        bool depthValid=color switch{0=>depth is 1 or 2 or 4 or 8 or 16,3=>depth is 1 or 2 or 4 or 8,_=>depth is 8 or 16};
        if(!depthValid||data[26]!=0||data[27]!=0||interlace>1)throw Invalid();
        byte[]? palette=null,transparency=null;
        using var compressed=new MemoryStream();
        int offset=8,chunks=0;bool ended=false,header=false,seenIdat=false,afterIdat=false;
        while(offset<data.Length)
        {
            if(++chunks>8192||data.Length-offset<12)throw Invalid();
            uint size=BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset));
            if(size>data.Length-offset-12)throw Invalid();
            int length=(int)size;var type=data.AsSpan(offset+4,4);var body=data.AsSpan(offset+8,length);
            if(Crc(data.AsSpan(offset+4,length+4))!=BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset+8+length)))throw Invalid();
            if(!header&&!type.SequenceEqual("IHDR"u8))throw Invalid();
            if(type.SequenceEqual("IHDR"u8))
            {if(header||length!=13)throw Invalid();header=true;}
            else if(type.SequenceEqual("PLTE"u8))
            {
                if(seenIdat||palette!=null||length==0||length%3!=0||length>768||color is 0 or 4)throw Invalid();
                palette=body.ToArray();
            }
            else if(type.SequenceEqual("tRNS"u8))
            {
                if(seenIdat||transparency!=null||color==0&&length!=2||color==2&&length!=6||
                    color==3&&(palette==null||length>palette.Length/3)||color is 4 or 6)throw Invalid();
                transparency=body.ToArray();
            }
            else if(type.SequenceEqual("IDAT"u8))
            {
                if(afterIdat||color==3&&palette==null)throw Invalid();
                seenIdat=true;compressed.Write(body);
            }
            else if(type.SequenceEqual("IEND"u8))
            {
                if(length!=0||!seenIdat||offset+12!=data.Length)throw Invalid();
                ended=true;break;
            }
            else if((type[0]&32)==0)throw Invalid();
            if(seenIdat&&!type.SequenceEqual("IDAT"u8))afterIdat=true;
            offset+=12+length;
        }
        if(!ended||compressed.Length==0)throw Invalid();
        byte[] rgba=new byte[checked(width*height*4)];
        compressed.Position=0;
        using var inflate=new ZLibStream(compressed,CompressionMode.Decompress);
        (int X,int Y,int StepX,int StepY)[] passes=interlace==0?[(0,0,1,1)]:
            [(0,0,8,8),(4,0,8,8),(0,4,4,8),(2,0,4,4),(0,2,2,4),(1,0,2,2),(0,1,1,2)];
        int bytesPerPixel=Math.Max(1,(channels*depth+7)/8);
        foreach(var pass in passes)
        {
            int pw=width<=pass.X?0:(width-pass.X+pass.StepX-1)/pass.StepX;
            int ph=height<=pass.Y?0:(height-pass.Y+pass.StepY-1)/pass.StepY;
            if(pw==0||ph==0)continue;
            int rowBytes=checked((pw*channels*depth+7)/8);
            byte[] prior=new byte[rowBytes],row=new byte[rowBytes];
            for(int y=0;y<ph;y++)
            {
                int filter=inflate.ReadByte();if(filter is <0 or >4)throw Invalid();
                inflate.ReadExactly(row);
                for(int x=0;x<row.Length;x++)
                {
                    int left=x>=bytesPerPixel?row[x-bytesPerPixel]:0,up=prior[x],corner=x>=bytesPerPixel?prior[x-bytesPerPixel]:0;
                    int predicted=filter switch{0=>0,1=>left,2=>up,3=>(left+up)/2,_=>Paeth(left,up,corner)};
                    row[x]=unchecked((byte)(row[x]+predicted));
                }
                for(int x=0;x<pw;x++)
                {
                    int target=((pass.Y+y*pass.StepY)*width+pass.X+x*pass.StepX)*4;
                    int sample=x*channels;
                    int Value(int channel)
                    {
                        int index=sample+channel;
                        if(depth==16)return BinaryPrimitives.ReadUInt16BigEndian(row.AsSpan(index*2));
                        if(depth==8)return row[index];
                        int bit=index*depth;return (row[bit/8]>>(8-depth-bit%8))&((1<<depth)-1);
                    }
                    byte Scale(int value)=>depth==16?(byte)(value>>8):depth==8?(byte)value:(byte)(value*255/((1<<depth)-1));
                    int first=Value(0);
                    if(color==3)
                    {
                        if(palette==null||first>=palette.Length/3)throw Invalid();
                        rgba[target]=palette[first*3];rgba[target+1]=palette[first*3+1];rgba[target+2]=palette[first*3+2];
                        rgba[target+3]=transparency!=null&&first<transparency.Length?transparency[first]:(byte)255;
                    }
                    else if(color is 0 or 4)
                    {
                        rgba[target]=rgba[target+1]=rgba[target+2]=Scale(first);
                        rgba[target+3]=color==4?Scale(Value(1)):transparency!=null&&first==BinaryPrimitives.ReadUInt16BigEndian(transparency)?(byte)0:(byte)255;
                    }
                    else
                    {
                        int green=Value(1),blue=Value(2);
                        rgba[target]=Scale(first);rgba[target+1]=Scale(green);rgba[target+2]=Scale(blue);
                        rgba[target+3]=color==6?Scale(Value(3)):transparency!=null&&first==BinaryPrimitives.ReadUInt16BigEndian(transparency)&&
                            green==BinaryPrimitives.ReadUInt16BigEndian(transparency.AsSpan(2))&&blue==BinaryPrimitives.ReadUInt16BigEndian(transparency.AsSpan(4))?(byte)0:(byte)255;
                    }
                }
                (prior,row)=(row,prior);
            }
        }
        if(inflate.ReadByte()!=-1)throw Invalid();
        return new(width,height,rgba);
    }
    private static int Paeth(int left,int up,int corner)
    {
        int estimate=left+up-corner,a=Math.Abs(estimate-left),b=Math.Abs(estimate-up),c=Math.Abs(estimate-corner);
        return a<=b&&a<=c?left:b<=c?up:corner;
    }
}
