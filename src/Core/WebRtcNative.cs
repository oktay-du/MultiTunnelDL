using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace MultiTunnelDL.Core;

internal sealed class WebRtcApi
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Configuration
    {
        internal nint IceServers;internal int IceServerCount;internal nint Proxy,BindAddress;internal int CertificateType;
        internal nint CertificateFile,KeyFile,KeyPass;
        internal int TransportPolicy;
        [MarshalAs(UnmanagedType.I1)]internal bool IceTcp;
        [MarshalAs(UnmanagedType.I1)]internal bool UdpMux;
        [MarshalAs(UnmanagedType.I1)]internal bool DisableAutoNegotiation;
        [MarshalAs(UnmanagedType.I1)]internal bool ForceMedia;
        internal ushort PortStart,PortEnd;
        internal int Mtu,MaximumMessage;
        [MarshalAs(UnmanagedType.I1)]internal bool DisableFingerprintVerification;
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate int Create(ref Configuration config);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate int IdCall(int id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate int TextCall(int id,[MarshalAs(UnmanagedType.LPUTF8Str)]string text);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate int DescriptionCall(int id,[MarshalAs(UnmanagedType.LPUTF8Str)]string sdp,
        [MarshalAs(UnmanagedType.LPUTF8Str)]string type);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate int BufferCall(int id,[Out]byte[] buffer,int size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate int PairCall(int id,[Out]byte[] local,int localSize,[Out]byte[] remote,int remoteSize);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate int SendCall(int id,byte[] bytes,int size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate void StateCallback(int id,int state,nint user);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate void ChannelCallback(int peer,int channel,nint user);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate void SimpleCallback(int id,nint user);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate void MessageCallback(int id,nint message,int size,nint user);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate int StateSet(int id,StateCallback callback);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate int ChannelSet(int id,ChannelCallback callback);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate int SimpleSet(int id,SimpleCallback callback);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]internal delegate int MessageSet(int id,MessageCallback callback);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)][return:MarshalAs(UnmanagedType.I1)]internal delegate bool BoolCall(int id);
    private readonly nint library;
    internal readonly Create CreatePeer;
    internal readonly IdCall ClosePeer,DeletePeer,DeleteChannel,Buffered;
    internal readonly TextCall LocalDescription,CreateChannel;
    internal readonly DescriptionCall RemoteDescription;
    internal readonly BufferCall GetDescription,GetLabel;
    internal readonly PairCall CandidatePair;
    internal readonly SendCall Send;
    internal readonly StateSet State,Gathering;
    internal readonly ChannelSet OnChannel;
    internal readonly SimpleSet OnOpen,OnClosed;
    internal readonly MessageSet OnMessage;
    internal readonly BoolCall IsOpen;
    private T Bind<T>(string symbol)where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library,symbol));
    internal T Function<T>(string symbol)where T:Delegate=>Bind<T>(symbol);
    private static readonly object instanceGate=new();
    private static WebRtcApi? instance;
    internal static WebRtcApi Get(){lock(instanceGate)return instance??=new WebRtcApi();}
    internal static bool Available()
    {
        string path=Path.Combine(AppContext.BaseDirectory,"datachannel.dll"),metadata=Path.Combine(AppContext.BaseDirectory,"datachannel.runtime.json");
        if(!File.Exists(path)||!File.Exists(metadata))return false;
        try
        {
            if(new FileInfo(metadata).Length>4096||new FileInfo(path).Length is <1024 or >33554432||
                File.GetAttributes(metadata).HasFlag(FileAttributes.ReparsePoint)||File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))return false;
            using var manifest=JsonDocument.Parse(File.ReadAllBytes(metadata));var root=manifest.RootElement;
            if(root.GetProperty("version").GetString()!="v0.25.0"||
                root.GetProperty("architecture").GetString()!=RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant())return false;
            string? hash=root.GetProperty("binarySha256").GetString();
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            return string.Equals(Convert.ToHexString(SHA256.HashData(stream)),hash,StringComparison.OrdinalIgnoreCase);
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException){return false;}
    }
    private WebRtcApi()
    {
        if(!Available())throw new IOException(I18n.Diagnostic("Set up WebRTC runtime in the device releases.", "69330d95d793"));
        library=NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory,"datachannel.dll"));
        try
        {
            CreatePeer=Bind<Create>("rtcCreatePeerConnection");ClosePeer=Bind<IdCall>("rtcClosePeerConnection");
            DeletePeer=Bind<IdCall>("rtcDeletePeerConnection");DeleteChannel=Bind<IdCall>("rtcDeleteDataChannel");
            Buffered=Bind<IdCall>("rtcGetBufferedAmount");LocalDescription=Bind<TextCall>("rtcSetLocalDescription");
            CreateChannel=Bind<TextCall>("rtcCreateDataChannel");RemoteDescription=Bind<DescriptionCall>("rtcSetRemoteDescription");
            GetDescription=Bind<BufferCall>("rtcGetLocalDescription");GetLabel=Bind<BufferCall>("rtcGetDataChannelLabel");
            CandidatePair=Bind<PairCall>("rtcGetSelectedCandidatePair");Send=Bind<SendCall>("rtcSendMessage");
            State=Bind<StateSet>("rtcSetStateChangeCallback");Gathering=Bind<StateSet>("rtcSetGatheringStateChangeCallback");
            OnChannel=Bind<ChannelSet>("rtcSetDataChannelCallback");OnOpen=Bind<SimpleSet>("rtcSetOpenCallback");
            OnClosed=Bind<SimpleSet>("rtcSetClosedCallback");OnMessage=Bind<MessageSet>("rtcSetMessageCallback");IsOpen=Bind<BoolCall>("rtcIsOpen");
        }
        catch{NativeLibrary.Free(library);throw;}
    }
    internal static void Check(int result){if(result<0)throw new IOException((I18n.Diagnostic("WebRTC runtime reports error", "8a6e98e9bc84") + " ")+result+".");}
    internal static string String(byte[] buffer)
    {
        int end=Array.IndexOf(buffer,(byte)0);if(end<0)end=buffer.Length;
        return new UTF8Encoding(false,true).GetString(buffer,0,end);
    }
}

internal static class WebRtcSdp
{
    internal static string Fingerprint(string sdp)
    {
        var lines=sdp.Split('\n').Select(line=>line.TrimEnd('\r')).Where(line=>line.StartsWith("a=fingerprint:",StringComparison.Ordinal)).ToArray();
        if(lines.Length==0||lines.Any(line=>!line.StartsWith("a=fingerprint:sha-256 ",StringComparison.OrdinalIgnoreCase)))
            throw new FormatException(I18n.Diagnostic("WebRTC offers require a SHA-256 certificate fingerprint.", "60ae21ec7f95"));
        var pins=lines.Select(line=>LocalSendProtocol.Pin(line["a=fingerprint:sha-256 ".Length..])).Distinct().ToArray();
        if(pins.Length!=1)throw new FormatException(I18n.Diagnostic("WebRTC offers different fingerprints.", "b22af9a73f4b"));return pins[0];
    }
    internal static IPAddress Candidate(string raw)
    {
        string text=raw.Trim();if(text.StartsWith("a=",StringComparison.Ordinal))text=text[2..];
        if(text.StartsWith("candidate:",StringComparison.OrdinalIgnoreCase))text=text[10..];
        var fields=text.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(fields.Length<8||fields[1]!="1"||!fields[2].Equals("udp",StringComparison.OrdinalIgnoreCase)||
            fields[6]!="typ"||fields[7]!="host"||!IPAddress.TryParse(fields[4],out var address)||
            !int.TryParse(fields[5],out int port)||port is <1 or >65535)throw new FormatException(I18n.Diagnostic("WebRTC requires a direct UDP host candidate.", "f0abd8f730d8"));
        return address;
    }
    internal static string Validate(string sdp,LocalLink link,IPAddress expected,bool remote)
    {
        if(sdp.Length is <1 or >65536||sdp.Any(c=>char.IsControl(c)&&c is not ('\r' or '\n')))
            throw new FormatException(I18n.Diagnostic("Invalid WebRTC offer.", "cae044417db2"));
        string[] lines=sdp.Split('\n',StringSplitOptions.RemoveEmptyEntries).Select(line=>line.TrimEnd('\r')).ToArray();
        if(lines.Length>400||lines.Any(line=>line.Length>4096))throw new FormatException(I18n.Diagnostic("WebRTC offer is too big.", "e873169a7a29"));
        var media=lines.Where(line=>line.StartsWith("m=",StringComparison.Ordinal)).ToArray();
        if(media.Length!=1||!media[0].StartsWith("m=application ",StringComparison.Ordinal)||
            !media[0].Contains("UDP/DTLS/SCTP webrtc-datachannel",StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("WebRTC offer must contain exactly one data channel.", "f1101cc3a546"));
        bool Matches(IPAddress address)=>remote?link.IsPeer(address,expected):
            address.AddressFamily==link.Family&&address.GetAddressBytes().AsSpan().SequenceEqual(expected.GetAddressBytes());
        var candidates=lines.Where(line=>line.StartsWith("a=candidate:",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(candidates.Length is <1 or >16||candidates.Any(candidate=>!Matches(Candidate(candidate)))||
            lines.Any(line=>line.StartsWith("a=remote-candidates:",StringComparison.OrdinalIgnoreCase)))
            throw new FormatException(I18n.Diagnostic("WebRTC offers contain a candidate outside the selected private address pair.", "79629704ff36"));
        foreach(var line in lines.Where(line=>line.StartsWith("c=",StringComparison.Ordinal)))
        {
            string[] words=line.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            if(words.Length!=3||!IPAddress.TryParse(words[2],out var address)||
                !address.Equals(IPAddress.Any)&&!address.Equals(IPAddress.IPv6Any)&&!Matches(address))
                throw new FormatException(I18n.Diagnostic("WebRTC offer contains another connection address.", "f7a5f1b30201"));
        }
        if(!lines.Any(line=>line.StartsWith("a=ice-ufrag:",StringComparison.Ordinal))||
            !lines.Any(line=>line.StartsWith("a=ice-pwd:",StringComparison.Ordinal)))throw new FormatException("WebRTC-ICE access is missing.");
        return Fingerprint(sdp);
    }
}

internal sealed class WebRtcNative:IAsyncDisposable
{
    private readonly WebRtcApi api;
    private readonly LocalLink link;
    private readonly IPAddress peer;
    private readonly int connection;
    private readonly Channel<byte[]> inbound=Channel.CreateBounded<byte[]>(new BoundedChannelOptions(48){SingleReader=true,SingleWriter=false,FullMode=BoundedChannelFullMode.Wait});
    private readonly TaskCompletionSource<bool> gathering=new(TaskCreationOptions.RunContinuationsAsynchronously),
        opened=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly WebRtcApi.StateCallback stateCallback,gatherCallback;
    private readonly WebRtcApi.ChannelCallback channelCallback;
    private readonly WebRtcApi.SimpleCallback openCallback,closeCallback;
    private readonly WebRtcApi.MessageCallback messageCallback;
    private readonly CancellationTokenSource stop;
    private int channel=-1,disposed;
    internal WebRtcNative(LocalLink link,IPAddress peer,bool offer,CancellationToken owner)
    {
        OfflineTestGuard.RequireLive("Private WebRTC connection");
        this.link=link;this.peer=peer;api=WebRtcApi.Get();stop=CancellationTokenSource.CreateLinkedTokenSource(owner);
        stateCallback=(_,state,_)=>{if(state is 4 or 5)Fail("WebRTC connection has been terminated.");};
        gatherCallback=(_,state,_)=>{if(state==2)gathering.TrySetResult(true);};
        channelCallback=(_,id,_)=>Register(id);
        openCallback=(id,_)=>{if(id==Volatile.Read(ref channel))opened.TrySetResult(true);};
        closeCallback=(id,_)=>{if(id==Volatile.Read(ref channel))Fail("WebRTC data channel has been terminated.");};
        messageCallback=(id,message,size,_)=>Message(id,message,size);
        nint bind=Marshal.StringToCoTaskMemUTF8(link.Address.ToString());
        try
        {
            var config=new WebRtcApi.Configuration{BindAddress=bind,DisableAutoNegotiation=true,MaximumMessage=65536};
            connection=api.CreatePeer(ref config);WebRtcApi.Check(connection);
        }
        catch{stop.Dispose();throw;}
        finally{Marshal.FreeCoTaskMem(bind);}
        try
        {
            WebRtcApi.Check(api.State(connection,stateCallback));WebRtcApi.Check(api.Gathering(connection,gatherCallback));
            WebRtcApi.Check(api.OnChannel(connection,channelCallback));
            if(offer)
            {
                int id=api.CreateChannel(connection,"multitunneldl-file-v1");WebRtcApi.Check(id);Register(id);
            }
        }
        catch{api.DeletePeer(connection);stop.Dispose();throw;}
    }
    private void Fail(string message)
    {
        if(Volatile.Read(ref disposed)!=0)return;
        var error=new IOException(message);opened.TrySetException(error);gathering.TrySetException(error);inbound.Writer.TryComplete(error);
        try{stop.Cancel();}catch(ObjectDisposedException){}
    }
    private void Register(int id)
    {
        if(Volatile.Read(ref disposed)!=0)return;
        try
        {
            byte[] label=new byte[128];WebRtcApi.Check(api.GetLabel(id,label,label.Length));
            if(WebRtcApi.String(label)!="multitunneldl-file-v1"||Interlocked.CompareExchange(ref channel,id,-1)!=-1)
            {Fail("WebRTC counterpart has opened an unexpected data channel.");return;}
            WebRtcApi.Check(api.OnMessage(id,messageCallback));WebRtcApi.Check(api.OnOpen(id,openCallback));WebRtcApi.Check(api.OnClosed(id,closeCallback));
            if(api.IsOpen(id))opened.TrySetResult(true);
        }
        catch{Fail("WebRTC data channel could not be set up.");}
    }
    private void Message(int id,nint pointer,int size)
    {
        if(Volatile.Read(ref disposed)!=0||id!=Volatile.Read(ref channel))return;
        try
        {
            if(size<=0||size>65536||pointer==0){Fail("Invalid WebRTC file message.");return;}
            byte[] data=new byte[size];Marshal.Copy(pointer,data,0,size);
            if(!inbound.Writer.TryWrite(data))Fail("WebRTC reception buffer is full.");
        }
        catch{Fail("WebRTC file message could not be adopted.");}
    }
    internal async Task<string> Local(bool offer,CancellationToken token)
    {
        WebRtcApi.Check(api.LocalDescription(connection,offer?"offer":"answer"));
        await gathering.Task.WaitAsync(TimeSpan.FromSeconds(20),token).ConfigureAwait(false);
        byte[] buffer=new byte[65536];WebRtcApi.Check(api.GetDescription(connection,buffer,buffer.Length));
        string sdp=WebRtcApi.String(buffer);_=WebRtcSdp.Validate(sdp,link,link.Address,false);return sdp;
    }
    internal void Remote(string sdp,bool offer)
    {link.RequireAvailable();_=WebRtcSdp.Validate(sdp,link,peer,true);WebRtcApi.Check(api.RemoteDescription(connection,sdp,offer?"offer":"answer"));}
    internal async Task Ready(CancellationToken token)
    {
        await opened.Task.WaitAsync(TimeSpan.FromSeconds(45),token).ConfigureAwait(false);
        byte[] local=new byte[2048],remote=new byte[2048];
        WebRtcApi.Check(api.CandidatePair(connection,local,local.Length,remote,remote.Length));
        var localAddress=WebRtcSdp.Candidate(WebRtcApi.String(local));var remoteAddress=WebRtcSdp.Candidate(WebRtcApi.String(remote));
        if(!localAddress.GetAddressBytes().AsSpan().SequenceEqual(link.Address.GetAddressBytes())||!link.IsPeer(remoteAddress,peer))
            throw new IOException(I18n.Diagnostic("WebRTC has selected a different address pair.", "dfc6dace3d11"));
    }
    internal async Task Send(byte[] message,CancellationToken token)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);linked.CancelAfter(TimeSpan.FromSeconds(30));
        int id=Volatile.Read(ref channel);
        if(id<0||!api.IsOpen(id)||message.Length>65536)throw new IOException(I18n.Diagnostic("WebRTC data channel is not available.", "a9e980a534b7"));
        while(api.Buffered(id)>512*1024)await Task.Delay(20,linked.Token).ConfigureAwait(false);
        linked.Token.ThrowIfCancellationRequested();link.RequireAvailable();WebRtcApi.Check(api.Send(id,message,message.Length));
    }
    internal async Task<byte[]> Read(CancellationToken token)
    {using var linked=CancellationTokenSource.CreateLinkedTokenSource(token,stop.Token);return await inbound.Reader.ReadAsync(linked.Token).ConfigureAwait(false);}
    public ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref disposed,1)==0)
        {
            stop.Cancel();inbound.Writer.TryComplete();int id=Interlocked.Exchange(ref channel,-1);
            if(id>=0)api.DeleteChannel(id);api.ClosePeer(connection);api.DeletePeer(connection);stop.Dispose();
            GC.KeepAlive(stateCallback);GC.KeepAlive(gatherCallback);GC.KeepAlive(channelCallback);GC.KeepAlive(messageCallback);GC.KeepAlive(openCallback);GC.KeepAlive(closeCallback);
        }
        return ValueTask.CompletedTask;
    }
}
