using System.Runtime.InteropServices;
using System.Text;

namespace MultiTunnelDL.Core;

// Optional Npcap adapter. Uses an existing raw 802.11/radiotap interface on
// a single fixed channel. No installation, operating-mode switch, WLAN
// configuration, scanning API, or unrestricted packet export is performed.
internal sealed class AwdlNpcapRadio:IAwdlRadio
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint OpenCall([MarshalAs(UnmanagedType.LPStr)]string name,int snap,int promiscuous,int timeout,[Out]byte[] error);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void CloseCall(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int TypeCall(nint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ModeCall(nint handle,int mode,[Out]byte[] error);
    [StructLayout(LayoutKind.Sequential)]
    private struct BpfProgram{internal uint Length;internal nint Instructions;}
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CompileCall(nint handle,out BpfProgram program,[MarshalAs(UnmanagedType.LPStr)]string expression,int optimize,uint mask);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int FilterCall(nint handle,ref BpfProgram program);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void FreeCall(ref BpfProgram program);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int NextCall(nint handle,out nint header,out nint packet);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int InjectCall(nint handle,[In]byte[] packet,nuint length);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint ErrorCall(nint handle);
    private readonly nint module;
    private readonly CloseCall close;
    private readonly NextCall next;
    private readonly InjectCall inject;
    private readonly ErrorCall error;
    private readonly AwdlMonitorCard card;
    private nint receive,transmit;
    private long lastCheck;
    private readonly object checkGate=new();
    public int Channel=>card.Channel;
    public int Width=>20;
    internal AwdlNpcapRadio(string library,AwdlMonitorCard card)
    {
        OfflineTestGuard.RequireLive("AWDL-Npcap-Rohfunk");
        this.card=AwdlMonitorInventory.Require(card.InterfaceId,card.Channel);
        if(this.card!=card)throw new IOException(I18n.Diagnostic("The confirmed monitor radio card has been changed.", "3e17851ce6a3"));
        if(!string.Equals(Path.GetFullPath(library),AwdlMonitorInventory.LibraryPath,StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Select the existing Windows Npcap runtime.", "c0e735ec84a8"));
        module=NativeLibrary.Load(library,typeof(AwdlNpcapRadio).Assembly,
            DllImportSearchPath.System32|DllImportSearchPath.UseDllDirectoryForDependencies);
        try
        {
            close=Function<CloseCall>("pcap_close");next=Function<NextCall>("pcap_next_ex");
            inject=Function<InjectCall>("pcap_inject");error=Function<ErrorCall>("pcap_geterr");
            receive=Open();transmit=Open();
            CheckCard(true);
        }
        catch
        {
            if(receive!=0)close!(receive);
            if(transmit!=0)close!(transmit);
            NativeLibrary.Free(module);throw;
        }
    }
    private T Function<T>(string name)where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(module,name));
    private string Error(nint handle)=>TvLibrary.Title(Marshal.PtrToStringAnsi(error(handle))??"Npcap error",180);
    private nint Open()
    {
        var open=Function<OpenCall>("pcap_open_live");var type=Function<TypeCall>("pcap_datalink");
        var mode=Function<ModeCall>("pcap_setnonblock");var compile=Function<CompileCall>("pcap_compile");
        var filter=Function<FilterCall>("pcap_setfilter");var free=Function<FreeCall>("pcap_freecode");
        byte[] message=new byte[256];
        string name=@"\Device\NPF_{"+card.InterfaceId+"}";
        nint handle=open(name,16384,0,1,message);
        if(handle==0)throw new IOException((I18n.Diagnostic("Npcap monitor interface could not be opened.", "136e53668e22") + " ")+TvLibrary.Title(Encoding.UTF8.GetString(message).TrimEnd('\0'),180));
        try
        {
            const int Radiotap=127;
            if(type(handle)!=Radiotap)throw new IOException(I18n.Diagnostic("Npcap does not report raw 802.11/Radiotap mode.", "206cd0a10c51"));
            if(compile(handle,out var program,"wlan addr3 00:25:00:ff:94:73",1,uint.MaxValue)!=0)
                throw new IOException((I18n.Diagnostic("AWDL raw radio filter could not be created.", "cedb24b87399") + " ")+Error(handle));
            try{if(filter(handle,ref program)!=0)throw new IOException((I18n.Diagnostic("AWDL raw filter could not be activated.", "9a647e35f2f3") + " ")+Error(handle));}
            finally{free(ref program);}
            if(mode(handle,1,message)!=0)throw new IOException(I18n.Diagnostic("Npcap non-lock mode could not be opened.", "835aaaa88529"));
            return handle;
        }
        catch{close(handle);throw;}
    }
    private void CheckCard(bool force=false)
    {
        lock(checkGate)
        {
            long now=Environment.TickCount64;
            if(!force&&now-lastCheck<1500)return;
            if(AwdlMonitorInventory.Require(card.InterfaceId,card.Channel)!=card)
                throw new IOException(I18n.Diagnostic("The dedicated AWDL monitor radio card has been modified.", "a9c661ed4ca3"));
            lastCheck=now;
        }
    }
    public async Task<AwdlRadioSample> Receive(CancellationToken token)
    {
        while(!token.IsCancellationRequested)
        {
            CheckCard();int result=next(receive,out nint header,out nint packet);
            if(result==0){await Task.Delay(2,token).ConfigureAwait(false);continue;}
            if(result!=1||header==0||packet==0)throw new IOException((I18n.Diagnostic("Npcap AWDL reception is terminated.", "a2a6a53ee825") + " ")+Error(receive));
            // Windows timeval uses two 32-bit longs even in a 64-bit process.
            int captured=Marshal.ReadInt32(header,8),original=Marshal.ReadInt32(header,12);
            if(captured<32||captured>16384||captured!=original)continue;
            uint seconds=unchecked((uint)Marshal.ReadInt32(header,0)),micros=unchecked((uint)Marshal.ReadInt32(header,4));
            long capturedAt=AwdlTime.CaptureTime(seconds,micros);
            byte[] bytes=new byte[captured];Marshal.Copy(packet,bytes,0,captured);return new(bytes,capturedAt);
        }
        throw new OperationCanceledException(token);
    }
    public Task Tune(byte channel,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(channel!=Channel)throw new IOException(I18n.Diagnostic("The prepared Npcap monitor mode uses exactly one channel.", "3358dddf23f9"));
        CheckCard();return Task.CompletedTask;
    }
    public Task Transmit(byte[] bytes,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();CheckCard();
        if(bytes.Length is <32 or >16384||inject(transmit,bytes,(nuint)bytes.Length)!=bytes.Length)
            throw new IOException((I18n.Diagnostic("This radio card has not confirmed the AWDL raw radio transmission.", "26be5be6c096") + " ")+Error(transmit));
        return Task.CompletedTask;
    }
    public void Dispose()
    {
        if(receive!=0){close(receive);receive=0;}
        if(transmit!=0){close(transmit);transmit=0;}
        NativeLibrary.Free(module);
    }
}
