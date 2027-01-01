using System.Buffers.Binary;
using static MultiTunnelDL.Core.NearbyWire;

namespace MultiTunnelDL.Core;

internal sealed record XiaomiMirrorConfiguration(long Session=0,uint Screen=0,int Port=0,int Width=0,int Height=0,
    int RealWidth=0,int RealHeight=0,string? Package=null,string? AppName=null,int Kind=0,bool Landscape=false,
    bool SupportsVolume=false,int Volume=0,bool AudioMuted=false);

// Xiaomi CAST application messages use a one-byte command and little-endian
// length followed by a protobuf payload. All commands remain scoped to a
// screen negotiated by the authenticated Lyra peer.
internal static class XiaomiMirrorWire
{
    internal const int Mouse=3,Input=4,Screen=5,ScreenCommand=12,AudioFocus=46,AppCommand=62;
    internal static byte[] Frame(int kind,params Field[] fields)
    {
        byte[] body=Write(fields);
        if(kind is <0 or >255||body.Length>60000)throw new FormatException(I18n.Diagnostic("Invalid Xiaomi-CAST command.", "6fb8798b5c30"));
        byte[] result=new byte[5+body.Length];
        result[0]=(byte)kind;BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(1),body.Length);
        body.CopyTo(result,5);return result;
    }
    internal sealed class Decoder
    {
        private byte[] pending=[];
        internal IEnumerable<(int Kind,byte[] Body)> Feed(byte[] data)
        {
            if(data.Length>16*1024*1024+5-pending.Length)throw new IOException(I18n.Diagnostic("Xiaomi-CAST message is too big.", "91ac1b2341d4"));
            byte[] bytes=new byte[pending.Length+data.Length];pending.CopyTo(bytes,0);data.CopyTo(bytes,pending.Length);
            var frames=new List<(int,byte[])>();int offset=0;
            while(bytes.Length-offset>=5)
            {
                int size=BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset+1,4));
                if(size<0||size>16*1024*1024)throw new IOException(I18n.Diagnostic("Invalid Xiaomi-CAST message length.", "b3356dde712c"));
                if(bytes.Length-offset-5<size)break;
                if(frames.Count>=1024)throw new IOException(I18n.Diagnostic("Too many Xiaomi-CAST messages.", "7a095b1b02e7"));
                frames.Add((bytes[offset],bytes.AsSpan(offset+5,size).ToArray()));
                offset+=5+size;
            }
            pending=bytes[offset..];return frames;
        }
    }
    internal static byte[] Open(string? package,int width,int height,int density,bool phoneIme)
    {
        if(package==null)return Frame(ScreenCommand,Integer(3,4));
        var fields=new List<Field>{Integer(1,width==0&&height==0?0:2),Text(4,package)};
        if(width>0)fields.Add(Integer(5,width));
        if(height>0){fields.Add(Integer(6,height));if(height>=width)fields.Add(Integer(2,1));}
        if(density>0)fields.Add(Integer(8,density));
        if(phoneIme)fields.Add(Integer(12,1));
        return Frame(AppCommand,fields.ToArray());
    }
    private static Field[] Id(XiaomiMirrorConfiguration config)
    {
        var fields=new List<Field>();
        if(config.Session!=0)fields.Add(Integer(1,config.Session));
        if(config.Screen!=0)fields.Add(Integer(2,config.Screen));
        return fields.ToArray();
    }
    internal static byte[] Close(XiaomiMirrorConfiguration config)=>Frame(ScreenCommand,config.Screen==0?Id(config):[..Id(config),Integer(3,5)]);
    internal static byte[] Acknowledge(XiaomiMirrorConfiguration config)=>Frame(Screen,[..Id(config),Integer(4,1)]);
    internal static byte[] SyncFocus(XiaomiMirrorConfiguration config)=>Frame(AudioFocus,[..Id(config),Integer(11,1)]);
    internal static byte[] Resize(XiaomiMirrorConfiguration config,int width,int height,int density)
    {
        if(config.Package==null||config.Screen==0||width is <240 or >3840||height is <240 or >3840||density is <0 or >960)
            throw new FormatException(I18n.Diagnostic("Check app resolution or pixel density.", "c92e3ee3e44a"));
        var fields=new List<Field>{Integer(1,2),Integer(3,1),Text(4,config.Package),Integer(5,width),Integer(6,height),Integer(7,config.Screen)};
        if(height>=width)fields.Add(Integer(2,1));
        if(density>0)fields.Add(Integer(8,density));
        return Frame(AppCommand,fields.ToArray());
    }
    internal static XiaomiMirrorConfiguration? Update(XiaomiMirrorConfiguration current,byte[] body,string? requested)
    {
        var value=Read(body);
        if(value.Number(4,false)!=0)return null;
        long id=value.Number(2,false),kind=value.Number(3,false),mediaPort=value.Number(5,false);
        string package=value.String(11,false);
        if(id<0||id>uint.MaxValue||kind is <0 or >255||mediaPort is <0 or >65535)throw new IOException(I18n.Diagnostic("Invalid Xiaomi screen identifier.", "f6994e114b3a"));
        if(requested==null&&id!=0)return null;
        if(requested!=null)
        {
            if(current.Screen!=0&&id!=current.Screen)return null;
            if(current.Screen==0&&!((kind==0&&id!=0&&mediaPort>0&&package==requested)||
                (kind is 3 or 7&&(package.Length==0||package==requested))))return null;
        }
        if(kind==7)throw new IOException(I18n.Diagnostic("The Xiaomi device has reached its screen sharing limit.", "817fef70b6ab"));
        long session=value.Number(1,false);
        if(current.Session!=0&&session!=0&&current.Session!=session)
            throw new IOException(I18n.Diagnostic("The active Xiaomi screen session has been changed.", "7a6ea5f7cec7"));
        int Dim(int field,int fallback)
        {
            long dimension=value.Number(field,false);
            if(dimension is <0 or >16384)throw new IOException(I18n.Diagnostic("Invalid Xiaomi screen dimension.", "c49ed68fb571"));
            return dimension==0?fallback:(int)dimension;
        }
        return current with{Screen=(uint)id,Session=session==0?current.Session:session,Kind=(int)kind,
            Port=mediaPort==0?current.Port:(int)mediaPort,Width=Dim(6,current.Width),Height=Dim(7,current.Height),
            RealWidth=Dim(23,current.RealWidth),RealHeight=Dim(24,current.RealHeight),Package=requested,
            AppName=value.Has(15)?TvLibrary.Title(value.String(15),100):current.AppName,
            Landscape=value.Has(14)?value.Number(14)!=0:current.Landscape,
            SupportsVolume=value.Has(21)?value.Number(21)!=0:current.SupportsVolume,
            Volume=value.Has(20)?(int)Math.Clamp(value.Number(20),0,10000):current.Volume};
    }
    internal static XiaomiMirrorConfiguration? Focus(XiaomiMirrorConfiguration current,byte[] body)
    {
        var value=Read(body);
        if(value.Number(11,false)!=0||value.Number(10,false)!=0||
            value.Has(2)&&value.Number(2)!=current.Screen||value.Has(1)&&value.Number(1)!=current.Session)return null;
        return current with{AudioMuted=value.Number(3,false)!=0};
    }
    internal static byte[] Pointer(XiaomiMirrorConfiguration config,int action,int x,int y,int state,int wheel)
    {
        int width=config.RealWidth>0?config.RealWidth:config.Width,height=config.RealHeight>0?config.RealHeight:config.Height;
        if(width<=0||height<=0||x is <0 or >10000||y is <0 or >10000||action is <0 or >9||
            state is <0 or >3||wheel is <-1200 or >1200)throw new FormatException(I18n.Diagnostic("Check Xiaomi pointer coordinates.", "664c40865bdc"));
        return Frame(Mouse,[..Id(config),Integer(3,action),Integer(4,state),Integer(5,(long)x*(width-1)/10000),
            Integer(6,(long)y*(height-1)/10000),Integer(7,wheel)]);
    }
    internal static byte[] Key(XiaomiMirrorConfiguration config,int code,int metadata,bool down)
    {
        if(code is <1 or >288||metadata is <0 or >0xffffff)throw new FormatException(I18n.Diagnostic("Check Android key code and modifiers.", "293040066be9"));
        return Frame(Input,[..Id(config),Data(3,Write(Integer(1,code),Integer(2,metadata),Integer(3,down?1:0))),Integer(5,1)]);
    }
    internal static byte[] CommitText(XiaomiMirrorConfiguration config,string text)
    {
        if(string.IsNullOrEmpty(text)||System.Text.Encoding.UTF8.GetByteCount(text)>8192||text.Contains('\0'))
            throw new FormatException(I18n.Diagnostic("Xiaomi text input is too long or empty.", "648f7b82c2d6"));
        return Frame(Input,[..Id(config),Text(4,text)]);
    }
}
