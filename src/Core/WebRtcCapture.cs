using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record WebRtcCaptureDevice(string Id,string Name,string Kind,int? Width=null,int? Height=null);
public sealed record WebRtcCaptureChoice(string? Screen=null,string? Camera=null,string? Audio=null,bool Cursor=true);
internal sealed record WebRtcCaptureInput(WebRtcCaptureDevice View,string Selector,int X=0,int Y=0);

internal sealed class WebRtcCaptureLease:IDisposable
{
    private int disposed;
    internal bool Active=>Volatile.Read(ref disposed)==0;
    public void Dispose()=>Interlocked.Exchange(ref disposed,1);
}

internal sealed record WebRtcCaptureSource(WebRtcCaptureInput? Video,WebRtcCaptureInput? Audio,bool Cursor)
{
    internal string Name=>string.Join(" · ",new[]{Video?.View.Name,Audio?.View.Name}.Where(value=>value!=null));
    internal bool Available()=>Video?.View.Kind!="screen"||WebRtcCaptureInventory.Screens().Contains(Video);
    internal (string Video,string Audio) AddInputs(Action<string[]> add,int fps=30)
    {
        static string Number(int value)=>value.ToString(CultureInfo.InvariantCulture);
        string videoMap="0:v:0",audioMap="0:a:0";
        if(Video is {View.Kind:"screen"} screen)
        {
            add(["-thread_queue_size","64","-f","gdigrab","-framerate",Number(Math.Clamp(fps,15,60)),"-draw_mouse",Cursor?"1":"0","-show_region","1",
                "-offset_x",Number(screen.X),"-offset_y",Number(screen.Y),"-video_size",
                Number(screen.View.Width!.Value)+"x"+Number(screen.View.Height!.Value),"-use_wallclock_as_timestamps","1","-i","desktop"]);
            if(Audio!=null)
            {
                add(["-thread_queue_size","128","-f","dshow","-use_wallclock_as_timestamps","1","-isync","0","-i","audio="+Audio.Selector]);
                audioMap="1:a:0";
            }
        }
        else
        {
            string input=string.Join(':',new[]{Video==null?null:"video="+Video.Selector,Audio==null?null:"audio="+Audio.Selector}.Where(value=>value!=null));
            add(["-thread_queue_size","128","-f","dshow","-use_wallclock_as_timestamps","1","-i",input]);
        }
        return (videoMap,audioMap);
    }
}

internal static class WebRtcCaptureInventory
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect{public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct MonitorInfo
    {
        public uint Size;
        public Rect Monitor,Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]public string Device;
    }
    private delegate bool MonitorCallback(nint monitor,nint dc,nint bounds,nint parameter);
    [DllImport("user32.dll")]private static extern bool EnumDisplayMonitors(nint dc,nint clip,MonitorCallback callback,nint parameter);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,EntryPoint="GetMonitorInfoW")]private static extern bool GetMonitorInfo(nint monitor,ref MonitorInfo info);
    [DllImport("user32.dll")]private static extern nint SetThreadDpiAwarenessContext(nint context);
    private static string Id(string kind,string selector)=>kind+"-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(selector)))[..24];
    internal static WebRtcCaptureInput[] Screens()
    {
        if(!OperatingSystem.IsWindows()||!Environment.UserInteractive)return [];
        var list=new List<WebRtcCaptureInput>();
        nint previous=SetThreadDpiAwarenessContext(new nint(-4));
        try
        {
            if(!EnumDisplayMonitors(0,0,(monitor,_,_,_)=>
            {
                var info=new MonitorInfo{Size=(uint)Marshal.SizeOf<MonitorInfo>(),Device=""};
                if(!GetMonitorInfo(monitor,ref info))return true;
                int width=info.Monitor.Right-info.Monitor.Left,height=info.Monitor.Bottom-info.Monitor.Top;
                if(width is <160 or >16384||height is <90 or >16384||string.IsNullOrWhiteSpace(info.Device))return true;
                string name=info.Device+" · "+width+" × "+height;
                if((info.Flags&1)!=0)name+=" · Main screen";
                list.Add(new(new(Id("screen",info.Device),name,"screen",width,height),info.Device,info.Monitor.Left,info.Monitor.Top));
                return list.Count<32;
            },0)&&list.Count<32)
                return [];
            return list.ToArray();
        }
        finally{if(previous!=0)SetThreadDpiAwarenessContext(previous);}
    }
    private static WebRtcCaptureInput[] ParseDevices(string text)
    {
        var entries=new List<WebRtcCaptureInput>();
        string? name=null,kind=null;
        foreach(string line in text.Split('\n'))
        {
            if(!line.Contains("[dshow @ ",StringComparison.Ordinal))continue;
            int end=line.IndexOf("] ",StringComparison.Ordinal);if(end<0)continue;
            string content=line[(end+2)..].Trim();
            var item=Regex.Match(content,"^\u0022(?<name>[^\u0022]{1,250})\u0022 \\((?<kind>video|audio)\\)$",RegexOptions.CultureInvariant);
            if(item.Success)
            {
                name=item.Groups["name"].Value;kind=item.Groups["kind"].Value=="video"?"camera":"audio";
                continue;
            }
            var alternative=Regex.Match(content,"^Alternative name \u0022(?<id>[^\u0022]{1,1024})\u0022$",RegexOptions.CultureInvariant);
            if(alternative.Success&&name!=null&&kind!=null)
            {
                string selector=alternative.Groups["id"].Value;
                // The DirectShow input string uses colons as stream separators.
                if(!selector.Any(value=>char.IsControl(value)||value==':'||value=='"')&&selector.StartsWith("@device_",StringComparison.Ordinal))
                    entries.Add(new(new(Id(kind,selector),name,kind),selector));
            }
            name=null;kind=null;
            if(entries.Count>=256)break;
        }
        return entries.DistinctBy(value=>value.View.Id).ToArray();
    }
    internal static async Task<WebRtcCaptureInput[]> Read(string ffmpeg,CancellationToken token)
    {
        var screens=Screens();
        if(!OperatingSystem.IsWindows()||!Environment.UserInteractive)return screens;
        string executable=MediaMuxer.LocalExecutable(ffmpeg);
        if(executable.Length==0)return screens;
        var info=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
            WorkingDirectory=Path.GetDirectoryName(executable)!};
        foreach(string option in new[]{"-hide_banner","-nostdin","-protocol_whitelist","file,pipe","-list_devices","true","-f","dshow","-i","dummy"})
            info.ArgumentList.Add(option);
        using var job=ManagedHelperProcess.CreateJob();
        using var process=ManagedHelperProcess.Start(info,"DirectShow device list could not be read.",job);
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var stdout=process.StandardOutput.BaseStream.CopyToAsync(Stream.Null,timeout.Token);
        try
        {
            byte[] result=await Torrent.ReadBounded(process.StandardError.BaseStream,256*1024,timeout.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return [..screens,..ParseDevices(Encoding.UTF8.GetString(result))];
        }
        finally
        {
            await timeout.CancelAsync().ConfigureAwait(false);
            job.Dispose();
            await stdout.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
    internal static WebRtcCaptureSource Resolve(WebRtcCaptureChoice choice,WebRtcCaptureInput[] inventory,bool video,bool audio)
    {
        if(choice.Screen!=null&&choice.Camera!=null||video!=(choice.Screen!=null||choice.Camera!=null)||audio!=(choice.Audio!=null))
            throw new FormatException(I18n.Diagnostic("Select the screen or camera as well as the desired sound source.", "006ed2c4cdd1"));
        WebRtcCaptureInput? Get(string? id,string kind)
        {
            if(id==null)return null;
            return inventory.SingleOrDefault(value=>value.View.Id==id&&value.View.Kind==kind)??throw new FormatException(I18n.Diagnostic("The selected recording device is not available.", "19115cd6f8b3"));
        }
        var result=new WebRtcCaptureSource(Get(choice.Screen,"screen")??Get(choice.Camera,"camera"),Get(choice.Audio,"audio"),choice.Cursor);
        if(!result.Available())throw new IOException(I18n.Diagnostic("The selected screen has been changed.", "866cd3972e9b"));
        return result;
    }
}
