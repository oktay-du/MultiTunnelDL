using System.Net;
using System.Text.Json;
using static MultiTunnelDL.Core.NearbyWire;

namespace MultiTunnelDL.Core;

public sealed record XiaomiCameraDevice(int Index,string Id,string Name,int Type,string Owner);

internal sealed class XiaomiCameraProtocol(XiaomiLyraIdentity identity)
{
    private const string Category="CATEG:com.xiaomi.dist.hardware.service:hardware_service:cmd";
    private int rpcSequence;
    internal sealed record Hardware(XiaomiCameraDevice Device,byte[] Wire);
    internal sealed class Configuration(IPAddress peer,int port,byte[] key,bool hevc,int width,int height):IDisposable
    {
        internal IPAddress Peer=>peer;
        internal int Port=>port;
        internal byte[] Key=>key;
        internal bool Hevc=>hevc;
        internal int Width=>width;
        internal int Height=>height;
        public void Dispose()=>System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
    }
    private byte[] Metadata(int action,byte[]? hardware=null)
    {
        var fields=new List<Field>{Integer(1,3000011),Integer(2,action),Integer(4,identity.Type),Text(5,"HardwareService")};
        if(hardware!=null)
        {
            if(action==5)fields.Add(Integer(3,1));
            fields.Add(Integer(6,1));fields.Add(Data(7,hardware));
        }
        var header=new List<Field>{Integer(1,1),Text(2,identity.ShortId),Integer(3,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),
            Text(4,Category),Integer(6,hardware==null?1:0),Data(8,Write(fields.ToArray()))};
        if(hardware==null)header.Add(Integer(5,1));
        return Write(header.ToArray());
    }
    private async Task<NearbyWire> Exchange(XiaomiLyraSdk channel,int action,byte[]? hardware,CancellationToken owner)
    {
        byte[] message=Metadata(action,hardware);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);
        timeout.CancelAfter(TimeSpan.FromSeconds(action==3?40:12));
        var token=timeout.Token;
        await channel.Send(message,token).ConfigureAwait(false);
        Task<byte[]>? pending=null;
        try
        {
            int responseAction=action+1;
            while(true)
            {
                pending??=channel.Read(token);
                if(action==3)
                {
                    var ready=await Task.WhenAny(pending,Task.Delay(TimeSpan.FromMilliseconds(1500),token)).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if(ready!=pending){await channel.Send(message,token).ConfigureAwait(false);continue;}
                }
                var response=Read(await pending.ConfigureAwait(false));pending=null;
                if(response.String(4,false)!=Category||!response.Has(8))continue;
                var body=response.Message(8);
                if(body.Number(1,false)!=3000011||body.Number(2,false)!=responseAction)continue;
                if(action==3)
                {
                    if(response.Number(7,false)!=1)throw new IOException(I18n.Diagnostic("Xiaomi device refuses the camera list.", "c74537a9682f"));
                }
                else
                {
                    long status=body.Number(8,false);
                    if(action==5?status is not (4 or 5):status is not (4 or 6))
                        throw new IOException(I18n.Diagnostic("Xiaomi device refuses camera hardware assignment.", "09decf7fdf86"));
                }
                return response;
            }
        }
        finally
        {
            await timeout.CancelAsync().ConfigureAwait(false);
            if(pending!=null)await ((Task)pending).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
    internal async Task<Hardware[]> Discover(XiaomiLyraSdk channel,CancellationToken token)
    {
        var response=await Exchange(channel,3,null,token).ConfigureAwait(false);
        var body=response.Message(8);
        var exposed=body.Repeated(7);
        if(exposed.Length>64)throw new IOException(I18n.Diagnostic("Too many Xiaomi hardware offers.", "b9934787e5ac"));
        var result=new List<Hardware>();
        for(int index=0;index<exposed.Length;index++)
        {
            var info=Read(exposed[index],32768);
            string id=info.String(1,false),owner=info.String(2,false);
            long kind=info.Number(4,false),type=info.Number(9,false);string peer=info.String(7,false);
            if(id.Length is <1 or >160||id.Any(char.IsControl)||owner.Length>160||kind<0||kind>255||type<0||type>255)continue;
            // Keep the exact hardware record and normalize fields that older
            // peers omit, so the association refers to the authenticated device.
            var fields=new List<Field>{Text(1,id),Text(2,owner),Integer(4,kind),Text(5,info.String(5,false)),
                Text(6,info.String(6,false)),Text(7,peer.Length==0?response.String(2,false):peer),
                Text(8,info.String(8,false)),Integer(9,type==0?body.Number(4,false):type)};
            result.Add(new(new(index,id,TvLibrary.Title(info.String(8,false),100),(int)kind,TvLibrary.Title(owner,100)),Write(fields.ToArray())));
        }
        return result.ToArray();
    }
    internal async Task Bind(XiaomiLyraSdk channel,Hardware hardware,CancellationToken token)
    {_=await Exchange(channel,5,hardware.Wire,token).ConfigureAwait(false);}
    internal async Task Unbind(XiaomiLyraSdk channel,Hardware hardware,CancellationToken token)
    {_=await Exchange(channel,7,hardware.Wire,token).ConfigureAwait(false);}
    private async Task<JsonElement> Rpc(XiaomiLyraSdk channel,string method,object? parameters,int seconds,CancellationToken owner)
    {
        int id=Interlocked.Increment(ref rpcSequence);
        var request=new Dictionary<string,object?>{["jsonrpc"]="2.0",["id"]=id,["method"]="rpcCamera."+method};
        if(parameters!=null)request["params"]=parameters;
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(request);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        await channel.Send(bytes,timeout.Token).ConfigureAwait(false);
        while(true)
        {
            byte[] reply=await channel.Read(timeout.Token).ConfigureAwait(false);
            if(reply.Length>1024*1024)throw new IOException(I18n.Diagnostic("Xiaomi camera response is too big.", "2d9a5192ac62"));
            using var document=JsonDocument.Parse(reply,new JsonDocumentOptions{MaxDepth=20});
            var root=document.RootElement;
            if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("id",out var correlation)||
                !correlation.TryGetInt32(out int value)||value!=id)continue;
            bool cleanup=method is "close" or "stopPreview";
            if(root.TryGetProperty("error",out var error))
            {
                int code=HuaweiDiscovery.Number(error,"code");
                if(cleanup&&code==-20001)return default;
                throw new IOException((I18n.Diagnostic("Xiaomi camera refused", "1d38c65a159e") + " ")+method+" ("+code+").");
            }
            if(!root.TryGetProperty("result",out var result))throw new IOException(I18n.Diagnostic("Xiaomi camera response does not contain a result.", "a4ae0cce27f7"));
            int codeResult=result.ValueKind==JsonValueKind.Object?HuaweiDiscovery.Number(result,"code"):0;
            if(codeResult!=0&&!(cleanup&&codeResult==-20001))throw new IOException((I18n.Diagnostic("Xiaomi camera reported", "d34236fab341") + " ")+method+" ("+codeResult+").");
            return result.Clone();
        }
    }
    internal Task<JsonElement> Versions(XiaomiLyraSdk channel,CancellationToken token)=>Rpc(channel,"querySupportedVersions",null,8,token);
    internal Task<JsonElement> Open(XiaomiLyraSdk channel,Hardware hardware,int cameraId,CancellationToken token)=>
        Rpc(channel,"open",new object?[]{1,cameraId,hardware.Device.Id,1,null,new{isComposing=false,isSwitchingCamera=false}},40,token);
    private static object[] Streams(int width,int height)=>[new{type=1,width,height,origin_width=width,origin_height=height}];
    internal async Task<Configuration> Configure(XiaomiLyraSdk channel,LocalLink link,IPAddress peer,int cameraId,int width,int height,CancellationToken token)
    {
        var configured=await Rpc(channel,"configure",new object[]{1,cameraId,0,0,Streams(width,height),
            new{rotation=0,mirrorMode=0,disableCropRotateScale=false}},40,token).ConfigureAwait(false);
        if(configured.ValueKind!=JsonValueKind.Object)throw new IOException(I18n.Diagnostic("Xiaomi camera does not report any media parameters.", "53e6669cfb41"));
        string address=HuaweiDiscovery.Text(configured,"ip");
        if(!IPAddress.TryParse(address,out var offered)||!link.IsPeer(offered,peer))
            throw new IOException(I18n.Diagnostic("Xiaomi camera offers a different media connection. Select the appropriate local adapter.", "d57d61eab3ce"));
        int port=HuaweiDiscovery.Number(configured,"port");
        if(port is <1 or >65535)throw new IOException(I18n.Diagnostic("Xiaomi camera reports an invalid media port.", "baf83f5ca442"));
        string format=HuaweiDiscovery.Text(configured,"videoFormat").ToLowerInvariant();
        bool hevc=format.Contains("hevc",StringComparison.Ordinal)||format.Contains("h265",StringComparison.Ordinal);
        if(configured.TryGetProperty("outputStreams",out var streams)&&streams.ValueKind==JsonValueKind.Array&&streams.GetArrayLength()>0)
        {
            var first=streams[0];int w=HuaweiDiscovery.Number(first,"width"),h=HuaweiDiscovery.Number(first,"height");
            if(w>0&&h>0&&(w!=width||h!=height))throw new IOException(I18n.Diagnostic("Xiaomi camera has chosen a different resolution than confirmed.", "58f3ea001f86"));
        }
        byte[] key=Convert.FromBase64String(HuaweiDiscovery.Text(configured,"encryptKey"));
        if(key.Length!=16){System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);throw new IOException(I18n.Diagnostic("Invalid Xiaomi camera key.", "82f97b0f002c"));}
        return new(peer,port,key,hevc,width,height);
    }
    internal Task<JsonElement> Start(XiaomiLyraSdk channel,int cameraId,int width,int height,CancellationToken token)=>
        Rpc(channel,"startPreview",new object[]{1,cameraId,Streams(width,height)},40,token);
    internal Task<JsonElement> Close(XiaomiLyraSdk channel,int cameraId,CancellationToken token)=>
        Rpc(channel,"close",new object[]{1,cameraId,new{isComposing=false}},5,token);
}
