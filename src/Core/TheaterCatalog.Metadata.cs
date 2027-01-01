using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed record TheaterMetadata(string Id,string Title,string Year,string Genre,string Description,string Credits,
    string Director,string Studio,string Collection,string Platform,string Publisher,string ProductVersion,string Identifier,
    string Section,bool Watched,int DurationMs,bool HasPoster,bool HasBackdrop,bool HasTrailer,bool HasRemoteArtwork,
    string Revision);
public sealed record TheaterMetadataChange(string Id,string Revision,bool Confirm=false,string? Title=null,string? Year=null,
    string? Genre=null,string? Description=null,string? Credits=null,string? Director=null,string? Studio=null,
    string? Collection=null,string? Platform=null,string? Publisher=null,string? ProductVersion=null,string? Identifier=null,
    string? Section=null,bool? Watched=null);
public sealed record TheaterArtworkPreference(bool Enabled,bool HidePictures,string Revision);
public sealed record TheaterArtworkChange(bool Enabled,string Revision,bool Confirm=false);

internal static partial class TheaterCatalog
{
    private static string MetadataRevision<T>(T value)=>TvLibrary.Hash(JsonSerializer.Serialize(value,Storage.Json));
    private static TheaterMetadata MetadataView(TheaterData data,DownloadItem job)
    {
        var card=data.Cards.GetValueOrDefault(job.Id)??new();
        string title=card.Title==""?Engine.TaskName(job):card.Title;
        var category=SectionFor(job,card,ContentCategories.Subjects(string.Join(" ",title,card.Genre,string.Join(" ",job.ContentTags??[]))));
        string revision=MetadataRevision(new{Profile=Storage.Root,job.Id,Category=category,Card=card});
        return new(job.Id,TvLibrary.Title(title,220),card.Year,card.Genre,card.Plot,card.Cast,card.Director,card.Studio,
            card.Collection,card.Platform,card.Publisher,card.ProductVersion,card.Identifier,category,card.Watched,card.Duration,
            card.Poster!=null,card.Backdrop!=null,card.Trailer!=null,card.RemotePoster!=null || card.RemoteBackdrop!=null,revision);
    }
    internal static TheaterMetadata Metadata(DownloadItem? job,string id)
    {
        lock(Gate)
        {
            var data=Read();
            job??=data.Files.TryGetValue(id,out var file)?Link(file):null;
            if(job==null || job.Id!=id)throw new FormatException(I18n.Diagnostic("Title not found in the media library.", "b28d70708cb9"));
            return MetadataView(data,job);
        }
    }
    internal static TheaterMetadata UpdateMetadata(DownloadItem? job,TheaterMetadataChange change)
    {
        lock(Gate)
        {
            var data=Read();
            job??=data.Files.TryGetValue(change.Id,out var file)?Link(file):null;
            if(job==null || job.Id!=change.Id)throw new FormatException(I18n.Diagnostic("Title not found in the media library.", "b28d70708cb9"));
            var current=MetadataView(data,job);
            if(!change.Confirm || change.Revision!=current.Revision)
                throw new FormatException(I18n.Diagnostic("Retrieve title details and confirm the change.", "637ae8c9e0e2"));
            var card=data.Cards.GetValueOrDefault(job.Id)??new();
            string Clean(string? value,string old,int maximum)
            {
                if(value==null)return old;
                string text=value.ReplaceLineEndings(" ").Trim();
                if(text.Length>maximum || TvLibrary.Title(text,maximum)!=text)
                    throw new FormatException(I18n.Diagnostic("Invalid or too long metadata value.", "79099ae6ffa8"));
                return text;
            }
            string year=Clean(change.Year,card.Year,4);
            if(year!="" && (year.Length!=4 || !year.All(char.IsAsciiDigit)))throw new FormatException(I18n.Diagnostic("Indicate a four-digit year.", "054ceb61fb53"));
            string? section=card.Section;
            if(change.Section!=null)
            {
                string chosen=change.Section;
                if(chosen!="" && !ContentCategories.BuiltIn.Contains(chosen))throw new FormatException("Unknown media category.");
                if(ContentCategories.Restricted(current.Section) && !ContentCategories.Restricted(chosen))
                    throw new FormatException(I18n.Diagnostic("For this title, select one of the separate 18+ ranges.", "7770be914728"));
                section=chosen==""?null:chosen;
            }
            string credits=Clean(change.Credits,card.Cast,520);
            var names=credits.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var updated=card with
            {
                Title=Clean(change.Title,card.Title,180),Year=year,Genre=Clean(change.Genre,card.Genre,180),
                Plot=Clean(change.Description,card.Plot,1800),Cast=credits,Director=Clean(change.Director,card.Director,180),
                Studio=Clean(change.Studio,card.Studio,180),Collection=Clean(change.Collection,card.Collection,180),
                Platform=Clean(change.Platform,card.Platform,120),Publisher=Clean(change.Publisher,card.Publisher,180),
                ProductVersion=Clean(change.ProductVersion,card.ProductVersion,100),Identifier=Clean(change.Identifier,card.Identifier,120),
                Section=section,Watched=change.Watched??card.Watched,
                People=change.Credits==null?card.People:card.People?.Where(person=>names.Contains(person.Name)).ToArray()
            };
            if(ContentCategories.Restricted(SectionFor(job,updated,[])))updated=updated with{AdditionalSections=null};
            data.Cards[job.Id]=updated;
            Save(data);
            return MetadataView(data,job);
        }
    }
    internal static TheaterArtworkPreference ArtworkPreference()
    {
        lock(Gate)
        {
            var data=Read();
            return new(data.RemoteArtwork,data.HidePictures,MetadataRevision(new{Profile=Storage.Root,data.RemoteArtwork,data.HidePictures}));
        }
    }
    internal static TheaterArtworkPreference UpdateArtworkPreference(TheaterArtworkChange change)
    {
        lock(Gate)
        {
            if(!change.Confirm || ArtworkPreference().Revision!=change.Revision)
                throw new FormatException(I18n.Diagnostic("Retrieve and confirm the cover setting.", "6f7cd5f4b750"));
            SetRemoteArtwork(change.Enabled);
            return ArtworkPreference();
        }
    }
}

public sealed partial class Engine
{
    public static TheaterMetadata SavedTheaterMetadata(string id)
    {
        TvLibrary.Require();
        return TheaterCatalog.Metadata(Storage.Read().Jobs.FirstOrDefault(j=>j.Id==id),id);
    }
    public TheaterMetadata UpdateTheaterMetadata(TheaterMetadataChange change)
    {
        lock(gate)return TheaterCatalog.UpdateMetadata(state.Jobs.FirstOrDefault(j=>j.Id==change.Id),change);
    }
    public static TheaterArtworkPreference SavedTheaterArtwork()=>TheaterCatalog.ArtworkPreference();
    public static TheaterArtworkPreference UpdateTheaterArtwork(TheaterArtworkChange change)=>TheaterCatalog.UpdateArtworkPreference(change);
}
