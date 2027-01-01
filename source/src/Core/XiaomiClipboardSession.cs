using System.Security.Cryptography;
using System.Text;
using static MultiTunnelDL.Core.NearbyWire;

namespace MultiTunnelDL.Core;

internal static class XiaomiClipboardSession
{
    internal sealed record Content(string? Text,string? Html);
    internal sealed record Offer(byte Sequence,byte[] Codes,XiaomiClipboardFile[] Files);
    internal sealed record SendResult(bool Announced,bool TextRequested,LocalSendFileResult[] Files);
    internal static async Task<SendResult> Send(XiaomiLyraSession session,Content content,XiaomiClipboardFiles.Source[] files,
        Action<string> status,Action<int,long,bool> progress,CancellationToken owner)
    {
        byte sequence=(byte)RandomNumberGenerator.GetInt32(0,127);
        byte? textCode=content.Text!=null&&content.Html!=null?XiaomiClipboardWire.BothCode:
            content.Text!=null?XiaomiClipboardWire.TextCode:content.Html!=null?XiaomiClipboardWire.HtmlCode:null;
        var codes=new List<byte>();
        if(textCode.HasValue)codes.Add(textCode.Value);
        codes.AddRange(files.Select(file=>XiaomiClipboardWire.Mime(file.File.Mime)));
        byte[] extended=[];
        if(files.Length==0&&textCode is XiaomiClipboardWire.TextCode or XiaomiClipboardWire.HtmlCode)
        {
            byte[] bytes=Encoding.UTF8.GetBytes(content.Text??content.Html!);
            if(bytes.Length<2048)extended=bytes;
        }
        var advertisement=new XiaomiClipboardWire.Advertisement(sequence,files.Length>0||extended.Length==0&&textCode.HasValue,codes.ToArray(),extended);
        await session.PublishClipboard(XiaomiClipboardWire.Encode(advertisement),owner).ConfigureAwait(false);
        status("announced");
        var results=files.Select(file=>new LocalSendFileResult(file.File.Index.ToString(),file.File.Name,file.File.Bytes,0,"pending",file.Hash)).ToArray();
        var textRequestedCodes=new HashSet<byte>();
        XiaomiLyraSdk? channel=null;
        using var active=CancellationTokenSource.CreateLinkedTokenSource(owner);
        try
        {
            channel=await session.AcceptClipboard(active.Token).ConfigureAwait(false);
            status("serving");
            var maintaining=session.Maintain(active.Token);
            var serving=Serve(channel,active.Token);
            try
            {
                var done=await Task.WhenAny(maintaining,serving).ConfigureAwait(false);
                await done.ConfigureAwait(false);
                if(done==serving)await channel.Flush(active.Token).ConfigureAwait(false);
            }
            finally
            {
                await active.CancelAsync().ConfigureAwait(false);
                await Task.WhenAll(maintaining,serving).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
        catch(OperationCanceledException)when(owner.IsCancellationRequested){}
        finally{if(channel!=null)await channel.DisposeAsync().ConfigureAwait(false);}
        return new(true,(content.Text==null||textRequestedCodes.Contains(XiaomiClipboardWire.TextCode))&&
            (content.Html==null||textRequestedCodes.Contains(XiaomiClipboardWire.HtmlCode)),results);

        async Task Serve(XiaomiLyraSdk link,CancellationToken token)
        {
            while(!token.IsCancellationRequested)
            {
                byte[] bytes=await link.Read(token).ConfigureAwait(false);
                var request=Read(bytes,2*1024*1024);
                long kind=request.Number(1,false);
                if(kind is not (0 or 1 or 4 or 6))continue;
                var body=request.Message((int)kind+2);
                long selected=body.Number(1,false);
                if(kind==6)
                {
                    // A peer may only enumerate the one publication explicitly
                    // selected in this session; never return OS clipboard history.
                    var previews=new List<Field>();
                    if(textCode.HasValue)
                        previews.Add(Data(3,Write(Integer(1,textCode.Value),Integer(3,Encoding.UTF8.GetByteCount(content.Text??content.Html!)))));
                    foreach(var file in files)
                        previews.Add(Data(3,Write(Integer(1,XiaomiClipboardWire.Mime(file.File.Mime)),Text(2,file.File.Name),Integer(3,file.File.Bytes))));
                    await link.Send(XiaomiClipboardWire.Message(7,Integer(1,sequence),
                        Data(2,Write([Integer(1,sequence),Integer(2,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),..previews]))),token).ConfigureAwait(false);
                    continue;
                }
                int index=(int)Math.Clamp(body.Number(2,false),int.MinValue,int.MaxValue);
                if(kind==0)
                {
                    long code=body.Number(3,false);
                    if(code is <0 or >255||selected is <0 or >126||index<0||index>7)throw new IOException(I18n.Diagnostic("Invalid Xiaomi clipboard request.", "e91f8ff2ec83"));
                    string? text=selected==sequence&&index==0?code switch
                    {XiaomiClipboardWire.TextCode=>content.Text,XiaomiClipboardWire.HtmlCode=>content.Html,_=>null}:null;
                    await link.Send(XiaomiClipboardWire.TextResponse((byte)selected,index,(byte)code,text),token).ConfigureAwait(false);
                    if(text!=null)textRequestedCodes.Add((byte)code);
                }
                else if(kind==1)
                {
                    if(selected is <0 or >126)throw new IOException(I18n.Diagnostic("Invalid Xiaomi clipboard identifier.", "a065c678144a"));
                    await link.Send(XiaomiClipboardWire.InfoResponse((byte)selected,selected==sequence?files.Select(item=>item.File):[]),token).ConfigureAwait(false);
                }
                else if(kind==4)
                {
                    if(selected is <0 or >126||index<0||index>7)throw new IOException(I18n.Diagnostic("Invalid Xiaomi clipboard file identifier.", "3526e546fd6f"));
                    int fileIndex=Array.FindIndex(files,file=>file.File.Index==index);
                    if(selected!=sequence||fileIndex<0)
                        await link.Send(XiaomiClipboardWire.FileFailure((byte)selected,index),token).ConfigureAwait(false);
                    else
                    {
                        var file=files[fileIndex];
                        await XiaomiClipboardFiles.SendFile(link,file,amount=>
                        {
                            results[fileIndex]=results[fileIndex] with{SentBytes=amount,State="sending"};
                            progress(fileIndex,amount,false);
                        },token).ConfigureAwait(false);
                        results[fileIndex]=results[fileIndex] with{SentBytes=file.File.Bytes,State="acknowledged"};
                        progress(fileIndex,file.File.Bytes,true);
                    }
                }
                bool allText=(content.Text==null||textRequestedCodes.Contains(XiaomiClipboardWire.TextCode))&&
                    (content.Html==null||textRequestedCodes.Contains(XiaomiClipboardWire.HtmlCode));
                if(allText&&results.All(file=>file.State=="acknowledged"))return;
            }
        }
    }
    internal static async Task<(Content Content,LocalSendFileResult[] Results)> Receive(XiaomiLyraSession session,string directory,long maximum,
        Func<Offer,CancellationToken,Task<bool>> approve,Func<string,XiaomiClipboardFile,string,CancellationToken,LocalSendFileResult> publish,
        Action<long> progress,CancellationToken owner)
    {
        XiaomiClipboardWire.Advertisement? advertisement=null;
        while(advertisement==null)
        {
            byte[] message=await session.ReadClipboard(owner).ConfigureAwait(false);
            advertisement=XiaomiClipboardWire.Decode(message).LastOrDefault();
        }
        if(advertisement.Mimes.Count(XiaomiClipboardWire.IsText)>1)throw new IOException(I18n.Diagnostic("Several independent Xiaomi clipboard texts are not clear.", "258b39c98e67"));
        string? text=XiaomiClipboardWire.Inline(advertisement,XiaomiClipboardWire.TextCode);
        string? html=XiaomiClipboardWire.Inline(advertisement,XiaomiClipboardWire.HtmlCode);
        if(text!=null||html!=null)
        {
            if(!await approve(new(advertisement.Sequence,advertisement.Mimes,[]),owner).ConfigureAwait(false))
                throw new OperationCanceledException(I18n.Diagnostic("Xiaomi clipboard offer rejected.", "da4056698222"));
            return (new(text,html),[]);
        }
        await using var channel=await session.OpenClipboard(owner).ConfigureAwait(false);
        using var active=CancellationTokenSource.CreateLinkedTokenSource(owner);
        var maintain=session.Maintain(active.Token);
        var transfer=Fetch(active.Token);
        try
        {
            var done=await Task.WhenAny(maintain,transfer).ConfigureAwait(false);
            if(done!=transfer)
            {await done.ConfigureAwait(false);throw new IOException(I18n.Diagnostic("Xiaomi interim storage connection terminated.", "91a6396a493e"));}
            var result=await transfer.ConfigureAwait(false);
            await channel.Flush(active.Token).ConfigureAwait(false);
            return result;
        }
        finally
        {
            await active.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(maintain,transfer).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        async Task<(Content,LocalSendFileResult[])> Fetch(CancellationToken token)
        {
            XiaomiClipboardFile[] files=[];
            if(advertisement.Mimes.Any(code=>!XiaomiClipboardWire.IsText(code)))
            {
                await channel.Send(XiaomiClipboardWire.InfoRequest(advertisement.Sequence),token).ConfigureAwait(false);
                files=XiaomiClipboardWire.ReadInfo(await ReadWithDeadline(channel,token).ConfigureAwait(false),advertisement,maximum);
                if(new DriveInfo(Path.GetPathRoot(directory)!).AvailableFreeSpace<files.Sum(file=>file.Bytes))
                    throw new IOException(I18n.Diagnostic("Storage space for Xiaomi clipboard files is not enough.", "3068aac4bbf8"));
            }
            if(!await approve(new(advertisement.Sequence,advertisement.Mimes,files),token).ConfigureAwait(false))
                throw new OperationCanceledException(I18n.Diagnostic("Xiaomi clipboard offer rejected.", "da4056698222"));
            for(int index=0;index<advertisement.Mimes.Length;index++)
            {
                byte code=advertisement.Mimes[index];
                if(code is XiaomiClipboardWire.TextCode or XiaomiClipboardWire.BothCode)text=await FetchText(index,XiaomiClipboardWire.TextCode,token).ConfigureAwait(false);
                if(code is XiaomiClipboardWire.HtmlCode or XiaomiClipboardWire.BothCode)html=await FetchText(index,XiaomiClipboardWire.HtmlCode,token).ConfigureAwait(false);
            }
            var results=new List<LocalSendFileResult>();long offset=0;
            foreach(var file in files)
            {
                token.ThrowIfCancellationRequested();
                if(LocalShareFiles.ValidateLocalOutputDirectory(directory)!=directory)throw new IOException(I18n.Diagnostic("Xiaomi reception folder has been changed.", "606009d7e57a"));
                string path=Path.Combine(directory,".mtdl-clipboard-"+Guid.NewGuid().ToString("N")+".part");
                await channel.Send(XiaomiClipboardWire.FileRequest(advertisement.Sequence,file.Index),token).ConfigureAwait(false);
                try
                {
                    results.Add(await XiaomiClipboardFiles.ReceiveFile(channel,file,path,(staging,hash)=>publish(staging,file,hash,token),
                        amount=>progress(offset+amount),token).ConfigureAwait(false));
                }
                finally{try{File.Delete(path);}catch(Exception error)when(error is IOException or UnauthorizedAccessException){}}
                offset+=file.Bytes;
            }
            return (new(text,html),results.ToArray());
        }
        async Task<string?> FetchText(int index,byte code,CancellationToken token)
        {
            await channel.Send(XiaomiClipboardWire.TextRequest(advertisement.Sequence,index,code),token).ConfigureAwait(false);
            return XiaomiClipboardWire.ReadText(await ReadWithDeadline(channel,token).ConfigureAwait(false),advertisement.Sequence,index,code);
        }
    }
    private static async Task<byte[]> ReadWithDeadline(XiaomiLyraSdk channel,CancellationToken owner)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(owner);timeout.CancelAfter(TimeSpan.FromSeconds(45));
        return await channel.Read(timeout.Token).ConfigureAwait(false);
    }
}
