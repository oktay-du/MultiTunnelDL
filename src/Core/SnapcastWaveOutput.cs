using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace MultiTunnelDL.Core;

public sealed record SnapcastAudioDevice(int Id,string Name,int Channels,uint Formats);
public sealed record SnapcastAudioCapabilities(IReadOnlyList<SnapcastAudioDevice> Devices,IReadOnlyList<string> Codecs,bool CompressedCodecsInstalled,IReadOnlyList<string>? BroadcastCodecs=null);

// App-owned PCM playback. No mixer settings are changed. Buffers remain pinned
// until Windows reports WHDR_DONE or the app resets its own waveOut handle.
internal sealed class SnapcastWaveOutput:IDisposable
{
    [StructLayout(LayoutKind.Sequential,Pack=2)]
    private struct WaveFormat
    {
        internal ushort Tag,Channels;
        internal uint SamplesPerSecond,BytesPerSecond;
        internal ushort BlockAlign,Bits,Extra;
    }
    [StructLayout(LayoutKind.Sequential,Pack=2)]
    private struct WaveFormatExtensible
    {
        internal WaveFormat Format;
        internal ushort ValidBits;
        internal uint ChannelMask;
        internal Guid SubFormat;
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct WaveCaps
    {
        internal ushort Manufacturer,Product;
        internal uint DriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)]internal string Name;
        internal uint Formats;
        internal ushort Channels,Reserved;
        internal uint Support;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        internal nint Data;
        internal uint Length,Recorded;
        internal nuint User;
        internal uint Flags,Loops;
        internal nint Next;
        internal nuint Reserved;
    }
    [StructLayout(LayoutKind.Explicit,Size=12)]
    private struct WaveTime
    {
        [FieldOffset(0)]internal uint Type;
        [FieldOffset(4)]internal uint Value;
    }
    [DllImport("winmm.dll")]private static extern uint waveOutOpen(out nint handle,uint device,ref WaveFormatExtensible format,nint callback,nint instance,uint flags);
    [DllImport("winmm.dll")]private static extern uint waveOutGetNumDevs();
    [DllImport("winmm.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]private static extern uint waveOutGetDevCapsW(nuint device,out WaveCaps caps,uint size);
    [DllImport("winmm.dll")]private static extern uint waveOutPrepareHeader(nint handle,nint header,uint size);
    [DllImport("winmm.dll")]private static extern uint waveOutWrite(nint handle,nint header,uint size);
    [DllImport("winmm.dll")]private static extern uint waveOutUnprepareHeader(nint handle,nint header,uint size);
    [DllImport("winmm.dll")]private static extern uint waveOutGetPosition(nint handle,ref WaveTime time,uint size);
    [DllImport("winmm.dll")]private static extern uint waveOutReset(nint handle);
    [DllImport("winmm.dll")]private static extern uint waveOutPause(nint handle);
    [DllImport("winmm.dll")]private static extern uint waveOutRestart(nint handle);
    [DllImport("winmm.dll")]private static extern uint waveOutClose(nint handle);
    private static readonly uint HeaderSize=(uint)Marshal.SizeOf<WaveHeader>();
    private sealed class Buffer:IDisposable
    {
        private GCHandle pin;
        internal readonly nint Header;
        internal readonly int Frames;
        internal Buffer(byte[] pcm,int frames)
        {
            pin=GCHandle.Alloc(pcm,GCHandleType.Pinned);Frames=frames;
            try
            {
                Header=Marshal.AllocHGlobal((int)HeaderSize);
                Marshal.StructureToPtr(new WaveHeader{Data=pin.AddrOfPinnedObject(),Length=(uint)pcm.Length},Header,false);
            }
            catch{if(Header!=0)Marshal.FreeHGlobal(Header);pin.Free();throw;}
        }
        internal bool Done=>(Marshal.PtrToStructure<WaveHeader>(Header).Flags&1)!=0;
        public void Dispose(){Marshal.FreeHGlobal(Header);pin.Free();}
    }
    private readonly Queue<Buffer> buffers=[];
    private readonly int rate,frameBytes;
    private nint handle;
    private long submitted,finished;
    private bool paused;
    internal static IReadOnlyList<SnapcastAudioDevice> Devices()
    {
        if(!OperatingSystem.IsWindows())return [];
        var result=new List<SnapcastAudioDevice>{new(-1,"Windows standard device",0,0)};
        uint count=Math.Min(256U,waveOutGetNumDevs());
        for(uint index=0;index<count;index++)
        {
            if(waveOutGetDevCapsW(index,out var caps,(uint)Marshal.SizeOf<WaveCaps>())==0)
                result.Add(new((int)index,string.IsNullOrWhiteSpace(caps.Name)?"Audio equipment "+index:caps.Name,caps.Channels,caps.Formats));
        }
        return result;
    }
    internal SnapcastWaveOutput(SnapAudioFormat format,int device=-1,string? expectedName=null)
    {
        rate=format.Rate;frameBytes=format.FrameBytes;
        if(!OperatingSystem.IsWindows()||device< -1)throw new FormatException(I18n.Diagnostic("Windows audio output is not available.", "1a0cc2d94cae"));
        if(device>=0)
        {
            var selected=Devices().FirstOrDefault(item=>item.Id==device);
            if(selected==null)throw new IOException(I18n.Diagnostic("The selected Windows audio device is not available.", "fb0cd7d2df04"));
            if(expectedName!=null&&selected.Name!=expectedName)
                throw new IOException(I18n.Diagnostic("The selected Windows audio device has been changed.", "b023bfe6c251"));
        }
        uint mask=format.Channels switch{1=>4U,2=>3U,3=>7U,4=>0x33U,5=>0x37U,6=>0x3fU,7=>0x70fU,8=>0x63fU,_=>0};
        var wave=new WaveFormatExtensible
        {
            Format=new(){Tag=(ushort)(format.Channels>2?0xfffe:1),Channels=(ushort)format.Channels,SamplesPerSecond=(uint)rate,
                Bits=16,BlockAlign=(ushort)frameBytes,BytesPerSecond=(uint)(rate*frameBytes),Extra=(ushort)(format.Channels>2?22:0)},
            ValidBits=16,ChannelMask=mask,SubFormat=new Guid("00000001-0000-0010-8000-00aa00389b71")
        };
        Check(waveOutOpen(out handle,device<0?uint.MaxValue:(uint)device,ref wave,0,0,0));
        try{Pause();}catch{waveOutClose(handle);handle=0;throw;}
    }
    private static void Check(uint value){if(value!=0)throw new IOException((I18n.Diagnostic("Windows Audio Output Reports Error", "6ae83db25d82") + " ")+value+".");}
    private void Reclaim(bool all=false)
    {
        while(buffers.TryPeek(out var buffer)&&(all||buffer.Done))
        {
            Check(waveOutUnprepareHeader(handle,buffer.Header,HeaderSize));
            buffers.Dequeue();finished+=buffer.Frames;buffer.Dispose();
        }
    }
    internal long QueuedFrames()
    {
        Reclaim();long played=finished;
        var time=new WaveTime{Type=2};
        if(waveOutGetPosition(handle,ref time,(uint)Marshal.SizeOf<WaveTime>())==0)
        {
            long observed=time.Type switch{2=>time.Value,4=>time.Value/frameBytes,1=>(long)time.Value*rate/1000,_=>finished};
            played=Math.Clamp(observed,finished,submitted);
        }
        return submitted-played;
    }
    internal void Queue(byte[] pcm,int volume,bool muted)
    {
        Reclaim();
        if(pcm.Length%frameBytes!=0||pcm.Length==0||buffers.Count>=128)throw new IOException(I18n.Diagnostic("Invalid or overcrowded snapcast audio buffer.", "1023a9718761"));
        int gain=muted?0:Math.Clamp(volume,0,100);
        if(gain==0)pcm.AsSpan().Clear();
        else if(gain!=100)
        {
            for(int i=0;i<pcm.Length;i+=2)
            {
                short sample=BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(i,2));
                BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i,2),(short)(sample*gain/100));
            }
        }
        var buffer=new Buffer(pcm,pcm.Length/frameBytes);bool prepared=false;
        try
        {
            Check(waveOutPrepareHeader(handle,buffer.Header,HeaderSize));prepared=true;
            Check(waveOutWrite(handle,buffer.Header,HeaderSize));buffers.Enqueue(buffer);submitted+=buffer.Frames;
        }
        catch
        {
            if(prepared)
            {
                // If an audio driver still owns a prepared header after an
                // error, reset only this handle before releasing its memory.
                if(waveOutUnprepareHeader(handle,buffer.Header,HeaderSize)!=0)
                {waveOutReset(handle);Check(waveOutUnprepareHeader(handle,buffer.Header,HeaderSize));}
            }
            buffer.Dispose();throw;
        }
    }
    internal void Pause(){if(!paused){Check(waveOutPause(handle));paused=true;}}
    internal void Start(){if(paused){Check(waveOutRestart(handle));paused=false;}}
    internal void Reset()
    {
        Check(waveOutReset(handle));Reclaim(true);submitted=finished=0;paused=false;Pause();
    }
    public void Dispose()
    {
        if(handle==0)return;
        if(waveOutReset(handle)==0)
        {
            // Drivers normally release all prepared buffers after Reset.
            // Retain a buffer rather than free memory still owned by a driver.
            while(buffers.TryPeek(out var buffer))
            {
                if(waveOutUnprepareHeader(handle,buffer.Header,HeaderSize)!=0)break;
                buffers.Dequeue();buffer.Dispose();
            }
        }
        if(buffers.Count==0&&waveOutClose(handle)==0)handle=0;
    }
}
