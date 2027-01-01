using System.Buffers.Binary;

namespace MultiTunnelDL.Core;

// HDMV presentation graphics (.sup). The same verified IMSC bitmap cues
// can be downloaded as a subtitle file or copied into a Matroska subtitle track.
internal static class CaptionPgs
{
    private const int MaximumOutput=64*1024*1024;
    internal static void Validate(ReadOnlySpan<byte> bytes)
    {
        if(bytes.Length is <13 or >MaximumOutput)throw new FormatException(I18n.Diagnostic("Invalid PGS file size.", "47d905f9c97f"));
        int offset=0;bool presentation=false,objectData=false,end=false;
        while(offset<bytes.Length)
        {
            if(bytes.Length-offset<13||bytes[offset]!='P'||bytes[offset+1]!='G')
                throw new FormatException(I18n.Diagnostic("Invalid PGS segment header.", "d72e3c772535"));
            byte type=bytes[offset+10];
            int length=BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(offset+11,2));
            offset+=13;
            if(length>bytes.Length-offset||type is not (0x14 or 0x15 or 0x16 or 0x17 or 0x80))
                throw new FormatException(I18n.Diagnostic("Invalid PGS segment.", "4d5e27e53d2a"));
            if(type==0x16){if(length<11)throw new FormatException(I18n.Diagnostic("Invalid PGS composition.", "de74162b1018"));presentation=true;}
            if(type==0x15){if(length<4)throw new FormatException(I18n.Diagnostic("Invalid PGS object.", "42692e0afdb2"));objectData=true;}
            if(type==0x80){if(length!=0)throw new FormatException(I18n.Diagnostic("Invalid PGS Degree.", "3e2e80f735d7"));end=true;}
            offset+=length;
        }
        if(!presentation||!objectData||!end)throw new FormatException(I18n.Diagnostic("Incomplete PGS image track.", "1d8a83ade66a"));
    }
    private sealed record Rectangle(int X,int Y,int Width,int Height);
    private sealed record Graphic(Rectangle Area,byte[] Indices,uint[] Palette,bool Forced);
    private static void U16(Stream stream,int value)
    {Span<byte> bytes=stackalloc byte[2];BinaryPrimitives.WriteUInt16BigEndian(bytes,checked((ushort)value));stream.Write(bytes);}
    private static void U24(Stream stream,int value)
    {
        if(value is <0 or >0xffffff)throw new IOException(I18n.Diagnostic("PGS object is too big.", "5a8a22a2949f"));
        stream.WriteByte((byte)(value>>16));stream.WriteByte((byte)(value>>8));stream.WriteByte((byte)value);
    }
    private static void Segment(Stream stream,long time,byte type,byte[] body)
    {
        if(time<0||time>uint.MaxValue/90L||body.Length>65535||stream.Length+13+body.Length>MaximumOutput)
            throw new IOException(I18n.Diagnostic("PGS subtitles exceed the time or storage limit.", "b831cdd06a1a"));
        Span<byte> header=stackalloc byte[13];
        header[0]=(byte)'P';header[1]=(byte)'G';
        BinaryPrimitives.WriteUInt32BigEndian(header[2..],(uint)(time*90));
        BinaryPrimitives.WriteUInt32BigEndian(header[6..],(uint)(time*90));
        header[10]=type;BinaryPrimitives.WriteUInt16BigEndian(header[11..],(ushort)body.Length);
        stream.Write(header);stream.Write(body);
    }
    private static Rectangle Scale(CaptionBitmap image,int width,int height)
    {
        int left=(int)Math.Round(image.X*(double)width/image.CanvasWidth),top=(int)Math.Round(image.Y*(double)height/image.CanvasHeight);
        int right=(int)Math.Round((image.X+image.Width)*(double)width/image.CanvasWidth),
            bottom=(int)Math.Round((image.Y+image.Height)*(double)height/image.CanvasHeight);
        return new(left,top,Math.Max(1,right-left),Math.Max(1,bottom-top));
    }
    private static Graphic Compose(CaptionBitmap[] images,int width,int height,Dictionary<string,CaptionRaster> decoded,CancellationToken token)
    {
        var rectangles=images.Select(image=>Scale(image,width,height)).ToArray();
        int left=rectangles.Min(item=>item.X),top=rectangles.Min(item=>item.Y),
            right=rectangles.Max(item=>item.X+item.Width),bottom=rectangles.Max(item=>item.Y+item.Height);
        int w=right-left,h=bottom-top;
        if(left<0||top<0||right>width||bottom>height||w<=0||h<=0||(long)w*h>8388608)
            throw new FormatException(I18n.Diagnostic("Invalid PGS image position.", "8e2bc2ca6394"));
        byte[] pixels=new byte[checked(w*h*4)];
        for(int index=0;index<images.Length;index++)
        {
            token.ThrowIfCancellationRequested();
            var image=images[index];var area=rectangles[index];
            if(!decoded.TryGetValue(image.Fingerprint,out var raster))
            {
                byte[] png=Convert.FromBase64String(image.Png);
                var dimensions=CaptionPng.Dimensions(png);
                if(decoded.Values.Sum(item=>(long)item.Width*item.Height)+(long)dimensions.Width*dimensions.Height>12582912)
                    throw new IOException(I18n.Diagnostic("Too many subtitle images decoded at the same time.", "a1866e1e5dc2"));
                raster=CaptionPng.Decode(png);
                // Retain only currently composited images to bound decoded RAM.
                decoded.Add(image.Fingerprint,raster);
            }
            for(int y=0;y<area.Height;y++)
            {
                token.ThrowIfCancellationRequested();
                int sourceY=Math.Min(raster.Height-1,(int)((long)y*raster.Height/area.Height));
                for(int x=0;x<area.Width;x++)
                {
                    int sourceX=Math.Min(raster.Width-1,(int)((long)x*raster.Width/area.Width));
                    int source=(sourceY*raster.Width+sourceX)*4,target=((area.Y-top+y)*w+area.X-left+x)*4;
                    int a=raster.Rgba[source+3];if(a==0)continue;
                    if(a==255||pixels[target+3]==0){raster.Rgba.AsSpan(source,4).CopyTo(pixels.AsSpan(target,4));continue;}
                    int previous=pixels[target+3],combined=a*255+previous*(255-a);
                    for(int c=0;c<3;c++)pixels[target+c]=(byte)((raster.Rgba[source+c]*a*255+pixels[target+c]*previous*(255-a)+combined/2)/combined);
                    pixels[target+3]=(byte)((combined+127)/255);
                }
            }
        }
        var (indices,palette)=Palette(pixels,token);
        return new(new(left,top,w,h),indices,palette,images.All(item=>item.Forced));
    }
    private static uint Color(byte[] pixels,int offset)=>pixels[offset+3]==0?0:BinaryPrimitives.ReadUInt32BigEndian(pixels.AsSpan(offset,4));
    private static uint Bin(uint value)
    {
        if(value==0)return 0;
        // Bounded histogram for complex antialiased artwork, with alpha kept
        // at four-bit precision rather than discarding transparency.
        uint r=(value>>28)&15,g=(value>>20)&15,b=(value>>12)&15,a=(value>>4)&15;
        return (r*17<<24)|(g*17<<16)|(b*17<<8)|Math.Max(1u,a*17);
    }
    private static (byte[] Indices,uint[] Palette) Palette(byte[] pixels,CancellationToken token)
    {
        var histogram=new Dictionary<uint,int>();
        bool quantized=false;
        for(int i=0;i<pixels.Length;i+=4)
        {
            if((i&0x3ffff)==0)token.ThrowIfCancellationRequested();
            uint color=Color(pixels,i);
            if(color==0)continue;
            if(quantized)color=Bin(color);
            histogram[color]=histogram.GetValueOrDefault(color)+1;
            if(!quantized&&histogram.Count>65535)
            {
                quantized=true;
                var compact=new Dictionary<uint,int>();
                foreach(var pair in histogram){uint key=Bin(pair.Key);compact[key]=compact.GetValueOrDefault(key)+pair.Value;}
                histogram=compact;
            }
            if(histogram.Count>1048576)throw new IOException(I18n.Diagnostic("Too many PGS colors.", "4ca99072679f"));
        }
        uint[] palette=[0,..histogram.OrderByDescending(item=>item.Value).ThenBy(item=>item.Key).Take(255).Select(item=>item.Key)];
        var map=new Dictionary<uint,byte>();
        for(int i=0;i<palette.Length;i++)map[palette[i]]=(byte)i;
        byte[] result=new byte[pixels.Length/4];
        for(int i=0,j=0;i<pixels.Length;i+=4,j++)
        {
            if((i&0x3ffff)==0)token.ThrowIfCancellationRequested();
            uint color=Color(pixels,i);if(quantized)color=Bin(color);
            if(color==0)continue;
            if(!map.TryGetValue(color,out byte chosen))
            {
                long distance=long.MaxValue;chosen=1;
                for(int p=1;p<palette.Length;p++)
                {
                    uint other=palette[p];
                    int dr=(int)(color>>24)-(int)(other>>24),dg=(int)((color>>16)&255)-(int)((other>>16)&255),
                        db=(int)((color>>8)&255)-(int)((other>>8)&255),da=(int)(color&255)-(int)(other&255);
                    long score=dr*dr+dg*dg+db*db+2L*da*da;
                    if(score<distance){chosen=(byte)p;distance=score;}
                }
                map[color]=chosen;
            }
            result[j]=chosen;
        }
        return (result,palette);
    }
    private static byte[] Rle(Graphic image)
    {
        using var output=new MemoryStream();
        int width=image.Area.Width,height=image.Area.Height;
        for(int y=0;y<height;y++)
        {
            int position=y*width,end=position+width;
            while(position<end)
            {
                byte color=image.Indices[position];int count=1;
                while(position+count<end&&image.Indices[position+count]==color&&count<16383)count++;
                if(count==1&&color!=0)output.WriteByte(color);
                else
                {
                    output.WriteByte(0);
                    if(count<64)output.WriteByte((byte)(count|(color!=0?0x80:0)));
                    else{output.WriteByte((byte)(0x40|(color!=0?0x80:0)|(count>>8)));output.WriteByte((byte)count);}
                    if(color!=0)output.WriteByte(color);
                }
                position+=count;
            }
            output.WriteByte(0);output.WriteByte(0);
        }
        return output.ToArray();
    }
    private static byte ConvertColor(double value)=>checked((byte)Math.Clamp(Math.Round(value),0,255));
    private static byte[] Colors(uint[] colors,int height)
    {
        using var result=new MemoryStream();
        result.WriteByte(0);result.WriteByte(0);
        bool sd=height<=576;
        double kr=sd ? .299 : .2126,kb=sd ? .114 : .0722,kg=1-kr-kb;
        for(int i=0;i<colors.Length;i++)
        {
            double r=(colors[i]>>24)/255d,g=((colors[i]>>16)&255)/255d,b=((colors[i]>>8)&255)/255d;
            double luma=kr*r+kg*g+kb*b;
            result.WriteByte((byte)i);result.WriteByte(ConvertColor(16+219*luma));
            result.WriteByte(ConvertColor(128+224*(r-luma)/(2*(1-kr))));
            result.WriteByte(ConvertColor(128+224*(b-luma)/(2*(1-kb))));
            result.WriteByte((byte)colors[i]);
        }
        return result.ToArray();
    }
    private static void Display(Stream output,long time,int width,int height,int sequence,Graphic? graphic)
    {
        using var presentation=new MemoryStream();
        U16(presentation,width);U16(presentation,height);presentation.WriteByte(0x10);U16(presentation,sequence&65535);
        presentation.WriteByte(graphic==null?(byte)0:(byte)0x80);presentation.WriteByte(0);presentation.WriteByte(0);
        presentation.WriteByte(graphic==null?(byte)0:(byte)1);
        if(graphic!=null)
        {
            U16(presentation,0);presentation.WriteByte(0);presentation.WriteByte(graphic.Forced?(byte)0x40:(byte)0);
            U16(presentation,graphic.Area.X);U16(presentation,graphic.Area.Y);
        }
        Segment(output,time,0x16,presentation.ToArray());
        if(graphic!=null)
        {
            using var window=new MemoryStream();window.WriteByte(1);window.WriteByte(0);
            U16(window,graphic.Area.X);U16(window,graphic.Area.Y);U16(window,graphic.Area.Width);U16(window,graphic.Area.Height);
            Segment(output,time,0x17,window.ToArray());
            Segment(output,time,0x14,Colors(graphic.Palette,height));
            byte[] rle=Rle(graphic);
            for(int offset=0;offset<rle.Length;)
            {
                using var part=new MemoryStream();bool first=offset==0;
                int count=Math.Min(rle.Length-offset,first?65524:65531);
                bool last=offset+count==rle.Length;
                U16(part,0);part.WriteByte(0);part.WriteByte((byte)((first?0x80:0)|(last?0x40:0)));
                if(first){U24(part,checked(rle.Length+4));U16(part,graphic.Area.Width);U16(part,graphic.Area.Height);}
                part.Write(rle,offset,count);offset+=count;
                Segment(output,time,0x15,part.ToArray());
            }
        }
        Segment(output,time,0x80,[]);
    }
    internal static byte[] Write(IEnumerable<BroadcastCaptionCue> input,CancellationToken token,int? canvasWidth=null,int? canvasHeight=null)
    {
        var cues=input.Where(cue=>cue.Image!=null&&cue.Start<cue.End&&cue.End>0).Distinct().OrderBy(cue=>cue.Start).ToArray();
        if(cues.Length==0)throw new FormatException(I18n.Diagnostic("There are no image-based subtitles.", "f8777b200f6f"));
        int width=canvasWidth??cues[0].Image!.CanvasWidth,height=canvasHeight??cues[0].Image!.CanvasHeight;
        if(width is <1 or >4096||height is <1 or >4096||(long)width*height>8388608)throw new FormatException(I18n.Diagnostic("PGS image is not supported.", "cc9215de408f"));
        var boundaries=cues.SelectMany(cue=>new[]{Math.Max(0,cue.Start),cue.End}).Distinct().Order().ToArray();
        if(boundaries.Length>100000)throw new IOException(I18n.Diagnostic("Too many PGS time changes.", "25b58e01f7cf"));
        using var output=new MemoryStream();var active=new List<BroadcastCaptionCue>();int next=0,sequence=0;
        var decoded=new Dictionary<string,CaptionRaster>(StringComparer.Ordinal);CaptionBitmap[] previous=[];
        foreach(long time in boundaries)
        {
            token.ThrowIfCancellationRequested();
            active.RemoveAll(cue=>cue.End<=time);
            while(next<cues.Length&&cues[next].Start<=time){if(cues[next].End>time)active.Add(cues[next]);next++;}
            var images=active.Select(cue=>cue.Image!).Distinct().Take(9).ToArray();
            if(images.Length>8)throw new IOException(I18n.Diagnostic("Too many simultaneously visible PGS subtitles.", "845150574aa5"));
            if(previous.SequenceEqual(images))continue;
            foreach(string key in decoded.Keys.Where(key=>!images.Any(image=>image.Fingerprint==key)).ToArray())decoded.Remove(key);
            var graphic=images.Length==0?null:Compose(images,width,height,decoded,token);
            Display(output,time,width,height,sequence++,graphic);
            previous=images;
        }
        return output.ToArray();
    }
}
