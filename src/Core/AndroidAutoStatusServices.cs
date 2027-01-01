using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record AndroidAutoMediaInfo(string State="waiting",string? Source=null,string? Title=null,string? Artist=null,string? Album=null,
    long? PositionSeconds=null,bool Shuffle=false,bool Repeat=false,bool RepeatOne=false,string? CoverHash=null,int CoverBytes=0,
    DateTimeOffset? Updated=null);
public sealed record AndroidAutoLaneDirection(int Shape,bool Recommended);
public sealed record AndroidAutoLane(AndroidAutoLaneDirection[] Directions);
public sealed record AndroidAutoTurn(int? Maneuver,string? Instruction,string[] Roads,AndroidAutoLane[] Lanes,int? ExitNumber=null,int? Angle=null,
    int? LegacySide=null,int? LegacyEvent=null);
public sealed record AndroidAutoDistance(long? Meters,string? Display,int Unit=0,long? Seconds=null);
public sealed record AndroidAutoDestination(string? Address,AndroidAutoDistance? Distance=null,string? Eta=null,int? Chargers=null,int? Available=null,int? PowerKw=null);
public sealed record AndroidAutoNavigationInfo(string State="waiting",AndroidAutoTurn[]? Turns=null,string? Road=null,
    AndroidAutoDistance? NextDistance=null,AndroidAutoDestination[]? Destinations=null,DateTimeOffset? Updated=null);
public sealed record AndroidAutoPhoneCall(string State,long Seconds);
public sealed record AndroidAutoPhoneInfo(AndroidAutoPhoneCall[]? Calls=null,int? SignalStrength=null,DateTimeOffset? Updated=null);
public sealed record AndroidAutoArtworkRequest(string Id,string Hash,bool Confirm=false);
public sealed record AndroidAutoArtwork(string Hash,string Mime,int Width,int Height,int Bytes,string? Data);

internal sealed partial class AndroidAutoSession
{
    private const int NavigationChannel=8,MediaInfoChannel=9,PhoneInfoChannel=10;
    private byte[]? mediaCover;
    private string? coverMime;
    private int coverWidth,coverHeight;
    private bool OptionalChannel(int channel)=>channel switch
    {
        NavigationChannel=>request.NavigationStatus,MediaInfoChannel=>request.MediaStatus,PhoneInfoChannel=>request.PhoneStatus,_=>false
    };
    private static string? StatusText(NearbyWire message,int number,int maximum=180)
    {
        string value=TvLibrary.Title(message.String(number,false),maximum);
        return value.Length==0?null:value;
    }
    private static long? StatusNumber(NearbyWire message,int number,long min,long max)=>
        message.Has(number)&&message.Number(number) is long value&&value>=min&&value<=max?value:null;
    private static int? StatusInteger(NearbyWire message,int number,int min,int max)=>(int?)StatusNumber(message,number,min,max);
    private static string? RepeatedText(byte[] data)
    {
        string value=TvLibrary.Title(new UTF8Encoding(false,true).GetString(data),180);
        return value.Length==0?null:value;
    }
    private static (string Mime,int Width,int Height)? CoverFormat(byte[] data)
    {
        if(data.Length is <24 or >512*1024)return null;
        int width=0,height=0;string mime;
        if(data.AsSpan().StartsWith(new byte[]{137,80,78,71,13,10,26,10})&&data.AsSpan(12,4).SequenceEqual("IHDR"u8))
        {
            mime="image/png";uint w=BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16)),h=BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(20));
            if(w>4096||h>4096)return null;width=(int)w;height=(int)h;
        }
        else if(data[0]==0xff&&data[1]==0xd8)
        {
            mime="image/jpeg";int offset=2;
            while(offset+4<=data.Length)
            {
                if(data[offset++]!=0xff)return null;
                while(offset<data.Length&&data[offset]==0xff)offset++;
                if(offset>=data.Length)return null;
                int marker=data[offset++];
                if(marker is 0xda or 0xd9)break;
                if(marker is 1 or >=0xd0 and <=0xd7)continue;
                if(offset+2>data.Length)return null;
                int length=BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset));
                if(length<2||offset+length>data.Length)return null;
                if(marker is >=0xc0 and <=0xc3 or >=0xc5 and <=0xc7 or >=0xc9 and <=0xcb or >=0xcd and <=0xcf)
                {
                    if(length<7)return null;
                    height=BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset+3));
                    width=BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset+5));break;
                }
                offset+=length;
            }
        }
        else return null;
        return width is >0 and <=4096&&height is >0 and <=4096&&(long)width*height<=16000000?(mime,width,height):null;
    }
    private void ClearMediaInfo()
    {
        lock(gate){mediaCover=null;coverMime=null;coverWidth=coverHeight=0;status=status with{MediaInfo=null};}
    }
    internal AndroidAutoArtwork ReadArtwork(string hash)
    {
        if(!allowed())throw new IOException(I18n.Diagnostic("Android Auto Device Sharing is over.", "b25db263345e"));
        lock(gate)
        {
            if(mediaCover==null||coverMime==null||status.MediaInfo?.CoverHash!=hash||status.State is "ended" or "failed")
                throw new IOException(I18n.Diagnostic("The specified Android auto cover has been changed.", "5a22d7ec02cf"));
            return new(hash,coverMime,coverWidth,coverHeight,mediaCover.Length,Convert.ToBase64String(mediaCover));
        }
    }
    private void MediaStatus(ushort code,NearbyWire data)
    {
        var now=DateTimeOffset.UtcNow;
        lock(gate)
        {
            var current=status.MediaInfo??new();
            if(code==0x8001)
            {
                long state=data.Number(1,false);
                string? app=StatusText(data,2);
                if(app!=null&&current.Source!=null&&app!=current.Source)
                {mediaCover=null;coverMime=null;coverWidth=coverHeight=0;current=new(Source:app);}
                current=current with{State=state switch{1=>"stopped",2=>"playing",3=>"paused",4=>"error",_=>"unknown"},
                    Source=app??current.Source,PositionSeconds=StatusNumber(data,3,0,604800),
                    Shuffle=data.Number(4,false)==1,Repeat=data.Number(5,false)==1,RepeatOne=data.Number(6,false)==1,Updated=now};
            }
            else if(code==0x8003)
            {
                byte[] image=data.Bytes(4,false);
                var format=CoverFormat(image);
                mediaCover=format.HasValue?image:null;coverMime=format?.Mime;coverWidth=format?.Width??0;coverHeight=format?.Height??0;
                current=current with{Title=StatusText(data,1),Artist=StatusText(data,2),Album=StatusText(data,3),
                    CoverHash=mediaCover==null?null:Convert.ToHexStringLower(SHA256.HashData(mediaCover)),CoverBytes=mediaCover?.Length??0,Updated=now};
            }
            else return;
            status=status with{MediaInfo=current};
        }
    }
    private static AndroidAutoTurn NavigationStep(NearbyWire step,bool modern)
    {
        var maneuver=step.Message(1,false,8192);
        string? instruction=StatusText(step.Message(2,false,8192),1);
        string[] roads=modern?step.Message(4,false,16384).Repeated(1).Take(8).Select(RepeatedText).OfType<string>().ToArray():
            instruction==null?[]:[instruction];
        var lanes=step.Repeated(3).Take(16).Select(raw=>
        {
            var lane=NearbyWire.Read(raw,8192,64);
            return new AndroidAutoLane(lane.Repeated(1).Take(12).Select(value=>
            {
                var direction=NearbyWire.Read(value,1024,16);
                return new AndroidAutoLaneDirection(StatusInteger(direction,1,0,9)??0,direction.Number(2,false)==1);
            }).ToArray());
        }).ToArray();
        return new(StatusInteger(maneuver,1,0,50),instruction,roads,lanes,StatusInteger(maneuver,2,0,99),StatusInteger(maneuver,3,-360,360));
    }
    private static AndroidAutoDistance ReadDistance(NearbyWire data,long? seconds=null)=>new(
        StatusNumber(data,1,0,100000000),StatusText(data,2,48),StatusInteger(data,3,0,7)??0,seconds);
    private static AndroidAutoDestination Destination(NearbyWire data)
    {
        var charging=data.Message(2,false,8192);
        return new(StatusText(data,1,220),Chargers:StatusInteger(charging,1,0,100000),
            Available:StatusInteger(charging,2,0,100000),PowerKw:StatusInteger(charging,3,0,100000));
    }
    private void NavigationStatus(ushort code,NearbyWire data)
    {
        lock(gate)
        {
            var nav=status.Navigation??new();
            var now=DateTimeOffset.UtcNow;
            switch(code)
            {
                case 0x8003:
                    string state=data.Number(1,false) switch{1=>"active",2=>"inactive",3=>"rerouting",_=>"unavailable"};
                    nav=state is "active" or "rerouting"?nav with{State=state,Updated=now}:new(State:state,Updated:now);break;
                case 0x8004:
                    string? road=StatusText(data,1);
                    var turn=request.ModernNavigation?
                        new AndroidAutoTurn(StatusInteger(data,2,0,50),road,road==null?[]:[road],[]):
                        new AndroidAutoTurn(null,road,road==null?[]:[road],[],StatusInteger(data,5,0,99),StatusInteger(data,6,-360,360),
                            StatusInteger(data,2,0,3),StatusInteger(data,3,0,50));
                    nav=nav with{Turns=[turn],State="active",Updated=now};break;
                case 0x8005 when !request.ModernNavigation:
                    long? meters=StatusNumber(data,1,0,100000000),time=StatusNumber(data,2,0,604800);
                    nav=nav with{NextDistance=new(meters,null,StatusInteger(data,4,0,7)??0,time),Updated=now};break;
                case 0x8006:
                    var steps=data.Repeated(1).Take(16).Select(raw=>NavigationStep(NearbyWire.Read(raw,128*1024,256),request.ModernNavigation)).ToArray();
                    var destinations=data.Repeated(2).Take(12).Select(raw=>Destination(NearbyWire.Read(raw,16384,64))).ToArray();
                    nav=nav with{Turns=steps,Destinations=destinations,State="active",Updated=now};break;
                case 0x8007:
                    var step=data.Message(1,false,8192);
                    var distance=step.Has(1)?ReadDistance(step.Message(1),StatusNumber(step,2,0,604800)):null;
                    var updates=data.Repeated(2).Take(12).Select(raw=>NearbyWire.Read(raw,8192,64)).ToArray();
                    var previous=nav.Destinations??[];
                    var targets=updates.Select((update,index)=>
                    {
                        var prior=previous.ElementAtOrDefault(index)??new AndroidAutoDestination(null);
                        return prior with{Distance=update.Has(1)?ReadDistance(update.Message(1),StatusNumber(update,3,0,604800)):null,
                            Eta=StatusText(update,2,64)};
                    }).ToArray();
                    nav=nav with{NextDistance=distance,Destinations=targets.Length==0?previous:targets,Road=StatusText(data.Message(3,false,8192),1),Updated=now};
                    break;
                default:return;
            }
            status=status with{Navigation=nav};
        }
    }
    private void PhoneStatus(ushort code,NearbyWire data)
    {
        if(code!=0x8001)return;
        var calls=data.Repeated(1).Take(16).Select(raw=>
        {
            var call=NearbyWire.Read(raw,256*1024,32);
            string state=call.Number(1,false) switch{1=>"active",2=>"hold",3=>"inactive",4=>"incoming",5=>"conference",6=>"muted",_=>"unknown"};
            return new AndroidAutoPhoneCall(state,StatusNumber(call,2,0,604800)??0);
        }).ToArray();
        Update(current=>current with{Calls=new(calls,StatusInteger(data,2,0,100),DateTimeOffset.UtcNow)});
    }
    private void HandleOptional(AndroidAutoTransport.Message message)
    {
        int limit=message.Channel==NavigationChannel?512*1024:1024*1024;
        var data=NearbyWire.Read(message.Data,limit,256);
        switch(message.Channel)
        {
            case NavigationChannel:NavigationStatus(message.Code,data);break;
            case MediaInfoChannel:MediaStatus(message.Code,data);break;
            case PhoneInfoChannel:PhoneStatus(message.Code,data);break;
        }
    }
}
