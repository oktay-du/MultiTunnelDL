using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace MultiTunnelDL.Core;

internal sealed class SnapcastCodec:IDisposable
{
    private static readonly string Folder=Path.Combine(AppContext.BaseDirectory,"Protocols","Snapcast");
    private static readonly string Binary=Path.Combine(Folder,"MultiTunnelDL.SnapcastCodec.dll");
    private static readonly object RuntimeGate=new();
    private static Api? runtime;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int VersionCall();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate nint OpenCall(int kind,byte[] header,int length,out int rate,out int channels);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int DecodeCall(Handle handle,byte[] data,int length,
        [Out]short[] pcm,int capacity,out int offset);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate void CloseCall(nint handle);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate nint EncodeOpenCall(int kind,int bitrate,int complexity,float quality,int serial,
        [Out]byte[] header,int capacity,out int length);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int EncodeCall(Handle handle,short[] pcm,int frames,
        [Out]byte[] output,int capacity,out long start,out int duration);

    private sealed class Api
    {
        internal readonly OpenCall Open;
        internal readonly DecodeCall Decode;
        internal readonly CloseCall Close;
        internal readonly EncodeOpenCall? EncodeOpen;
        internal readonly EncodeCall? Encode;
        internal readonly CloseCall? EncodeClose;
        internal Api()
        {
            if(!Available())throw new NotSupportedException(I18n.Diagnostic("Set up opus/pre-bis audio codecs in the snapcast runtime.", "57e8be0cf398"));
            nint module=NativeLibrary.Load(Binary,typeof(SnapcastCodec).Assembly,
                DllImportSearchPath.System32|DllImportSearchPath.UseDllDirectoryForDependencies);
            try
            {
                T Bind<T>(string name)where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(module,name));
                if(Bind<VersionCall>("mtdl_snap_codec_version")()!=1)throw new NotSupportedException(I18n.Diagnostic("The Snapcast codec version does not fit.", "a083f9493ec5"));
                Open=Bind<OpenCall>("mtdl_snap_codec_open");
                Decode=Bind<DecodeCall>("mtdl_snap_codec_decode");
                Close=Bind<CloseCall>("mtdl_snap_codec_close");
                if(NativeLibrary.TryGetExport(module,"mtdl_snap_encoder_open",out var open)&&
                    NativeLibrary.TryGetExport(module,"mtdl_snap_encoder_encode",out var encode)&&
                    NativeLibrary.TryGetExport(module,"mtdl_snap_encoder_close",out var close))
                {
                    EncodeOpen=Marshal.GetDelegateForFunctionPointer<EncodeOpenCall>(open);
                    Encode=Marshal.GetDelegateForFunctionPointer<EncodeCall>(encode);
                    EncodeClose=Marshal.GetDelegateForFunctionPointer<CloseCall>(close);
                }
            }
            catch{NativeLibrary.Free(module);throw;}
        }
    }
    private sealed class Handle:SafeHandleZeroOrMinusOneIsInvalid
    {
        private readonly CloseCall close;
        internal Handle(nint value,CloseCall close):base(true){this.close=close;SetHandle(value);}
        protected override bool ReleaseHandle(){close(handle);return true;}
    }
    internal static bool Available()
    {
        if(!OperatingSystem.IsWindows())return false;
        try
        {
            string path=Path.Combine(Folder,"snapcast-codec.runtime.json");
            using var manifest=LocalShareFiles.Open(path);
            if(manifest.Length is <1 or >8192)return false;
            using var json=JsonDocument.Parse(manifest);var root=json.RootElement;
            if(root.GetProperty("schema").GetInt32()!=1||
                root.GetProperty("architecture").GetString()!=RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant())return false;
            string hash=root.GetProperty("sha256").GetString()??"";
            if(hash.Length!=64||!hash.All(char.IsAsciiHexDigit))return false;
            using var input=LocalShareFiles.Open(Binary);
            return input.Length is >0 and <=67108864&&CryptographicOperations.FixedTimeEquals(SHA256.HashData(input),Convert.FromHexString(hash));
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or FormatException or JsonException or InvalidOperationException or KeyNotFoundException)
        {return false;}
    }

    internal static bool EncoderAvailable()
    {
        if(!Available())return false;
        try{lock(RuntimeGate)return (runtime??=new Api()).EncodeOpen!=null;}
        catch(Exception error)when(error is IOException or NotSupportedException or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {return false;}
    }
    internal sealed class Encoder:IDisposable
    {
        private readonly Api api;
        private readonly Handle handle;
        private readonly short[] samples=new short[1920];
        private readonly byte[] output=new byte[60000];
        internal byte[] Header{get;}
        internal Encoder(string codec,int bitrate,int complexity,double quality)
        {
            lock(RuntimeGate)api=runtime??=new Api();
            if(api.EncodeOpen==null||api.Encode==null||api.EncodeClose==null)
                throw new IOException(I18n.Diagnostic("Update Snapcast Codec Runtime for Audio Sharing.", "3ca6c5258ad5"));
            nint value=api.EncodeOpen(codec=="opus"?1:2,bitrate,complexity,(float)quality,RandomNumberGenerator.GetInt32(int.MaxValue),
                output,output.Length,out int length);
            if(value==0)throw new IOException(I18n.Diagnostic("The Snapcast audio encoder could not be set up.", "48ec93a5f04c"));
            handle=new(value,api.EncodeClose);
            if(length is <1 or >60000){handle.Dispose();throw new IOException(I18n.Diagnostic("Invalid snapcast encoder head.", "ff585d4296c0"));}
            Header=output[..length];
        }
        internal SnapcastEncodedChunk? Encode(byte[] pcm,int length)
        {
            if(length<0||length>3840||length%4!=0||length>pcm.Length)throw new FormatException(I18n.Diagnostic("Invalid Snapcast PCM block.", "d43af919f0f6"));
            if(length>0)Buffer.BlockCopy(pcm,0,samples,0,length);
            int encoded=api.Encode!(handle,samples,length/4,output,output.Length,out long start,out int duration);
            if(encoded<0||encoded>output.Length||start<0||duration is <0 or >96000)
                throw new IOException(I18n.Diagnostic("The Snapcast audio encoder could not process the block.", "6493f5776516"));
            return encoded==0?null:new(output[..encoded],start,duration);
        }
        public void Dispose()=>handle.Dispose();
    }

    private readonly Api api;
    private readonly Handle handle;
    private readonly short[] samples;
    private readonly int capacity;
    internal SnapAudioFormat Format{get;}
    internal SnapcastCodec(string codec,byte[] header)
    {
        lock(RuntimeGate)api=runtime??=new Api();
        nint value=api.Open(codec=="opus"?1:2,header,header.Length,out int rate,out int channels);
        if(value==0)throw new FormatException(I18n.Diagnostic("The Snapcast-", "69010f7d051c")+codec.ToUpperInvariant()+I18n.Diagnostic("-Codec header is invalid.", "94c02b417e91"));
        handle=new(value,api.Close);
        try
        {
            if(rate is <8000 or >192000||channels is <1 or >8)
                throw new FormatException(I18n.Diagnostic("Snapcast audio codec is outside the supported limits.", "1c98a8d17534"));
            Format=new(codec,rate,channels,16);
            capacity=codec=="opus"?rate*120/1000:rate*2;
            samples=new short[checked(capacity*channels)];
        }
        catch{handle.Dispose();throw;}
    }
    internal (byte[] Data,int OffsetFrames) Decode(byte[] payload)
    {
        int frames=api.Decode(handle,payload,payload.Length,samples,capacity,out int offset);
        if(frames<0||frames>capacity||offset<0||offset>capacity-frames)
            throw new IOException("Snapcast-"+Format.Codec.ToUpperInvariant()+I18n.Diagnostic("Audio block is invalid.", "eb7639dae228"));
        var pcm=new byte[checked(frames*Format.FrameBytes)];
        Buffer.BlockCopy(samples,0,pcm,0,pcm.Length);
        return(pcm,offset);
    }
    public void Dispose()=>handle.Dispose();
}
