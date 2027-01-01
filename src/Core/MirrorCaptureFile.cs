using System.Security.Cryptography;
using System.Threading.Channels;

namespace MultiTunnelDL.Core;

public sealed record MirrorRecordingStatus(string State="idle",long Bytes=0,string? Path=null,string? Issue=null);

// The mirror receivers write complete Matroska clusters or MPEG-TS payloads.
// Commit whole writes and keep playback independent from the recording cap.
internal sealed class MirrorCaptureFile:IAsyncDisposable
{
    private readonly FileStream output;
    private readonly IncrementalHash digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly long maximum;
    private readonly Channel<ReadOnlyMemory<byte>> queue=Channel.CreateBounded<ReadOnlyMemory<byte>>(new BoundedChannelOptions(32)
    {SingleReader=true,SingleWriter=false,FullMode=BoundedChannelFullMode.Wait});
    private readonly Task writer;
    private long queuedBytes,committed;
    private int stopped,accepting=1;
    private int chunks;
    private bool closed,complete=true;
    internal string Stage{get;}
    internal string Directory{get;}
    internal string Name{get;}
    internal long Bytes=>Interlocked.Read(ref committed);
    internal string? Issue{get;private set;}
    internal bool CanPublish=>complete&&chunks>1&&Bytes>0;
    internal string State=>closed?"closed":Volatile.Read(ref stopped)!=0?"partial":"recording";
    internal MirrorRecordingStatus View=>new(State,Bytes,Path.Combine(Directory,Name),Issue);
    internal MirrorCaptureFile(string path,long maximum)
    {
        Directory=Path.GetDirectoryName(path)!;Name=Path.GetFileName(path);this.maximum=maximum;
        Stage=Path.Combine(Directory,".mtdl-mirror-"+Guid.NewGuid().ToString("N")+".part");
        output=new FileStream(Stage,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous|FileOptions.SequentialScan);
        writer=Task.Run(WriteQueued);
    }
    private void Stop(string reason)
    {
        if(Interlocked.Exchange(ref stopped,1)==0)Issue=reason;
        Volatile.Write(ref accepting,0);
        queue.Writer.TryComplete();
    }
    internal void EnqueueCopy(ReadOnlyMemory<byte> data)
    {
        if(Volatile.Read(ref accepting)==0||closed)return;
        if(data.Length==0)return;
        if(Interlocked.Add(ref queuedBytes,data.Length)>32L*1024*1024)
        {
            Interlocked.Add(ref queuedBytes,-data.Length);
            if(Volatile.Read(ref accepting)!=0)Stop("The recording memory is utilized and the reproduction continues.");
            return;
        }
        if(!queue.Writer.TryWrite(data.ToArray()))
        {
            Interlocked.Add(ref queuedBytes,-data.Length);
            if(Volatile.Read(ref accepting)!=0)Stop("The recording memory is utilized and the reproduction continues.");
        }
    }
    private async Task WriteQueued()
    {
        long nextSpaceCheck=0,available=0;
        try
        {
            await foreach(var data in queue.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                Interlocked.Add(ref queuedBytes,-data.Length);
                long now=Environment.TickCount64;
                if(now>=nextSpaceCheck)
                {
                    available=new DriveInfo(Path.GetPathRoot(Directory)!).AvailableFreeSpace;
                    nextSpaceCheck=now+1000;
                }
                if(data.Length>maximum-Bytes||available<data.Length+16*1024*1024L)
                {Stop("Recording limit or free memory is reached.");break;}
                await output.WriteAsync(data).ConfigureAwait(false);
                digest.AppendData(data.Span);Interlocked.Add(ref committed,data.Length);available-=data.Length;chunks++;
            }
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException)
        {
            Stop(TvLibrary.Title(error.Message,180));
            try{output.SetLength(Bytes);output.Position=Bytes;}
            catch(Exception failure)when(failure is IOException or UnauthorizedAccessException){complete=false;}
        }
        finally{while(queue.Reader.TryRead(out _)){}}
    }
    internal async Task<string> Finish()
    {
        if(closed)throw new IOException(I18n.Diagnostic("Recording is already finished.", "3d72ce40092e"));
        try
        {
            Volatile.Write(ref accepting,0);queue.Writer.TryComplete();
            await writer.ConfigureAwait(false);
            await output.FlushAsync().ConfigureAwait(false);
            if(output.Length!=Bytes)throw new IOException(I18n.Diagnostic("The recording file contains incomplete data.", "ee6736647642"));
            return Convert.ToHexStringLower(digest.GetHashAndReset());
        }
        finally{closed=true;output.Dispose();digest.Dispose();}
    }
    public async ValueTask DisposeAsync()
    {
        if(!closed)
        {
            Volatile.Write(ref accepting,0);queue.Writer.TryComplete();
            try{await writer.ConfigureAwait(false);}
            finally{closed=true;output.Dispose();digest.Dispose();}
        }
        if(chunks<=1||Bytes==0)
            try{File.Delete(Stage);}catch(IOException){}catch(UnauthorizedAccessException){}
    }
}

public sealed partial class Engine
{
    private static string? ReviewMirrorRecording(string? requested,long maximum,string extension)
    {
        if(string.IsNullOrWhiteSpace(requested))return null;
        if(maximum is <1048576 or >1099511627776L||!Path.IsPathFullyQualified(requested))
            throw new FormatException(I18n.Diagnostic("Choose a local recording destination and a valid size limit.", "b8a1befc75d1"));
        string path=Path.GetFullPath(requested);
        string directory=LocalShareFiles.ValidateLocalOutputDirectory(Path.GetDirectoryName(path)!);
        string name=LocalSendProtocol.FileName(Path.GetFileName(path));
        if(!name.EndsWith(extension,StringComparison.OrdinalIgnoreCase)||!Directory.Exists(directory)||File.Exists(Path.Combine(directory,name))||
            new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<Math.Min(maximum,32*1024*1024L))
            throw new IOException((I18n.Diagnostic("A new", "d7ecb7fe9576") + " ")+extension+I18n.Diagnostic("Select recording target with sufficient memory.", "84c159e364f1"));
        return Path.Combine(directory,name);
    }
    private async Task<MirrorRecordingStatus> FinalizeMirrorCapture(MirrorCaptureFile capture,string profile,string kind,string source,bool interrupted)
    {
        string? path=null,issue=capture.Issue;string stateName="failed";
        try
        {
            string hash=await capture.Finish().ConfigureAwait(false);
            issue=capture.Issue;
            if(capture.CanPublish)
            {
                bool partial=issue!=null||interrupted;
                if(!LocalUsers.Locked&&Storage.Root==profile)
                {
                    string extension=Path.GetExtension(capture.Name);
                    string name=partial?TvLibrary.Title(Path.GetFileNameWithoutExtension(capture.Name),216)+".partial"+extension:capture.Name;
                    var result=PublishPrivateReceivedFile(profile,capture.Directory,capture.Stage,
                        new(Guid.NewGuid().ToString("N"),name,capture.Bytes,extension.Equals(".ts",StringComparison.OrdinalIgnoreCase)?"video/mp2t":"video/x-matroska",null),
                        hash,null,kind,source,CancellationToken.None,requiresNetwork:false);
                    path=Path.Combine(capture.Directory,result.Name);stateName=result.State=="received"?(partial?"partial-saved":"saved"):"saved-unindexed";
                }
                else{path=capture.Stage;stateName="saved-unindexed";issue="Reopen the profile for the course.";}
            }
            else{issue??="No complete media packages were included.";if(capture.Bytes>0)path=capture.Stage;}
        }
        catch(Exception error)when(error is not OutOfMemoryException)
        {path=File.Exists(capture.Stage)?capture.Stage:null;issue=TvLibrary.Title(error.Message,180);}
        finally{await capture.DisposeAsync().ConfigureAwait(false);}
        if(path!=null&&!File.Exists(path))path=null;
        return new(stateName,capture.Bytes,path,issue);
    }
}

internal sealed class MirrorCaptureStream(Stream playback,MirrorCaptureFile capture):Stream
{
    public override bool CanRead=>false;
    public override bool CanSeek=>false;
    public override bool CanWrite=>true;
    public override long Length=>throw new NotSupportedException();
    public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
    public override void Flush()=>playback.Flush();
    public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        capture.EnqueueCopy(buffer);
        await playback.WriteAsync(buffer,token).ConfigureAwait(false);
    }
    public override int Read(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
    public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
    public override void SetLength(long value)=>throw new NotSupportedException();
}
