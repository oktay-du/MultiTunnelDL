using MultiTunnelDL.Core;
using System.Diagnostics;

internal sealed partial class TheaterWindow
{
    private static readonly (int Id,string Label)[] Sections=[
        (0,"Start"),(18,I18n.Get("Live now", "9135b2dadd65")),(19,I18n.Get("Coming up", "e7ed6a8c26a0")),(20,"Sport"),(2,I18n.Get("Movies", "59c2d9e82046")),(3,I18n.Get("Series", "ff515b37a67f")),(25,"K-Drama"),(12,"Anime"),
        (4,I18n.Get("Music", "8ff931605795")),(28,"Podcasts"),(29,I18n.Get("Audiobooks", "379552c9aedf")),(14,I18n.Get("Books", "a74462dfa466")),(30,"Comics"),(21,"Manga"),(23,"Manhwa"),(26,"Manhua"),(24,"Webtoon"),(27,"BL · Boys’ Love"),
        (15,"Programme"),(31,I18n.Get("Source code", "2bd9b1e515ae")),(13,I18n.Get("Games", "f164905a5c2e")),(32,"Mods"),(5,I18n.Get("Images", "214feaf164d4")),(17,I18n.Get("Documents", "36f250abd259")),(33,I18n.Get("Data sets", "b0f5ce1bc0f6")),(34,I18n.Get("Other", "9f3d5f8d94cf")),
        (9,"Porno · 18+"),(22,"Hentai · 18+")];
    // Keep the original shelf IDs stable, independent of the order of the navigation buttons.
    private static readonly Dictionary<int,string> SubjectsByShelf=new(){
        [12]=ContentCategories.Anime,[21]=ContentCategories.Manga,[22]=ContentCategories.Hentai,
        [23]=ContentCategories.Manhwa,[24]=ContentCategories.Webtoon,[25]=ContentCategories.KDrama,
        [26]=ContentCategories.Manhua,[27]=ContentCategories.BoysLove,[28]=ContentCategories.Podcasts,[29]=ContentCategories.Audiobooks,
        [30]=ContentCategories.Comics,[31]=ContentCategories.SourceCode,[32]=ContentCategories.Mods,[33]=ContentCategories.Data,[34]=ContentCategories.Other};
    private static string? SubjectFor(int shelf)=>SubjectsByShelf.GetValueOrDefault(shelf);
    private static int ShelfOf(string? section,int fallback=0)=>section switch
    {
        ContentCategories.Adult=>9,ContentCategories.Movies=>2,ContentCategories.Television=>3,ContentCategories.Music=>4,
        ContentCategories.Images=>5,ContentCategories.Games=>13,ContentCategories.Books=>14,ContentCategories.Software=>15,
        ContentCategories.Documents=>17,
        _=>SubjectsByShelf.FirstOrDefault(p=>p.Value==section).Key is >0 and var id?id:fallback
    };
    private static readonly string[] SectionChoices=new[]{I18n.Get("Automatic", "4c2a3993c15d"),ContentCategories.Books,ContentCategories.Comics,
        ContentCategories.Manga,ContentCategories.Software,ContentCategories.Games,ContentCategories.Mods,ContentCategories.Adult}
        .Concat(SubjectsByShelf.Values).Concat(ContentCategories.BuiltIn.Where(s=>s!=ContentCategories.Unknown)).Distinct().ToArray();
    private readonly Dictionary<int,Button> sectionButtons=new();
    private FlowLayoutPanel BuildSections()
    {
        var links=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true,WrapContents=true,
            Padding=Padding.Empty,Margin=Padding.Empty};
        links.AccessibleName=I18n.Get("Categories of the Media Library", "7e03700524e2");
        var extras=new ContextMenuStrip{Renderer=new AppearanceMenuRenderer()};
        links.Disposed+=(_,_)=>extras.Dispose();
        void SelectShelf(int id){
            titleSearch.Clear();titleDelay.Stop();
            page=0;
            if(shelfFilter.SelectedIndex==id)RenderShelf();else shelfFilter.SelectedIndex=id;
        }
        foreach(var (id,label) in Sections){
            if(id is 0 or 18 or 19 or 20 or 2 or 3 or 4 or 28)
                sectionButtons.Add(id,ActionButton(links,label,()=>SelectShelf(id)));
            else{
                if(id is 14 or 15 or 5 or 9)extras.Items.Add(new ToolStripSeparator());
                extras.Items.Add(new ToolStripMenuItem(label,null,(_,_)=>SelectShelf(id)){Tag=id});
            }
            if(id==2)ActionButton(links,"Free Movies",()=>MovieFinder(this,shelfFilter.SelectedIndex==2?titleSearch.Text:""));
        }
        var more=MainWindow.Button(I18n.Get("More categories ▾", "f7f12bb7bb28"));
        more.AccessibleName=I18n.Get("Other categories of the media library", "30ac7ce16ec7");
        more.Click+=(_,_)=>extras.Show(more,new Point(0,more.Height));
        extras.Opening+=(_,_)=>{
            foreach(var item in extras.Items.OfType<ToolStripMenuItem>())
                item.Checked=item.Tag is int index && index==shelfFilter.SelectedIndex;
        };
        links.Controls.Add(more);
        sectionButtons.Add(-1,more);
        return links;
    }
    private void HighlightSection()
    {
        foreach(var (index,button) in sectionButtons)
        {
            bool active=index<0 ? !sectionButtons.ContainsKey(shelfFilter.SelectedIndex) : shelfFilter.SelectedIndex==index;
            if(index<0){
                string? current=Sections.FirstOrDefault(x=>x.Id==shelfFilter.SelectedIndex).Label;
                button.Text=(active && current!=null?current:I18n.Get("More categories", "d48f5966211f"))+" ▾";
            }
            button.BackColor=active?accent:card;
            button.ForeColor=active?SystemInformation.HighContrast?SystemColors.HighlightText:canvas:ink;
            if(active && button.Parent is FlowLayoutPanel panel && !panel.ClientRectangle.Contains(button.Bounds))
                panel.ScrollControlIntoView(button);
            button.AccessibleDescription=active?I18n.Get("Selected", "569bbd50b0bf"):I18n.Get("Open area", "fc79f1046973");
        }
        titleSearch.PlaceholderText=shelfFilter.SelectedIndex switch{
            21 or 23 or 24 or 26=>I18n.Get("Series, band, author …", "42d01e17d61f"),27=>I18n.Get("Title, Author, Series …", "df9d4f75f31f"),
            14=>I18n.Get("Title, Author, Format …", "28601e64fd9c"),15=>I18n.Get("Program, editor …", "27c980497279"),13=>I18n.Get("Game, studio, genre …", "7e23548330a3"),
            28=>I18n.Get("Podcast, episode, speaker …", "20814d61069f"),29=>I18n.Get("Title, Author, Speaker …", "c483fe2e4c00"),30=>I18n.Get("Comic, series, band …", "c45dea69fc1a"),
            31=>I18n.Get("Project, language, version …", "98c630af56bc"),32=>"Game, mod, version …",33=>"Data set, theme, format …",
            9 or 22=>I18n.Get("Title, genre, contributors …", "ec668a271804"),_=>I18n.Get("Title, season, language …", "cedc161216de")};
    }
    private static bool Book(string? section)=>section is ContentCategories.Books or ContentCategories.Comics || ContentCategories.Illustrated(section);
    private static bool PlayableGame(string? section)=>section is ContentCategories.Games or ContentCategories.Mods;
    private static string FileType(Entry item)=>Path.GetExtension(item.Job.File).TrimStart('.').ToUpperInvariant();
    private static string TypeCaption(Entry item)=>item.Section switch{
        ContentCategories.Games=>I18n.Get("Game", "684fe0017ea8"),ContentCategories.Mods=>"Mod",ContentCategories.Software=>I18n.Get("Programme", "1968b3b25513"),
        ContentCategories.Books=>I18n.Get("Book", "5f36321c4299"),ContentCategories.Comics=>"Comic",ContentCategories.BoysLove=>"BL · Boys’ Love",
        ContentCategories.Podcasts=>"Podcast",ContentCategories.Audiobooks=>I18n.Get("Audiobook", "bf69b6ba34a2"),ContentCategories.SourceCode=>I18n.Get("Source code", "2bd9b1e515ae"),
        ContentCategories.Documents=>I18n.Get("Documentation", "836ae9356297"),ContentCategories.Data=>I18n.Get("Data set", "4a8b6a5f2c22"),
        ContentCategories.Hentai=>"Hentai · 18+",_ when ContentCategories.Special(item.Section)=>item.Section,
        ContentCategories.Adult=>"18+",_=>item.Kind switch{
            "episode"=>I18n.Get("Series", "ab7743a4ad9a"),"music"=>I18n.Get("Music", "8ff931605795"),"audiobook"=>I18n.Get("Audiobook", "bf69b6ba34a2"),"podcast"=>"Podcast","image"=>I18n.Get("Picture", "375e84034b8f"),"movie"=>"Film",_=>I18n.Get("File", "e9028a569297")}};
    private string RowOf(Entry item)
    {
        if(item.Broadcast is {} tv)return TvLibrary.Sport(tv.Show)?"Sport":tv.Show.Start<=DateTimeOffset.Now?I18n.Get("Live now", "9135b2dadd65"):I18n.Get("Coming up", "e7ed6a8c26a0");
        var type=FileType(item);
        if(SubjectFor(shelfFilter.SelectedIndex) is {} shelf)
        {
            if(!item.Restricted && item.Section!=shelf && ContentCategories.Special(item.Section))return TypeCaption(item);
            if(!string.IsNullOrWhiteSpace(item.Card.Genre))return item.Card.Genre.Split([',',';','/'])[0].Trim();
            return item.Kind switch{"episode"=>I18n.Get("Series", "ff515b37a67f"),"movie"=>I18n.Get("Movies", "59c2d9e82046"),"image"=>I18n.Get("Images", "214feaf164d4"),
                _ when type.Length>0=>type,_=>TypeCaption(item)};
        }
        if(shelfFilter.SelectedIndex is 9 or 13 or 14 or 15)
        {
            if(item.Card.Genre.Length>0)return item.Card.Genre.Split([',',';','/'])[0].Trim() is { Length:>0 } genre?genre:"Other titles";
            return shelfFilter.SelectedIndex switch{
                14=>item.Section==ContentCategories.Comics || ContentCategories.Illustrated(item.Section)?item.Section:
                    type switch{"PDF"=>I18n.Get("PDF books", "16aad4030f05"),"EPUB"=>"EPUB","AZW" or "AZW3" or "MOBI"=>"Kindle",_=>I18n.Get("Other books", "5e72202702ba")},
                13=>item.Section==ContentCategories.Mods?"Mods":type switch{
                    "EXE" or "MSI" or "MSIX"=>I18n.Get("PC games", "90fd768f5d4b"),"ISO" or "BIN"=>I18n.Get("Data carriers", "799a7bf67d3a"),
                    "ZIP" or "7Z" or "RAR"=>"Spielarchive","APK"=>I18n.Get("Android games", "95db14e044eb"),_=>I18n.Get("Other games", "0d7a5a5a4ed6")},
                15=>type switch{"EXE" or "MSI" or "MSIX" or "MSIXBUNDLE" or "APPX"=>"Windows",
                    "APK"=>"Android","DMG" or "PKG"=>"macOS","DEB" or "RPM"=>"Linux",_=>I18n.Get("Packages and archives", "d657693bef63")},
                _=>item.Kind switch{"episode"=>I18n.Get("Series · 18+", "362b19b7825e"),"movie"=>I18n.Get("Movies · 18+", "5a35b1cf277c"),"image"=>I18n.Get("Images · 18+", "701429d5b8cd"),_=>I18n.Get("Other Titles · 18+", "00bbe1ac3c8b")}};
        }
        if(ContentCategories.Special(item.Section))return TypeCaption(item);
        if(Book(item.Section))return I18n.Get("Books", "a74462dfa466");
        if(PlayableGame(item.Section))return I18n.Get("Games", "f164905a5c2e");
        if(item.Section==ContentCategories.Software)return "Programme";
        if(item.Section is ContentCategories.Podcasts or ContentCategories.Audiobooks or ContentCategories.SourceCode or ContentCategories.Data or ContentCategories.Documents)
            return item.Section;
        return item.Kind switch{"movie"=>I18n.Get("Movies", "59c2d9e82046"),"episode"=>I18n.Get("Series", "ff515b37a67f"),"image"=>I18n.Get("Images", "214feaf164d4"),
            "music" or "audiobook" or "podcast"=>I18n.Get("Music, audiobooks and podcasts", "2a69b7699d04"),_=>I18n.Get("Other files", "1b7f12030af5")};
    }
    private static bool Readable(Entry entry)=>entry.Kind=="other" && (LibraryReader.Supports(entry.Job.File) ||
        (Book(entry.Section) || entry.Section is ContentCategories.Hentai or ContentCategories.BoysLove) &&
        FileType(entry) is ("PDF" or "MOBI" or "AZW3" or "AZW" or "CBR" or "CB7" or "DJVU"));
    private void OpenEntryFile(Entry entry,bool revealOnly=false)
    {
        var path=entry.Local?TheaterCatalog.PlaybackFile(entry.Job.Id):LocalShareFiles.ValidatePath(entry.Job.File);
        if(!File.Exists(path) && !Directory.Exists(path))throw new IOException("The entry was moved or removed.");
        if(!revealOnly && LibraryReader.Supports(path) && File.Exists(path))
        {
            bool manga=entry.Section is ContentCategories.Manga or ContentCategories.Hentai or ContentCategories.BoysLove;
            using var reader=new LibraryReaderWindow(engine,entry.Job.Id,entry.Title,manga);
            reader.ShowDialog(this);
            LoadShelf();
            return;
        }
        if(!revealOnly && Readable(entry) && File.Exists(path))
        {
            try{using var opened=Process.Start(new ProcessStartInfo(path){UseShellExecute=true,Verb="open"});return;}
            catch(System.ComponentModel.Win32Exception){}
        }
        var explorer=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"));
        explorer.ArgumentList.Add("/select,"+path);
        using var process=Process.Start(explorer);
    }
}
