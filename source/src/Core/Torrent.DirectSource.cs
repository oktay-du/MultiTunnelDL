using System.Net;
using System.Net.Http.Headers;

namespace MultiTunnelDL.Core;

internal static partial class Torrent
{
    internal sealed record DirectSource(string InfoHash,int FileIndex,long Length,Uri Address,string? Tag,
        Func<bool> StillAllowed);

    // One selected HTTPS file. Peer pieces that straddle a boundary stay with the swarm.
    private sealed class DirectReader(HttpClient http,Meta meta,DirectSource source,DownloadPacer? pacer)
    {
        private string? version=source.Tag;
        private FileEntry File=>meta.Files[source.FileIndex];
        internal bool Covers(int index,int size)
        {
            if(meta.Private || source.InfoHash!=meta.SelectionHash || (uint)source.FileIndex>=(uint)meta.Files.Length ||
                File.Padding || File.Offset is not {} start || File.Size!=source.Length)return false;
            long relative=(long)index*meta.PieceSize-start;
            return relative>=0 && size>0 && relative<=File.Size-size;
        }

        internal async Task<bool> Read(int index,Memory<byte> bytes,CancellationToken token,Action<int>? received=null)
        {
            if(!Covers(index,bytes.Length) || !source.StillAllowed())throw new IOException(I18n.Diagnostic("HTTPS mapping expired.", "dafafec3a1a6"));
            long from=(long)index*meta.PieceSize-File.Offset!.Value;
            long end=from+bytes.Length-1;
            using var request=new HttpRequestMessage(HttpMethod.Get,source.Address);
            request.Options.Set(Transport.NoRedirect,true);
            request.Options.Set(Transport.BuiltinDownload,true);
            request.Headers.AcceptEncoding.ParseAdd("identity");
            request.Headers.Range=new RangeHeaderValue(from,end);
            if(version!=null)
            {
                if(!EntityTagHeaderValue.TryParse(version,out var tag) || tag.IsWeak || tag.Tag=="*")
                    throw new IOException(I18n.Diagnostic("Not a strong version document.", "76661dd8fe65"));
                request.Headers.IfMatch.Add(tag);
            }
            using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(20));
            using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,limit.Token);
            var headers=response.Content.Headers;
            var range=headers.ContentRange;
            if(response.StatusCode!=HttpStatusCode.PartialContent || range?.Unit!="bytes" || range.From!=from ||
                range.To!=end || range.Length!=source.Length || headers.ContentEncoding.Count!=0 ||
                headers.ContentLength!=bytes.Length || headers.ContentType?.MediaType is "text/html" or "application/xhtml+xml" ||
                response.Headers.ETag is not {IsWeak:false,Tag:not "*"} actual ||
                version!=null && actual.ToString()!=version ||
                response.RequestMessage?.RequestUri is {} final && final!=source.Address)
                throw new IOException(I18n.Diagnostic("Unconfirmed file range or modified HTTPS version.", "02347e429099"));
            version??=actual.ToString();
            await using var input=await response.Content.ReadAsStreamAsync(limit.Token);
            await ReadSeedBody(input,bytes,pacer,limit,token,received);
            limit.CancelAfter(TimeSpan.FromSeconds(20));
            if(await input.ReadAsync(new byte[1],limit.Token)!=0 || !source.StillAllowed())
                throw new IOException(I18n.Diagnostic("HTTPS source has changed.", "79d081c211ad"));
            return VerifyPiece(meta,index,bytes.Span);
        }
    }
}

