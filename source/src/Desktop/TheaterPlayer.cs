using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Globalization;
using System.Collections.Concurrent;
using MultiTunnelDL.Core;

internal interface IPlaybackDevice : IDisposable
{
    int Duration{get;}
    bool Muted{get;}
    string Explanation{get;}
    int Position{get;}
    bool Stopped{get;}
    void Peaks(int position,Span<float> values);
    void Move(int value,bool play);
    int Pause();
    void Fit(Size area);
}

// Each instance uses a private mtdl:// protocol. Only its own two exact stream
// identifiers can be opened. Never expose provider URLs or credentials to mpv.
internal sealed partial class TheaterPlayer : IPlaybackDevice
{
    private const string Digest="0CDEA144D82472C0FA7B74E6184D30CBEA123D2BCAD9F4F8DEC9BDED4FCCB62A";
    private const UnmanagedType Utf8=UnmanagedType.LPUTF8Str;
    private const CallingConvention C=CallingConvention.Cdecl;
    [StructLayout(LayoutKind.Sequential)]
    private struct Info { public nint Cookie,Read,Seek,Size,Close,Cancel; }
    [UnmanagedFunctionPointer(C)] private delegate nint Create();
    [UnmanagedFunctionPointer(C)] private delegate uint Version();
    [UnmanagedFunctionPointer(C)] private delegate int Init(nint handle);
    [UnmanagedFunctionPointer(C)] private delegate void Destroy(nint handle);
    [UnmanagedFunctionPointer(C)] private delegate int Set(nint handle,[MarshalAs(Utf8)]string name,[MarshalAs(Utf8)]string value);
    [UnmanagedFunctionPointer(C)] private delegate int Get(nint handle,[MarshalAs(Utf8)]string name,int format,out long value);
    [UnmanagedFunctionPointer(C)] private delegate nint Event(nint handle,double timeout);
    [UnmanagedFunctionPointer(C)] private delegate int Command(nint handle,ulong userdata,nint args);
    [UnmanagedFunctionPointer(C)] private delegate int Register(nint handle,[MarshalAs(Utf8)]string scheme,nint data,Open open);
    [UnmanagedFunctionPointer(C)] private delegate int Open(nint data,nint uri,out Info info);
    [UnmanagedFunctionPointer(C)] private delegate long Read(nint cookie,nint buffer,ulong size);
    [UnmanagedFunctionPointer(C)] private delegate long Seek(nint cookie,long offset);
    [UnmanagedFunctionPointer(C)] private delegate long SizeOf(nint cookie);
    [UnmanagedFunctionPointer(C)] private delegate void Done(nint cookie);
    private static readonly Lazy<nint> Native=new(()=>
    {
        string path=Path.Combine(AppContext.BaseDirectory,"libmpv-2.dll");
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(!Environment.Is64BitProcess || file.Length!=123267584 ||
            (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0 || Convert.ToHexString(SHA256.HashData(file))!=Digest)
            throw new IOException(I18n.Get("The installed video player does not fit this version.", "1454e38eaac0"));
        return NativeLibrary.Load(path,typeof(TheaterPlayer).Assembly,DllImportSearchPath.System32);
    });
    private static T Fn<T>(string name) where T:Delegate=>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(Native.Value,"mpv_"+name));
    private readonly Set set=Fn<Set>("set_property_string");
    private readonly Get get=Fn<Get>("get_property");
    private readonly Event poll=Fn<Event>("wait_event");
    private readonly Destroy shutdown=Fn<Destroy>("terminate_destroy");
    private readonly string? file;
    private readonly BroadcastSink? live;
    private readonly Open opening;
    private readonly bool second;
    private IDisposable? videoPriority,enhancementPriority;
    private VideoGpuSession? gpuSession;
    private readonly ConcurrentQueue<string> gpuNotices=new();
    internal bool TakeGpuNotice(out string? text)=>gpuNotices.TryDequeue(out text);
    private Task effectsStopped=Task.CompletedTask;
    internal string? GpuError=>gpuSession?.Error;
    internal string? GpuWait=>gpuSession is { Ready:false } session ? session.Message : null;
    internal bool ReserveEnhancement()
    {
        var prefs=AiPreferences.Load();
        if(handle==0 || prefs.LocalDisabled || LocalUsers.Locked || OfflineTestGuard.IsSealed)return false;
        if(prefs.UsesScheduler && gpuSession==null)
        {
            OfflineTestGuard.RequireLive();
            string device=PlaybackDevice?.Vendor switch {0x10DE=>"nvidia",0x8086=>"intel",0x1002=>"amd",_=>"auto"};
            gpuSession=new VideoGpuSession(device);
        }
        if(gpuSession is {Ready:false})return false;
        enhancementPriority??=PlaybackPriority.StartVideo(enhancement:true);
        return !PlaybackPriority.Draining;
    }
    private void StopRenderer()
    {
        if(rtx==null)return;
        rtx.Stop();
        effectsStopped=effectsStopped.IsCompletedSuccessfully ? rtx.Completion : Task.WhenAll(effectsStopped,rtx.Completion);
        rtx=null;
    }
    internal void ReleaseEnhancement()
    {
        Interlocked.Exchange(ref enhancementPriority,null)?.Dispose();
        if(Interlocked.Exchange(ref gpuSession,null) is {} session)
        {
            session.End(effectsStopped);
            _=session.Completion.ContinueWith(_=>{
                if(session.ReleaseError is string error)gpuNotices.Enqueue(error);
            },TaskScheduler.Default);
        }
    }
    private nint handle;
    private bool ended,loaded,started,failed;
    private int waitingPosition;
    private bool wantPlay;
    private readonly ConcurrentDictionary<string,byte[]> externalCaptions=new(StringComparer.Ordinal);
    private static readonly Read read=ReadBlock;
    private static readonly Seek seek=Reposition;
    private static readonly SizeOf size=Length;
    private static readonly Done close=Release;
    private static readonly Done cancel=Interrupt;
    private sealed class Reader(Stream stream)
    {
        internal readonly Stream Stream=stream;
        internal readonly byte[] Buffer=new byte[65536];
    }
    private static Reader From(nint cookie)=>(Reader)GCHandle.FromIntPtr(cookie).Target!;
    private static long ReadBlock(nint cookie,nint buffer,ulong size)
    {
        try
        {
            var link=From(cookie);
            int n=link.Stream.Read(link.Buffer,0,(int)Math.Min((ulong)link.Buffer.Length,size));
            if(n>0)Marshal.Copy(link.Buffer,0,buffer,n);
            return n;
        }
        catch{return -1;}
    }
    private static long Reposition(nint cookie,long offset)
    {
        try{return offset<0?-1:From(cookie).Stream.Seek(offset,SeekOrigin.Begin);}
        catch{return -1;}
    }
    private static long Length(nint cookie)
    {
        try{return From(cookie).Stream.Length;}catch{return -1;}
    }
    private static void Release(nint cookie)
    {
        try{From(cookie).Stream.Dispose();}catch{}
        finally{GCHandle.FromIntPtr(cookie).Free();}
    }
    private static void Interrupt(nint cookie)
    {
        try
        {
            var stream=From(cookie).Stream;
            if(stream is BroadcastPipe pipe)pipe.Interrupt();
            else if(stream is ProtectedMediaStream media)media.Interrupt();
            else if(stream is ReaderMediaStream bookMedia)bookMedia.Interrupt();
        }
        catch{}
    }
    private int OpenStream(nint data,nint uri,out Info info)
    {
        info=default;
        try
        {
            string? name=Marshal.PtrToStringUTF8(uri);
            Stream? stream=name switch
            {
                "mtdl://media" when file!=null=>LocalShareFiles.Open(file,true),
                "mtdl://media"=>live?.Media,
                "mtdl://sound" when second=>live?.Audio,
                _ when name!=null && externalCaptions.TryGetValue(name,out var text)=>new MemoryStream(text,writable:false),
                _=>null
            };
            if(stream==null)return -13;
            info.Read=Marshal.GetFunctionPointerForDelegate(read);
            info.Close=Marshal.GetFunctionPointerForDelegate(close);
            info.Cancel=Marshal.GetFunctionPointerForDelegate(cancel);
            if(stream.CanSeek)
            {
                info.Seek=Marshal.GetFunctionPointerForDelegate(seek);
                info.Size=Marshal.GetFunctionPointerForDelegate(size);
            }
            info.Cookie=GCHandle.ToIntPtr(GCHandle.Alloc(new Reader(stream)));
            return 0;
        }
        catch{return -20;}
    }

    internal TheaterPlayer(nint parent,string? path,BroadcastSink? sink=null,bool split=false,bool video=true,string? audioContext=null)
    {
        if(parent==0 || (path==null)==(sink==null) || Fn<Version>("client_api_version")()>>16!=2)
            throw new IOException(I18n.Get("The video window is not available.", "03beb08b83b4"));
        file=path;live=sink;second=split;videoParent=parent;
        AudioContext=MediaAudioEffects.Context(audioContext??(video?"video":sink==null?"music":"radio"));
        opening=OpenStream;
        handle=Fn<Create>("create")();
        if(handle==0)throw new IOException(I18n.Get("The video player could not be started.", "f576477af97a"));
        try
        {
            if(video)videoPriority=PlaybackPriority.StartVideo();
            var option=Fn<Set>("set_option_string");
            void SetOption(string key,string value)
            {
                if(option(handle,key,value)<0)throw new IOException((I18n.Get("Player option not available ·", "94ab6e36d71f") + " ")+key);
            }
            SetOption("config","no");
            SetOption("load-scripts","no");
            SetOption("ytdl","no");
            SetOption("terminal","no");
            SetOption("osc","no");
            SetOption("input-default-bindings","no");
            SetOption("input-vo-keyboard","no");
            SetOption("audio-file-auto","no");
            SetOption("sub-auto","no");
            SetOption("autoload-files","no");
            SetOption("access-references","no");
            SetOption("demuxer","lavf");
            SetOption("demuxer-lavf-o","protocol_whitelist=mtdl");
            SetOption("idle","yes");
            SetOption("keep-open",sink==null?"yes":"no");
            SetOption("vo","gpu-next");
            SetOption("gpu-api","d3d11");
            SetOption("gpu-context","d3d11");
            if(video){
                PlaybackDevice=PlaybackAdapters.Select(DesktopAppearance.Current.PlaybackAdapter);
                if(PlaybackDevice!=null)option(handle,"d3d11-adapter",PlaybackDevice.Name);
            }
            SetOption("hwdec","auto-safe");
            SetOption("d3d11-warp","auto");
            SetOption("video-sync","audio");
            SetOption("framedrop","vo");
            if(!video)SetOption("vid","no");
            SetOption("wid",parent.ToInt64().ToString(CultureInfo.InvariantCulture));
            SetOption("cache","yes");
            SetOption("demuxer-max-bytes",sink==null?"64MiB":"24MiB");
            SetOption("demuxer-readahead-secs",sink==null?"4":"2");
            SetOption("cache-pause-initial","no");
            if(second)SetOption("audio-files","mtdl://sound");
            if(Fn<Init>("initialize")(handle)<0 || Fn<Register>("stream_cb_add_ro")(handle,"mtdl",0,opening)<0)
                throw new IOException(I18n.Get("The protected video input could not be opened.", "9f31ffec231d"));
            InitializeCaptions();
            InitializeLiveCaptions();
            InitializeAudioEffects();
            if(video)messages(handle,"v");
        }
        catch{Dispose();throw;}
    }

    private void Apply(string property,string value)
    {
        if(handle==0 || set(handle,property,value)<0)throw new IOException((I18n.Get("Playback option not available ·", "226a5de6ebad") + " ")+property);
    }
    private double Number(string property)=>handle!=0 && get(handle,property,5,out long bits)>=0 &&
        double.IsFinite(BitConverter.Int64BitsToDouble(bits))?BitConverter.Int64BitsToDouble(bits):0;
    private bool Flag(string property)=>handle!=0 && get(handle,property,3,out long bits)>=0 && (int)bits!=0;
    internal (int Width,int Height) Resolution=>((int)Number("width"),(int)Number("height"));
    internal bool HasVideo=>loaded && Number("width")>0;
    internal bool Ready=>loaded;
    internal bool Enhanced{get;private set;}
    internal bool Comparing{get;private set;}
    internal bool CanCompare=>Enhanced && !lightFilter && !RtxBound;
    private bool lightFilter;

    // Read the renderer's diagnostics on demand. Some drivers do not expose pass
    // names, so the absence of a name must not be reported as a successful 2x pass.
    internal string FilterInfo()
    {
        if(!Enhanced)return I18n.Get("image filters of:", "3fb9779fd018");
        if(lightFilter)return "Sparmodus";
        if(RtxBound)return rtx!.Rendered>0?$"GPU · Tonausgleich {correction} ms":I18n.Get("GPU · Launch is now underway", "80edfc77bb93");
        if(MotionBound)return I18n.Get("GPU intermediate images and detail filters", "78fa3c77c882");
        foreach(var type in new[]{"fresh","redraw"})
        {
            var prefix="vo-passes/"+type+"/";
            int count=(int)Math.Clamp(Number(prefix+"count"),0,48);
            if(count==0)continue;
            for(int i=0;i<count;i++)
            {
                var pass=Value(prefix+i+"/desc");
                if(pass.Contains("MTDL 2x",StringComparison.Ordinal))return "2x before the output";
                if(pass.Contains("MTDL detail",StringComparison.Ordinal))return "Detailed filter in display resolution";
            }
            break;
        }
        return Effect==VideoEffect.Native || Resolution.Width>1920 || Resolution.Height>1080?
            I18n.Get("Detailed filter selected", "fcfa71efda4a"):I18n.Get("Detailed filter or 2x depending on the window size", "3b17574eee21");
    }
    internal bool Error=>failed;
    internal bool Silent{get=>Flag("mute");set=>Apply("mute",value?"yes":"no");}
    internal int Volume{get=>(int)Number("volume");set=>Apply("volume",Math.Clamp(value,0,100).ToString(CultureInfo.InvariantCulture));}
    internal void AudioSpeed(double speed)
    {
        if(file==null || !double.IsFinite(speed) || speed is <.5 or >3)
            throw new FormatException(I18n.Get("The playback speed belongs to a local audio file.", "39033170ac7a"));
        Apply("audio-pitch-correction","yes");
        Apply("speed",speed.ToString("0.00",CultureInfo.InvariantCulture));
    }
    private readonly Dictionary<string,string> originalScaler=[];
    private void RestoreScaler()
    {
        foreach(var (key,value) in originalScaler)set(handle,key,value);
        originalScaler.Clear();
    }
    internal void Enhance(bool on,AiPreferences prefs,bool compare=false)
    {
        if(on){
            AiPreferences.RequireLocal();
            if(!ReserveEnhancement())throw new IOException(I18n.Get("Local AI is released.", "1d15f2c823ea"));
        }
        bool light=on && prefs.VideoLight;
        var selected=on && !light?Effect:VideoEffect.Adaptive;
        if(selected==VideoEffect.Motion && !SupportsEffect(selected))selected=Effect=VideoEffect.Native;
        bool pipeline=GpuEffect(selected) || selected==VideoEffect.LocalFrames;
        bool native=pipeline || selected is VideoEffect.Motion or VideoEffect.Native or VideoEffect.NvidiaVsr or VideoEffect.IntelVsr;
        bool super=on && !light && !native && prefs.VideoSupersample;
        bool smooth=on && !light && prefs.VideoSmooth && !pipeline && selected is not (VideoEffect.Motion or VideoEffect.AmdFrc);
        compare=on && !light && !pipeline && compare;
        string shader=on && !light && !pipeline?PlaybackShader.Prepare(prefs,compare,native,Look,Neural,selected==VideoEffect.Motion?Resolution.Width:0,Colors):"";
        try
        {
            if(handle==0)throw new ObjectDisposedException(nameof(TheaterPlayer));
            if(!Enhanced)
                foreach(var key in new[]{"scale","dscale","correct-downscaling","deband"})
                    if(Value(key) is {Length:>0} before)originalScaler[key]=before;
            if(on)
            {
                Apply("scale",light?"bilinear":super?"ewa_lanczossharp":"spline36");
                Apply("dscale",light?"bilinear":super?"lanczos":"mitchell");
                Apply("correct-downscaling",light?"no":"yes");
                // Debanding operates on both halves before the comparison shader.
                Apply("deband",!light && !compare && prefs.VideoDenoise?"yes":"no");
            }
            else RestoreScaler();
            shaderFailed=false;
            if(selected==VideoEffect.Motion)Apply("glsl-shaders",shader);
            BindEffect(selected);
            rtx?.Update(Look,Neural,prefs);
            if(selected!=VideoEffect.Motion)Apply("glsl-shaders",shader);
            Apply("video-sync",smooth?"display-resample":"audio");
            Apply("interpolation",smooth?"yes":"no");
            Enhanced=on;Comparing=compare;lightFilter=light;
            if(!on)ReleaseEnhancement();
            slowFrames=0;lastDrops=Number("frame-drop-count");
        }
        catch
        {
            if(handle==0)throw;
            RestoreScaler();
            if(IsProcessor(bound) || IsProcessor(selected))
            {
                DetachRtx();
                set(handle,"vf","");
                Effect=bound=VideoEffect.Adaptive;
                messages(handle,"warn");
            }
            set(handle,"glsl-shaders","");
            set(handle,"interpolation","no");
            set(handle,"video-sync","audio");
            Enhanced=Comparing=lightFilter=false;
            ReleaseEnhancement();
            throw;
        }
    }

    private void CommandAsync(params string[] values)=>CommandAsync(1,values);

    private void CommandAsync(ulong request,params string[] values)
    {
        var args=new nint[values.Length+1];
        var block=Marshal.AllocHGlobal(IntPtr.Size*args.Length);
        try
        {
            for(int i=0;i<values.Length;i++)args[i]=Marshal.StringToCoTaskMemUTF8(values[i]);
            Marshal.Copy(args,0,block,args.Length);
            if(Fn<Command>("command_async")(handle,request,block)<0)throw new IOException(I18n.Get("Player command failed.", "38fdb62d6ccc"));
        }
        finally
        {
            foreach(var arg in args)if(arg!=0)Marshal.FreeCoTaskMem(arg);
            Marshal.FreeHGlobal(block);
        }
    }
    internal void Pump()
    {
        if(handle==0)return;
        for(int i=0;i<128;i++)
        {
            nint message=poll(handle,0);
            int kind=Marshal.ReadInt32(message);
            if(kind==0)return;
            if(kind==2)ObserveRenderer(Marshal.ReadIntPtr(message,16));
            if(kind==8)
            {
                loaded=true;
                if(currentCaptionStyle.Enabled)ApplyCaptionStyle(currentCaptionStyle);
                if(CanSeek && waitingPosition>0 && waitingPosition<Duration)
                    SeekTo(waitingPosition);
                waitingPosition=0;
                Apply("pause",wantPlay?"no":"yes");
            }
            if(kind==7)
            {
                nint data=Marshal.ReadIntPtr(message,16);
                ended=true;
                failed=!loaded || (data!=0 && Marshal.ReadInt32(data)==4);
            }
            if(kind==5)
            {
                bool success=Marshal.ReadInt32(message,4)>=0;
                if(Marshal.ReadInt64(message,8)==2)CompleteCaption(success);
                else if(!success)failed=ended=true;
            }
        }
    }

    public int Duration=>Math.Max(1,(int)Math.Min(int.MaxValue,Number("duration")*1000));
    internal bool CanSeek=>file!=null || live?.CanSeek==true;
    public int Position=>loaded?(int)Math.Clamp(Number("time-pos")*1000,0,int.MaxValue):waitingPosition;
    public bool Stopped=>ended || (loaded && Flag("eof-reached"));
    public bool Muted=>false; // reserved for the WAV waveform preview
    public string Explanation=>"Direct3D 11";
    public void Peaks(int position,Span<float> values)=>values.Clear();
    public void Fit(Size area){} // The embedded video surface follows its parent HWND.
    public int Pause()
    {
        wantPlay=false;
        Apply("pause","yes");
        return Position;
    }
    internal void Resume()
    {
        wantPlay=true;
        Apply("pause","no");
    }
    private void SeekTo(int value)=>CommandAsync("seek",(value/1000.0).ToString("0.000",CultureInfo.InvariantCulture),"absolute+exact");
    public void Move(int value,bool play)
    {
        wantPlay=play;
        if(!loaded)waitingPosition=Math.Max(0,value);
        if(!started)
        {
            Apply("pause",CanSeek || !play?"yes":"no");
            CommandAsync("loadfile","mtdl://media","replace");
            started=true;
        }
        else
        {
            if(CanSeek && loaded && Math.Abs((long)value-Position)>75)SeekTo(value);
            Apply("pause",play?"no":"yes");
        }
    }
    public void Dispose()
    {
        DisposeLiveCaptions();
        StopRenderer();
        nint old=Interlocked.Exchange(ref handle,0);
        if(old==0)return;
        Interlocked.Exchange(ref videoPriority,null)?.Dispose();
        live?.Dispose();
        // A native child can synchronously send messages to the form during
        // teardown. Do not wait for that worker from the WinForms thread.
        var closing=Task.Run(()=>{shutdown(old);GC.KeepAlive(opening);});
        effectsStopped=Task.WhenAll(effectsStopped,closing);
        ReleaseEnhancement();
    }
}
