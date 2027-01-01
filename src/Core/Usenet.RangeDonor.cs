using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace MultiTunnelDL.Core;

internal static partial class Usenet
{
    // A checkpoint can contain sparse data beyond the verified prefix. Never offer these holes as decoded bytes.
    internal sealed record DecodedRange(string Path,long Available,Func<FileStream,CancellationToken,Task<bool>> Verify);

    internal static DecodedRange? DecodedCandidate(DownloadItem from,string name,long size)
    {
        if(from.NzbData is not {Length:>0 and <=5600000} encoded || from.Archive!=null || size<=0 ||
            name!=Path.GetFileName(name) || string.IsNullOrWhiteSpace(name) ||
            System.Text.RegularExpressions.Regex.IsMatch(name,@"\.(rar|zip|7z|tar|gz|bz2|xz|par2|vol\d+|[rz]\d+|\d{3,}|part\d+|enc|aes)(\.|$)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase|System.Text.RegularExpressions.RegexOptions.CultureInvariant))return null;
        var data=Convert.FromBase64String(encoded);
        if(data.Length>MaxNzb || Parse(data) is not [{Name:{} actual} file] ||
            !name.Equals(actual,StringComparison.OrdinalIgnoreCase))return null;
        using var xml=XmlReader.Create(new MemoryStream(data,false),new XmlReaderSettings {
            XmlResolver=null,DtdProcessing=DtdProcessing.Ignore,MaxCharactersInDocument=MaxNzb});
        var doc=XElement.Load(xml);
        if(doc.Descendants().Any(e=>e.Name.LocalName=="meta" && ((string?)e.Attribute("type"))?.Equals("password",
            StringComparison.OrdinalIgnoreCase)==true))return null;
        string? subject=(string?)doc.Elements().Single(e=>e.Name.LocalName=="file").Attribute("subject");
        if(subject?.Contains("yEnc",StringComparison.OrdinalIgnoreCase)!=true)return null;

        if(Engine.IsLibraryDownload(from))
        {
            if(from.UsenetMetrics is not {Files:1,UnavailableArticles:0,RejectedArticles:0,RepairedFiles:0} metrics ||
                metrics.ExpectedArticles!=file.Articles.Length || metrics.ResumedBytes+metrics.Sources.Sum(s=>s.DecodedBytes)!=size)
                return null;
            var path=LocalShareFiles.ValidatePath(from.File);
            if(Directory.Exists(path))path=Path.Combine(path,actual);
            if(!Path.GetFileName(path).Equals(actual,StringComparison.OrdinalIgnoreCase))return null;
            return new(path,size,(stream,_)=>Task.FromResult(stream.Length==size && Plain(stream)));
        }
        if(from.Status!="Paused")return null;
        var basename=Path.Combine(from.File,CheckpointDirectory,"0");
        string stamp=LocalShareFiles.ValidatePath(basename+".json");
        var identity=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n',file.Articles))));
        using var json=LocalShareFiles.Open(stamp);
        if(json.Length>1024*1024)return null;
        Checkpoint? cp;
        try{cp=JsonSerializer.Deserialize<Checkpoint>(json);}
        catch(JsonException){return null;}
        if(cp==null || cp.Identity!=identity || cp.Name!=actual || cp.Total!=size ||
            cp.NextArticle<1 || cp.NextArticle>file.Articles.Length || cp.Bytes<=0 || cp.Bytes>size)return null;
        return new(basename+".part",cp.Bytes,async(stream,token)=>{
            if(!Plain(stream))return false;
            var proof=await ReadCheckpoint(stamp,identity,file.Articles.Length,stream,token);
            return proof!=null && proof.Bytes==cp.Bytes && proof.Name==actual && proof.Total==size && proof.Crc==cp.Crc;
        });
    }

    private static bool Plain(FileStream file)
    {
        Span<byte> first=stackalloc byte[8];
        int n=RandomAccess.Read(file.SafeFileHandle,first,0);
        var bytes=first[..n];
        return !bytes.StartsWith("Rar!"u8) && !bytes.StartsWith("PK\x03\x04"u8) &&
            !bytes.StartsWith("Salted__"u8) &&
            !(n>=2 && (first[0]==0x1f && first[1]==0x8b || first[0]==0x37 && first[1]==0x7a));
    }
}

