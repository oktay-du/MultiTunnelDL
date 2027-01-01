using System.Net;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record HdHomeRunLineupRequest(string Path,string DeviceAddress,string LocalAddress,string AdapterId,
    string Name="HDHomeRun",string? Country=null,string? Language=null,string? Revision=null,bool Confirm=false);
public sealed record HdHomeRunChannelView(string Number,string Name,bool HighDefinition);
public sealed record HdHomeRunLineupReview(string Source,string Name,string DeviceAddress,string Adapter,
    int Channels,int Ignored,HdHomeRunChannelView[] Preview,string Revision);

public static partial class TvLibrary
{
    private sealed record HdHomeRunPrepared(HdHomeRunLineupReview Review,TvDefinition Definition,TvLine[] Channels,string Root);

    private static HdHomeRunPrepared PrepareHdHomeRun(HdHomeRunLineupRequest request,CancellationToken token)
    {
        string root=Storage.Root;Require(root);
        if(!IPAddress.TryParse(request.DeviceAddress,out var device)||!TunerConfig.PrivateAddress(device))
            throw new FormatException(I18n.Diagnostic("Provide the private IPv4 address of the HDHomeRun tuner.", "7c3485d74e39"));
        var link=LocalLink.Select(request.LocalAddress,request.AdapterId);
        if(link.IsIpv6)throw new FormatException(I18n.Diagnostic("Select an IPv4 home network adapter for the HTTP tuner.", "3b13147bfa58"));
        device=link.Peer(device.ToString());
        string country=(request.Country??"").Trim().ToUpperInvariant(),language=Code(request.Language);
        if(country.Length!=0&&(country.Length!=2||!country.All(char.IsAsciiLetter))||
            !string.IsNullOrWhiteSpace(request.Language)&&language.Length==0)
            throw new FormatException(I18n.Diagnostic("Check the country and language abbreviations.", "ef0f027cbaf0"));
        string name=Title(request.Name);
        if(name.Length==0)name="HDHomeRun";
        string path=LocalShareFiles.ValidatePath(request.Path);
        if(!Path.GetExtension(path).Equals(".json",StringComparison.OrdinalIgnoreCase))
            throw new FormatException(I18n.Diagnostic("Select a saved HDHomeRun-lineup.json.", "90e410a5f81d"));
        using var stream=File.OpenRead(path);
        byte[] data=Limited(stream,8*1024*1024,token);
        using var json=JsonDocument.Parse(data,new JsonDocumentOptions{MaxDepth=12});
        if(json.RootElement.ValueKind!=JsonValueKind.Array||json.RootElement.GetArrayLength()>20000)
            throw new FormatException(I18n.Diagnostic("Invalid HDHomeRun channel list.", "dd8313b1a8ee"));
        string id=Hash("hdhomerun\n"+device+"\n"+link.View.Id+"\n"+link.Address);
        var previous=CachedBroadcast(root,id);
        var families=(previous?.Stations??[]).DistinctBy(x=>x.Id).ToDictionary(x=>x.Id,x=>x.FamilyIdentity);
        var channels=new List<TvLine>();
        var preview=new List<HdHomeRunChannelView>();
        var seen=new HashSet<string>(StringComparer.Ordinal);
        int ignored=0;
        static string Field(JsonElement item,string field)
            =>item.TryGetProperty(field,out var val)&&val.ValueKind==JsonValueKind.String?val.GetString()??"":"";
        static bool Flag(JsonElement item,string field)
            =>item.TryGetProperty(field,out var val)&&(val.ValueKind==JsonValueKind.True||
                val.ValueKind==JsonValueKind.Number&&val.TryGetInt32(out int number)&&number!=0);
        foreach(var item in json.RootElement.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            if(item.ValueKind!=JsonValueKind.Object||Flag(item,"DRM"))
            {ignored++;continue;}
            string number=Field(item,"GuideNumber"),title=Title(Field(item,"GuideName"));
            string address=Field(item,"URL");
            if(title.Length==0||number.Length==0||number.Length>15||
                !System.Text.RegularExpressions.Regex.IsMatch(number,@"^[0-9]{1,8}(?:\.[0-9]{1,6})?$"))
            {ignored++;continue;}
            TunerTarget target;
            try{target=TunerConfig.ParseHttp(address,link.Address.ToString(),link.View.Id);}
            catch(FormatException){ignored++;continue;}
            if(!target.Endpoint.Address.Equals(device)||!target.Address.AbsolutePath.EndsWith("/v"+number,StringComparison.Ordinal)||
                !seen.Add(target.Address.AbsoluteUri))
            {ignored++;continue;}
            // Multiple tuner endpoints may advertise the same virtual channel number.
            // The virtual number and exact address distinguish those alternatives.
            string stationId=Hash(id+"\n"+number+"\n"+target.Address.Port+"\n"+target.Address.AbsolutePath+"\n"+target.Address.Query);
            channels.Add(new(stationId,title,"HTTP","Home Network · HDHomeRun",country,language,number,false,
                target.Address.AbsoluteUri,FamilyIdentity:families.GetValueOrDefault(stationId)??DefaultFamily(title,number,stationId,false)));
            if(preview.Count<100)preview.Add(new(number,title,Flag(item,"HD")));
        }
        if(channels.Count==0)throw new FormatException(I18n.Diagnostic("No usable HDHomeRun HTTP address found for the selected device.", "84f78a0dd9a5"));
        string revision=RuleRevision(new{Profile=root,Source=id,Name=name,Country=country,Language=language,
            Data=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)),Prior=previous?.Updated});
        var review=new HdHomeRunLineupReview(id,name,device.ToString(),link.View.Name,channels.Count,ignored,preview.ToArray(),revision);
        var definition=new TvDefinition(id,"Own files","TV","HDHomeRun",name,"",null,true,true,
            TunerHttpInterface:link.Address.ToString(),TunerHttpAdapter:link.View.Id);
        Require(root);
        return new(review,definition,channels.ToArray(),root);
    }

    public static HdHomeRunLineupReview PreviewHdHomeRun(HdHomeRunLineupRequest request,CancellationToken token)
        =>PrepareHdHomeRun(request,token).Review;

    public static HdHomeRunLineupReview ImportHdHomeRun(HdHomeRunLineupRequest request,CancellationToken token)
    {
        if(!request.Confirm)throw new FormatException(I18n.Diagnostic("Confirm the local HDHomeRun list before importing.", "c0baf8a17d1a"));
        // Keep review and commit under one catalog lock so another importer cannot replace the reviewed revision.
        lock(Gate)
        {
            var prepared=PrepareHdHomeRun(request,token);
            if(request.Revision!=prepared.Review.Revision)throw new FormatException(I18n.Diagnostic("List or existing source has been changed.", "e18fbd29de7f"));
            token.ThrowIfCancellationRequested();
            Commit(prepared.Root,prepared.Definition,new(prepared.Definition.Id,prepared.Channels,[],DateTimeOffset.UtcNow),true);
            return prepared.Review;
        }
    }
}
