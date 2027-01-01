using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record PrivateMediaDownloadRequest(string Profile,string Revision,string Track,string Directory,long MaximumBytes=1073741824,
    bool Confirm=false);
public sealed record PrivateMediaDownloadStatus(string? Id=null,string State="idle",string? Profile=null,string? Name=null,long Bytes=0,
    long? Total=null,string? Issue=null);
public sealed record PrivateMediaDownloadStop(string Id,bool Confirm=false);
public sealed record PrivateMediaPlayRequest(string Profile,string Revision,string Track,bool Confirm=false);
public sealed record PrivateMediaArtworkRequest(string Profile,string Revision,string Track,string? Output=null,bool Confirm=false);
public sealed record PrivateMediaArtworkResult(string Profile,string Track,string Mime,long Bytes,string Sha256,string? File=null);
internal sealed record PrivateMediaPlayLaunch(string Root,PrivateMediaPlayRequest Request,string Title);

internal sealed record DmapTag(string Code,ReadOnlyMemory<byte> Value)
{
    internal DmapTag[] Children()=>DmapTags.Read(Value);
}
internal static class DmapTags
{
    internal static DmapTag[] Read(ReadOnlyMemory<byte> data)
    {
        var result=new List<DmapTag>();int offset=0;
        while(offset<data.Length)
        {
            if(data.Length-offset<8||result.Count>=8192)throw new IOException(I18n.Diagnostic("Invalid DMAP tag list.", "9ac34510abbf"));
            var header=data.Span.Slice(offset,8);
            string code=Encoding.ASCII.GetString(header[..4]);
            if(code.Any(character=>!char.IsAsciiLetterOrDigit(character)))throw new IOException(I18n.Diagnostic("Invalid DMAP tag.", "7098b5289798"));
            uint size=BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
            if(size>data.Length-offset-8)throw new IOException(I18n.Diagnostic("DMAP tag is incomplete.", "50b518ab7292"));
            result.Add(new(code,data.Slice(offset+8,(int)size)));offset+=8+(int)size;
        }
        return result.ToArray();
    }
    internal static DmapTag[] Root(byte[] data,string code)
    {
        var tags=Read(data);if(tags.Length!=1||tags[0].Code!=code)throw new IOException(I18n.Diagnostic("Unexpected DMAP response.", "b3d648445e22"));
        var fields=tags[0].Children();long? status=Number(fields,"mstt");
        if(status.HasValue&&status.Value!=200)throw new IOException((I18n.Diagnostic("DMAP server reports status", "6984363cca3a") + " ")+status+".");
        return fields;
    }
    internal static DmapTag? Find(IEnumerable<DmapTag> fields,string code)=>fields.FirstOrDefault(item=>item.Code==code);
    internal static string? Text(IEnumerable<DmapTag> fields,string code)
    {
        var value=Find(fields,code)?.Value;
        if(value==null||value.Value.Length>16384)return null;
        return new UTF8Encoding(false,true).GetString(value.Value.Span);
    }
    internal static long? Number(IEnumerable<DmapTag> fields,string code)
    {
        var value=Find(fields,code)?.Value;if(value==null)return null;
        var bytes=value.Value.Span;return bytes.Length switch
        {1=>bytes[0],2=>BinaryPrimitives.ReadUInt16BigEndian(bytes),4=>BinaryPrimitives.ReadUInt32BigEndian(bytes),
            8=>BinaryPrimitives.ReadUInt64BigEndian(bytes)<=long.MaxValue?(long)BinaryPrimitives.ReadUInt64BigEndian(bytes):null,_=>null};
    }
    internal static ulong? Unsigned(IEnumerable<DmapTag> fields,string code)
    {
        var tag=Find(fields,code);if(tag==null)return null;
        return tag.Value.Length==8?BinaryPrimitives.ReadUInt64BigEndian(tag.Value.Span):Number(fields,code) is long number?(ulong)number:null;
    }
    internal static DmapTag[][] Listing(DmapTag[] fields)
    {
        var list=Find(fields,"mlcl")?.Children()??[];
        if(list.Length>4096||list.Any(item=>item.Code!="mlit"))throw new IOException(I18n.Diagnostic("Invalid or too large a DMAP library.", "125809c341bb"));
        return list.Select(item=>item.Children()).ToArray();
    }
}

internal static partial class PrivateMediaControl
{
    private sealed class DmapConnection(HttpClient client,uint session,Func<bool> allowed):IAsyncDisposable
    {
        internal readonly HttpClient Client=client;
        internal string Address(string path,string? parameters=null)=>path+"?session-id="+session.ToString(CultureInfo.InvariantCulture)+
            (string.IsNullOrEmpty(parameters)?"":"&"+parameters);
        internal async Task<byte[]> Get(string path,string? parameters,CancellationToken token,int maximum=4194304)
        {
            if(!allowed())throw new IOException(I18n.Diagnostic("Local media release has been revoked.", "e276b2efe354"));
            return await HttpRead(Client,Address(path,parameters),token,maximum:maximum).ConfigureAwait(false);
        }
        public async ValueTask DisposeAsync()
        {
            if(allowed())
            {
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try{_=await Get("/logout",null,timeout.Token,65536).ConfigureAwait(false);}
                catch(Exception error)when(error is IOException or HttpRequestException or OperationCanceledException){}
            }
            Client.Dispose();
        }
    }
    private static async Task<DmapConnection> DmapOpen(PrivateMediaProfile profile,LocalLink link,IPAddress peer,Func<bool> allowed,CancellationToken token)
    {
        var client=Http(profile,link,peer,allowed);
        try
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation("Client-DAAP-Version","3.0");
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent","MultiTunnelDL/1.0");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Codecs","mp3,aac,alac,flac,wav,pcm,ogg,vorbis,opus,aiff,wma,mp4,h264,hevc");
            if(profile.Password.Length>0)
                client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Basic",Convert.ToBase64String(Encoding.UTF8.GetBytes(":"+profile.Password)));
            string login="/login"+(profile.PairingCode!=null?"?pairing-guid=0x"+profile.PairingCode.ToUpperInvariant():"");
            var reply=DmapTags.Root(await HttpRead(client,login,token,maximum:65536).ConfigureAwait(false),"mlog");
            long? id=DmapTags.Number(reply,"mlid");if(id is null or <=0 or >uint.MaxValue)throw new IOException(I18n.Diagnostic("DMAP server did not provide a valid session ID.", "fe59df07c238"));
            // The session identifies subsequent requests; do not keep resending the library password.
            client.DefaultRequestHeaders.Authorization=null;
            return new(client,(uint)id.Value,allowed);
        }
        catch{client.Dispose();throw;}
    }
    private static string Numeric(string value)
    {
        if(!uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out uint id)||id==0)
            throw new FormatException(I18n.Diagnostic("Invalid DAAP library ID.", "596ddb85ef98"));
        return id.ToString(CultureInfo.InvariantCulture);
    }
    private static string NumericTag(DmapTag[] row,string code)
    {
        long? id=DmapTags.Number(row,code);
        if(id is null or <=0 or >uint.MaxValue)throw new IOException(I18n.Diagnostic("Invalid DMAP element ID.", "ca7f9c0e1656"));
        return id.Value.ToString(CultureInfo.InvariantCulture);
    }
    private const string DaapBasicMeta="dmap.itemid,dmap.itemname,dmap.persistentid,daap.songartist,daap.songalbum,daap.songtime,daap.songformat,daap.songsize";
    private const string DaapMeta=DaapBasicMeta+",daap.songlongsize,daap.songalbumartist,daap.songgenre,daap.songyear,daap.songartworkcount,daap.songcomposer";
    private static (string Tag,string Field,string Label) DaapCategory(string value)=>value switch
    {
        "artists"=>("abar","daap.songartist","Interpreters"),"albums"=>("abal","daap.songalbum","Albums"),
        "genres"=>("abgn","daap.songgenre","Genres"),"composers"=>("abcp","daap.songcomposer","Composers"),
        _=>throw new FormatException(I18n.Diagnostic("Select DAAP music category.", "d8c889580bf7"))
    };
    private static string DaapQueryValue(string value)=>value.Replace("\\","\\\\",StringComparison.Ordinal).Replace("'","\\'",StringComparison.Ordinal);
    private static string DaapCategoryToken(string value)=>Convert.ToBase64String(Encoding.UTF8.GetBytes(value)).TrimEnd('=').Replace('+','-').Replace('/','_');
    private static string DaapCategoryValue(string token)
    {
        if(token.Length>1280||token.Any(character=>!char.IsAsciiLetterOrDigit(character)&&character is not ('-' or '_')))
            throw new FormatException(I18n.Diagnostic("Invalid DAAP category selection.", "69f71a3a6481"));
        string encoded=token.Replace('-','+').Replace('_','/');
        encoded=encoded.PadRight((encoded.Length+3)/4*4,'=');
        try{return new UTF8Encoding(false,true).GetString(Convert.FromBase64String(encoded));}
        catch(DecoderFallbackException){throw new FormatException(I18n.Diagnostic("Invalid DAAP category selection.", "69f71a3a6481"));}
    }
    internal static async Task<PrivateMediaView> DaapRead(PrivateMediaProfile profile,LocalLink link,IPAddress peer,PrivateMediaBrowseRequest request,
        Func<bool> allowed,CancellationToken token)
    {
        await using var connection=await DmapOpen(profile,link,peer,allowed,token).ConfigureAwait(false);
        string path=Text(request.Path,2048),query=Text(request.Query,192);
        var databases=DmapTags.Listing(DmapTags.Root(await connection.Get("/databases",null,token).ConfigureAwait(false),"avdb"));
        var rows=new List<PrivateMediaRow>();
        foreach(var database in databases)
        {
            string id=NumericTag(database,"miid");
            rows.Add(new("database",id,Display(DmapTags.Text(database,"minm")??id),"db/"+id+"/0"));
        }
        if(path.Length==0)return new(profile.Id,profile.Kind,"","connected",rows.ToArray(),Query:query);
        string[] parts=path.Split('/');
        bool playlistPath=parts.Length==5&&parts[2]=="playlist",browsePath=parts.Length==5&&parts[2]=="browse",
            filterPath=parts.Length==6&&parts[2]=="filter";
        if(parts[0]!="db"||!(parts.Length==3||playlistPath||browsePath||filterPath))
            throw new FormatException(I18n.Diagnostic("Select a DAAP library or playlist.", "ccd69a237c4a"));
        string db=Numeric(parts[1]);
        if(!rows.Any(row=>row.Id==db))throw new IOException(I18n.Diagnostic("The confirmed DAAP library is no longer available.", "907e3653c7f2"));
        if(!int.TryParse(parts[^1],NumberStyles.None,CultureInfo.InvariantCulture,out int offset)||offset<0||offset>1000000)
            throw new FormatException(I18n.Diagnostic("Invalid DAAP library page.", "6ea5a89b9af0"));
        string? playlist=playlistPath?Numeric(parts[3]):null;
        var category=browsePath||filterPath?DaapCategory(parts[3]):default;
        string? filter=filterPath?DaapCategoryValue(parts[4]):null;
        if(filterPath&&(string.IsNullOrWhiteSpace(filter)||filter.Length>240||filter.Any(char.IsControl)))
            throw new FormatException(I18n.Diagnostic("Invalid DAAP category selection.", "69f71a3a6481"));
        bool supportsBrowse=false,supportsQuery=false;
        try
        {
            var capabilities=DmapTags.Root(await connection.Get("/server-info",null,token,65536).ConfigureAwait(false),"msrv");
            supportsQuery=DmapTags.Number(capabilities,"msqy")==1;supportsBrowse=DmapTags.Number(capabilities,"msbr")==1;
        }
        catch(Exception error)when(error is IOException or HttpRequestException or FormatException){}
        if(supportsBrowse)
            foreach(string key in new[]{"artists","albums","genres","composers"})
            {
                string linkPath="db/"+db+"/browse/"+key+"/0";
                rows.Add(new("browse",linkPath,DaapCategory(key).Label,linkPath,db));
            }
        if(browsePath)
        {
            if(!supportsBrowse)throw new IOException(I18n.Diagnostic("The DAAP library does not offer categories.", "c7487b2bdde6"));
            string index="index="+offset.ToString(CultureInfo.InvariantCulture)+"-"+(offset+199).ToString(CultureInfo.InvariantCulture);
            var browsed=DmapTags.Root(await connection.Get("/databases/"+db+"/browse/"+parts[3],index,token).ConfigureAwait(false),"abro");
            var values=DmapTags.Find(browsed,category.Tag)?.Children()??[];
            if(values.Length>200||values.Any(item=>item.Code!="mlit"))throw new IOException(I18n.Diagnostic("Invalid DAAP Category List.", "98c7b667aeaa"));
            foreach(var value in values)
            {
                string? label=DmapTags.Text([value],"mlit");
                if(string.IsNullOrWhiteSpace(label)||label.Length>240||label.Any(char.IsControl)||
                    query.Length>0&&!label.Contains(query,StringComparison.CurrentCultureIgnoreCase))continue;
                string detail="db/"+db+"/filter/"+parts[3]+"/"+DaapCategoryToken(label)+"/0";
                rows.Add(new("browse-value",detail,Display(label),detail,db));
            }
            if(offset+values.Length<(DmapTags.Number(browsed,"mtco")??values.Length)&&values.Length>0)
            {
                string next=string.Join("/",parts[..^1])+"/"+(offset+values.Length).ToString(CultureInfo.InvariantCulture);
                rows.Add(new("page",next,"Next page",next,db));
            }
            return new(profile.Id,profile.Kind,"","connected",rows.ToArray(),path,query);
        }
        var playlists=DmapTags.Listing(DmapTags.Root(await connection.Get("/databases/"+db+"/containers",null,token).ConfigureAwait(false),"aply"));
        foreach(var entry in playlists)
        {
            string id=NumericTag(entry,"miid");
            rows.Add(new("playlist",db+"/"+id,Display(DmapTags.Text(entry,"minm")??id),"db/"+db+"/playlist/"+id+"/0",db));
        }
        if(playlist!=null&&!rows.Any(row=>row.Type=="playlist"&&row.Id==db+"/"+playlist))
            throw new IOException(I18n.Diagnostic("DAAP playlist is no longer available.", "af8b0e0ebbc2"));
        string basis="/databases/"+db+(playlist==null?"":"/containers/"+playlist)+"/items";
        string paging="&index="+offset.ToString(CultureInfo.InvariantCulture)+"-"+(offset+199).ToString(CultureInfo.InvariantCulture);
        string queryParameters="";
        if(supportsQuery&&(query.Length>0||filter!=null))
        {
            var conditions=new List<string>();
            if(filter!=null)conditions.Add("'"+category.Field+":"+DaapQueryValue(filter)+"'");
            if(query.Length>0)
            {
                string first=query.Split(' ',StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()??query;
                string escaped=DaapQueryValue(first);
                conditions.Add("("+string.Join(",",new[]{"dmap.itemname","daap.songartist","daap.songalbum","daap.songalbumartist","daap.songgenre","daap.songyear","daap.songcomposer"}
                    .Select(field=>"'"+field+":*"+escaped+"*'"))+")");
            }
            queryParameters="&query="+Uri.EscapeDataString(string.Join("+",conditions));
        }
        string kind=playlist==null?"adbs":"apso";
        DmapTag[] result;
        try{result=DmapTags.Root(await connection.Get(basis,"meta="+Uri.EscapeDataString(DaapMeta)+paging+queryParameters,token).ConfigureAwait(false),kind);}
        catch(Exception error)when(error is IOException or HttpRequestException or FormatException)
        {
            // Older DAAP servers may lack the newer fields or query grammar.
            try{result=DmapTags.Root(await connection.Get(basis,"meta="+Uri.EscapeDataString(DaapMeta)+paging,token).ConfigureAwait(false),kind);}
            catch(Exception legacy)when(legacy is IOException or HttpRequestException or FormatException)
            {result=DmapTags.Root(await connection.Get(basis,"meta="+Uri.EscapeDataString(DaapBasicMeta)+paging,token).ConfigureAwait(false),kind);}
        }
        var songs=DmapTags.Listing(result);
        if(songs.Length>200)throw new IOException(I18n.Diagnostic("DAAP server does not support the requested page size.", "3ffe2d8cbfcd"));
        foreach(var song in songs)
        {
            string id=NumericTag(song,"miid"),format=(DmapTags.Text(song,"asfm")??"").ToLowerInvariant();
            if(!SupportedFormat(format))continue;
            string title=Display(DmapTags.Text(song,"minm")??id),artist=Display(DmapTags.Text(song,"asar")),album=Display(DmapTags.Text(song,"asal"));
            string? albumArtist=Display(DmapTags.Text(song,"asaa")),genre=Display(DmapTags.Text(song,"asgn")),composer=Display(DmapTags.Text(song,"ascp"));
            long? year=DmapTags.Number(song,"asyr");
            if(filter!=null&&!string.Equals(parts[3] switch
                {"artists"=>artist,"albums"=>album,"genres"=>genre,"composers"=>composer,_=>null},Display(filter),StringComparison.OrdinalIgnoreCase))
                continue;
            if(query.Length>0&&!string.Join(" ",title,artist,album,albumArtist,genre,composer,year?.ToString(CultureInfo.InvariantCulture))
                .Contains(query,StringComparison.CurrentCultureIgnoreCase))continue;
            long? longSize=DmapTags.Number(song,"asls");
            rows.Add(new("track",db+"/"+id+"/"+format,title,format,db,DurationMs:DmapTags.Number(song,"astm"),Artist:artist,Album:album,
                Bytes:longSize is >0?longSize:DmapTags.Number(song,"assz"),AlbumArtist:albumArtist,Genre:genre,Year:year,
                ArtworkCount:DmapTags.Number(song,"asac"),Composer:composer));
        }
        long total=DmapTags.Number(result,"mtco")??songs.Length;
        if(offset+songs.Length<total&&songs.Length>0)
        {
            string next=string.Join("/",parts[..^1])+"/"+(offset+songs.Length).ToString(CultureInfo.InvariantCulture);
            rows.Add(new("page",next,"Next page",next,db));
        }
        return new(profile.Id,profile.Kind,"","connected",rows.DistinctBy(row=>(row.Type,row.Id)).ToArray(),path,query);
    }
    private static bool SupportedFormat(string format)=>format is "mp3" or "aac" or "m4a" or "m4b" or "alac" or "wav" or "aif" or "aiff" or
        "flac" or "ogg" or "opus" or "mp4" or "m4v" or "mov" or "mkv" or "wma";
    internal static string DaapFileName(PrivateMediaRow row)
    {
        string[] fields=row.Id.Split('/');if(fields.Length!=3||!SupportedFormat(fields[2]))throw new FormatException("Invalid DAAP media file.");
        string title=row.Name;
        foreach(char character in Path.GetInvalidFileNameChars())title=title.Replace(character,'_');
        title=title.Trim().TrimEnd('.');
        if(title.Length==0)title="DAAP-"+Numeric(fields[1]);
        return LocalSendProtocol.FileName(title[..Math.Min(title.Length,150)]+"."+fields[2]);
    }
    internal static async Task<(byte[] Bytes,string Mime)> DaapArtwork(PrivateMediaProfile profile,LocalLink link,IPAddress peer,
        PrivateMediaRow row,Func<bool> allowed,CancellationToken token)
    {
        string[] parts=row.Id.Split('/');
        if(parts.Length!=3||!SupportedFormat(parts[2]))throw new FormatException(I18n.Diagnostic("Invalid DAAP title.", "8b1c641843db"));
        string db=Numeric(parts[0]),id=Numeric(parts[1]);
        await using var connection=await DmapOpen(profile,link,peer,allowed,token).ConfigureAwait(false);
        string path="/databases/"+db+"/items/"+id+"/extra_data/artwork";
        return await PrivateHttpArtwork(connection.Client,connection.Address(path,"mw=1024&mh=1024"),link,allowed,token).ConfigureAwait(false);
    }
    private static async Task<(byte[] Bytes,string Mime)> PrivateHttpArtwork(HttpClient client,string path,LocalLink link,Func<bool> allowed,CancellationToken token)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,path);
        request.Headers.TryAddWithoutValidation("Accept","image/jpeg, image/png, image/bmp");
        request.Headers.TryAddWithoutValidation("Accept-Encoding","identity");
        using var reply=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
        if(reply.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NoContent)
            throw new IOException(I18n.Diagnostic("The DAAP library does not provide a cover for this title.", "618099acc9e2"));
        reply.EnsureSuccessStatusCode();
        const int maximum=4194304;
        long? length=reply.Content.Headers.ContentLength;string mime=reply.Content.Headers.ContentType?.MediaType??"";
        if(length>maximum||!DlnaLibraryClient.ImageMime(mime)&&mime!="application/octet-stream"&&mime!=""||
            reply.Content.Headers.ContentEncoding.Any(value=>!value.Equals("identity",StringComparison.OrdinalIgnoreCase)))
            throw new IOException(I18n.Diagnostic("DAAP cover exceeds the image size or uses an impermissible format.", "8befd3073e94"));
        await using var source=await reply.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var output=new MemoryStream();byte[] buffer=new byte[65536];
        while(true)
        {
            if(!allowed()||!link.Available())throw new IOException(I18n.Diagnostic("DAAP cover revocation has been revoked.", "3c221e261c4d"));
            int count=await source.ReadAsync(buffer,token).ConfigureAwait(false);if(count==0)break;
            if(output.Length+count>maximum||length.HasValue&&output.Length+count>length.Value)
                throw new IOException(I18n.Diagnostic("DAAP cover exceeds the specified size.", "9e5a2bc8b104"));
            output.Write(buffer,0,count);
        }
        if(!allowed()||length.HasValue&&output.Length!=length.Value)throw new IOException(I18n.Diagnostic("DAAP cover remained incomplete.", "131bfae2eda4"));
        byte[] bytes=output.ToArray();
        if(!DlnaLibraryClient.ImageMime(mime))
            mime=bytes.AsSpan().StartsWith(new byte[]{255,216,255})?"image/jpeg":
                bytes.AsSpan().StartsWith(new byte[]{137,80,78,71,13,10,26,10})?"image/png":
                bytes.AsSpan().StartsWith("BM"u8)?"image/bmp":"";
        DlnaImageHeader.Validate(bytes,mime);return (bytes,mime);
    }
    internal static async Task<(long Bytes,string Hash)> DaapDownload(PrivateMediaProfile profile,LocalLink link,IPAddress peer,PrivateMediaRow row,
        string staging,long maximum,Func<bool> allowed,Action<long,long?> progress,CancellationToken token)
    {
        var parts=row.Id.Split('/');if(parts.Length!=3||!SupportedFormat(parts[2]))throw new FormatException("Invalid DAAP media file.");
        string db=Numeric(parts[0]),id=Numeric(parts[1]);
        await using var connection=await DmapOpen(profile,link,peer,allowed,token).ConfigureAwait(false);
        return await PrivateHttpDownload(connection.Client,connection.Address("/databases/"+db+"/items/"+id+"."+parts[2]),link,
            staging,maximum,null,allowed,progress,token).ConfigureAwait(false);
    }
    private static async Task<(long Bytes,string Hash)> PrivateHttpDownload(HttpClient client,string path,LocalLink link,
        string staging,long maximum,long? expected,Func<bool> allowed,Action<long,long?> progress,CancellationToken token)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,path);
        request.Headers.TryAddWithoutValidation("Accept-Encoding","identity");request.Headers.TryAddWithoutValidation("Accept","audio/*, video/*, application/octet-stream");
        using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();long? total=response.Content.Headers.ContentLength;
        string mime=response.Content.Headers.ContentType?.MediaType??"";
        if(total>maximum||expected.HasValue&&total.HasValue&&expected!=total||response.Content.Headers.ContentEncoding.Any(value=>!value.Equals("identity",StringComparison.OrdinalIgnoreCase))||
            (!mime.StartsWith("audio/",StringComparison.OrdinalIgnoreCase)&&!mime.StartsWith("video/",StringComparison.OrdinalIgnoreCase)&&mime!="application/octet-stream"))
            throw new IOException(I18n.Diagnostic("Music Server does not deliver a supported medium or exceeds the file boundary.", "b7997d8a2fa1"));
        var drive=new DriveInfo(Path.GetPathRoot(staging)!);
        if(total.HasValue&&drive.AvailableFreeSpace<total.Value)throw new IOException(I18n.Diagnostic("Too little free memory for the DAAP file.", "5e811cfc9378"));
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var input=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var output=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous);
        byte[] buffer=new byte[65536];long bytes=0,nextSpaceCheck=0;
        while(true)
        {
            if(!allowed()||!link.Available())throw new IOException(I18n.Diagnostic("DAAP file retrieval has been revoked.", "c3eb78c56d45"));
            using var readLimit=CancellationTokenSource.CreateLinkedTokenSource(token);readLimit.CancelAfter(TimeSpan.FromSeconds(30));
            int read=await input.ReadAsync(buffer.AsMemory(),readLimit.Token).ConfigureAwait(false);
            if(read==0)break;
            bytes+=read;if(bytes>maximum||total.HasValue&&bytes>total.Value||expected.HasValue&&bytes>expected.Value)throw new IOException(I18n.Diagnostic("Music file exceeds the confirmed size.", "56a4749e3f97"));
            if(bytes>=nextSpaceCheck)
            {
                if(drive.AvailableFreeSpace<Math.Max(read,Math.Min(1048576,maximum-bytes+read)))
                    throw new IOException(I18n.Diagnostic("Too little free memory for the DAAP file.", "5e811cfc9378"));
                nextSpaceCheck=bytes+1048576;
            }
            await output.WriteAsync(buffer.AsMemory(0,read),token).ConfigureAwait(false);hash.AppendData(buffer.AsSpan(0,read));progress(bytes,total);
        }
        if(bytes==0||total.HasValue&&bytes!=total.Value||expected.HasValue&&bytes!=expected.Value||!allowed()||!link.Available())
            throw new IOException(I18n.Diagnostic("Music file is incomplete or the release has been revoked.", "d3540b40e5fd"));
        await output.FlushAsync(token).ConfigureAwait(false);return (bytes,Convert.ToHexStringLower(hash.GetHashAndReset()));
    }
    internal static async Task DaapPlay(PrivateMediaProfile profile,LocalLink link,IPAddress peer,PrivateMediaRow row,
        BroadcastSink sink,Func<bool> allowed,CancellationToken token)
    {
        var parts=row.Id.Split('/');if(parts.Length!=3||!SupportedFormat(parts[2]))throw new FormatException("Invalid DAAP media file.");
        string db=Numeric(parts[0]),id=Numeric(parts[1]);
        await using var connection=await DmapOpen(profile,link,peer,allowed,token).ConfigureAwait(false);
        string path=connection.Address("/databases/"+db+"/items/"+id+"."+parts[2]);
        await PlayPrivateHttpMedia(connection.Client,path,link,sink,null,allowed,token).ConfigureAwait(false);
    }
    private static async Task PlayPrivateHttpMedia(HttpClient client,string path,LocalLink link,BroadcastSink sink,
        long? expectedLength,Func<bool> allowed,CancellationToken token)
    {
        var address=new Uri(client.BaseAddress!,path);
        void Validate(){if(!allowed())throw new IOException(I18n.Diagnostic("Music playback was revoked.", "d781ba208f0b"));link.RequireAvailable();}
        try
        {
            using var direct=await ProtectedMediaStream.Open(client,address,Validate,token,expectedLength).ConfigureAwait(false);
            if(direct!=null)
            {
                sink.Ready(direct);await direct.Completion.WaitAsync(token).ConfigureAwait(false);return;
            }
            Validate();using var request=new HttpRequestMessage(HttpMethod.Get,address);
            request.Headers.TryAddWithoutValidation("Accept-Encoding","identity");
            using var opening=CancellationTokenSource.CreateLinkedTokenSource(token);opening.CancelAfter(TimeSpan.FromSeconds(20));
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,opening.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            string mime=response.Content.Headers.ContentType?.MediaType??"";
            if(!mime.StartsWith("audio/",StringComparison.OrdinalIgnoreCase)&&!mime.StartsWith("video/",StringComparison.OrdinalIgnoreCase)&&mime!="application/octet-stream")
                throw new IOException(I18n.Diagnostic("Music Server does not provide an audio or video source.", "e30dba2cb783"));
            if(expectedLength.HasValue&&response.Content.Headers.ContentLength is long size&&expectedLength.Value!=size||
                response.Content.Headers.ContentEncoding.Any(value=>!value.Equals("identity",StringComparison.OrdinalIgnoreCase)))
                throw new IOException(I18n.Diagnostic("Music Server provides a different media version.", "83b3f2dc4fa2"));
            sink.Ready(false);await using var input=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            byte[] buffer=new byte[65536];long check=0,received=0;
            while(true)
            {
                if(Environment.TickCount64>=check){Validate();check=Environment.TickCount64+1000;}
                using var readLimit=CancellationTokenSource.CreateLinkedTokenSource(token);readLimit.CancelAfter(TimeSpan.FromSeconds(30));
                int read=await input.ReadAsync(buffer.AsMemory(),readLimit.Token).ConfigureAwait(false);if(read==0)break;
                received+=read;
                if(expectedLength.HasValue&&received>expectedLength.Value)throw new IOException(I18n.Diagnostic("Music Server provides more data than confirmed.", "5a0a96b214aa"));
                await sink.Video.WriteAsync(buffer.AsMemory(0,read),token).ConfigureAwait(false);
            }
            if(expectedLength.HasValue&&received!=expectedLength.Value)throw new IOException(I18n.Diagnostic("Music Server delivers an incomplete file.", "d5e8a411fe9e"));
        }
        finally{sink.Video.Dispose();sink.Audio.Dispose();}
    }
    internal static async Task<PrivateMediaView> DacpRead(PrivateMediaProfile profile,LocalLink link,IPAddress peer,Func<bool> allowed,CancellationToken token)
    {
        await using var connection=await DmapOpen(profile,link,peer,allowed,token).ConfigureAwait(false);
        string properties="properties="+Uri.EscapeDataString("dmcp.volume,dacp.playerstate,dacp.nowplaying,dacp.playingtime,dacp.shufflestate,dacp.repeatstate");
        var value=DmapTags.Root(await connection.Get("/ctrl-int/1/getproperty",properties,token,65536).ConfigureAwait(false),"cmgt");
        string state=DmapTags.Number(value,"caps") switch{3=>"paused",4=>"playing",_=>"stopped"};
        long? length=DmapTags.Number(value,"cast"),remaining=DmapTags.Number(value,"cant");
        var rows=new List<PrivateMediaRow>();
        if(DmapTags.Text(value,"cann") is {Length:>0} title)
            rows.Add(new("now-playing","current",Display(title),DurationMs:length,Artist:Display(DmapTags.Text(value,"cana")),Album:Display(DmapTags.Text(value,"canl"))));
        if(DmapTags.Number(value,"cash") is long shuffle)rows.Add(new("mode","shuffle","Zufallswiedergabe",State:shuffle.ToString(CultureInfo.InvariantCulture)));
        if(DmapTags.Number(value,"carp") is long repeat)rows.Add(new("mode","repeat","Retry",State:repeat.ToString(CultureInfo.InvariantCulture)));
        var speakers=DmapTags.Root(await connection.Get("/ctrl-int/1/getspeakers",null,token,1048576).ConfigureAwait(false),"casp");
        foreach(var speaker in speakers.Where(tag=>tag.Code=="mdcl"))
        {
            var fields=speaker.Children();var id=DmapTags.Unsigned(fields,"msma");if(id==null)continue;
            rows.Add(new("speaker",id.Value.ToString("x",CultureInfo.InvariantCulture),Display(DmapTags.Text(fields,"minm")),
                Volume:(int?)DmapTags.Number(fields,"cmvo"),State:DmapTags.Find(fields,"caia")!=null?"selected":"available"));
        }
        return new(profile.Id,profile.Kind,"",state,rows.ToArray(),Volume:(int?)DmapTags.Number(value,"cmvo"),
            PositionMs:length.HasValue&&remaining.HasValue?Math.Max(0,length.Value-remaining.Value):null);
    }
    internal static async Task DacpApply(PrivateMediaProfile profile,LocalLink link,IPAddress peer,PrivateMediaView review,PrivateMediaView fresh,
        PrivateMediaAction request,Func<bool> allowed,CancellationToken token)
    {
        string path,parameters="";
        switch(request.Action)
        {
            case "play":case "resume":path="play";break;
            case "pause":path="pause";break;
            case "stop":path="stop";break;
            case "next":path="nextitem";break;
            case "previous":path="previtem";break;
            case "volume":path="setproperty";parameters="dmcp.volume="+Range(request.Value,0,100).ToString(CultureInfo.InvariantCulture);break;
            case "seek":path="setproperty";parameters="dacp.playingtime="+(Range(request.Value,0,86400)*1000L).ToString(CultureInfo.InvariantCulture);break;
            case "random":path="setproperty";parameters="dacp.shufflestate="+(Toggle(request.Enabled)?"1":"0");break;
            case "repeat":path="setproperty";parameters="dacp.repeatstate="+(Toggle(request.Enabled)?"2":"0");break;
            case "speaker":
            {
                var speaker=Target(review,fresh,"speaker",request.Target);
                var ids=fresh.Rows.Where(row=>row.Type=="speaker"&&row.State=="selected"&&row.Id!=speaker.Id).Select(row=>row.Id).ToList();
                if(Toggle(request.Enabled))ids.Add(speaker.Id);
                if(ids.Count>64)throw new FormatException(I18n.Diagnostic("Too many DACP speakers.", "b28a013bc89e"));
                path="setspeakers";parameters="speaker-id="+Uri.EscapeDataString(string.Join(",",ids.Select(id=>"0x"+id)));break;
            }
            case "speaker-volume":
            {
                var speaker=Target(review,fresh,"speaker",request.Target);
                if(!ulong.TryParse(speaker.Id,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out ulong id))
                    throw new FormatException(I18n.Diagnostic("Invalid DACP speaker ID.", "b1b3bcbcb542"));
                path="setproperty";parameters="dmcp.volume="+Range(request.Value,0,100).ToString(CultureInfo.InvariantCulture)+
                    "&speaker-id="+id.ToString(CultureInfo.InvariantCulture);break;
            }
            default:throw new FormatException(I18n.Diagnostic("This DACP action is not available.", "4c94a80f7ce7"));
        }
        if(!allowed())throw new IOException(I18n.Diagnostic("DACP control has been revoked.", "f1adb9e2d273"));
        await using var connection=await DmapOpen(profile,link,peer,allowed,token).ConfigureAwait(false);
        _=await connection.Get("/ctrl-int/1/"+path,parameters,token,65536).ConfigureAwait(false);
    }
}
