using MultiTunnelDL.Core;

internal sealed partial class TheaterWindow
{
    private readonly LocalMediaIndex mediaIndex = new();

    private async Task AddLocalMedia()
    {
        using var prompt=new Form();
        ServicesWindow.Style(prompt,I18n.Get("Add your own media", "3951d98e742e"),new Size(650,290));
        var description=new Label{Text=I18n.Get("Files stay in the previous location. A folder only offers directly contained media, subfolders, network locations and shortcuts are left out.", "c6194287d5a7"),
            AutoSize=false,Dock=DockStyle.Top,Height=93,Padding=new Padding(9)};
        var category=Picker(I18n.Get("Category for selection", "18c4a6361950"),274,SectionChoices);
        category.SelectedIndex=SubjectFor(shelfFilter.SelectedIndex) is {} subject?Array.IndexOf(SectionChoices,subject):
            shelfFilter.SelectedIndex switch{2=>Array.IndexOf(SectionChoices,ContentCategories.Movies),
                3=>Array.IndexOf(SectionChoices,ContentCategories.Television),4=>Array.IndexOf(SectionChoices,ContentCategories.Music),
                5=>Array.IndexOf(SectionChoices,ContentCategories.Images),9=>7,13=>5,14=>1,15=>4,
                17=>Array.IndexOf(SectionChoices,ContentCategories.Documents),_=>0};
        var line=Bar();line.Controls.AddRange([new Label{Text=I18n.Get("Category", "52f2a87a419c"),AutoSize=true,Padding=new Padding(7)},category]);
        var actions=Bar(DockStyle.Bottom);
        ActionButton(actions,I18n.Get("Files …", "694a22f7c5b8"),()=>prompt.DialogResult=DialogResult.OK,true);
        ActionButton(actions,I18n.Get("Folder …", "779b440cbf2e"),()=>prompt.DialogResult=DialogResult.Yes);
        var cancel=ActionButton(actions,I18n.Get("Cancel", "f7ff1178af20"),()=>prompt.DialogResult=DialogResult.Cancel);
        prompt.CancelButton=cancel;
        prompt.Controls.AddRange([line,description,actions]);
        var mode=prompt.ShowDialog(this);
        IEnumerable<string> files;
        if(mode==DialogResult.OK)
        {
            using var picker=new OpenFileDialog{Title=I18n.Get("Selecting Media", "97374beca261"),Multiselect=true,CheckFileExists=true,Filter=
                "Video, music and images|*.mp4;*.wmv;*.mov;*.mkv;*.avi;*.m4v;*.mpg;*.mpeg;*.webm;*.ts;*.mp3;*.aac;*.flac;*.wav;*.m4a;*.m4b;*.opus;*.ogg;*.aiff;*.alac;*.wma;*.jpg;*.jpeg;*.png;*.bmp"+
                "|Books and comics|*.pdf;*.epub;*.mobi;*.azw;*.azw3;*.prc;*.pdb;*.cbz;*.cbr;*.cb7;*.fb2;*.djvu;*.lit"+
                "|Documents, spreadsheets and presentations|*.txt;*.md;*.rtf;*.docx;*.docm;*.dotx;*.dotm;*.odt;*.ott;*.html;*.htm;*.xhtml;*.xlsx;*.xlsm;*.xltx;*.xltm;*.ods;*.ots;*.pptx;*.pptm;*.ppsx;*.ppsm;*.potx;*.potm;*.odp;*.otp"+
                "|Programs, games and archives|*.exe;*.msi;*.msix;*.appx;*.appxbundle;*.msixbundle;*.apk;*.deb;*.rpm;*.dmg;*.pkg;*.xci;*.nsp;*.gba;*.nes;*.sfc;*.gb;*.gbc;*.gog;*.zip;*.rar;*.7z;*.iso;*.bin;*.tar;*.gz|All files|*.*",
                FilterIndex=Book(category.Text)?2:category.Text==ContentCategories.Documents?3:category.SelectedIndex switch{4 or 5 or 6=>4,0=>5,
                    _ when category.Text is ContentCategories.Hentai or ContentCategories.BoysLove or
                        ContentCategories.SourceCode or ContentCategories.Data or ContentCategories.Other=>5,_=>1}};
            if(picker.ShowDialog(this)!=DialogResult.OK)return;
            files=picker.FileNames;
        }
        else if(mode==DialogResult.Yes)
        {
            using var folder=new FolderBrowserDialog{UseDescriptionForTitle=true,Description=I18n.Get("Select local media folder", "3e3d0506347f"),ShowNewFolderButton=false};
            if(folder.ShowDialog(this)!=DialogResult.OK)return;
            string path=LocalShareFiles.ValidatePath(folder.SelectedPath);
            files=mediaIndex.Candidates(path,Storage.Root,lifetime.Token);
        }
        else return;
        var token=lifetime.Token;
        string root=Storage.Root;
        string? section=category.SelectedIndex>0?category.Text:null;
        bool restricted=ContentCategories.Restricted(section);
        var existing=engine.Snapshot().Jobs.Where(x=>x.Status=="Finished").Select(x=>x.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var choices=await Task.Run(()=>TheaterCatalog.Preview(files.Where(x=>!existing.Contains(x)),restricted,token,section),token);
        if(IsDisposed || token.IsCancellationRequested)return;
        if(choices.Length==0){Tell(I18n.Get("No new supported media files in the selection.", "230b15344e0e"));return;}
        using var approve=new Form();
        ServicesWindow.Style(approve,I18n.Get("Media library · Check selection", "f017dca7def1"),new Size(675,495));
        var list=new CheckedListBox{AccessibleName=I18n.Get("Files for the media library", "2ec497df427b"),Dock=DockStyle.Fill,CheckOnClick=true,HorizontalScrollbar=true};
        foreach(var entry in choices)list.Items.Add(Path.GetFileName(entry.File)+$"   ·   {entry.Section??TheaterCatalog.SectionOf(entry.File)}   ·   {entry.Size/1048576d:0.#} MB",true);
        var toolbar=Bar(DockStyle.Bottom);
        void Check(bool value){for(int i=0;i<choices.Length;i++)list.SetItemChecked(i,value);}
        ActionButton(toolbar,I18n.Get("All", "3801a35c5182"),()=>Check(true));ActionButton(toolbar,I18n.Get("None", "8a572015c49b"),()=>Check(false));
        ActionButton(toolbar,I18n.Get("Add", "cbb95cf02b7d"),()=>approve.DialogResult=DialogResult.OK,true);
        approve.CancelButton=ActionButton(toolbar,I18n.Get("Cancel", "f7ff1178af20"),()=>approve.DialogResult=DialogResult.Cancel);
        approve.Controls.AddRange([list,toolbar]);
        if(approve.ShowDialog(this)!=DialogResult.OK || list.CheckedIndices.Count==0)return;
        var chosen=list.CheckedIndices.Cast<int>().Select(i=>choices[i]).ToArray();
        var count=TheaterCatalog.Include(root,chosen);
        if(chosen.All(x=>x.Section==chosen[0].Section))section=chosen[0].Section;
        page=0;titleSearch.Clear();titleDelay.Stop();shelfFilter.SelectedIndex=ShelfOf(section,Book(section)?14:PlayableGame(section)?13:section==ContentCategories.Software?15:10);LoadShelf();
        Tell($"{count} {I18n.Get("Entries are stored in the library. The original files remain at their previous location.", "47085e6b38a4")}");
    }

    private void EditShelf()=>_ = Configure(EditShelfAsync);
    private async Task EditShelfAsync()
    {
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("View of the Mediathek", "5e89c5f436d2"),new Size(575,478));
        var sizes=Picker(I18n.Get("Poster format", "25ec2455a5cf"),185,"Klein",I18n.Get("Resources", "6604277e642c"),I18n.Get("Large", "251097f33d8d"));
        sizes.SelectedIndex=Math.Clamp(shelfData.Size,0,2);
        var hide=new CheckBox{Text=I18n.Get("Hiding pictures", "45969494abc5"),AutoSize=true,Checked=shelfData.HidePictures,Padding=new Padding(5,6,0,0)};
        var first=Bar();first.Controls.AddRange([sizes,hide]);
        var order=new ListBox{Dock=DockStyle.Fill,AccessibleName=I18n.Get("Order of the start page", "ddf9b98409bf")};
        string[] all=[I18n.Get("Continue to look", "5c5ec2b01f28"),"Merkliste",I18n.Get("Recordings", "e80dd0e998f2"),I18n.Get("Movies", "59c2d9e82046"),I18n.Get("Series", "ff515b37a67f"),ContentCategories.KDrama,ContentCategories.Anime,
            I18n.Get("Music and audiobooks", "3acc0fd3554d"),I18n.Get("Images", "214feaf164d4"),I18n.Get("Books", "a74462dfa466"),ContentCategories.Manga,ContentCategories.Manhwa,ContentCategories.Manhua,
            ContentCategories.Webtoon,"BL · Boys’ Love",I18n.Get("Games", "f164905a5c2e"),"Programme",ContentCategories.Podcasts,ContentCategories.Audiobooks,
            ContentCategories.SourceCode,ContentCategories.Documents,ContentCategories.Data,"Downloads",I18n.Get("Other files", "1b7f12030af5")];
        order.Items.AddRange(shelfData.Order.Where(all.Contains).Concat(all).Distinct().Cast<object>().ToArray());
        order.SelectedIndex=0;
        var bottom=Bar(DockStyle.Bottom);
        void MoveItem(int shift)
        {
            int i=order.SelectedIndex,n=i+shift;
            if(i<0 || n<0 || n>=order.Items.Count)return;
            var value=order.Items[i];order.Items.RemoveAt(i);order.Items.Insert(n,value);order.SelectedIndex=n;
        }
        ActionButton(bottom,I18n.Get("Up", "ed16527abbf5"),()=>MoveItem(-1));
        ActionButton(bottom,I18n.Get("Downwards", "54245735eed0"),()=>MoveItem(1));
        ActionButton(bottom,I18n.Get("Save", "f6b2ff39f540"),()=>dialog.DialogResult=DialogResult.OK,true);
        dialog.CancelButton=ActionButton(bottom,I18n.Get("Cancel", "f7ff1178af20"),()=>dialog.Close());
        dialog.Controls.AddRange([order,bottom,first]);
        if(await SettingsNavigator.Edit(this,dialog,I18n.Get("Media and indexers", "ab76d89f040d"))!=DialogResult.OK)return;
        TheaterCatalog.Preferences(shelfLayout.SelectedIndex,sizes.SelectedIndex,hide.Checked,order.Items.Cast<string>().ToArray());
        LoadShelf();
    }

    private void PickAdditionalSections(Form owner,string primary,ref string[] extra)
    {
        using var pick=new Form();
        ServicesWindow.Style(pick,I18n.Get("Other areas", "c6c1ff8662eb"),new Size(490,465));
        pick.FormBorderStyle=FormBorderStyle.Sizable;pick.MinimumSize=new Size(400,375);
        pick.Padding=new Padding(14);
        var help=new Label{Dock=DockStyle.Top,Height=Font.Height*4,UseMnemonic=false,
            Text=I18n.Get("This title will also appear in the selected areas, the main area and file will remain intact.", "bafc0a57177c")};
        var selections=new CheckedListBox{Dock=DockStyle.Fill,CheckOnClick=true,IntegralHeight=false,
            AccessibleName=I18n.Get("Other areas for this title", "520712c8ccbb"),BackColor=card,ForeColor=ink};
        foreach(var subject in SubjectsByShelf.Values.Where(x=>!ContentCategories.Restricted(x) && x!=primary))
            selections.Items.Add(subject,extra.Contains(subject));
        var row=Bar(DockStyle.Bottom);
        pick.AcceptButton=ActionButton(row,I18n.Get("Apply", "936378b371b9"),()=>pick.DialogResult=DialogResult.OK,true);
        pick.CancelButton=ActionButton(row,I18n.Get("Cancel", "f7ff1178af20"),()=>pick.DialogResult=DialogResult.Cancel);
        pick.Controls.AddRange([selections,help,row]);
        if(pick.ShowDialog(owner)==DialogResult.OK)extra=selections.CheckedItems.Cast<string>().ToArray();
    }

    private void EditCard()
    {
        if(showing is not {} selection)throw new FormatException(I18n.Get("First, select a title.", "1a68d28c9565"));
        string id=selection.Job.Id;
        var original=selection.Card;
        var draft=original;
        using var win=new Form();
        ServicesWindow.Style(win,"Details · "+selection.Title,new Size(815,635));
        win.FormBorderStyle=FormBorderStyle.Sizable;win.MinimumSize=new Size(570,462);
        var grid=ServicesWindow.Grid(win,10);
        grid.AutoScroll=true;
        grid.RowStyles[4].Height=127;grid.RowStyles[8].Height=85;grid.RowStyles[9].Height=91;
        TextBox Field(int index,string label,int limit,bool multi=false)
        {
            var box=new TextBox{MaxLength=limit,Multiline=multi,Dock=DockStyle.Fill,ScrollBars=multi?ScrollBars.Vertical:ScrollBars.None};
            ServicesWindow.Row(grid,label,box,index);return box;
        }
        var title=Field(0,I18n.Get("Title", "abcafc82daaf"),180);
        var year=Field(1,I18n.Get("Year", "ed1ad93b8967"),4);
        var genre=Field(2,"Genre",180);
        genre.PlaceholderText=I18n.Get("Separate several items with comma, e.g. Manhwa, Webtoon, BL", "ba513fa0cc4a");
        genre.AccessibleDescription=genre.PlaceholderText;
        var cast=Field(3,Book(selection.Section)?I18n.Get("Author", "07280b6aeabd"):PlayableGame(selection.Section)?"Studio":
            selection.Section==ContentCategories.Software?I18n.Get("Publishers", "279e12715bbe"):I18n.Get("Contributors", "07c5512e2bb3"),520);
        var plot=Field(4,I18n.Get("Description", "e9262f007dfb"),1800,true);
        var poster=Field(5,"Poster",1024);var backdrop=Field(6,I18n.Get("Background", "204b70a7dc3f"),1024);
        poster.ReadOnly=backdrop.ReadOnly=true;
        var section=Picker(I18n.Get("Title area", "5c3ef23e9f2c"),216,SectionChoices);
        section.SelectedIndex=Math.Max(0,Array.IndexOf(SectionChoices,original.Section));
        if(selection.Restricted)
        {
            section.Items.Clear();
            section.Items.AddRange([ContentCategories.Adult,ContentCategories.Hentai]);
            section.SelectedItem=selection.Section;
        }
        var watched=new CheckBox{Text=Book(selection.Section)?I18n.Get("Read", "7c56ce4856a2"):PlayableGame(selection.Section)?I18n.Get("Played", "f7107dd7e0ff"):
            selection.Kind=="other"?I18n.Get("Done at the end of", "467e01ba533e"):I18n.Get("Seen", "c1b38784739a"),AutoSize=true,Checked=original.Watched};
        string[] extra=original.AdditionalSections??[];
        var state=Bar();state.Controls.Add(section);
        grid.RowStyles[7].Height=54;
        var multiple=MainWindow.Button(I18n.Get("Other areas …", "da802588abaa"));
        state.Controls.Add(multiple);
        multiple.Click+=(_,_)=>{
            PickAdditionalSections(win,section.SelectedIndex==0?selection.Section:section.Text,ref extra);
            UpdateAreas();
        };
        state.Controls.Add(watched);
        void UpdateAreas()
        {
            bool restricted=selection.Restricted || ContentCategories.Restricted(section.Text);
            multiple.Visible=!restricted;
            multiple.Text=extra.Length==0?I18n.Get("Other areas …", "da802588abaa"):$"{I18n.Get("Other areas (", "92f0b9a2a312")}{extra.Length}) …";
            multiple.AccessibleDescription=string.Join(", ",extra);
            grid.RowStyles[7].Height=Math.Max(54,state.GetPreferredSize(new Size(Math.Max(150,grid.ClientSize.Width-225),0)).Height+6);
        }
        section.SelectedIndexChanged+=(_,_)=>UpdateAreas();
        win.Shown+=(_,_)=>UpdateAreas();
        win.Resize+=(_,_)=>UpdateAreas();
        ServicesWindow.Row(grid,I18n.Get("Area", "14d5fc54b22c"),state,7);
        var details=new TextBox{Text=selection.Detail+Environment.NewLine+selection.Job.File,Multiline=true,ReadOnly=true,
            ScrollBars=ScrollBars.Vertical,Dock=DockStyle.Fill,AccessibleName=I18n.Get("Order details and local storage location", "b49fe56260c5")};
        ServicesWindow.Row(grid,I18n.Get("File", "e9028a569297"),details,8);
        var bottom=Bar();
        grid.Controls.Add(bottom,0,9);grid.SetColumnSpan(bottom,2);
        void Load(FilmCard source)
        {
            draft=source;
            title.Text=source.Title.Length==0?selection.Title:source.Title;
            year.Text=source.Year.Length==0?selection.Year:source.Year;
            genre.Text=source.Genre;cast.Text=source.Cast;plot.Text=source.Plot;
            poster.Text=source.Poster??"";backdrop.Text=source.Backdrop??"";
        }
        void Pick(TextBox place)
        {
            using var choose=new OpenFileDialog{Title=I18n.Get("Selecting a local image", "a738fc806281"),Filter="Images|*.png;*.jpg;*.jpeg;*.bmp"};
            if(choose.ShowDialog(win)!=DialogResult.OK)return;
            using var image=Artwork.Load(choose.FileName,128,128);
            place.Text=choose.FileName;
        }
        Load(original);
        ActionButton(bottom,"Poster …",()=>Pick(poster));ActionButton(bottom,I18n.Get("Background …", "3c71c4af89eb"),()=>Pick(backdrop));
        ActionButton(bottom,"NFO …",()=>{
            using var nfo=new OpenFileDialog{Title=I18n.Get("Local Kodi Description", "02caa85c4041"),Filter="NFO|*.nfo"};
            if(nfo.ShowDialog(win)!=DialogResult.OK)return;
            var data=TheaterCatalog.ImportNfo(nfo.FileName,draft with{Title=title.Text,Year=year.Text,Genre=genre.Text,
                Cast=cast.Text,Plot=plot.Text,Poster=poster.Text,Backdrop=backdrop.Text});
            Load(data);
        });
        ActionButton(bottom,I18n.Get("Other metadata …", "93558c1afdaf"),()=>
        {
            using var metadata=new Form();
            ServicesWindow.Style(metadata,I18n.Get("Other metadata", "c5412f5555f3"),new Size(635,460));
            var rows=ServicesWindow.Grid(metadata,9);
            TextBox Value(int row,string label,string value,int maximum=180)
            {
                var input=SearchBox(label,360);input.Text=value;input.MaxLength=maximum;
                ServicesWindow.Row(rows,label,input,row);return input;
            }
            var director=Value(0,I18n.Get("Director", "0bff8f050f2a"),draft.Director);
            var studio=Value(1,I18n.Get("Studio / Developer", "c40e91a6d3ed"),draft.Studio);
            var collection=Value(2,I18n.Get("Collection/series", "d0a1daf8d666"),draft.Collection);
            var platform=Value(3,I18n.Get("Platform", "cdf648878bc0"),draft.Platform,120);
            var publisher=Value(4,I18n.Get("Publishers", "279e12715bbe"),draft.Publisher);
            var version=Value(5,I18n.Get("Version / Edition", "fa5ceb5b4071"),draft.ProductVersion,100);
            var identifier=Value(6,I18n.Get("Identification / ISBN", "eaf7b06be0e4"),draft.Identifier,120);
            string? trailerPath=draft.Trailer;
            var trailerInput=Bar();
            var trailerLabel=new Label{Text=trailerPath==null?I18n.Get("No trailer", "ff5859dd4013"):Path.GetFileName(trailerPath),AutoSize=true,UseMnemonic=false};
            trailerInput.Controls.Add(trailerLabel);
            ActionButton(trailerInput,I18n.Get("File …", "9cd0d32fc9e5"),()=>
            {
                using var picker=new OpenFileDialog{Filter="Videos|*.mp4;*.mkv;*.webm;*.mov"};
                if(picker.ShowDialog(metadata)!=DialogResult.OK)return;
                trailerPath=LocalShareFiles.ValidatePath(picker.FileName);
                trailerLabel.Text=Path.GetFileName(trailerPath);
            });
            ActionButton(trailerInput,I18n.Get("Remove", "3828375a2d45"),()=>{trailerPath=null;trailerLabel.Text=I18n.Get("No trailer", "ff5859dd4013");});
            rows.RowStyles[7].Height=60;ServicesWindow.Row(rows,I18n.Get("Local Trailer", "967423ad88a9"),trailerInput,7);
            var save=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);save.DialogResult=DialogResult.OK;
            ServicesWindow.Actions(metadata,rows,save,8);
            if(metadata.ShowDialog(win)!=DialogResult.OK)return;
            draft=draft with{Director=TvLibrary.Title(director.Text),Studio=TvLibrary.Title(studio.Text),
                Collection=TvLibrary.Title(collection.Text),Platform=TvLibrary.Title(platform.Text,120),
                Publisher=TvLibrary.Title(publisher.Text),ProductVersion=TvLibrary.Title(version.Text,100),
                Identifier=TvLibrary.Title(identifier.Text,120),Trailer=trailerPath};
        });
        ActionButton(bottom,I18n.Get("Reset", "1ba0463c46e6"),()=>{extra=[];UpdateAreas();Load(new());});
        if(selection.Local)ActionButton(bottom,I18n.Get("Remove from Media Library …", "b65d0cd697d4"),()=>{
            if(MessageBox.Show(win,"Remove the entry only? The file remains.","Media library",
                MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes)win.DialogResult=DialogResult.No;
        });
        ActionButton(bottom,I18n.Get("Save", "f6b2ff39f540"),()=>win.DialogResult=DialogResult.OK,true);
        win.CancelButton=ActionButton(bottom,I18n.Get("Cancel", "f7ff1178af20"),()=>win.DialogResult=DialogResult.Cancel);
        var result=win.ShowDialog(this);
        if(result==DialogResult.No)
        {
            TheaterCatalog.Forget(id);
            if(saved.Contains(id))TvLibrary.Bookmark(id,true);
        }
        else if(result==DialogResult.OK)
        {
            if(year.Text!="" && (year.Text.Length!=4 || !year.Text.All(char.IsAsciiDigit)))throw new FormatException(I18n.Get("Indicate a four-digit year.", "054ceb61fb53"));
            var names=cast.Text.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
            TheaterCatalog.Card(id,draft with{Title=TvLibrary.Title(title.Text,180),Year=year.Text,Genre=TvLibrary.Title(genre.Text,180),
                Plot=TvLibrary.Title(plot.Text.ReplaceLineEndings(" "),1800),Cast=TvLibrary.Title(cast.Text,520),Poster=poster.Text==""?null:poster.Text,
                Backdrop=backdrop.Text==""?null:backdrop.Text,Watched=watched.Checked,
                SourceKey=original.SourceKey,Credit=original.Credit,Thumbnail=original.Thumbnail,
                Viewed=original.Viewed,Duration=draft.Duration>0?draft.Duration:original.Duration,
                People=cast.Text==draft.Cast?draft.People:draft.People?.Where(person=>names.Contains(person.Name)).ToArray(),
                AdditionalSections=selection.Restricted || ContentCategories.Restricted(section.Text) || extra.Length==0?null:
                    extra.Where(x=>x!=section.Text && ContentCategories.Special(x) && !ContentCategories.Restricted(x)).Distinct().ToArray(),
                Section=!selection.Restricted && section.SelectedIndex==0?null:section.Text});
        }
        else return;
        LoadShelf();
    }
}
