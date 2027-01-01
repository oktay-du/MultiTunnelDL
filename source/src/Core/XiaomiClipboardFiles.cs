using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record XiaomiClipboardFile(int Index,string Name,long Bytes,string Mime);

internal static class XiaomiClipboardFiles
{
    private const uint Send=1,Accepted=2,Succeeded=3,Failed=4,Cancel=5;
    internal sealed record Source(XiaomiClipboardFile File,FileStream Input,string Hash);
    private sealed record FileOffer(uint Task,long Length,string Name,string Mime,string Tag);
    private static uint TaskId()=>unchecked((uint)RandomNumberGenerator.GetInt32(1,int.MaxValue));
    private static byte[] Event(uint task,uint result)=>XiaomiLyraExpress.Encode(2,XiaomiLyraExpress.Int(0,task),
        XiaomiLyraExpress.Int(1,result),XiaomiLyraExpress.Field(257,2,[255,255]));
    private static byte[] Offer(uint task,XiaomiClipboardFile file)
    {
        byte[] metadata=[..XiaomiLyraExpress.Long(0,-1),..XiaomiLyraExpress.Bytes(1,Encoding.UTF8.GetBytes(file.Mime)),
            ..XiaomiLyraExpress.Bytes(2,Encoding.UTF8.GetBytes(file.Name)),..XiaomiLyraExpress.Bytes(3,[])];
        return XiaomiLyraExpress.Encode(2,XiaomiLyraExpress.Int(0,task),XiaomiLyraExpress.Int(1,Send),
            XiaomiLyraExpress.Field(257,2,[0,0,..XiaomiLyraExpress.Field(256,0,metadata)]));
    }
    private static Dictionary<ushort,byte[]> Fields(ReadOnlySpan<byte> bytes)
    {
        var result=new Dictionary<ushort,byte[]>();
        while(bytes.Length>0)
        {
            if(bytes.Length<8||result.Count>=16)throw new IOException(I18n.Diagnostic("Invalid Xiaomi SDK file metadata.", "6bb713f74669"));
            ushort tag=BinaryPrimitives.ReadUInt16BigEndian(bytes[2..]);
            int length=BinaryPrimitives.ReadInt32BigEndian(bytes[4..]);
            bytes=bytes[8..];
            if(length<0||length>bytes.Length||!result.TryAdd(tag,bytes[..length].ToArray()))
                throw new IOException(I18n.Diagnostic("Invalid Xiaomi SDK file field.", "e83b6186e5cb"));
            bytes=bytes[length..];
        }
        return result;
    }
    private static FileOffer ReadOffer(XiaomiLyraExpress.Frame frame)
    {
        if(frame.Kind!=2||frame.Number(1)!=Send)throw new IOException(I18n.Diagnostic("Xiaomi SDK file offer expected.", "dd9a369d5e66"));
        byte[] raw=frame.Value(2);
        if(raw.Length<2||raw[0]!=0||raw[1]!=0)throw new IOException(I18n.Diagnostic("Invalid Xiaomi SDK file metadata.", "6bb713f74669"));
        var groups=Fields(raw.AsSpan(2));
        if(!groups.TryGetValue(0,out var group))throw new IOException(I18n.Diagnostic("Xiaomi SDK file metadata is missing.", "e85957374173"));
        var values=Fields(group);
        byte[] Value(ushort tag)=>values.TryGetValue(tag,out var value)?value:throw new IOException(I18n.Diagnostic("Xiaomi SDK file field is missing.", "ec1e2c29a424"));
        string String(ushort tag)=>new UTF8Encoding(false,true).GetString(Value(tag));
        var size=Value(0);
        if(size.Length!=8)throw new IOException(I18n.Diagnostic("Invalid Xiaomi SDK file size.", "262afbf0ca9a"));
        return new(frame.Number(0),BinaryPrimitives.ReadInt64BigEndian(size),LocalSendProtocol.FileName(String(2)),
            String(1),String(3));
    }
    private static byte[] Data(uint task,long offset,byte[] bytes)=>XiaomiLyraExpress.Encode(3,XiaomiLyraExpress.Int(0,task),
        XiaomiLyraExpress.Long(1,offset),XiaomiLyraExpress.Int(2,(uint)bytes.Length),XiaomiLyraExpress.Bytes(3,bytes));
    private static async Task<XiaomiLyraExpress.Frame> Next(XiaomiLyraSdk channel,CancellationToken owner)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);timeout.CancelAfter(TimeSpan.FromSeconds(45));
        return await channel.ReadRaw(timeout.Token).ConfigureAwait(false);
    }
    private static async Task Expect(XiaomiLyraSdk channel,uint task,uint result,CancellationToken token)
    {
        var frame=await Next(channel,token).ConfigureAwait(false);
        if(frame.Kind!=2||frame.Number(0)!=task||frame.Number(1)!=result)
            throw new IOException(I18n.Diagnostic("Xiaomi SDK file transfer was not confirmed.", "c56486010cbe"));
    }
    internal static async Task SendFile(XiaomiLyraSdk channel,Source source,Action<long> progress,CancellationToken token)
    {
        uint task=TaskId();
        source.Input.Position=0;
        await channel.SendRaw(Offer(task,source.File),token).ConfigureAwait(false);
        try
        {
            await Expect(channel,task,Accepted,token).ConfigureAwait(false);
            byte[] buffer=new byte[60000-100];long offset=0;
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            // One watcher consumes the receiver's final FILE event. Its result is
            // inspected while data is being sent so early cancellation is observed.
            using var watch=CancellationTokenSource.CreateLinkedTokenSource(token);
            var response=channel.ReadRaw(watch.Token);
            try
            {
                while(offset<source.File.Bytes)
                {
                    if(response.IsCompleted)throw new IOException(I18n.Diagnostic("Xiaomi receiver has terminated the file channel prematurely.", "910d2a5979a0"));
                    int available=(int)Math.Min(buffer.Length,source.File.Bytes-offset);
                    int count=await source.Input.ReadAsync(buffer.AsMemory(0,available),token).ConfigureAwait(false);
                    if(count==0)throw new IOException(I18n.Diagnostic("Xiaomi clipboard file has been shortened.", "b6660870af39"));
                    hash.AppendData(buffer,0,count);
                    await channel.SendRaw(Data(task,offset,buffer.AsSpan(0,count).ToArray()),token).ConfigureAwait(false);
                    offset+=count;progress(offset);
                }
                if(Convert.ToHexStringLower(hash.GetHashAndReset())!=source.Hash)
                    throw new IOException(I18n.Diagnostic("Xiaomi clipboard file has been changed.", "606656776d56"));
                await channel.SendRaw(Data(task,offset,[]),token).ConfigureAwait(false);
                var final=await response.WaitAsync(TimeSpan.FromSeconds(45),token).ConfigureAwait(false);
                if(final.Kind!=2||final.Number(0)!=task||final.Number(1)!=Succeeded)
                    throw new IOException(I18n.Diagnostic("Xiaomi recipient did not confirm the file completion.", "3781b1909e4c"));
            }
            finally
            {
                await watch.CancelAsync().ConfigureAwait(false);
                await ((Task)response).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        catch
        {
            if(!token.IsCancellationRequested)
                try{await channel.SendRaw(Event(task,Cancel),token).ConfigureAwait(false);}catch(Exception error)when(error is IOException or OperationCanceledException){}
            throw;
        }
    }
    internal static async Task<LocalSendFileResult> ReceiveFile(XiaomiLyraSdk channel,XiaomiClipboardFile file,string path,
        Func<string,string,LocalSendFileResult> publish,Action<long> progress,CancellationToken token)
    {
        var offer=ReadOffer(await Next(channel,token).ConfigureAwait(false));
        if(offer.Length < -1||offer.Length>=0&&offer.Length!=file.Bytes||offer.Name!=file.Name||
            offer.Tag.Length>128||offer.Mime.Length>256)
        {
            await channel.SendRaw(Event(offer.Task,Failed),token).ConfigureAwait(false);
            throw new IOException(I18n.Diagnostic("Xiaomi SDK file deviates from the confirmed clipboard offer.", "7eea24627b26"));
        }
        bool created=false;
        try
        {
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long offset=0;
            await using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous))
            {
                created=true;
                await channel.SendRaw(Event(offer.Task,Accepted),token).ConfigureAwait(false);
                while(true)
                {
                    if(offer.Length==0)break;
                    var chunk=await Next(channel,token).ConfigureAwait(false);
                    if(chunk.Kind!=3||chunk.Number(0)!=offer.Task||chunk.Size(1)!=offset)
                        throw new IOException(I18n.Diagnostic("Xiaomi SDK file data is not part of the current file offer.", "12030f13a9db"));
                    byte[] data=chunk.Value(3);
                    if(chunk.Number(2)!=data.Length||data.Length>file.Bytes-offset)
                        throw new IOException(I18n.Diagnostic("Xiaomi SDK file block exceeds the confirmed size.", "b34a4add4ba5"));
                    if(data.Length==0)break;
                    await output.WriteAsync(data,token).ConfigureAwait(false);
                    hash.AppendData(data);offset+=data.Length;progress(offset);
                    if(offer.Length>=0&&offset==offer.Length)break;
                }
                if(offset!=file.Bytes)throw new IOException(I18n.Diagnostic("Xiaomi clipboard file is incomplete.", "99872e424ff3"));
                await output.FlushAsync(token).ConfigureAwait(false);output.Flush(true);
            }
            var saved=publish(path,Convert.ToHexStringLower(hash.GetHashAndReset()));
            await channel.SendRaw(Event(offer.Task,Succeeded),token).ConfigureAwait(false);
            return saved;
        }
        catch
        {
            if(created)try{File.Delete(path);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
            if(!token.IsCancellationRequested)
                try{await channel.SendRaw(Event(offer.Task,Failed),token).ConfigureAwait(false);}catch(Exception error)when(error is IOException or OperationCanceledException){}
            throw;
        }
    }
}
