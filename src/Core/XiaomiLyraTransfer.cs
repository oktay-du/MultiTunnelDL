using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using static MultiTunnelDL.Core.XiaomiLyraExpress;
using static MultiTunnelDL.Core.NearbyWire;

namespace MultiTunnelDL.Core;

internal static class XiaomiLyraTransfer
{
    internal sealed record Source(string Id,string Name,long Length,string Hash,FileStream Stream);
    internal sealed record IncomingOffer(string Name,LocalSendIncomingFile[] Files,long Bytes);
    private sealed record ReceivedFile(string Id,string Name,long Size,string? ExpectedHash,string Type);
    private sealed record Staged(ReceivedFile File,string Path,string Hash,bool Verified);
    private static byte[] TextBytes(string value)=>Encoding.UTF8.GetBytes(value);
    private static int RandomId()=>RandomNumberGenerator.GetInt32(1,int.MaxValue);

    internal static async Task Send(XiaomiLyraExpress media,LocalLink link,IPAddress peer,string name,IReadOnlyList<Source> files,
        int maximumLanes,Action<string> status,Action<int,long,bool> progress,CancellationToken token)
    {
        if(files.Count is <1 or >32||maximumLanes is <1 or >16)
            throw new FormatException(I18n.Diagnostic("Check Lyra files and parallel file channels.", "7f6a8a7d7dc4"));
        var hello=await media.ReadEvent(1,token).ConfigureAwait(false);
        uint port=hello.Number(3),count=hello.Number(5);
        byte[] key=hello.Value(4);
        if(port is 0 or >65535||count is 0 or >32||key.Length!=16)throw new IOException(I18n.Diagnostic("Invalid Lyra file channel negotiation.", "2eee580d93d1"));
        var lanes=new List<NetworkStream>();
        try
        {
            for(int lane=0;lane<Math.Min((int)count,maximumLanes);lane++)
            {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(15));
                lanes.Add(await link.Connect(peer,(int)port,timeout.Token).ConfigureAwait(false));
            }
            int requestId=RandomId();
            string job=Guid.NewGuid().ToString();
            var information=new List<NearbyWire.Field>{Integer(1,requestId),Text(2,name),Text(3,job)};
            foreach(var file in files)
                information.Add(Data(5,Write(Text(1,file.Name),Integer(2,file.Length),Text(3,file.Id),Text(4,file.Hash),
                    Text(5,LocalSendProtocol.FileType(file.Name)))));
            await media.SendEnvelope(1,Write(information.ToArray()),token).ConfigureAwait(false);
            status("awaiting-recipient");
            var response=Read(await media.ReadEnvelope(2,token).ConfigureAwait(false));
            long answerId=response.Number(1,false);
            if(answerId!=0&&answerId!=requestId)throw new IOException(I18n.Diagnostic("Lyra recipient confirms another offer.", "6645c3bd719c"));
            if(response.Number(3,false)!=0)throw new IOException(I18n.Diagnostic("The Xiaomi device has refused to share files.", "fe9d8e34062c"));
            status("sending");
            byte[] buffer=new byte[512*1024];
            for(int index=0;index<files.Count;index++)
            {
                var file=files[index];
                uint id=(uint)(index+1);
                await media.Event(3,token,Int(1,id),Long(2,file.Length),Bytes(3,[]),Bytes(4,TextBytes(file.Name)),Bytes(5,TextBytes(file.Id))).ConfigureAwait(false);
                var begin=await media.ReadEvent(4,token).ConfigureAwait(false);
                uint mode=begin.Number(2);
                if(begin.Number(1)!=id||mode is not (1 or 2))throw new IOException(I18n.Diagnostic("Lyra file channel was not confirmed.", "2575b2d8cd7a"));
                file.Stream.Position=0;
                long offset=0;
                int currentLane=0;
                using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                while(offset<file.Length)
                {
                    int size=(int)Math.Min(buffer.Length,file.Length-offset);
                    await file.Stream.ReadExactlyAsync(buffer.AsMemory(0,size),token).ConfigureAwait(false);
                    byte[] block=buffer.AsSpan(0,size).ToArray();
                    digest.AppendData(block);
                    await WriteChunk(lanes[currentLane],key,id,offset,block,token).ConfigureAwait(false);
                    offset+=size;
                    if(mode==2)currentLane=(currentLane+1)%lanes.Count;
                    progress(index,offset,false);
                }
                if(file.Stream.Length!=file.Length||!Convert.ToHexStringLower(digest.GetHashAndReset()).Equals(file.Hash,StringComparison.OrdinalIgnoreCase))
                    throw new IOException(I18n.Diagnostic("A Xiaomi Lyra source file was changed during the transfer.", "055e33bf24f9"));
                await WriteChunk(lanes[currentLane],key,id,offset,[],token).ConfigureAwait(false);
                var end=await media.ReadEvent(5,token).ConfigureAwait(false);
                if(end.Number(1)!=id||end.Number(2)!=1)throw new IOException(I18n.Diagnostic("Lyra object did not confirm a file.", "fe119326c7d0"));
                progress(index,offset,true);
            }
            await media.SendEnvelope(7,Write(Integer(1,requestId),Text(2,job)),token).ConfigureAwait(false);
            var complete=Read(await media.ReadEnvelope(8,token).ConfigureAwait(false));
            long completedId=complete.Number(1,false);
            if(completedId!=0&&completedId!=requestId)
                throw new IOException(I18n.Diagnostic("Lyra recipient confirms another degree.", "1d1a3138dbef"));
        }
        finally
        {
            foreach(var lane in lanes)lane.Dispose();
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static ReceivedFile[] ReviewFiles(NearbyWire body)
    {
        byte[][] raw=body.Repeated(5);
        if(raw.Length is <1 or >32)throw new IOException(I18n.Diagnostic("Lyra file offer does not contain a permitted number of files.", "a1407cd086f7"));
        var ids=new HashSet<string>(StringComparer.Ordinal);
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files=new List<ReceivedFile>();
        foreach(var item in raw)
        {
            var file=Read(item,65536);
            string id=file.String(3),name=LocalSendProtocol.FileName(file.String(1));
            long size=file.Number(2);
            if(id.Length is <1 or >128||id.Any(char.IsControl)||!ids.Add(id)||!names.Add(name)||size<0)
                throw new IOException(I18n.Diagnostic("Invalid Lyra file entry.", "ef2164cf07a7"));
            string? hash=file.String(4,false);
            if(hash.Length!=64||!hash.All(Uri.IsHexDigit))hash=null;
            files.Add(new(id,name,size,hash,LocalSendProtocol.FileType(name)));
        }
        return files.ToArray();
    }
    private static async Task<Staged> Stage(ChannelReader<Chunk> reader,uint stream,ReceivedFile file,string directory,
        Action<long> progress,CancellationToken owner)
    {
        string path=Path.Combine(directory,".mtdl-lyra-"+Guid.NewGuid().ToString("N")+".part");
        if(LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory)throw new IOException(I18n.Diagnostic("Lyra reception folder has been changed.", "a59919615d3b"));
        bool owned=false,keep=false;
        try
        {
            await using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous);
            owned=true;
            using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var pending=new SortedDictionary<long,byte[]>();
            long next=0,buffered=0;
            bool end=false;
            while(!end||next!=file.Size)
            {
                using var idle=CancellationTokenSource.CreateLinkedTokenSource(owner);
                idle.CancelAfter(TimeSpan.FromSeconds(120));
                var item=await reader.ReadAsync(idle.Token).ConfigureAwait(false);
                if(item.Id!=stream||item.Offset<next||item.Offset>file.Size||item.Data.Length>file.Size-item.Offset)
                    throw new IOException(I18n.Diagnostic("Lyra file block does not belong to the confirmed file range.", "3bd118289056"));
                if(item.Data.Length==0)
                {
                    if(end||item.Offset!=file.Size)throw new IOException(I18n.Diagnostic("Lyra file ends prematurely or double.", "ca31f4d0f730"));
                    end=true;continue;
                }
                long last=item.Offset+item.Data.Length;
                if(pending.Any(entry=>entry.Key<last&&entry.Key+entry.Value.Length>item.Offset))
                    throw new IOException(I18n.Diagnostic("Lyra file blocks overlap.", "e0b6ecaf23b2"));
                if(pending.Count>=4096||buffered+item.Data.Length>128L*1024*1024)
                    throw new IOException(I18n.Diagnostic("Lyra file channels are too far apart.", "ffedc22c77a8"));
                pending.Add(item.Offset,item.Data);buffered+=item.Data.Length;
                while(pending.Remove(next,out var bytes))
                {
                    await output.WriteAsync(bytes,owner).ConfigureAwait(false);
                    digest.AppendData(bytes);
                    next+=bytes.Length;buffered-=bytes.Length;progress(next);
                }
            }
            await output.FlushAsync(owner).ConfigureAwait(false);output.Flush(true);
            string hash=Convert.ToHexStringLower(digest.GetHashAndReset());
            if(file.ExpectedHash!=null&&!hash.Equals(file.ExpectedHash,StringComparison.OrdinalIgnoreCase))
                throw new CryptographicException(I18n.Diagnostic("Lyra file does not match the confirmed SHA-256 checksum.", "b89895b37811"));
            keep=true;
            return new(file,path,hash,file.ExpectedHash!=null);
        }
        finally{if(owned&&!keep)try{File.Delete(path);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}}
    }

    internal static async Task Receive(XiaomiLyraExpress media,LocalLink link,IPAddress peer,string directory,int laneCount,long maximum,
        Func<IncomingOffer,CancellationToken,Task<bool>> approve,Func<string,LocalSendIncomingFile,string,CancellationToken,LocalSendFileResult> publish,
        Action<long> progress,Action<LocalSendFileResult> completed,CancellationToken owner)
    {
        if(laneCount is <1 or >8)throw new FormatException(I18n.Diagnostic("Select up to eight Lyra reception channels.", "a906c9a73ca4"));
        using var listener=link.ListenTcp(0,laneCount+2);
        byte[] key=RandomNumberGenerator.GetBytes(16);
        int port=((IPEndPoint)listener.LocalEndPoint!).Port;
        using var transfer=CancellationTokenSource.CreateLinkedTokenSource(owner);
        var token=transfer.Token;
        var chunks=Channel.CreateBounded<Chunk>(new BoundedChannelOptions(laneCount*2)
        {SingleReader=true,SingleWriter=false,FullMode=BoundedChannelFullMode.Wait});
        var staged=new List<Staged>();
        var readers=new List<Task>();
        var acceptedOffer=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? accepter=null;
        try
        {
            async Task ReadLane(NetworkStream stream)
            {
                using(stream)
                {
                    try
                    {
                        if(!await acceptedOffer.Task.WaitAsync(token).ConfigureAwait(false))return;
                        while(!token.IsCancellationRequested&&await ReadChunk(stream,key,token).ConfigureAwait(false) is {} part)
                            await chunks.Writer.WriteAsync(part,token).ConfigureAwait(false);
                    }
                    catch(OperationCanceledException)when(token.IsCancellationRequested){}
                    catch(Exception error)when(error is not OutOfMemoryException){chunks.Writer.TryComplete(error);}
                }
            }
            accepter=Task.Run(async()=>
            {
                using var accepting=CancellationTokenSource.CreateLinkedTokenSource(token);
                accepting.CancelAfter(TimeSpan.FromMinutes(3));
                try
                {
                    while(readers.Count<laneCount)
                    {
                        var stream=await link.AcceptTcp(listener,peer,accepting.Token).ConfigureAwait(false);
                        readers.Add(ReadLane(stream));
                    }
                }
                catch(OperationCanceledException){}
                catch(Exception error)when(error is not OutOfMemoryException){chunks.Writer.TryComplete(error);}
                finally
                {
                    listener.Dispose();
                    await Task.WhenAll(readers).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    chunks.Writer.TryComplete();
                }
            },CancellationToken.None);
            // Establish the TCP lanes before consent, but leave their readers
            // blocked until the exact offer has been accepted.
            await media.Event(1,token,Int(1,1),Int(2,0),Int(3,(uint)port),Bytes(4,key),Byte(5,(byte)laneCount),Byte(6,0)).ConfigureAwait(false);
            var offered=Read(await media.ReadEnvelope(1,token).ConfigureAwait(false));
            var files=ReviewFiles(offered);
            long total=files.Sum(file=>file.Size),request=offered.Number(1,false);
            string name=TvLibrary.Title(offered.String(2,false),100);
            bool allowed=total<=maximum&&new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace>=total+16*1024*1024&&
                await approve(new(name,files.Select(file=>new LocalSendIncomingFile(file.Id,file.Name,file.Size,file.Type,file.ExpectedHash)).ToArray(),total),token).ConfigureAwait(false);
            await media.SendEnvelope(2,Write(Integer(1,request),Integer(3,allowed?0:1)),token).ConfigureAwait(false);
            acceptedOffer.TrySetResult(allowed);
            if(!allowed){await media.Flush(token).ConfigureAwait(false);throw new IOException(I18n.Diagnostic("The Xiaomi Lyra file offer has been rejected or is too large.", "ccdd90759da9"));}
            var remaining=files.ToDictionary(file=>file.Id,StringComparer.Ordinal);
            var streamIds=new HashSet<uint>();
            long done=0;
            while(remaining.Count>0)
            {
                var opening=await media.ReadEvent(3,token).ConfigureAwait(false);
                uint id=opening.Number(1);
                if(id==0||!streamIds.Add(id)||!remaining.Remove(opening.String(5),out var file)||
                    opening.Size(2)>=0&&opening.Size(2)!=file.Size||opening.String(4)!=file.Name)
                    throw new IOException(I18n.Diagnostic("Lyra file channel is not part of the confirmed offer.", "61dad91a810b"));
                await media.Event(4,token,Int(1,id),Int(2,laneCount==1?1u:2u)).ConfigureAwait(false);
                var result=await Stage(chunks.Reader,id,file,directory,bytes=>progress(done+bytes),token).ConfigureAwait(false);
                staged.Add(result);
                done+=file.Size;
                await media.Event(5,token,Int(1,id),Int(2,1)).ConfigureAwait(false);
            }
            _=await media.ReadEnvelope(7,token).ConfigureAwait(false);
            foreach(var file in staged)
            {
                token.ThrowIfCancellationRequested();
                completed(publish(file.Path,new LocalSendIncomingFile(file.File.Id,file.File.Name,file.File.Size,file.File.Type,file.File.ExpectedHash),
                    file.Hash,token));
            }
            await media.SendEnvelope(8,Write(Integer(1,request)),token).ConfigureAwait(false);
            await media.Flush(token).ConfigureAwait(false);
        }
        finally
        {
            await transfer.CancelAsync().ConfigureAwait(false);
            listener.Dispose();
            if(accepter!=null)await accepter.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            foreach(var file in staged)try{File.Delete(file.Path);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}
            CryptographicOperations.ZeroMemory(key);
        }
    }
}
