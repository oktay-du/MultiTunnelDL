using System.Buffers.Binary;
using System.Diagnostics;

namespace MultiTunnelDL.Core;

public sealed record AndroidAutoStatus(string State="idle",string? Id=null,string? Peer=null,string? Protocol=null,string? Phone=null,
    bool Encrypted=false,bool InputReady=false,int Width=0,int Height=0,long Frames=0,long AudioPackets=0,long Bytes=0,long Gaps=0,
    int[]? Channels=null,string? Issue=null,MirrorRecordingStatus? Recording=null,AndroidAutoMicrophoneStatus? Microphone=null,string Transport="tcp",
    AndroidAutoMediaInfo? MediaInfo=null,AndroidAutoNavigationInfo? Navigation=null,AndroidAutoPhoneInfo? Calls=null,int OptionalMessageErrors=0);
public sealed record AndroidAutoInputRequest(string Id,string Action,int X=0,int Y=0,int Pointer=0,bool? Enabled=null,bool Confirm=false);
public sealed record AndroidAutoStop(string Id,bool Confirm=false);

internal sealed partial class AndroidAutoSession(AndroidAutoTransport transport,AndroidAutoIdentity identity,AndroidAutoRequest request,
    BroadcastSink sink,Func<bool> allowed,CarlinkMicSource? micSource=null)
{
    private readonly int[] channelOrder=micSource==null?[3,4,5,6,1,2]:[3,4,5,6,7,1,2];
    private readonly int[] inputKeys=micSource==null?[3,4,19,20,21,22,23,24,25,85,87,88,126,127]:
        [3,4,5,6,19,20,21,22,23,24,25,84,85,87,88,126,127];
    private readonly AndroidAutoMedia media=new(sink,request.Audio);
    private readonly object gate=new();
    private readonly SemaphoreSlim inputs=new(1,1);
    private readonly HashSet<int> opened=[];
    private readonly Dictionary<int,int> mediaSessions=[];
    private readonly List<(int Id,int X,int Y)> contacts=[];
    private AndroidAutoStatus status=new("negotiating",Peer:request.Peer,Transport:request.UsbDevice!=null?"usb":"tcp");
    private bool discovered,finished,openingFromHeadUnit;
    private volatile bool inputReady,sensorReady,night=request.Night;
    private long discoveryTime,openRequestedAt,lastPing;
    private int? pendingChannel;
    private long pingTimestamp;
    private AndroidAutoMicrophone? microphone;
    internal AndroidAutoStatus Status
    {get{lock(gate)return status with{Microphone=microphone?.View()??status.Microphone};}}
    private void Update(Func<AndroidAutoStatus,AndroidAutoStatus> change){lock(gate)status=change(status);}
    private static NearbyWire.Field N(int field,long value)=>NearbyWire.Integer(field,value);
    private static NearbyWire.Field B(int field,params NearbyWire.Field[] values)=>NearbyWire.Data(field,NearbyWire.Write(values));
    private static NearbyWire.Field S(int field,string text)=>NearbyWire.Text(field,text);
    private static byte[] P(params NearbyWire.Field[] values)=>NearbyWire.Write(values);
    private static long Micros()=>DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()*1000L;
    private bool Av(int channel)=>channel is >=3 and <=6;
    private int VideoConfigCount=>request.Width==800?1:2;
    private byte[] Discovery()
    {
        var fields=new List<NearbyWire.Field>();
        var video=new List<NearbyWire.Field>{N(1,3)};
        video.Add(B(4,N(1,1),N(2,request.Fps==60?2:1),N(3,0),N(4,0),N(5,request.Dpi),N(10,3)));
        if(request.Width!=800)
            video.Add(B(4,N(1,request.Width==1280?2:3),N(2,request.Fps==60?2:1),N(3,0),N(4,0),N(5,request.Dpi),N(10,3)));
        fields.Add(B(1,N(1,3),B(3,video.ToArray())));
        foreach(int channel in new[]{4,5,6})
        {
            int streamType=channel==4?3:channel==5?2:1;
            fields.Add(B(1,N(1,channel),B(3,N(1,1),N(2,streamType),B(3,N(1,channel==4?48000:16000),N(2,16),N(3,channel==4?2:1)))));
        }
        if(micSource!=null)fields.Add(B(1,N(1,7),B(5,N(1,1),B(2,N(1,16000),N(2,16),N(3,1)),N(3,1))));
        var input=new List<NearbyWire.Field>();
        if(request.Input)input.AddRange(inputKeys.Select(key=>N(1,key)));
        input.Add(B(2,N(1,request.Width),N(2,request.Height)));
        fields.Add(B(1,N(1,1),B(4,input.ToArray())));
        fields.Add(B(1,N(1,2),B(2,B(1,N(1,10)),B(1,N(1,13)))));
        if(request.NavigationStatus)fields.Add(B(1,N(1,NavigationChannel),B(8,N(1,500),N(2,request.ModernNavigation?1:2))));
        if(request.MediaStatus)fields.Add(B(1,N(1,MediaInfoChannel),B(9)));
        if(request.PhoneStatus)fields.Add(B(1,N(1,PhoneInfoChannel),B(10)));
        string version=typeof(Engine).Assembly.GetName().Version?.ToString()??"1.0";
        fields.AddRange([S(2,request.Name),S(3,"Desktop"),S(4,DateTime.UtcNow.Year.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            S(5,identity.Pin[..16]),N(6,1),S(7,"MultiTunnelDL"),S(8,"Desktop"),S(9,version),S(10,version),N(11,0),
            S(14,request.Name)]);
        return P(fields.ToArray());
    }
    private Task Send(int channel,ushort code,byte[] data,CancellationToken token,bool control=false,bool encrypted=true)=>
        transport.Send((byte)channel,code,data,encrypted,control,token);
    private Task Sensor(CancellationToken token)
    {
        byte[] data=P(B(10,N(1,night?1:0)),B(13,N(1,request.StationaryDesktop?0:31)));
        return Send(2,0x8003,data,token);
    }
    private async Task ChannelOpened(int channel,CancellationToken token)
    {
        if(!opened.Add(channel))return;
        Update(current=>current with{Channels=opened.Order().ToArray()});
        if(channel==2){sensorReady=true;await Sensor(token).ConfigureAwait(false);}
        if(channel==NavigationChannel)
        {
            Update(current=>current with{Navigation=new()});
            await Send(channel,0x8001,[],token).ConfigureAwait(false);
        }
        if(channel==MediaInfoChannel)Update(current=>current with{MediaInfo=new()});
        if(channel==PhoneInfoChannel)Update(current=>current with{Calls=new()});
    }
    private async Task Control(AndroidAutoTransport.Message message,CancellationToken token)
    {
        var data=NearbyWire.Read(message.Data,1024*1024,256);
        switch(message.Code)
        {
            case 5:
                if(message.Channel!=0)throw new IOException(I18n.Diagnostic("Android car service request on unexpected channel.", "03d7c8011544"));
                string name=TvLibrary.Title(data.String(4,false),120),brand=TvLibrary.Title(data.String(5,false),80);
                Update(current=>current with{Phone=string.Join(" ",new[]{brand,name}.Where(value=>value.Length>0)),State="discovering"});
                await Send(0,6,Discovery(),token).ConfigureAwait(false);
                discovered=true;discoveryTime=Stopwatch.GetTimestamp();break;
            case 7:
            {
                if(!discovered)throw new IOException(I18n.Diagnostic("Android Auto opens a channel before the service agreement.", "bae065a1403d"));
                int channel=checked((int)data.Number(2,false,message.Channel));
                if(message.Channel!=0&&message.Channel!=channel||!channelOrder.Contains(channel)&&!OptionalChannel(channel))
                {await Send(message.Channel,8,P(N(1,1)),token,control:message.Channel!=0).ConfigureAwait(false);return;}
                await Send(message.Channel,8,P(N(1,0)),token,control:message.Channel!=0).ConfigureAwait(false);
                await ChannelOpened(channel,token).ConfigureAwait(false);
                if(pendingChannel==channel)pendingChannel=null;
                break;
            }
            case 8:
                if(pendingChannel is int pending&&(message.Channel==0||message.Channel==pending))
                {
                    pendingChannel=null;
                    if(data.Number(1,false)!=0)throw new IOException(I18n.Diagnostic("Android Auto has rejected an offered channel.", "acdfaffc9340"));
                    await ChannelOpened(pending,token).ConfigureAwait(false);
                }
                break;
            case 9:
                int closing=checked((int)data.Number(2,false,message.Channel));
                opened.Remove(closing);mediaSessions.Remove(closing);
                if(closing==7&&microphone!=null)await microphone.Close(token).ConfigureAwait(false);
                if(closing==2)sensorReady=false;
                if(closing==1){inputReady=false;Update(current=>current with{InputReady=false});}
                if(closing==NavigationChannel)Update(current=>current with{Navigation=null});
                if(closing==PhoneInfoChannel)Update(current=>current with{Calls=null});
                if(closing==MediaInfoChannel)ClearMediaInfo();
                Update(current=>current with{Channels=opened.Order().ToArray()});
                if(closing==3&&media.Ready)finished=true;
                break;
            case 0x000b:
                await Send(0,0x000c,P(N(1,data.Number(1,false))),token,encrypted:message.Encrypted).ConfigureAwait(false);break;
            case 0x000c:
                if(data.Number(1,false)==pingTimestamp||data.Number(1,false)==0)pingTimestamp=0;
                break;
            case 0x000d:await Send(0,0x000e,P(N(1,2)),token).ConfigureAwait(false);break;
            case 0x000f:
                await Send(0,0x0010,[],token).ConfigureAwait(false);finished=true;break;
            case 0x0010:finished=true;break;
            case 0x0012:
                await Send(0,0x0013,P(N(1,data.Number(1,false)==4?3:1)),token).ConfigureAwait(false);break;
            default:
                // Unknown optional control messages do not extend local device capabilities.
                break;
        }
    }
    private async Task AvMessage(AndroidAutoTransport.Message message,CancellationToken token)
    {
        int channel=message.Channel;
        if(!opened.Contains(channel))throw new IOException("Android Auto sends AV data on an unopened channel.");
        if(message.Code is 0 or 1)
        {
            if(!mediaSessions.TryGetValue(channel,out int session))throw new IOException(I18n.Diagnostic("Android Auto sends AV data before the media session starts.", "c5c982fb21bc"));
            ulong? timestamp=null;byte[] raw=message.Data;
            if(message.Code==0)
            {
                if(raw.Length<8)throw new IOException(I18n.Diagnostic("Android car media timestamp is missing.", "881c8445930c"));
                timestamp=BinaryPrimitives.ReadUInt64BigEndian(raw);raw=raw[8..];
            }
            if(channel==3)await media.Video(raw,timestamp,token).ConfigureAwait(false);
            else media.Audio(message.Channel,raw,timestamp,mediaSessions.ContainsKey(5)||mediaSessions.ContainsKey(6));
            await Send(channel,0x8004,P(N(1,session),N(2,1)),token).ConfigureAwait(false);
            return;
        }
        var data=NearbyWire.Read(message.Data,1024*1024,256);
        switch(message.Code)
        {
            case 0x8000:
                int count=channel==3?VideoConfigCount:1;
                var response=new List<NearbyWire.Field>{N(1,2),N(2,channel==3?8:1)};
                for(int index=0;index<count;index++)response.Add(N(3,index));
                await Send(channel,0x8003,P(response.ToArray()),token).ConfigureAwait(false);
                if(channel==3)await Send(channel,0x8008,P(N(1,1),N(2,1)),token).ConfigureAwait(false);
                break;
            case 0x8001:
                long sessionId=data.Number(1),config=data.Number(2,false);
                if(sessionId is <0 or >int.MaxValue||config<0||config>=(channel==3?VideoConfigCount:1))
                    throw new IOException(I18n.Diagnostic("Invalid Android Auto Media Session.", "4ed9562fe9e3"));
                mediaSessions[channel]=(int)sessionId;
                if(channel==3)Update(current=>current with{State="waiting-video"});
                break;
            case 0x8002:
                mediaSessions.Remove(channel);if(channel==3&&media.Ready)finished=true;
                break;
            case 0x8007 when channel==3:
                long focus=data.Number(2,false,data.Number(1,false,1));
                if(focus is <1 or >4)focus=1;
                await Send(channel,0x8008,P(N(1,focus),N(2,0)),token).ConfigureAwait(false);break;
        }
    }
    private async Task Handle(AndroidAutoTransport.Message message,CancellationToken token)
    {
        if(!message.Encrypted&&(message.Channel!=0||message.Code is not (0x000b or 0x000c)))
            throw new IOException(I18n.Diagnostic("Android Auto session data was transmitted unencrypted.", "4d1d199c6531"));
        if(message.Channel==0||message.Control||message.Code is 7 or 8 or 9)
        {await Control(message,token).ConfigureAwait(false);return;}
        if(Av(message.Channel)){await AvMessage(message,token).ConfigureAwait(false);return;}
        if(OptionalChannel(message.Channel))
        {
            if(!opened.Contains(message.Channel))throw new IOException("Android Auto sends status data on an unopened channel.");
            try{HandleOptional(message);}
            catch(Exception error)when(error is IOException or FormatException or OverflowException)
            {Update(current=>current with{OptionalMessageErrors=Math.Min(1000000,current.OptionalMessageErrors+1)});}
            return;
        }
        if(message.Channel==7)
        {
            if(!opened.Contains(7)||microphone==null)throw new IOException("Android Auto does not have a shared microphone channel.");
            var mic=NearbyWire.Read(message.Data,8192,32);
            switch(message.Code)
            {
                case 0x8000:
                    await Send(7,0x8003,P(N(1,2),N(2,1),N(3,0)),token).ConfigureAwait(false);break;
                case 0x8005:
                    long window=mic.Number(4,false);
                    if(window is <0 or >1024||mic.Number(1,false)>1)throw new IOException(I18n.Diagnostic("Invalid Android car microphone request.", "de313a7ff47d"));
                    await microphone.Request(mic.Number(1,false)==1,(int)window,token).ConfigureAwait(false);break;
                case 0x8004:
                    long id=mic.Number(1),count=mic.Number(2);
                    if(id is <0 or >int.MaxValue||count is <0 or >int.MaxValue)throw new IOException(I18n.Diagnostic("Invalid microphone confirmation.", "166e057856b7"));
                    await microphone.Ack((int)id,(int)count,token).ConfigureAwait(false);break;
            }
            return;
        }
        if(!opened.Contains(message.Channel))throw new IOException("Android Auto uses an unopened input or sensor channel.");
        var data=NearbyWire.Read(message.Data,256*1024,256);
        if(message.Channel==1&&message.Code==0x8002)
        {
            long[] requested=data.RepeatedNumbers(1,128);
            bool compatible=!request.Input||requested.All(key=>inputKeys.Contains((int)key));
            await Send(1,0x8003,P(N(1,compatible?0:1)),token).ConfigureAwait(false);
            inputReady=compatible&&request.Input;
            Update(current=>current with{InputReady=inputReady});
        }
        else if(message.Channel==2&&message.Code==0x8001)
        {
            long kind=data.Number(1,false);bool supported=kind is 10 or 13;
            await Send(2,0x8002,P(N(1,supported?0:1)),token).ConfigureAwait(false);
            if(supported)await Sensor(token).ConfigureAwait(false);
        }
    }
    private async Task Tick(CancellationToken token)
    {
        long now=Stopwatch.GetTimestamp();
        if(request.AutoOpenChannels&&discovered&&Stopwatch.GetElapsedTime(discoveryTime)>TimeSpan.FromSeconds(2)&&
            (opened.Count==0||openingFromHeadUnit))
        {
            openingFromHeadUnit=true;
            if(pendingChannel!=null&&Stopwatch.GetElapsedTime(openRequestedAt)>TimeSpan.FromSeconds(8))
                throw new IOException(I18n.Diagnostic("Android Auto channel opening has not been confirmed.", "47e35c131807"));
            if(pendingChannel==null)
            {
                int channel=channelOrder.FirstOrDefault(value=>!opened.Contains(value));
                if(channel!=0)
                {
                    pendingChannel=channel;openRequestedAt=now;
                    await Send(0,7,P(N(1,0),N(2,channel)),token).ConfigureAwait(false);
                }
            }
        }
        if(lastPing==0||Stopwatch.GetElapsedTime(lastPing)>TimeSpan.FromSeconds(5))
        {
            if(pingTimestamp!=0&&Stopwatch.GetElapsedTime(lastPing)>TimeSpan.FromSeconds(15))
                throw new IOException(I18n.Diagnostic("Android Auto Item does not answer the connection status.", "fbd5b13c9e2d"));
            if(pingTimestamp==0)
            {
                pingTimestamp=Micros();lastPing=now;
                await Send(0,0x000b,P(N(1,pingTimestamp)),token,encrypted:false).ConfigureAwait(false);
            }
        }
        await media.Drain(media.Now,false,token).ConfigureAwait(false);
        if(microphone!=null&&opened.Contains(7))await microphone.Drain(token).ConfigureAwait(false);
        Update(current=>current with{State=media.Ready?"streaming":current.State,Frames=media.Frames,AudioPackets=media.AudioPackets,
            Bytes=media.Bytes,Gaps=media.Gaps,Width=media.Width,Height=media.Height});
    }
    internal async Task Run(CancellationToken token)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        Task<AndroidAutoTransport.Message>? incoming=null;
        try
        {
            await transport.Start(identity,request.PeerFingerprint,request.EncryptedAuth,stop.Token).ConfigureAwait(false);
            if(micSource!=null)microphone=new AndroidAutoMicrophone(micSource,allowed,(code,data,ct)=>Send(7,code,data,ct),stop.Token);
            Update(current=>current with{State="waiting-discovery",Encrypted=true,Protocol=transport.Version});
            long start=Stopwatch.GetTimestamp();
            while(!finished)
            {
                stop.Token.ThrowIfCancellationRequested();
                if(!allowed())throw new IOException(I18n.Diagnostic("Android Auto Device Sharing has been revoked.", "111f47130b86"));
                incoming??=transport.Read(stop.Token);
                var next=await Task.WhenAny(incoming,Task.Delay(30,stop.Token)).ConfigureAwait(false);
                if(next==incoming)
                {
                    var message=await incoming.ConfigureAwait(false);incoming=null;
                    await Handle(message,stop.Token).ConfigureAwait(false);
                }
                if(!media.Ready&&Stopwatch.GetElapsedTime(start)>TimeSpan.FromSeconds(180))
                    throw new IOException(I18n.Diagnostic("The phone doesn't provide an Android car projection image. Device sharing and developer endpoint check.", "d8f44aba6b5b"));
                await Tick(stop.Token).ConfigureAwait(false);
            }
            if(media.Ready)await media.Drain(media.Now,true,stop.Token).ConfigureAwait(false);
            Update(current=>current with{State="ended",InputReady=false});
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){Update(current=>current with{State="ended",InputReady=false});}
        catch(Exception error)when(error is not OutOfMemoryException)
        {Update(current=>current with{State="failed",Issue=TvLibrary.Title(error.Message,200),InputReady=false});throw;}
        finally
        {
            inputReady=false;
            await stop.CancelAsync().ConfigureAwait(false);
            if(incoming!=null)await ((Task)incoming).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if(microphone!=null)
            {
                await microphone.DisposeAsync().ConfigureAwait(false);
                var finalMic=microphone.View();Update(current=>current with{Microphone=finalMic});
            }
            if(transport.Encrypted&&allowed()&&!finished)
            {
                using var end=new CancellationTokenSource(TimeSpan.FromMilliseconds(700));
                try
                {
                    await inputs.WaitAsync(end.Token).ConfigureAwait(false);
                    try
                    {
                        if(contacts.Count>0){await Touch(0,3,end.Token).ConfigureAwait(false);contacts.Clear();}
                        if(opened.Contains(NavigationChannel))await Send(NavigationChannel,0x8002,[],end.Token).ConfigureAwait(false);
                        await Send(0,0x000f,P(N(1,1)),end.Token).ConfigureAwait(false);
                    }
                    finally{inputs.Release();}
                }
                catch(Exception error)when(error is IOException or OperationCanceledException or ObjectDisposedException){}
            }
            ClearMediaInfo();Update(current=>current with{Navigation=null,Calls=null});
            sink.Complete();
        }
    }
    private Task Touch(int index,int action,CancellationToken token)
    {
        var data=contacts.Select(contact=>B(1,N(1,contact.X*(request.Width-1L)/10000),N(2,contact.Y*(request.Height-1L)/10000),N(3,contact.Id))).ToList();
        data.Add(N(2,index));data.Add(N(3,action));
        return Send(1,0x8001,P(N(1,Micros()),N(2,0),B(3,data.ToArray())),token);
    }
    internal async Task<bool> Input(AndroidAutoInputRequest input,CancellationToken token)
    {
        if(input.Action=="microphone")
            return input.Enabled.HasValue&&microphone!=null&&allowed()&&
                await microphone.SetEnabled(input.Enabled.Value,token).ConfigureAwait(false);
        if(!request.Input||!allowed())return false;
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(2));
        var ct=deadline.Token;await inputs.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if(!inputReady||!transport.Encrypted||!allowed())return false;
            if(input.Action=="release")
            {
                if(contacts.Count>0)await Touch(0,3,ct).ConfigureAwait(false);
                contacts.Clear();return true;
            }
            if(input.Action=="night")
            {
                if(!input.Enabled.HasValue||!sensorReady)return false;
                night=input.Enabled.Value;await Sensor(ct).ConfigureAwait(false);return true;
            }
            if(input.Action is "touch-down" or "touch-move" or "touch-up")
            {
                if(input.Pointer is <0 or >9||input.X is <0 or >10000||input.Y is <0 or >10000)
                    throw new FormatException(I18n.Diagnostic("Invalid Android car touch.", "6a6ff28a7ce9"));
                int index=contacts.FindIndex(item=>item.Id==input.Pointer);
                if(input.Action=="touch-down")
                {
                    if(index>=0||contacts.Count>=10)return false;
                    contacts.Add((input.Pointer,input.X,input.Y));
                    await Touch(contacts.Count-1,contacts.Count==1?0:5,ct).ConfigureAwait(false);
                }
                else
                {
                    if(index<0)return false;
                    contacts[index]=(input.Pointer,input.X,input.Y);
                    bool up=input.Action=="touch-up";
                    await Touch(index,up?(contacts.Count==1?1:6):2,ct).ConfigureAwait(false);
                    if(up)contacts.RemoveAt(index);
                }
                return true;
            }
            int key=input.Action switch{"home"=>3,"back"=>4,"up"=>19,"down"=>20,"left"=>21,"right"=>22,"select"=>23,
                "volume-up"=>24,"volume-down"=>25,"play-pause"=>85,"next"=>87,"previous"=>88,"play"=>126,"pause"=>127,
                "voice" when micSource!=null=>84,"phone" when micSource!=null=>5,"call-end" when micSource!=null=>6,
                _=>throw new FormatException(I18n.Diagnostic("Unknown Android auto input.", "8b20a288a727"))};
            foreach(int state in new[]{1,0})
                await Send(1,0x8001,P(N(1,Micros()),B(4,B(1,N(1,key),N(2,state),N(3,0),N(4,0)))),ct).ConfigureAwait(false);
            return true;
        }
        finally{inputs.Release();}
    }
}
