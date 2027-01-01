using System.Globalization;
using System.Text.Json;

namespace MultiTunnelDL.Core;

internal static partial class Services
{
    private static FilmCard ArrCard(Service service,JsonElement row,string title,int? year,string category,string identifier)
    {
        string? Image(string type)
        {
            if(!row.TryGetProperty("images",out var images) || images.ValueKind!=JsonValueKind.Array)return null;
            foreach(var image in images.EnumerateArray().Take(20))
            {
                if(!String(image,"coverType").Equals(type,StringComparison.OrdinalIgnoreCase))continue;
                string value=String(image,"remoteUrl");
                if(TheaterCatalog.GalleryImageAddress(value,out var address))return address.AbsoluteUri;
            }
            return null;
        }
        long? runtime=Number(row,"runtime");
        string author=row.TryGetProperty("author",out var person)?TheaterCatalog.Field(person,"authorName"):"";
        return new(Title:TvLibrary.Title(title,200),Year:year?.ToString(CultureInfo.InvariantCulture)??"",
            Genre:TheaterCatalog.Field(row,"genres"),Plot:TheaterCatalog.Field(row,"overview",1800),
            Cast:author,Duration:runtime is >0 and <=1000?(int)runtime.Value*60000:0,
            Credit:service.Name,Section:category,Studio:TheaterCatalog.Field(row,"studio"),
            Publisher:TheaterCatalog.Field(row,"publisher"),Identifier:TvLibrary.Title(identifier,120),
            RemotePoster:Image("poster")??Image("cover"),RemoteBackdrop:Image("fanart"));
    }

    private static async Task<SearchHit[]> ArrLookup(Service service,HttpClient http,Uri uri,string query,CancellationToken token)
    {
        bool music=service.Kind=="lidarr";
        string path=music?"api/v1/artist/lookup":"api/v1/book/lookup";
        using var document=await JsonGet(http,Query(Child(uri,path),("term",query)),service.Secret,token).ConfigureAwait(false);
        if(document.RootElement.ValueKind!=JsonValueKind.Array)
            throw new IOException(I18n.Diagnostic("The media service did not provide a title list.", "82136e688b0c"));
        var results=new List<SearchHit>();
        foreach(var row in document.RootElement.EnumerateArray().Take(50))
        {
            if(row.ValueKind!=JsonValueKind.Object)continue;
            string title=TvLibrary.Title(String(row,music?"artistName":"title"),200);
            if(title=="")continue;
            long? suppliedYear=Number(row,"year");
            int? year=suppliedYear is >=1800 and <=2200?(int)suppliedYear.Value:null;
            if(year==null && DateTimeOffset.TryParse(String(row,"releaseDate"),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var date) &&
                date.Year is >=1800 and <=2200)year=date.Year;
            string external=TvLibrary.Title(String(row,music?"foreignArtistId":"foreignBookId"),100);
            string link=external!=""?(music?"musicbrainz:":"book:")+external:
                "metadata:"+TvLibrary.Hash(service.Name+"\n"+title+"\n"+year);
            string category=music?ContentCategories.Music:ContentCategories.Books;
            results.Add(new(title,service.Name,"metadata",link,ContentCategory:category)
            {
                Media=new SearchMedia(Year:year),CatalogDetails=ArrCard(service,row,title,year,category,external)
            });
        }
        return results.ToArray();
    }
}
