using System.Text.RegularExpressions;

namespace MultiTunnelDL.Core;

public sealed record LibraryEditionInfo(string Id,string Name,string Category,string Version,string Audio,string[] Languages,int? Height,
    long? Bytes,string Status,string Network,string Source);
public sealed record LibraryEditionGroup(string SelectedId,string Family,LibraryEditionInfo[] Editions);

public sealed partial class Engine
{
    public static LibraryEditionGroup SavedLibraryEditions(string id)
    {
        TvLibrary.Require();
        var catalog=TheaterCatalog.Snapshot();
        var jobs=Storage.Read().Jobs.ToArray();
        var knownPaths=jobs.Where(j=>j.Status=="Finished" && j.File!="").Select(j=>j.File)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var local=catalog.Files.Values.Where(x=>!knownPaths.Contains(x.File) || x.Id==id).Select(TheaterCatalog.Link);
        var all=jobs.Concat(local).ToArray();
        var restrictedPaths=all.Where(j=>j.File!="").Select(j=>(j.File,Section:ContentCategories.Restriction(j.ContentCategory,
            catalog.Cards.GetValueOrDefault(j.Id)?.Section,
            ContentCategories.Subjects(Path.GetFileName(j.File)+" "+string.Join(" ",j.ContentTags??[])))))
            .Where(x=>x.Section!=null).GroupBy(x=>x.File,StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g=>g.Key,g=>g.Any(x=>x.Section==ContentCategories.Hentai)?ContentCategories.Hentai:ContentCategories.Adult,
                StringComparer.OrdinalIgnoreCase);
        var entries=new List<(LibraryEditionInfo Info,TheaterReleaseInfo Identity)>();
        foreach(var job in all)
        {
            try
            {
                string kind=MediaType(job)??"other";
                var card=catalog.Cards.GetValueOrDefault(job.Id)??new();
                if(restrictedPaths.TryGetValue(job.File,out var restriction) && !ContentCategories.Restricted(card.Section))
                    card=card with{Section=ContentCategories.Restricted(restriction)?restriction:ContentCategories.Adult};
                string raw=TaskName(job);
                string title=card.Title!=""?card.Title:job.Status=="Finished" && kind is not ("other" or "book" or "subtitle" or "lyrics")?
                    DescribeMedia(job).Title:raw;
                string name=TvLibrary.Title(raw,260);
                if(name=="")name=TvLibrary.Title(title,260);
                if(name=="")continue;
                string section=TheaterCatalog.SectionFor(job,card,ContentCategories.Subjects(string.Join(" ",title,raw,card.Genre,
                    string.Join(" ",job.ContentTags??[]))));
                var media=job.SearchDetails??SearchMedia.FromRelease(raw);
                var identity=TheaterRelease.Describe(raw,title,section,kind,media,card.ProductVersion);
                entries.Add((new(job.Id,name,section,identity.Version,identity.Audio,media.Languages??[],media.Height,
                    job.Total??(job.Bytes>0?job.Bytes:(long?)null),job.Status,job.Kind,
                    TvLibrary.Title(job.SearchSource??card.Credit??(job.Kind==TheaterCatalog.LocalKind?"Own file":"Download"))),identity));
            }
            catch(Exception e) when(e is FormatException or ArgumentException or IOException){}
        }
        var subject=entries.FirstOrDefault(x=>x.Info.Id==id);
        if(subject.Info==null)throw new FormatException(I18n.Diagnostic("Title not found in the media library.", "b28d70708cb9"));
        var policy=TvLibrary.Preferences();
        bool restricted=ContentCategories.Restricted(subject.Info.Category);
        var editions=entries.Where(x=>x.Identity.Family==subject.Identity.Family &&
            (restricted?x.Info.Category==subject.Info.Category:!ContentCategories.Restricted(x.Info.Category)))
            .OrderByDescending(x=>x.Identity.VersionKey,StringComparer.Ordinal)
            .ThenBy(x=>x.Info.Languages.Select(code=>policy.LanguageRank(TvLibrary.Code(code))).DefaultIfEmpty(policy.Languages.Length+1).Min())
            .ThenByDescending(x=>x.Info.Height??0)
            .ThenByDescending(x=>Regex.IsMatch(x.Info.Audio,"ATMOS|TRUEHD|DTS.HD"))
            .ThenByDescending(x=>x.Info.Audio.Length!=0).ThenByDescending(x=>x.Info.Status=="Finished").ThenBy(x=>x.Info.Name)
            .Select(x=>x.Info).ToArray();
        return new(subject.Info.Id,subject.Identity.Family,editions);
    }
}
