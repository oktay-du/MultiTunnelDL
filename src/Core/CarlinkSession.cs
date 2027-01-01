using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace MultiTunnelDL.Core;

public sealed record CarlinkStatus(string State="idle",string? Id=null,string? Device=null,string? Phone=null,string? Firmware=null,int Phase=0,
    string? Pin=null,int Width=0,int Height=0,long Frames=0,long AudioPackets=0,long Bytes=0,long Gaps=0,
    string? Title=null,string? Artist=null,string? Album=null,string? Issue=null,MirrorRecordingStatus? Recording=null,
    CarlinkMicStatus? Microphone=null);
public sealed record CarlinkInputRequest(string Id,string Action,int X=0,int Y=0,int Pointer=0,bool? Enabled=null,bool Confirm=false);

internal sealed class CarlinkSession(CarlinkUsb usb,CarlinkRequest request,BroadcastSink sink,Func<bool> allowed,CarlinkMicSource? micSource=null)
{
    private readonly SemaphoreSlim writes=new(1,1),inputs=new(1,1);
    private readonly object gate=new();
    private readonly CarlinkMedia media=new(sink);
    private readonly Dictionary<int,(int X,int Y)> contacts=[];
    private readonly Channel<CarlinkMessage> incoming=Channel.CreateBounded<CarlinkMessage>(new BoundedChannelOptions(16)
    {SingleReader=true,SingleWriter=true,FullMode=BoundedChannelFullMode.Wait});
    private CarlinkStatus status=new("opening",Device:request.Device);
    private bool running,finished;
    private uint phone;
    private long lastKeyFrame;
    private CarlinkMicrophone? microphone;
    internal CarlinkStatus Status
    {
        get{lock(gate)return status with{Microphone=microphone?.View()??status.Microphone};}
    }
    private void Update(Func<CarlinkStatus,CarlinkStatus> change){lock(gate)status=change(status);}
    private void Guard()
    {
        if(!allowed())throw new IOException(I18n.Diagnostic("The USB projection release has been revoked.", "3c1792d2f7bd"));
    }
    private async Task Send(uint type,byte[] data,CancellationToken token)
    {
        Guard();
        byte[] bytes=[..CarlinkWire.Header(type,data.Length),..data];
        await writes.WaitAsync(token).ConfigureAwait(false);
        try{Guard();await Task.Run(()=>usb.Write(bytes,token),token).ConfigureAwait(false);}
        finally{writes.Release();}
    }
    private async Task Reader(CancellationToken token)
    {
        try
        {
            while(!token.IsCancellationRequested)
            {
                Guard();var message=CarlinkWire.Read(usb,token);
                await incoming.Writer.WriteAsync(message,token).ConfigureAwait(false);
            }
            incoming.Writer.TryComplete();
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){incoming.Writer.TryComplete();}
        catch(Exception error)when(error is not OutOfMemoryException){incoming.Writer.TryComplete(error);throw;}
    }
    private async Task Heartbeat(CancellationToken token)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(2));
        while(await timer.WaitForNextTickAsync(token).ConfigureAwait(false))await Send(0xaa,[],token).ConfigureAwait(false);
    }
    private static string Phone(uint value)=>value switch
    {
        1=>"Android mirroring",2=>"CarLife",3 or 8=>"CarPlay",4=>"iPhone mirroring",5=>"Android Auto",6=>"HiCar",7=>"ICCOA",_=>"Compatible mobile device"
    };
    private static string Limited(byte[] data,int maximum)
    {
        string value=Encoding.UTF8.GetString(data.AsSpan(0,Math.Min(data.Length,maximum))).TrimEnd('\0');
        return TvLibrary.Title(value,maximum);
    }
    private void Metadata(byte[] body)
    {
        if(body.Length<6||body.Length>65536||CarlinkWire.Number(body)!=1)return;
        int length=body.Length-4;while(length>0&&body[4+length-1]==0)length--;
        try
        {
            using var doc=JsonDocument.Parse(body.AsMemory(4,length),new JsonDocumentOptions{MaxDepth=16});
            if(doc.RootElement.ValueKind!=JsonValueKind.Object)return;
            string? Get(string key)=>doc.RootElement.TryGetProperty(key,out var value)&&value.ValueKind==JsonValueKind.String?
                TvLibrary.Title(value.GetString()??"",180):null;
            Update(current=>current with{Title=Get("MediaSongName")??current.Title,Artist=Get("MediaArtistName")??current.Artist,
                Album=Get("MediaAlbumName")??current.Album});
        }
        catch(JsonException){}
    }
    private async Task Message(CarlinkMessage message,CancellationToken token)
    {
        byte[] data=message.Data;
        switch(message.Type)
        {
            case 1:
                if(data.Length<28)throw new IOException(I18n.Diagnostic("The Carlinkit adapter did not confirm the session parameters.", "86ba33a93f12"));
                Update(current=>current with{State="waiting-phone"});break;
            case 2:
                if(data.Length<4)throw new IOException(I18n.Diagnostic("Invalid Carlinkit device identifier.", "188bc6111f85"));
                phone=CarlinkWire.Number(data);
                Update(current=>current with{Phone=Phone(phone),State="connecting-phone",Pin=null});break;
            case 3:
                if(data.Length<4)throw new IOException(I18n.Diagnostic("Invalid Carlinkit session status.", "6fc35f0210e7"));
                uint phase=CarlinkWire.Number(data);if(phase>10000)throw new IOException(I18n.Diagnostic("Unknown Carlinkit session status.", "0c7b84d6e6cc"));
                if(phase==0&&media.Ready){finished=true;return;}
                Update(current=>current with{Phase=(int)phase,State=media.Ready?"streaming":phase==8?"waiting-video":"connecting-phone"});break;
            case 4:
                if(microphone!=null)await microphone.Disconnect(token).ConfigureAwait(false);
                if(media.Ready){finished=true;return;}
                phone=0;Update(current=>current with{Phone=null,State="waiting-phone",Pin=null});break;
            case 6:
                await media.Video(data,token).ConfigureAwait(false);
                if(media.Ready)Update(current=>current with{State="streaming",Pin=null});break;
            case 7:
                if(microphone!=null)await microphone.Signal(7,data,token).ConfigureAwait(false);
                if(request.Audio)media.Audio(data);break;
            case 8:
                if(microphone!=null)await microphone.Signal(8,data,token).ConfigureAwait(false);
                break;
            case 12:case 43:
                string pin=Limited(data,24);
                if(pin.Length is >=4 and <=12&&pin.All(char.IsAsciiDigit))Update(current=>current with{Pin=pin,State="waiting-pairing"});
                break;
            case 42:Metadata(data);break;
            case 204:Update(current=>current with{Firmware=Limited(data,96)});break;
        }
    }
    private void ReportMedia()
    {
        Update(current=>current with{Width=media.Width,Height=media.Height,Frames=media.Frames,AudioPackets=media.AudioPackets,Bytes=media.Bytes,Gaps=media.Gaps});
    }
    internal async Task Run(CancellationToken token)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        Task? reader=null,heartbeat=null;
        try
        {
            Guard();
            if(micSource!=null)
                lock(gate)microphone=new(micSource,allowed,(payload,ct)=>Send(7,payload,ct),stop.Token);
            reader=Task.Run(()=>Reader(stop.Token),stop.Token);
            await Send(0xaa,[],stop.Token).ConfigureAwait(false);
            heartbeat=Task.Run(()=>Heartbeat(stop.Token),stop.Token);
            if(request.DisplayParameters)await Send(0x99,CarlinkWire.DisplayFile(true,request.Dpi),stop.Token).ConfigureAwait(false);
            await Send(1,CarlinkWire.Open(request.Width,request.Height,request.Fps),stop.Token).ConfigureAwait(false);
            if(request.DisplayParameters)await Send(0x99,CarlinkWire.DisplayFile(false,request.Night?1:0),stop.Token).ConfigureAwait(false);
            if(request.Audio)await Send(8,CarlinkWire.Words(23),stop.Token).ConfigureAwait(false);
            if(microphone!=null)await Send(8,CarlinkWire.Words(7),stop.Token).ConfigureAwait(false);
            lock(gate)running=true;
            Update(current=>current with{State="waiting-phone"});
            long startup=Stopwatch.GetTimestamp(),lastReport=0;
            Task<bool>? waiting=null;
            while(!finished)
            {
                stop.Token.ThrowIfCancellationRequested();Guard();
                waiting??=incoming.Reader.WaitToReadAsync(stop.Token).AsTask();
                var complete=await Task.WhenAny(waiting,heartbeat,Task.Delay(30,stop.Token)).ConfigureAwait(false);
                if(complete==heartbeat){await heartbeat.ConfigureAwait(false);throw new IOException(I18n.Diagnostic("Carlinkit USB control channel was terminated.", "7829d239b225"));}
                if(complete==waiting)
                {
                    if(!await waiting.ConfigureAwait(false))break;
                    waiting=null;
                    for(int count=0;count<12&&incoming.Reader.TryRead(out var message);count++)
                    {
                        await Message(message,stop.Token).ConfigureAwait(false);if(finished)break;
                    }
                }
                if(!media.Ready&&Stopwatch.GetElapsedTime(startup)>TimeSpan.FromSeconds(150))
                    throw new IOException(I18n.Diagnostic("The adapter does not provide an H.264 image. Check mobile device and pairing.", "8b774354db23"));
                if(!media.Ready&&phone!=0&&Stopwatch.GetElapsedTime(startup)>TimeSpan.FromSeconds(8)&&
                    (lastKeyFrame==0||Stopwatch.GetElapsedTime(lastKeyFrame)>TimeSpan.FromSeconds(10)))
                {lastKeyFrame=Stopwatch.GetTimestamp();await Send(12,[],stop.Token).ConfigureAwait(false);}
                long now=media.Now;await media.Drain(now,false,stop.Token).ConfigureAwait(false);
                if(now-lastReport>=200){ReportMedia();lastReport=now;}
            }
            if(media.Ready)await media.Drain(media.Now,true,stop.Token).ConfigureAwait(false);
            Update(current=>current with{State="ended",Pin=null});ReportMedia();
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested)
        {Update(current=>current with{State="ended",Pin=null});}
        catch(Exception error)when(error is not OutOfMemoryException)
        {
            Update(current=>current with{State="failed",Issue=TvLibrary.Title(error.Message,180),Pin=null});throw;
        }
        finally
        {
            lock(gate)running=false;
            await stop.CancelAsync().ConfigureAwait(false);
            if(microphone!=null)
            {
                await microphone.DisposeAsync().ConfigureAwait(false);
                lock(gate){status=status with{Microphone=microphone.View()};microphone=null;}
            }
            if(reader!=null)await reader.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(heartbeat!=null)await heartbeat.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            using var end=new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                await inputs.WaitAsync().ConfigureAwait(false);
                try{if(allowed())await Release(end.Token).ConfigureAwait(false);}
                finally{inputs.Release();}
            }
            catch(Exception error)when(error is IOException or OperationCanceledException){}
            ReportMedia();sink.Complete();
        }
    }
    private bool MultiTouch=>request.TouchMode=="multi"||request.TouchMode=="auto"&&phone is 3 or 8;
    private Task Touch(string action,int pointer,int x,int y,CancellationToken token)=>
        MultiTouch?Send(23,CarlinkWire.MultiTouch(action,x,y,pointer),token):Send(5,CarlinkWire.SingleTouch(action,x,y),token);
    private async Task Release(CancellationToken token)
    {
        foreach(var entry in contacts.ToArray())await Touch("up",entry.Key,entry.Value.X,entry.Value.Y,token).ConfigureAwait(false);
        contacts.Clear();
    }
    internal async Task<bool> Input(CarlinkInputRequest input,CancellationToken token)
    {
        if(input.Action=="microphone")
        {
            CarlinkMicrophone? mic;lock(gate)mic=running?microphone:null;
            if(mic==null||!input.Enabled.HasValue||!allowed())return false;
            await mic.SetEnabled(input.Enabled.Value,token).ConfigureAwait(false);
            return true;
        }
        if(!request.Input||!allowed())return false;
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(3));
        await inputs.WaitAsync(deadline.Token).ConfigureAwait(false);
        try
        {
            lock(gate)if(!running||!media.Ready)return false;
            if(input.Action=="release"){await Release(deadline.Token).ConfigureAwait(false);return true;}
            if(input.Action is "touch-down" or "touch-move" or "touch-up")
            {
                if(input.X is <0 or >10000||input.Y is <0 or >10000||input.Pointer<0||input.Pointer>(MultiTouch?4:0))
                    throw new FormatException(I18n.Diagnostic("Invalid Carlinkit Touch.", "02bf2c1905b8"));
                string action=input.Action[6..];bool held=contacts.ContainsKey(input.Pointer);
                if(action=="down"&&held||action!="down"&&!held)return false;
                await Touch(action,input.Pointer,input.X,input.Y,deadline.Token).ConfigureAwait(false);
                if(action=="up")contacts.Remove(input.Pointer);else contacts[input.Pointer]=(input.X,input.Y);
                return true;
            }
            if(input.Action=="keyframe"){await Send(12,[],deadline.Token).ConfigureAwait(false);return true;}
            if(input.Action=="disconnect-phone")
            {
                await Release(deadline.Token).ConfigureAwait(false);
                await Send(15,[],deadline.Token).ConfigureAwait(false);return true;
            }
            uint command=input.Action switch
            {
                "home"=>200,"back"=>106,"left"=>100,"right"=>101,"up"=>113,"down"=>114,"select"=>104,
                "play"=>201,"pause"=>202,"play-pause"=>203,"next"=>204,"previous"=>205,
                "night" when input.Enabled.HasValue=>input.Enabled.Value?16u:17u,
                _=>throw new FormatException(I18n.Diagnostic("Unknown Carlinkit media action.", "be27bc927cd2"))
            };
            await Send(8,CarlinkWire.Words(command),deadline.Token).ConfigureAwait(false);
            if(command==104)await Send(8,CarlinkWire.Words(105),deadline.Token).ConfigureAwait(false);
            return true;
        }
        finally{inputs.Release();}
    }
}
