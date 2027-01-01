using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;

namespace MultiTunnelDL.Core;

internal static class RokuAudioTranscode
{
    internal const int Rate=44100;
    internal const int Mp3Kbps=192;
    internal static string NativeCodec(DaapLibraryTrack item)=>item.Codec?.ToLowerInvariant() switch
    {
        "mp3"=>"mpeg","aac"=>"mp4a","alac"=>"alac","wmav1" or "wmav2" or "wmapro" or "wmalossless"=>"wma",
        null=>item.Format switch{"mp3"=>"mpeg","m4a" or "m4b" or "aac"=>"mp4a","aif" or "aiff"=>"aiff",_=>item.Format},
        var codec when codec.StartsWith("pcm_",StringComparison.Ordinal)=>item.Format=="wav"?"wav":item.Format,
        var codec=>codec!
    };
    internal static HashSet<string> Accept(string? header)
    {
        if(string.IsNullOrWhiteSpace(header))return new(["wma","mpeg","wav","mp4a","alac"],StringComparer.OrdinalIgnoreCase);
        if(header.Length>512)throw new FormatException(I18n.Diagnostic("The RSP code is too long.", "48ef92dba63f"));
        var codecs=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(string item in header.Split(','))
        {
            string codec=item.Trim().ToLowerInvariant();
            if(codec.Length is <1 or >32||codec.Any(ch=>!char.IsAsciiLetterOrDigit(ch)&&ch is not ('-' or '_')))throw new FormatException(I18n.Diagnostic("Invalid RSP code citation.", "8bce119e8e83"));
            codecs.Add(codec=="mp3"?"mpeg":codec);
        }
        return codecs;
    }
    internal static string Choose(DaapLibraryTrack item,string profile,HashSet<string> accepted,int maximumMiB)
    {
        if(profile=="original")return profile;
        if(profile=="wav")return "wav";
        if(profile=="mp3")return NativeCodec(item)=="mpeg"?"original":"mp3";
        if(accepted.Contains(NativeCodec(item)))return "original";
        long estimate=Estimate(item,"wav");
        if(accepted.Contains("wav")&&(!accepted.Contains("mpeg")||estimate>0&&estimate<=maximumMiB*1024L*1024))return "wav";
        if(accepted.Contains("mpeg"))return "mp3";
        return "unavailable";
    }
    internal static long Estimate(DaapLibraryTrack track,string format)
    {
        if(track.DurationMs is not int ms||ms<=0)return 0;
        return format=="wav"?44+(long)Math.Ceiling(ms*Rate/1000d)*4:
            (long)Math.Ceiling(ms*Mp3Kbps/8d)+2048;
    }
    internal static string Mime(string format)=>format=="wav"?"audio/wav":"audio/mpeg";
    internal static DaapLibraryTrack Describe(DaapLibraryTrack track,string format,long exactBytes)
    {
        if(format is not ("wav" or "mp3"))return track;
        return track with{Format=format,Mime=Mime(format),Codec=format=="wav"?"pcm_s16le":"mp3",
            SampleRate=Rate,BitrateKbps=format=="wav"?Rate*4*8/1000:Mp3Kbps,
            Bytes=exactBytes>0?exactBytes:Estimate(track,format)};
    }
    private static ProcessStartInfo Decoder(string ffmpeg,string path,string format,int bitrate,int startSeconds)
    {
        var info=new ProcessStartInfo(ffmpeg){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,
            RedirectStandardError=true,WorkingDirectory=Path.GetDirectoryName(ffmpeg)!};
        void Add(params string[] values){foreach(string item in values)info.ArgumentList.Add(item);}
        Add("-hide_banner","-nostdin","-loglevel","error","-protocol_whitelist","file,pipe",
            "-format_whitelist","mov,aac,mp3,flac,ogg,wav,aiff,asf,matroska,webm,ac3,eac3");
        if(startSeconds>0)Add("-ss",startSeconds.ToString(CultureInfo.InvariantCulture));
        Add("-i",path,
            "-map","0:a:0","-map_metadata","-1","-map_chapters","-1","-vn","-sn","-dn","-ar",Rate.ToString(CultureInfo.InvariantCulture),"-ac","2");
        if(format=="wav")Add("-c:a","pcm_s16le","-f","s16le");
        else Add("-c:a","libmp3lame","-b:a",bitrate.ToString(CultureInfo.InvariantCulture)+"k","-write_xing","0","-id3v2_version","0","-f","mp3");
        Add("pipe:1");return info;
    }
    private static byte[] WaveHeader(long dataLength)
    {
        if(dataLength<=0||dataLength%4!=0||dataLength>uint.MaxValue-36)throw new IOException(I18n.Diagnostic("Invalid PCM-WAV length.", "e334037c80a9"));
        byte[] header=new byte[44];"RIFF"u8.CopyTo(header);BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4),(uint)dataLength+36);
        "WAVEfmt "u8.CopyTo(header.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16),16);BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(20),1);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(22),2);BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24),Rate);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(28),Rate*4);BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(32),4);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(34),16);"data"u8.CopyTo(header.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(40),(uint)dataLength);return header;
    }
    internal static async Task<FileStream> Convert(string ffmpeg,string path,string format,string folder,long maximumBytes,
        Func<bool> allowed,CancellationToken owner,int bitrate=Mp3Kbps,int startSeconds=0)
    {
        if(format is not ("wav" or "mp3")||bitrate is <32 or >320||startSeconds is <0 or >604800)
            throw new FormatException(I18n.Diagnostic("Invalid audio conversion.", "560b0e8c34c1"));
        string filename=Path.Combine(folder,"mtdl-rsp-"+Guid.NewGuid().ToString("N")+".tmp");
        var drive=new DriveInfo(Path.GetPathRoot(folder)!);
        long budget=Math.Min(maximumBytes,Math.Max(0,drive.AvailableFreeSpace-128L*1024*1024));
        if(budget<1024*1024)throw new IOException(I18n.Diagnostic("Too little memory for RSP audio conversion.", "ccd24dfe8af7"));
        FileStream? output=null;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(owner);
        var token=stop.Token;
        try
        {
            owner.ThrowIfCancellationRequested();if(!allowed())throw new OperationCanceledException(owner);
            output=new FileStream(filename,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.Read|FileShare.Delete,65536,
                FileOptions.Asynchronous|FileOptions.RandomAccess|FileOptions.DeleteOnClose);
            if(format=="wav")await output.WriteAsync(new byte[44],token).ConfigureAwait(false);
            using var job=ManagedHelperProcess.CreateJob();
            using var process=ManagedHelperProcess.Start(Decoder(ffmpeg,path,format,bitrate,startSeconds),"FFmpeg could not convert the audio file.",job);
            Task drain=process.StandardError.BaseStream.CopyToAsync(Stream.Null,token);
            long length=output.Position;byte[] buffer=new byte[65536];
            try
            {
                while(allowed())
                {
                    using var idle=CancellationTokenSource.CreateLinkedTokenSource(token);
                    idle.CancelAfter(TimeSpan.FromSeconds(20));
                    int count=await process.StandardOutput.BaseStream.ReadAsync(buffer,idle.Token).ConfigureAwait(false);
                    if(count==0)break;
                    if(length+count>budget)throw new IOException(I18n.Diagnostic("The configured RSP buffer memory limit has been reached.", "abe6d6c76e6a"));
                    await output.WriteAsync(buffer.AsMemory(0,count),token).ConfigureAwait(false);length+=count;
                }
                if(!allowed())throw new OperationCanceledException(token);
                using var exit=CancellationTokenSource.CreateLinkedTokenSource(token);exit.CancelAfter(TimeSpan.FromSeconds(5));
                await process.WaitForExitAsync(exit.Token).ConfigureAwait(false);
                if(process.ExitCode!=0||length<=44)throw new IOException(I18n.Diagnostic("The RSP audio conversion could not be completed.", "eb34bcfcb175"));
                if(format=="wav")
                {
                    output.Position=0;await output.WriteAsync(WaveHeader(length-44),token).ConfigureAwait(false);
                }
                else
                {
                    output.Position=0;byte[] prefix=new byte[3];await output.ReadExactlyAsync(prefix,token).ConfigureAwait(false);
                    if(!prefix.AsSpan().SequenceEqual("ID3"u8)&&(prefix[0]!=0xff||(prefix[1]&0xe0)!=0xe0))
                        throw new IOException(I18n.Diagnostic("The RSP encoder did not provide MP3 data.", "312789b92807"));
                }
                await output.FlushAsync(token).ConfigureAwait(false);
                output.Position=0;var result=output;output=null;return result;
            }
            finally
            {
                await stop.CancelAsync().ConfigureAwait(false);
                if(!process.HasExited)job.Dispose();
                await drain.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        finally{if(output!=null)await output.DisposeAsync().ConfigureAwait(false);}
    }
}

// One bounded, app-owned temporary representation for the active RSP share.
// Repeated seeks reuse it; a different track waits until readers release it.
internal sealed class RokuAudioCache(string ffmpeg,string folder,int maximumMiB):IDisposable
{
    internal sealed class BusyException():IOException(I18n.Diagnostic("The previous RSP conversion is still used.", "71250ce8229a")){}
    internal sealed class Entry(uint track,string sourceTag,string format,FileStream stream)
    {
        internal readonly uint Track=track;
        internal readonly string SourceTag=sourceTag,Format=format;
        internal readonly FileStream Stream=stream;
        internal readonly string Tag="\""+Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16))+"\"";
        internal readonly long Bytes=stream.Length;
        private int references;
        private bool retired,closed;
        internal bool Match(uint trackId,string tag,string output)=>!retired&&Track==trackId&&SourceTag==tag&&Format==output;
        internal bool CanReplace=>references==0;
        internal long CachedSize=>closed?0:Bytes;
        internal void Add(){if(retired)throw new IOException(I18n.Diagnostic("RSP audio has been revoked.", "385b69180fc5"));references++;}
        internal void Release(){references--;if(retired&&references==0)Close();}
        internal void Retire(){retired=true;if(references==0)Close();}
        private void Close(){if(!closed){closed=true;Stream.Dispose();}}
    }
    internal sealed class Lease(RokuAudioCache owner,Entry entry,bool created=false):IDisposable
    {
        private int released;
        internal FileStream Stream=>entry.Stream;
        internal long Bytes=>entry.Bytes;
        internal string Tag=>entry.Tag;
        internal bool Created{get;}=created;
        public void Dispose(){if(Interlocked.Exchange(ref released,1)==0)owner.Release(entry);}
    }
    private readonly object gate=new();
    private readonly SemaphoreSlim conversion=new(1,1);
    private Entry? current;
    private bool closed;
    internal long CachedSize{get{lock(gate)return current?.CachedSize??0;}}
    internal long CachedBytes(uint track,string tag,string format)
    {lock(gate)return current?.Match(track,tag,format)==true?current.Bytes:0;}
    internal void Invalidate(uint[] tracks)
    {lock(gate){if(current!=null&&tracks.Contains(current.Track))current.Retire();}}
    private void Release(Entry entry){lock(gate)entry.Release();}
    internal async Task<Lease> Acquire(uint track,string tag,string path,string format,Func<bool> allowed,CancellationToken token,
        int bitrate=RokuAudioTranscode.Mp3Kbps,int startSeconds=0)
    {
        string key=bitrate==RokuAudioTranscode.Mp3Kbps&&startSeconds==0?format:
            FormattableString.Invariant($"{format}:{bitrate}:{startSeconds}");
        await conversion.WaitAsync(token).ConfigureAwait(false);
        try
        {
            lock(gate)
            {
                if(closed)throw new IOException(I18n.Diagnostic("RSP audio release has been terminated.", "e13948fb144f"));
                if(current?.Match(track,tag,key)==true){current.Add();return new(this,current);}
                if(current!=null&&!current.CanReplace)throw new BusyException();
                current?.Retire();current=null;
            }
            var stream=await RokuAudioTranscode.Convert(ffmpeg,path,format,folder,maximumMiB*1024L*1024,allowed,token,bitrate,startSeconds).ConfigureAwait(false);
            try
            {
                lock(gate)
                {
                    token.ThrowIfCancellationRequested();
                    if(closed)throw new IOException(I18n.Diagnostic("RSP audio release has been terminated.", "e13948fb144f"));
                    var entry=new Entry(track,tag,key,stream);entry.Add();current=entry;return new(this,entry,true);
                }
            }
            catch{await stream.DisposeAsync().ConfigureAwait(false);throw;}
        }
        finally{conversion.Release();}
    }
    public void Dispose()
    {
        lock(gate)
        {
            if(closed)return;
            closed=true;current?.Retire();current=null;
        }
    }
}
