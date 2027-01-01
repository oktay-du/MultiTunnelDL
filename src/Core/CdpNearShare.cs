using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

internal static class CdpNearShare
{
    private const string Application="0D472C30-80B5-4722-A279-0F3B97F0DCF2",ApplicationName="NearSharePlatform";
    private const uint Start=1,Complete=2,Request=3,Response=4,Cancel=5,Handshake=6;
    private const int Block=102400;
    internal const long MaximumBytes=128L*1024*1024*1024;
    internal sealed record File(uint Content,string Name,long Bytes);
    internal sealed record Offer(File[] Files,long Total,string? Link,CdpResumeOffer? Resume=null);
    internal sealed record Outgoing(File File,Stream Data);
    internal static string Link(string value)
    {
        if(value.Length>8192 || value.Any(char.IsControl) || !Uri.TryCreate(value,UriKind.Absolute,out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.UserInfo.Length>0)throw new FormatException(I18n.Diagnostic("Specify a single HTTP or HTTPS address.", "e30ffad48cf1"));
        return value;
    }
    internal static string FileName(string value)=>LocalSendProtocol.FileName(value);
    internal static string Id(uint value)=>value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    private static uint Control(IReadOnlyDictionary<string,object> message)=>checked((uint)CdpValueSet.Number(message,"ControlMessage"));
    private static async Task<(ulong Channel,bool Resume)> SenderChannel(CdpSession session,bool resume,CancellationToken token)
    {
        ulong handshake=await session.OpenChannel(Application,ApplicationName,token).ConfigureAwait(false);Guid operation=Guid.NewGuid();
        var request=new Dictionary<string,object>{["ControlMessage"]=Handshake,["MinPlatformVersion"]=1u,
            ["MaxPlatformVersion"]=1u,["OperationId"]=operation};
        if(resume)CdpResumeOffer.Advertise(request);
        await session.WriteValue(handshake,0,request,token).ConfigureAwait(false);
        var result=await session.ReadValue(handshake,token).ConfigureAwait(false);
        if(CdpValueSet.Number(result.Values,"VersionHandShakeResult")!=1 ||
            CdpValueSet.Number(result.Values,"SelectedPlatformVersion")!=1)throw new IOException(I18n.Diagnostic("Nearby sharing protocol version was rejected.", "d95f3a6582b9"));
        return (await session.OpenChannel(operation.ToString("D").ToUpperInvariant(),ApplicationName,token).ConfigureAwait(false),
            resume && CdpResumeOffer.Supports(result.Values));
    }
    internal static async Task<(ulong Channel,bool Resume)> ReceiverChannel(CdpSession session,CancellationToken token,bool resume=false)
    {
        ulong handshake=await session.AnswerChannel(Application,ApplicationName,1,token).ConfigureAwait(false);
        var request=await session.ReadValue(handshake,token).ConfigureAwait(false);
        var values=request.Values;
        if(Control(values)!=Handshake || CdpValueSet.Number(values,"MinPlatformVersion")>1 ||
            CdpValueSet.Number(values,"MaxPlatformVersion")<1 || CdpValueSet.Get<Guid>(values,"OperationId")==Guid.Empty)
            throw new IOException(I18n.Diagnostic("Nearby sharing protocol version is not available.", "8e0cf256ddea"));
        Guid operation=CdpValueSet.Get<Guid>(values,"OperationId");
        bool negotiated=resume && CdpResumeOffer.Supports(values);
        var response=new Dictionary<string,object>{["SelectedPlatformVersion"]=1u,["VersionHandShakeResult"]=1u};
        if(negotiated)CdpResumeOffer.Advertise(response);
        await session.WriteValue(handshake,request.Message,response,token).ConfigureAwait(false);
        return (await session.AnswerChannel(operation.ToString("D").ToUpperInvariant(),ApplicationName,2,token).ConfigureAwait(false),negotiated);
    }
    private static Dictionary<string,object> Describe(Offer offer)
    {
        if(offer.Link!=null)return new(){["ControlMessage"]=Start,["DataKind"]=1u,["BytesToSend"]=0UL,["FileCount"]=0u,["Uri"]=offer.Link};
        var values=new Dictionary<string,object>{["ControlMessage"]=Start,["DataKind"]=2u,["BytesToSend"]=(ulong)offer.Total,["FileCount"]=(uint)offer.Files.Length,
            ["ContentIds"]=offer.Files.Select(file=>file.Content).ToArray(),["ContentSizes"]=offer.Files.Select(file=>(ulong)file.Bytes).ToArray(),
            ["FileNames"]=offer.Files.Select(file=>file.Name).ToArray()};
        offer.Resume?.Describe(values,offer.Resume.Continuation);
        return values;
    }
    internal static async Task<(Offer View,uint Message)> ReadOffer(CdpSession session,ulong channel,long maximum,CancellationToken token,bool resume=false)
    {
        var incoming=await session.ReadValue(channel,token).ConfigureAwait(false);var values=incoming.Values;
        if(Control(values)!=Start)throw CdpWire.Invalid();
        ulong kind=CdpValueSet.Number(values,"DataKind"),count=CdpValueSet.Number(values,"FileCount"),total=CdpValueSet.Number(values,"BytesToSend");
        if(kind==1 && count==0 && total==0)
        {
            _=CdpResumeOffer.Read(values,0,resume);
            return (new([],0,Link(CdpValueSet.Get<string>(values,"Uri"))),incoming.Message);
        }
        if(kind!=2 || count is <1 or >32 || total>(ulong)maximum)throw CdpWire.Invalid();
        var ids=CdpValueSet.Get<uint[]>(values,"ContentIds");var sizes=CdpValueSet.Get<ulong[]>(values,"ContentSizes");
        var names=CdpValueSet.Get<string[]>(values,"FileNames");
        if(ids.LongLength!=(long)count || sizes.Length!=ids.Length || names.Length!=ids.Length || ids.Distinct().Count()!=ids.Length)
            throw CdpWire.Invalid();
        var result=new File[ids.Length];var used=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long sum=0;
        for(int i=0;i<ids.Length;i++)
        {
            string name=FileName(names[i]);
            if(!used.Add(name) || sizes[i]>(ulong)maximum || sizes[i]>(ulong)(maximum-sum))throw CdpWire.Invalid();
            long bytes=(long)sizes[i];sum+=bytes;result[i]=new(ids[i],name,bytes);
        }
        if((ulong)sum!=total)throw CdpWire.Invalid();
        return (new(result,sum,null,CdpResumeOffer.Read(values,result.Length,resume)),incoming.Message);
    }
    internal static Task Decision(CdpSession session,ulong channel,uint message,bool accepted,CancellationToken token)=>
        session.WriteValue(channel,message,new(){["ControlMessage"]=accepted?Complete:Cancel},token);
    internal static async Task Download(CdpSession session,ulong channel,uint message,File file,Stream output,
        Action<long> progress,Func<bool> allowed,CancellationToken token,long offset=0)
    {
        if(offset<0 || offset>file.Bytes || output.Length!=offset)throw CdpWire.Invalid();
        output.Position=offset;
        if(offset>0 && offset==file.Bytes)return;
        // Empty files are requested once, so the sender can acknowledge their
        // existence independently of the byte count.
        do
        {
            if(!allowed())throw new OperationCanceledException(token);
            using var idle=CancellationTokenSource.CreateLinkedTokenSource(token);idle.CancelAfter(TimeSpan.FromSeconds(40));
            int size=(int)Math.Min(Block,file.Bytes-offset);
            (uint Message,Dictionary<string,object> Values) response;
            try
            {
                await session.WriteValue(channel,message,new(){["ControlMessage"]=Request,["ContentId"]=file.Content,
                    ["BlobPosition"]=(ulong)offset,["BlobSize"]=(uint)size},idle.Token).ConfigureAwait(false);
                response=await session.ReadValue(channel,idle.Token).ConfigureAwait(false);
            }
            catch(Exception error)when(!token.IsCancellationRequested && allowed() && NearbyTransportInterruption.Recoverable(error))
            {throw new CdpConnectionLostException(error);}
            var values=response.Values;
            if(Control(values)==Cancel)throw new OperationCanceledException(I18n.Diagnostic("The near-sharing channel has cancelled.", "76426d54d43d"));
            if(Control(values)!=Response || response.Message!=message || CdpValueSet.Number(values,"ContentId")!=file.Content ||
                CdpValueSet.Number(values,"BlobPosition")!=(ulong)offset)throw CdpWire.Invalid();
            byte[] bytes=CdpValueSet.Get<byte[]>(values,"DataBlob");
            if(bytes.Length!=size || !allowed())throw CdpWire.Invalid();
            await output.WriteAsync(bytes,token).ConfigureAwait(false);
            offset+=bytes.Length;progress(offset);
        }while(offset<file.Bytes);
    }
    private sealed class Coverage
    {
        private readonly List<(long Start,long End)> ranges=[];
        internal long Received{get;private set;}
        internal void Include(long start,long end)
        {
            if(end==start)return;
            int at=0;while(at<ranges.Count && ranges[at].End<start)at++;
            while(at<ranges.Count && ranges[at].Start<=end)
            {
                var existing=ranges[at];Received-=existing.End-existing.Start;
                start=Math.Min(start,existing.Start);end=Math.Max(end,existing.End);ranges.RemoveAt(at);
            }
            if(ranges.Count>=4096)throw new IOException(I18n.Diagnostic("Nearby sharing recipients request too many separate areas.", "52767ac8e8f7"));
            ranges.Insert(at,(start,end));Received+=end-start;
        }
    }
    internal static async Task<bool> Upload(CdpSession session,Outgoing[] files,string? link,Action<string,uint,long> progress,
        Func<bool> allowed,CancellationToken token,CdpResumeSendState? resume=null,bool continuation=false)
    {
        ulong channel;bool negotiated;
        using(var setup=CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            setup.CancelAfter(TimeSpan.FromSeconds(40));(channel,negotiated)=await SenderChannel(session,resume!=null,setup.Token).ConfigureAwait(false);
            if(continuation && !negotiated)throw new CryptographicException(I18n.Diagnostic("Nearby sharing continuation is no longer available.", "f114c8a155fc"));
            var offer=new Offer(files.Select(file=>file.File).ToArray(),files.Sum(file=>file.File.Bytes),link,
                negotiated?resume!.Offer with{Continuation=continuation}:null);
            await session.WriteValue(channel,10,Describe(offer),setup.Token).ConfigureAwait(false);
        }
        var selected=files.ToDictionary(file=>file.File.Content);var coverage=files.ToDictionary(file=>file.File.Content,_=>new Coverage());
        bool announced=false;var offeredEmpty=files.Where(file=>file.File.Bytes==0).Select(file=>file.File.Content).ToHashSet();
        progress(continuation?"reconnecting":"awaiting-receiver",0,0);
        if(negotiated)
        {
            using var confirmation=CancellationTokenSource.CreateLinkedTokenSource(token);
            confirmation.CancelAfter(TimeSpan.FromSeconds(continuation?30:120));
            var accepted=await session.ReadValue(channel,confirmation.Token).ConfigureAwait(false);
            if(Control(accepted.Values)==Cancel)return false;
            if(accepted.Message!=10)throw CdpWire.Invalid();
            var offsets=resume!.Offer.ReadApproval(accepted.Values,files.Select(item=>item.File).ToArray(),continuation);
            resume.Confirm(offsets);announced=true;
            foreach(var offset in offsets)
            {
                coverage[offset.Content].Include(0,offset.Bytes);
                if(offset.Complete)offeredEmpty.Remove(offset.Content);
                progress("sending",offset.Content,offset.Bytes);
            }
        }
        long repeated=0;long allowance=files.Sum(file=>file.File.Bytes);
        while(allowed())
        {
            using var idle=CancellationTokenSource.CreateLinkedTokenSource(token);
            idle.CancelAfter(TimeSpan.FromSeconds(announced?45:120));
            var response=await session.ReadValue(channel,idle.Token).ConfigureAwait(false);
            var values=response.Values;
            if(negotiated && response.Message!=10)throw CdpWire.Invalid();
            switch(Control(values))
            {
                case Cancel:return false;
                case Complete:
                    if(files.Any(file=>coverage[file.File.Content].Received!=file.File.Bytes))
                        throw new IOException(I18n.Diagnostic("Nearby sharing confirmation contains file areas that have not yet been delivered.", "67827546d4d3"));
                    if(negotiated)
                    {
                        if(offeredEmpty.Count!=0)throw new IOException(I18n.Diagnostic("An empty nearby sharing file was not confirmed.", "181185c5155c"));
                        try{await session.WriteValue(channel,response.Message,resume!.Offer.FinalReceipt(),idle.Token).ConfigureAwait(false);}
                        catch(Exception error)when(!token.IsCancellationRequested && NearbyTransportInterruption.Recoverable(error)){}
                    }
                    return true;
                case Request:
                    if(link!=null)throw CdpWire.Invalid();
                    uint content=checked((uint)CdpValueSet.Number(values,"ContentId"));
                    ulong from=CdpValueSet.Number(values,"BlobPosition"),length=CdpValueSet.Number(values,"BlobSize");
                    if(!selected.TryGetValue(content,out var file) || from>(ulong)file.File.Bytes ||
                        length>131072 || length>(ulong)file.File.Bytes-from || length==0 && !offeredEmpty.Remove(content))
                        throw CdpWire.Invalid();
                    byte[] part=new byte[(int)length];file.Data.Position=(long)from;
                    try{await file.Data.ReadExactlyAsync(part,token).ConfigureAwait(false);}
                    catch(EndOfStreamException){throw new IOException(I18n.Diagnostic("The confirmed nearby sharing file has been shortened.", "ac5a72771eeb"));}
                    await session.WriteValue(channel,response.Message,new(){["ControlMessage"]=Response,["ContentId"]=content,
                        ["BlobPosition"]=from,["DataBlob"]=part},idle.Token).ConfigureAwait(false);
                    var ranges=coverage[content];long before=ranges.Received;
                    ranges.Include((long)from,(long)(from+length));repeated+=(long)length-(ranges.Received-before);
                    if(repeated>allowance+1024*1024)throw new IOException(I18n.Diagnostic("Nearby sharing recipients repeat too many file ranges.", "a72df8aad927"));
                    announced=true;progress("sending",content,ranges.Received);break;
                default:throw CdpWire.Invalid();
            }
        }
        throw new OperationCanceledException(token);
    }
}
