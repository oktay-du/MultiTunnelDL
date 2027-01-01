using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace MultiTunnelDL.Core;

public sealed record MiracastInputStatus(string State="off",int Port=0,bool GenericPointer=false,bool MultiTouch=false,
    bool HidKeyboard=false,bool HidMouse=false,int Width=0,int Height=0,long Sent=0,string? Issue=null,
    bool HidTouch=false,bool HidMultiTouch=false,bool HidJoystick=false,bool HidRemote=false,int MaximumContacts=1);
public sealed record MiracastInputPoint(int Id,int X,int Y,int Pressure=512);
public sealed record MiracastGamepad(int Buttons=0,int LeftX=0,int LeftY=0,int RightX=0,int RightY=0,
    int LeftTrigger=0,int RightTrigger=0,int Hat=-1);
// Coordinates are in 0..10000 logical units. Keyboard codes are USB HID
// usage IDs, not operating-system virtual key codes.
public sealed record MiracastInputRequest(string Id,string Action,int X=0,int Y=0,int Dx=0,int Dy=0,int Button=1,
    int Key=0,int Modifiers=0,int Wheel=0,MiracastInputPoint[]? Points=null,bool Confirm=false,
    MiracastGamepad? Gamepad=null,int ConsumerUsage=0);

internal static class MiracastUibcWire
{
    internal const string Capability="input_category_list=GENERIC, HIDC;generic_cap_list=Mouse, SingleTouch, MultiTouch;hidc_cap_list=Keyboard/USB, Mouse/USB, SingleTouch/USB, MultiTouch/USB, Joystick/USB, RemoteControl/USB;port=none";
    internal sealed record Offer(int Port,bool Pointer,bool MultiTouch,bool Keyboard,bool Mouse,bool Touch=false,
        bool HidMulti=false,bool Joystick=false,bool Remote=false)
    {
        internal bool UseHidTouch=>HidMulti||Touch&&!Pointer;
        internal int ContactLimit=>UseHidTouch?(HidMulti?5:1):MultiTouch?10:1;
        internal bool Any=>Pointer||Keyboard||Mouse||Touch||HidMulti||Joystick||Remote;
    }
    internal static Offer Parse(string value)
    {
        if(value.Equals("none",StringComparison.OrdinalIgnoreCase))return new(0,false,false,false,false);
        if(value.Length>1024)throw new FormatException(I18n.Diagnostic("The Miracast feedback parameters are too large.", "22f4100aa7eb"));
        var fields=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(string field in value.Split(';',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries))
        {
            string[] pair=field.Split('=',2,StringSplitOptions.TrimEntries);
            if(pair.Length!=2||!fields.TryAdd(pair[0],pair[1]))throw new FormatException(I18n.Diagnostic("Invalid Miracast feedback parameters.", "ed226a52468e"));
        }
        bool Has(string field,string type)=>fields.GetValueOrDefault(field,"").Split(',',StringSplitOptions.TrimEntries)
            .Contains(type,StringComparer.OrdinalIgnoreCase);
        if(!int.TryParse(fields.GetValueOrDefault("port"),NumberStyles.None,CultureInfo.InvariantCulture,out int port)||port is <1 or >65535)
            return new(0,false,false,false,false);
        bool generic=Has("input_category_list","GENERIC"),hid=Has("input_category_list","HIDC");
        bool multi=generic&&Has("generic_cap_list","MultiTouch");
        return new(port,generic&&(multi||Has("generic_cap_list","SingleTouch")||Has("generic_cap_list","Mouse")),multi,
            hid&&Has("hidc_cap_list","Keyboard/USB"),hid&&Has("hidc_cap_list","Mouse/USB"),
            hid&&Has("hidc_cap_list","SingleTouch/USB"),hid&&Has("hidc_cap_list","MultiTouch/USB"),
            hid&&Has("hidc_cap_list","Joystick/USB"),hid&&Has("hidc_cap_list","RemoteControl/USB"));
    }
    internal static (int Width,int Height) Resolution(string selection)
    {
        string[] fields=selection.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(fields.Length!=13||!uint.TryParse(fields[4],NumberStyles.HexNumber,CultureInfo.InvariantCulture,out uint modes)||modes==0)
            return default;
        (int Width,int Height)[] cea=[(640,480),(720,480),(720,480),(720,576),(720,576),
            (1280,720),(1280,720),(1920,1080),(1920,1080),(1920,1080),(1280,720),(1280,720),
            (1920,1080),(1920,1080),(1920,1080),(1280,720),(1920,1080)];
        (int Width,int Height) size=default;
        for(int i=0;i<cea.Length;i++)
        {
            if((modes&(1u<<i))==0)continue;
            if(size.Width!=0&&size!=cea[i])return default;
            size=cea[i];
        }
        return size;
    }
    internal static byte[] Generic(byte type,ReadOnlySpan<byte> data)
    {
        byte[] body=new byte[(3+data.Length+1)&~1];
        body[0]=type;BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(1),checked((ushort)data.Length));data.CopyTo(body.AsSpan(3));
        return body;
    }
    internal static byte[] Pointer(byte type,IReadOnlyList<MiracastInputPoint> points,int width,int height)
    {
        if(points.Count is <1 or >10||points.Any(point=>point==null)||points.Select(point=>point.Id).Distinct().Count()!=points.Count||width<=0||height<=0)
            throw new FormatException(I18n.Diagnostic("Invalid touch or Miracast image size.", "21bc6f59d902"));
        byte[] data=new byte[1+points.Count*5];data[0]=(byte)points.Count;
        for(int i=0;i<points.Count;i++)
        {
            var point=points[i];
            if(point.Id is <0 or >255||point.X is <0 or >10000||point.Y is <0 or >10000)
                throw new FormatException(I18n.Diagnostic("Invalid Miracast pointer coordinate.", "909c2957994e"));
            int offset=1+i*5;data[offset]=(byte)point.Id;
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset+1),checked((ushort)(point.X*(long)(width-1)/10000)));
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset+3),checked((ushort)(point.Y*(long)(height-1)/10000)));
        }
        return Generic(type,data);
    }
    internal static byte[] Scroll(int notches,bool horizontal)
    {
        if(notches is <-127 or >127||notches==0)throw new FormatException(I18n.Diagnostic("Invalid Miracast wheel step.", "1a7e4d57ce84"));
        Span<byte> data=stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(data,(ushort)(0x4000|(notches>0?0x2000:0)|Math.Abs(notches)));
        return Generic(horizontal?(byte)7:(byte)6,data);
    }
    internal static byte[] Hid(byte type,bool descriptor,ReadOnlySpan<byte> value)
    {
        byte[] body=new byte[(5+value.Length+1)&~1];body[0]=1;body[1]=type;body[2]=descriptor?(byte)1:(byte)0;
        BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(3),checked((ushort)value.Length));value.CopyTo(body.AsSpan(5));
        return body;
    }
    // USB boot keyboard, and a standard relative three-button mouse with a
    // vertical wheel. The exact descriptors travel before any reports.
    internal static readonly byte[] KeyboardDescriptor=[
        0x05,0x01,0x09,0x06,0xA1,0x01,0x05,0x07,0x19,0xE0,0x29,0xE7,
        0x15,0x00,0x25,0x01,0x75,0x01,0x95,0x08,0x81,0x02,0x95,0x01,
        0x75,0x08,0x81,0x03,0x95,0x06,0x75,0x08,0x15,0x00,0x25,0x73,
        0x05,0x07,0x19,0x00,0x29,0x73,0x81,0x00,0xC0];
    internal static readonly byte[] MouseDescriptor=[
        0x05,0x01,0x09,0x02,0xA1,0x01,0x09,0x01,0xA1,0x00,
        0x05,0x09,0x19,0x01,0x29,0x03,0x15,0x00,0x25,0x01,0x95,0x03,0x75,0x01,0x81,0x02,
        0x95,0x01,0x75,0x05,0x81,0x03,0x05,0x01,0x09,0x30,0x09,0x31,0x09,0x38,
        0x15,0x81,0x25,0x7F,0x75,0x08,0x95,0x03,0x81,0x06,0xC0,0xC0];
    internal static byte[] TouchDescriptor(int contacts)
    {
        if(contacts is not (1 or 5))throw new ArgumentOutOfRangeException(nameof(contacts));
        var descriptor=new List<byte>{0x05,0x0D,0x09,0x04,0xA1,0x01,0x85,0x01};
        for(int contact=0;contact<contacts;contact++)
        {
            descriptor.AddRange([
                0x05,0x0D,0x09,0x22,0xA1,0x02,0x09,0x42,0x09,0x32,0x15,0x00,0x25,0x01,
                0x75,0x01,0x95,0x02,0x81,0x02,0x95,0x06,0x81,0x03,
                0x09,0x51,0x15,0x00,0x26,0xFF,0x00,0x75,0x08,0x95,0x01,0x81,0x02,
                0x05,0x01,0x09,0x30,0x09,0x31,0x15,0x00,0x26,0xFF,0x7F,0x75,0x10,0x95,0x02,0x81,0x02,
                0x05,0x0D,0x09,0x30,0x15,0x00,0x26,0xFF,0x03,0x75,0x10,0x95,0x01,0x81,0x02,0xC0]);
        }
        descriptor.AddRange([0x05,0x0D,0x09,0x54,0x15,0x00,0x25,(byte)contacts,0x75,0x08,0x95,0x01,0x81,0x02,
            0x85,0x02,0x09,0x55,0x15,(byte)contacts,0x25,(byte)contacts,0x75,0x08,0x95,0x01,0xB1,0x02,0xC0]);
        return descriptor.ToArray();
    }
    internal static byte[] TouchReport(MiracastInputPoint[] active,MiracastInputPoint[] released,int maximum)
    {
        var contacts=active.Select(point=>(Point:point,Active:true)).Concat(released.Select(point=>(Point:point,Active:false))).ToArray();
        if(maximum is not (1 or 5)||contacts.Length>maximum||
            contacts.Select(contact=>contact.Point.Id).Distinct().Count()!=contacts.Length||
            contacts.Any(contact=>contact.Point.Id is <0 or >255||contact.Point.X is <0 or >10000||
                contact.Point.Y is <0 or >10000||contact.Point.Pressure is <0 or >1023))
            throw new FormatException(I18n.Diagnostic("Invalid HID contact point.", "3cc4c7a5bcaf"));
        byte[] report=new byte[2+maximum*8];report[0]=1;report[^1]=(byte)contacts.Length;
        for(int index=0;index<contacts.Length;index++)
        {
            var contact=contacts[index];int offset=1+index*8;report[offset]=contact.Active?(byte)3:(byte)0;
            report[offset+1]=(byte)contact.Point.Id;
            BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(offset+2),(ushort)(contact.Point.X*32767L/10000));
            BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(offset+4),(ushort)(contact.Point.Y*32767L/10000));
            BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(offset+6),(ushort)(contact.Active?contact.Point.Pressure:0));
        }
        return report;
    }
    internal static readonly byte[] JoystickDescriptor=[
        0x05,0x01,0x09,0x04,0xA1,0x01,
        0x05,0x09,0x19,0x01,0x29,0x10,0x15,0x00,0x25,0x01,0x75,0x01,0x95,0x10,0x81,0x02,
        0x05,0x01,0x09,0x30,0x09,0x31,0x09,0x33,0x09,0x34,0x16,0x00,0x80,0x26,0xFF,0x7F,0x75,0x10,0x95,0x04,0x81,0x02,
        0x09,0x32,0x09,0x35,0x15,0x00,0x26,0xFF,0x00,0x75,0x08,0x95,0x02,0x81,0x02,
        0x09,0x39,0x15,0x00,0x25,0x07,0x35,0x00,0x46,0x3B,0x01,0x65,0x14,0x75,0x04,0x95,0x01,0x81,0x42,
        0x65,0x00,0x75,0x04,0x95,0x01,0x81,0x03,0xC0];
    internal static byte[] JoystickReport(MiracastGamepad value)
    {
        if(value.Buttons is <0 or >65535||value.LeftX is <short.MinValue or >short.MaxValue||value.LeftY is <short.MinValue or >short.MaxValue||
            value.RightX is <short.MinValue or >short.MaxValue||value.RightY is <short.MinValue or >short.MaxValue||
            value.LeftTrigger is <0 or >255||value.RightTrigger is <0 or >255||value.Hat is <-1 or >7)
            throw new FormatException(I18n.Diagnostic("Invalid HID controller state.", "b2b7e6e56cc3"));
        byte[] report=new byte[13];
        BinaryPrimitives.WriteUInt16LittleEndian(report,(ushort)value.Buttons);
        BinaryPrimitives.WriteInt16LittleEndian(report.AsSpan(2),(short)value.LeftX);
        BinaryPrimitives.WriteInt16LittleEndian(report.AsSpan(4),(short)value.LeftY);
        BinaryPrimitives.WriteInt16LittleEndian(report.AsSpan(6),(short)value.RightX);
        BinaryPrimitives.WriteInt16LittleEndian(report.AsSpan(8),(short)value.RightY);
        report[10]=(byte)value.LeftTrigger;report[11]=(byte)value.RightTrigger;report[12]=(byte)(value.Hat<0?8:value.Hat);
        return report;
    }
    internal static readonly byte[] RemoteDescriptor=[
        0x05,0x0C,0x09,0x01,0xA1,0x01,0x15,0x00,0x26,0xFF,0x03,0x19,0x00,0x2A,0xFF,0x03,0x75,0x10,0x95,0x01,0x81,0x00,0xC0];
    internal static byte[] RemoteReport(int usage)
    {
        if(usage is <0 or >1023)throw new FormatException(I18n.Diagnostic("Invalid HID media button.", "caf3504e83a4"));
        byte[] report=new byte[2];BinaryPrimitives.WriteUInt16LittleEndian(report,(ushort)usage);return report;
    }
    internal static byte[] Frame(byte category,byte[] body,Func<byte[],byte[]>? protect)
    {
        if(protect!=null)body=protect(body);
        byte[] result=new byte[4+body.Length];result[1]=category;
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(2),checked((ushort)result.Length));body.CopyTo(result,4);
        return result;
    }
}

internal sealed class MiracastUibc(LocalLink link,IPAddress source,Func<bool> allowed,Func<byte[],byte[]>? protect):IDisposable
{
    private readonly SemaphoreSlim send=new(1,1);
    private readonly object gate=new();
    private MiracastUibcWire.Offer? offer;
    private MiracastInputStatus status=new("waiting");
    private NetworkStream? stream;
    private bool enabled,disposed,failed;
    private int buttons,modifiers;
    private readonly HashSet<byte> keys=[];
    private MiracastInputPoint[] contacts=[];
    private MiracastGamepad joystick=new();
    internal MiracastInputStatus Status{get{lock(gate)return status;}}
    private void State(string state,string? issue=null){lock(gate)status=status with{State=state,Issue=issue};}
    internal async Task Negotiate(Dictionary<string,string> parameters,CancellationToken token)
    {
        await send.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if(disposed||failed)return;
            if(parameters.TryGetValue("wfd_video_formats",out var video))
            {
                var size=MiracastUibcWire.Resolution(video);
                if(contacts.Length>0&&size!=(Status.Width,Status.Height))await Release(token).ConfigureAwait(false);
                lock(gate)status=status with{Width=size.Width,Height=size.Height};
            }
            if(parameters.TryGetValue("wfd_uibc_capability",out var capability))
            {
                var selected=MiracastUibcWire.Parse(capability);
                if(stream!=null&&offer!=selected)
                {
                    await Release(token).ConfigureAwait(false);
                    // Capability changes on an established UIBC TCP
                    // connection require compatible descriptors and one port.
                    if(offer==null||selected.Port!=offer.Port||selected.Keyboard!=offer.Keyboard||selected.Mouse!=offer.Mouse||
                        selected.Touch!=offer.Touch||selected.HidMulti!=offer.HidMulti||selected.Joystick!=offer.Joystick||selected.Remote!=offer.Remote)
                        throw new IOException(I18n.Diagnostic("The source has changed the agreed Miracast return.", "cb65270d4e28"));
                }
                offer=selected;
                lock(gate)status=status with{Port=selected.Port,GenericPointer=selected.Pointer,MultiTouch=selected.ContactLimit>1,
                    HidKeyboard=selected.Keyboard,HidMouse=selected.Mouse,HidTouch=selected.UseHidTouch,HidMultiTouch=selected.HidMulti,
                    HidJoystick=selected.Joystick,HidRemote=selected.Remote,MaximumContacts=selected.ContactLimit};
            }
            if(parameters.TryGetValue("wfd_uibc_setting",out var setting))
            {
                if(setting.Equals("disable",StringComparison.OrdinalIgnoreCase))
                {
                    await Release(token).ConfigureAwait(false);enabled=false;State("disabled");return;
                }
                if(!setting.Equals("enable",StringComparison.OrdinalIgnoreCase))throw new FormatException("Invalid Miracast UIBC state.");
                enabled=true;
            }
            if(!enabled)return;
            if(offer is not {Port:>0} current||!current.Any){State("unsupported");return;}
            if(!allowed()){State("disabled");return;}
            if(stream==null)
            {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(3));
                stream=await link.Connect(source,current.Port,timeout.Token).ConfigureAwait(false);
                if(current.Keyboard)await Packet(1,MiracastUibcWire.Hid(0,true,MiracastUibcWire.KeyboardDescriptor),timeout.Token).ConfigureAwait(false);
                if(current.Mouse)await Packet(1,MiracastUibcWire.Hid(1,true,MiracastUibcWire.MouseDescriptor),timeout.Token).ConfigureAwait(false);
                if(current.Touch)await Packet(1,MiracastUibcWire.Hid(2,true,MiracastUibcWire.TouchDescriptor(1)),timeout.Token).ConfigureAwait(false);
                if(current.HidMulti)await Packet(1,MiracastUibcWire.Hid(3,true,MiracastUibcWire.TouchDescriptor(5)),timeout.Token).ConfigureAwait(false);
                if(current.Joystick)await Packet(1,MiracastUibcWire.Hid(4,true,MiracastUibcWire.JoystickDescriptor),timeout.Token).ConfigureAwait(false);
                if(current.Remote)await Packet(1,MiracastUibcWire.Hid(7,true,MiracastUibcWire.RemoteDescriptor),timeout.Token).ConfigureAwait(false);
            }
            State("ready");
        }
        catch(Exception error)when(error is IOException or FormatException or SocketException or OperationCanceledException)
        {if(token.IsCancellationRequested)throw;Fail(error);}
        finally{send.Release();}
    }
    private void Fail(Exception error)
    {
        failed=true;enabled=false;stream?.Dispose();stream=null;contacts=[];buttons=modifiers=0;keys.Clear();joystick=new();
        State("failed",TvLibrary.Title(error.Message,160));
    }
    private async Task Packet(byte category,byte[] body,CancellationToken token)
    {
        if(!allowed()||!link.Available()||stream==null)throw new IOException(I18n.Diagnostic("Miracast feedback has been terminated.", "0d424f113491"));
        byte[] bytes=MiracastUibcWire.Frame(category,body,protect);
        await stream.WriteAsync(bytes,token).ConfigureAwait(false);
        lock(gate)status=status with{Sent=status.Sent+1};
    }
    private Task Keyboard(CancellationToken token)
    {
        byte[] report=new byte[8];report[0]=(byte)modifiers;keys.CopyTo(report,2);
        return Packet(1,MiracastUibcWire.Hid(0,false,report),token);
    }
    private Task Mouse(int dx,int dy,int wheel,CancellationToken token)
    {
        if(dx is <-127 or >127||dy is <-127 or >127||wheel is <-127 or >127)
            throw new FormatException(I18n.Diagnostic("Relative Miracast movement is too big.", "2377b0660a26"));
        return Packet(1,MiracastUibcWire.Hid(1,false,[(byte)buttons,unchecked((byte)dx),unchecked((byte)dy),unchecked((byte)wheel)]),token);
    }
    private async Task Release(CancellationToken token)
    {
        if(stream!=null&&allowed()&&link.Available())
        {
            if(contacts.Length>0&&offer?.UseHidTouch==true)
                await Packet(1,MiracastUibcWire.Hid(offer.HidMulti?(byte)3:(byte)2,false,
                    MiracastUibcWire.TouchReport([],contacts,offer.ContactLimit)),token).ConfigureAwait(false);
            else if(contacts.Length>0&&Status.Width>0)
                await Packet(0,MiracastUibcWire.Pointer(1,contacts,Status.Width,Status.Height),token).ConfigureAwait(false);
            if(buttons!=0){buttons=0;await Mouse(0,0,0,token).ConfigureAwait(false);}
            if(keys.Count!=0||modifiers!=0){keys.Clear();modifiers=0;await Keyboard(token).ConfigureAwait(false);}
            if(joystick!=new MiracastGamepad()&&offer?.Joystick==true)
                await Packet(1,MiracastUibcWire.Hid(4,false,MiracastUibcWire.JoystickReport(new())),token).ConfigureAwait(false);
        }
        contacts=[];buttons=modifiers=0;keys.Clear();joystick=new();
    }
    internal async Task<bool> Input(MiracastInputRequest request,CancellationToken token)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(2));
        await send.WaitAsync(timeout.Token).ConfigureAwait(false);
        try
        {
            if(disposed||failed||!enabled||stream==null||offer==null||!allowed())return false;
            var current=offer;
            switch(request.Action)
            {
                case "release":await Release(timeout.Token).ConfigureAwait(false);break;
                case "pointer-down":case "pointer-move":case "pointer-up":
                {
                    if(!current.UseHidTouch&&(!current.Pointer||Status.Width==0))throw new FormatException(I18n.Diagnostic("The source did not agree on a clear pointer resolution.", "2bf840e80ffd"));
                    var points=request.Points??[new(0,request.X,request.Y)];
                    if(points.Length is 0||points.Length>current.ContactLimit||points.Any(point=>point==null)||
                        points.Select(point=>point.Id).Distinct().Count()!=points.Length)
                        throw new FormatException(I18n.Diagnostic("The source does not support these touch points.", "eaf3914be038"));
                    byte type=request.Action=="pointer-down"?(byte)0:request.Action=="pointer-up"?(byte)1:(byte)2;
                    if(type==0&&contacts.Select(contact=>contact.Id).Concat(points.Select(point=>point.Id)).Distinct().Count()>current.ContactLimit)
                        throw new FormatException(I18n.Diagnostic("Too many simultaneous Miracast touch points.", "6ac1d98b2645"));
                    var next=type==1?contacts.Where(point=>!points.Any(released=>released.Id==point.Id)).ToArray():
                        type==0?contacts.Where(point=>!points.Any(nextPoint=>nextPoint.Id==point.Id)).Concat(points).ToArray():
                        contacts.Select(point=>points.FirstOrDefault(nextPoint=>nextPoint.Id==point.Id)??point).ToArray();
                    if(current.UseHidTouch)
                    {
                        var released=type==1?points.Where(point=>contacts.Any(old=>old.Id==point.Id)).ToArray():[];
                        if(type!=0&&contacts.Length==0)return true;
                        byte[] report=MiracastUibcWire.TouchReport(next,released,current.ContactLimit);
                        await Packet(1,MiracastUibcWire.Hid(current.HidMulti?(byte)3:(byte)2,false,report),timeout.Token).ConfigureAwait(false);
                    }
                    else await Packet(0,MiracastUibcWire.Pointer(type,points,Status.Width,Status.Height),timeout.Token).ConfigureAwait(false);
                    contacts=next;
                    break;
                }
                case "relative" when current.Mouse:await Mouse(request.Dx,request.Dy,0,timeout.Token).ConfigureAwait(false);break;
                case "button-down":case "button-up":
                {
                    if(!current.Mouse||request.Button is <1 or >3)throw new FormatException(I18n.Diagnostic("The source does not support this mouse action.", "6de5c13fed95"));
                    int mask=1<<(request.Button-1);
                    buttons=request.Action=="button-down"?buttons|mask:buttons&~mask;
                    await Mouse(0,0,0,timeout.Token).ConfigureAwait(false);break;
                }
                case "wheel":case "wheel-horizontal":
                    if(request.Action=="wheel"&&current.Mouse)await Mouse(0,0,request.Wheel,timeout.Token).ConfigureAwait(false);
                    else if(current.Pointer)await Packet(0,MiracastUibcWire.Scroll(request.Wheel,request.Action=="wheel-horizontal"),timeout.Token).ConfigureAwait(false);
                    else throw new FormatException(I18n.Diagnostic("The source does not support this mouse wheel.", "879393c006eb"));
                    break;
                case "key":case "key-down":case "key-up":
                {
                    if(!current.Keyboard||request.Key is <0 or >0x73||request.Key is >0 and <4||request.Modifiers is <0 or >255)
                        throw new FormatException(I18n.Diagnostic("The source does not support this HID keyboard input.", "8fbcbf1bdff6"));
                    byte key=(byte)request.Key;modifiers=request.Modifiers;
                    if(request.Action=="key-up"){keys.Remove(key);await Keyboard(timeout.Token).ConfigureAwait(false);break;}
                    if(key!=0&&!keys.Contains(key)&&keys.Count>=6)throw new FormatException("Maximum of six simultaneous HID buttons.");
                    if(key!=0)keys.Add(key);
                    await Keyboard(timeout.Token).ConfigureAwait(false);
                    if(request.Action=="key")
                    {
                        keys.Remove(key);modifiers=0;await Keyboard(timeout.Token).ConfigureAwait(false);
                    }
                    break;
                }
                case "gamepad":
                    if(!current.Joystick||request.Gamepad==null)throw new FormatException(I18n.Diagnostic("The source does not support a HID controller.", "858cdc99b3b1"));
                    byte[] controller=MiracastUibcWire.JoystickReport(request.Gamepad);
                    await Packet(1,MiracastUibcWire.Hid(4,false,controller),timeout.Token).ConfigureAwait(false);
                    joystick=request.Gamepad;
                    break;
                case "remote":
                    if(!current.Remote||request.ConsumerUsage==0)throw new FormatException(I18n.Diagnostic("The source does not support this media button.", "9bf171830010"));
                    await Packet(1,MiracastUibcWire.Hid(7,false,MiracastUibcWire.RemoteReport(request.ConsumerUsage)),timeout.Token).ConfigureAwait(false);
                    await Packet(1,MiracastUibcWire.Hid(7,false,MiracastUibcWire.RemoteReport(0)),timeout.Token).ConfigureAwait(false);
                    break;
                default:throw new FormatException(I18n.Diagnostic("Unknown or unagreed Miracast input.", "6b12acc6eff0"));
            }
            return true;
        }
        catch(Exception error)when(error is IOException or SocketException or OperationCanceledException)
        {Fail(error);if(token.IsCancellationRequested)throw;return false;}
        finally{send.Release();}
    }
    internal async Task Close()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        try
        {
            await send.WaitAsync(timeout.Token).ConfigureAwait(false);
            try{await Release(timeout.Token).ConfigureAwait(false);}
            finally{send.Release();}
        }
        catch(Exception error)when(error is IOException or SocketException or OperationCanceledException){}
        finally{Dispose();}
    }
    public void Dispose()
    {
        disposed=true;stream?.Dispose();stream=null;
        if(!failed)State("closed");
    }
}
