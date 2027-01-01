using System.Globalization;
using System.Text;

namespace MultiTunnelDL.Core;

public sealed record AirDropFileOffer(string Name,string Path,string Type,long? Bytes,bool Directory);
public sealed record AirDropPeer(string Address,int Port,string Instance,int? Flags,string? Name=null,string? Model=null,string? Fingerprint=null,
    string? Contact=null);
public sealed record AirDropIncoming(string Id,string Revision,string Sender,string Model,string Address,string? Fingerprint,
    AirDropFileOffer[] Files,string[] Links,long? Bytes,string? Contact=null);
public sealed record AirDropReceipt(string Id,string Direction,string Peer,string State,DateTimeOffset Started,DateTimeOffset Finished,
    LocalSendFileResult[] Files,int Links=0,string? Issue=null,int Directories=0);

internal static class AirDropProtocol
{
    internal const string Service="_airdrop._tcp.local";
    internal const int DiscoverFlag=0x80;
    internal const int LinkFlag=0x01;
    internal const int DvZipFlag=0x02;
    // Only advertise implemented capabilities: links, Discover and DVZip.
    internal const int Flags=DiscoverFlag|LinkFlag|DvZipFlag|0x08; // mixed media/file types
    internal const int MetadataLimit=256*1024;
    internal const int MaxOffers=32;
    internal const int MaxFiles=256;
    internal const long MaxFileBytes=8589934591L; // 11 octal digits in odc.
    internal const long MaxBytes=128L*1024*1024*1024;
    internal const int MaxLinks=16;
    internal sealed record Ask(string? Transfer,string Name,string Model,AirDropFileOffer[] Files,string[] Links,long? Bytes);

    internal static string SafeName(string? value)
    {
        string name=LocalSendProtocol.FileName(value);
        if(Encoding.UTF8.GetByteCount(name)>255 || name.Any(c=>c is >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069'))
            throw new FormatException(I18n.Diagnostic("Invalid AirDrop filename.", "d69347b1305b"));
        return name;
    }
    internal static string SafePath(string value)
    {
        if(value.StartsWith("./",StringComparison.Ordinal))value=value[2..];
        string relative=LocalSendProtocol.RelativeName(value);
        foreach(string part in relative.Split('/'))_=SafeName(part);
        return relative;
    }
    internal static string Link(string? value)
    {
        if(value is not {Length:>0 and <=8192} || value.Any(char.IsControl) || !Uri.TryCreate(value,UriKind.Absolute,out var url) ||
            url.Scheme is not ("http" or "https") || string.IsNullOrWhiteSpace(url.Host) || url.UserInfo!="")
            throw new FormatException(I18n.Diagnostic("AirDrop supports verified HTTP and HTTPS links.", "fe69b3cda193"));
        return value;
    }
    internal static string DisplayName(string? value,int maximum=100)
    {
        string result=TvLibrary.Title(value,maximum);
        if(result.Length==0)throw new FormatException(I18n.Diagnostic("Provide a device name.", "47a41e46c449"));
        return result;
    }
    internal static string TransferId()=>Guid.NewGuid().ToString().ToUpperInvariant();
    private static string? String(IReadOnlyDictionary<string,object?> data,string key)=>
        data.TryGetValue(key,out object? value)?value as string:null;
    private static long? Number(IReadOnlyDictionary<string,object?> data,string key)
    {
        if(!data.TryGetValue(key,out var value))return null;
        if(value is long number)return number;
        throw new FormatException(I18n.Diagnostic("Invalid AirDrop number.", "9ec54c9dd3cd"));
    }
    private static object?[] Array(IReadOnlyDictionary<string,object?> data,string key)
    {
        if(!data.TryGetValue(key,out var value))return [];
        return value as object?[]??throw new FormatException(I18n.Diagnostic("Invalid AirDrop file list.", "d25550b17441"));
    }
    private static string TypeFor(string name)=>Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg"=>"public.jpeg",".png"=>"public.png",".gif"=>"com.compuserve.gif",".heic"=>"public.heic",
        ".heif"=>"public.heif",".tif" or ".tiff"=>"public.tiff",".webp"=>"org.webmproject.webp",
        ".pdf"=>"com.adobe.pdf",".txt"=>"public.plain-text",".html" or ".htm"=>"public.html",
        ".mp4"=>"public.mpeg-4",".mov"=>"com.apple.quicktime-movie",".m4v"=>"com.apple.m4v-video",
        ".mp3"=>"public.mp3",".wav"=>"com.microsoft.waveform-audio",".m4a"=>"public.mpeg-4-audio",
        ".zip"=>"public.zip-archive",".epub"=>"org.idpf.epub-container",_=>"public.data"
    };
    internal static AirDropFileOffer Offer(string relative,long? bytes,bool directory=false)
    {
        relative=SafePath(relative);
        return new(relative.Split('/')[^1],relative,directory?"public.folder":TypeFor(relative),bytes,directory);
    }
    internal static byte[] DiscoverRequest(byte[]? identity=null)
    {
        var values=new Dictionary<string,object>{["DeviceSupportFlags"]=Flags};
        if(identity!=null)values["SenderRecordData"]=identity;
        return AirPlayPlist.WriteBinary(values,extended:true);
    }
    internal static byte[]? IdentityRecord(byte[] data,string key="SenderRecordData")
    {
        var map=AirPlayPlist.ReadObject(data);
        return map.TryGetValue(key,out var value)&&value is byte[] record&&record.Length<=128*1024?record:null;
    }
    internal static (string Name,string Model) DiscoverResponse(byte[] data)
    {
        var map=AirPlayPlist.ReadObject(data);
        if(Number(map,"StatusCode")==401 || String(map,"ReceiverComputerName") is not {} name || string.IsNullOrWhiteSpace(name))
            throw new IOException(I18n.Diagnostic("The device is not visible for public AirDrop requests.", "5c218a792cf6"));
        return (DisplayName(name),TvLibrary.Title(String(map,"ReceiverModelName"),100));
    }
    internal static byte[] DiscoverAnswer(string name,byte[]? identity=null,bool contact=false)
    {
        var values=new Dictionary<string,object>
        {
            ["StatusCode"]=contact?200:100,["ReceiverComputerName"]=name,["ReceiverModelName"]="Windows",
            ["IsAirDropable"]=true,["ReceiverMediaCapabilities"]=Encoding.UTF8.GetBytes("{\"Version\":1}")
        };
        if(identity!=null)values["ReceiverRecordData"]=identity;
        return AirPlayPlist.WriteBinary(values,extended:true);
    }
    internal static byte[] DiscoverDenied()=>AirPlayPlist.WriteBinary(new Dictionary<string,object>{["StatusCode"]=401},extended:true);
    internal static byte[] AskAnswer(string name,byte[]? identity=null)
    {
        var values=new Dictionary<string,object>{["ReceiverComputerName"]=name,["ReceiverModelName"]="Windows"};
        if(identity!=null)values["ReceiverRecordData"]=identity;
        return AirPlayPlist.WriteBinary(values,extended:true);
    }
    internal static byte[] AskRequest(string name,string serviceId,string transfer,AirDropFileOffer[] files,string[] links,byte[]? identity=null)
    {
        if(files.Length>MaxOffers || links.Length>MaxLinks || (files.Length==0)==(links.Length==0))
            throw new FormatException(I18n.Diagnostic("Select either files, folders or links for AirDrop.", "976be9d52a57"));
        var entries=files.Select(item=>(object)new Dictionary<string,object>
        {
            ["FileName"]=item.Name,["FileType"]=item.Type,["FileBomPath"]="./"+item.Path,
            ["FileSize"]=item.Bytes??0L,["FileIsDirectory"]=item.Directory,
            ["ShouldConvertMediaFormats"]=false,["ConvertMediaFormats"]=0
        }).ToArray();
        var values=new Dictionary<string,object>
        {
            ["SenderComputerName"]=name,["SenderModelName"]="Windows",["SenderID"]=serviceId,
            ["BundleID"]="com.apple.finder",["ConvertMediaFormats"]=false,["Files"]=entries,["Items"]=links.Cast<object>().ToArray(),
            ["TransferID"]=new Dictionary<string,object>{["id"]=transfer},
            ["TransferType"]=new Dictionary<string,object>{[links.Length==0?"files":"links"]=new Dictionary<string,object>()}
        };
        if(identity!=null)values["SenderRecordData"]=identity;
        return AirPlayPlist.WriteBinary(values,extended:true);
    }
    internal static Ask ParseAsk(byte[] data,long maximum)
    {
        var map=AirPlayPlist.ReadObject(data);
        string name=DisplayName(String(map,"SenderComputerName")??"AirDrop device");
        string model=TvLibrary.Title(String(map,"SenderModelName"),100);
        string? transfer=null;
        if(map.TryGetValue("TransferID",out var id))
        {
            transfer=id is Dictionary<string,object?> dictionary?String(dictionary,"id"):id as string;
            if(transfer is not {Length:36} || !Guid.TryParseExact(transfer,"D",out _))throw new FormatException(I18n.Diagnostic("Invalid AirDrop transf detection.", "1a4bedc3ead2"));
        }
        var items=Array(map,"Items");
        var entries=Array(map,"Files");
        if(entries.Length>MaxOffers || items.Length>MaxLinks || (entries.Length==0)==(items.Length==0))
            throw new FormatException(I18n.Diagnostic("Invalid AirDrop list of offers.", "2f0b5f040f0e"));
        if(map.TryGetValue("TransferType",out var suppliedType) &&
            (suppliedType is not Dictionary<string,object?> types || types.Count!=1 || !types.ContainsKey(items.Length>0?"links":"files")))
            throw new FormatException(I18n.Diagnostic("The AirDrop transmission type is not correct.", "34c2cb5c9c7c"));
        var files=new List<AirDropFileOffer>();var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total=0;bool known=true;
        foreach(var entry in entries)
        {
            if(entry is not Dictionary<string,object?> file)throw new FormatException(I18n.Diagnostic("Invalid AirDrop file details.", "02a8eb12da88"));
            string fileName=SafeName(String(file,"FileName"));
            string raw=String(file,"FileBomPath")??"./"+fileName;
            if(!raw.StartsWith("./",StringComparison.Ordinal))throw new FormatException("Invalid relative AirDrop archive path.");
            string path=SafePath(raw);
            bool directory=file.TryGetValue("FileIsDirectory",out var folder) && (folder is true || folder is 1L);
            if(path.Split('/')[^1]!=fileName || path.Count(c=>c=='/')>1 || directory && path.Contains('/') || !names.Add(path))
                throw new FormatException(I18n.Diagnostic("The AirDrop file displayed does not match its archive path.", "0eef12abcbd7"));
            long? size=Number(file,"FileSize");
            if(size<0 || size>maximum-total || !directory && size>MaxFileBytes)throw new FormatException(I18n.Diagnostic("AirDrop file size exceeds the reception limit.", "fddad81446da"));
            if(size==null || directory)known=false;
            // A directory's reported size can be an estimate or just filesystem
            // metadata. Bound its actual contents when decoding the archive.
            if(!directory && size!=null)total+=size.Value;
            string type=TvLibrary.Title(String(file,"FileType"),100);
            files.Add(new(fileName,path,type==""?"public.data":type,size,directory));
        }
        foreach(var file in files)
            for(int slash=file.Path.IndexOf('/');slash>=0;slash=file.Path.IndexOf('/',slash+1))
                if(names.Contains(file.Path[..slash]))throw new FormatException("Overlapping AirDrop offering paths.");
        string[] links=items.Select(item=>Link(item as string)).ToArray();
        return new(transfer,name,model,files.ToArray(),links,known?total:null);
    }
    internal static int? ParseFlags(Dictionary<string,string> txt)
    {
        if(!txt.TryGetValue("flags",out var value) || value.Length>12)return null;
        if(value.StartsWith("0x",StringComparison.OrdinalIgnoreCase))
            return int.TryParse(value.AsSpan(2),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out int hex) && hex>=0?hex:null;
        return int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int number) && number>=0?number:null;
    }
}
