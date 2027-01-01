using MultiTunnelDL.Core;
using System.Text.RegularExpressions;

internal sealed partial class TheaterWindow
{
    private Dictionary<string,List<Airing>> broadcastIndex=new();
    private IReadOnlyDictionary<string,string> eventGroups=new Dictionary<string,string>();
    private IReadOnlyDictionary<string,string> eventGroupNames=new Dictionary<string,string>();
    private TvPolicy policy=TvPolicy.Default;
    private readonly Dictionary<string,TvSignal> signals=[];
    private int signalHeight=-1;
    private static string Canon(string s)=>Regex.Replace(s.ToLowerInvariant(),@"[^\p{L}\p{N}]+"," ").Trim();
    private static string? ListingTopic(TvProgramme p)
    {
        var tags=ContentCategories.Subjects(p.Category+" "+p.Title);
        return ContentCategories.Restriction(null,null,tags)??ContentCategories.Topic(tags);
    }
    private static string TvTitle(TvProgramme p)=>TvLibrary.Sport(p) && !string.IsNullOrWhiteSpace(p.Subtitle)?p.Subtitle:p.Title;
    private static string BaseTitle(Entry e)
    {
        if(e.Broadcast is {} tv)return tv.Show.Title;
        var title=e.Title;
        if(e.Track?.Title is {Length:>0} label && e.Card.Title=="")title=label;
        title=Regex.Replace(title,@"(?i)\.(?:mkv|mp4|avi|mov|webm|m4v|torrent|nzb|ts)$","");
        var stop=Tail.Match(title);
        if(stop.Success && stop.Index>0)title=title[..stop.Index];
        if(e.Format.Year is int year && title.IndexOf(year.ToString(),StringComparison.Ordinal) is >0 and var i)
            title=title[..i];
        return title.Replace('.',' ').Replace('_',' ').Trim(' ','-','[','(','·');
    }
    private static bool SameEpisode(Entry e,TvProgramme p)
    {
        if(!string.IsNullOrEmpty(p.Year) && e.Year!="" && e.Year!=p.Year && e.Kind!="episode")return false;
        if(e.Format.Season==null && e.Track?.Season==null)return true;
        if(string.IsNullOrWhiteSpace(p.Episode))return false;
        var cmp=SearchMedia.FromRelease("Show "+p.Episode);
        if(cmp.Season!=(e.Format.Season??e.Track?.Season))return false;
        var targets=e.Format.Episodes??e.Track?.Episodes??[];
        return targets.Length==0 || targets.Any(x=>cmp.Episodes?.Any(a=>x.From<=a.To && x.To>=a.From)==true);
    }
    private void IndexSchedule()
    {
        broadcastIndex.Clear();
        eventGroups=TvLibrary.EventGroupsMap();
        eventGroupNames=TvLibrary.SavedEventGroups().ToDictionary(group=>group.Id,group=>group.Name,StringComparer.Ordinal);
        var now=DateTimeOffset.UtcNow;
        foreach(var s in stations)
            if(schedules.TryGetValue(s.Id,out var shows))
                foreach(var p in shows.Where(p=>p.End>now))
                {
                    foreach(string name in TvLibrary.ProgrammeTitles(p).Select(Canon).Distinct(StringComparer.Ordinal))
                    {
                        if(!broadcastIndex.TryGetValue(name,out var group))broadcastIndex[name]=group=[];
                        group.Add(new(s,p));
                    }
                }
    }
    private IEnumerable<Airing> Airings(Entry item)
    {
        if(item.Kind=="image" || item.Kind=="other" && (Book(item.Section) || PlayableGame(item.Section) ||
            item.Section is ContentCategories.Software or ContentCategories.Documents))yield break;
        var now=DateTimeOffset.UtcNow;
        if(item.Broadcast is {} live && (TvLibrary.Sport(live.Show) ||
            eventGroups.ContainsKey(TvLibrary.EventFingerprint(live))))
        {
            foreach(var airing in ParallelShows(live.Station,live.Show))
                if(airing.Show.End>now)yield return airing;
            yield break;
        }
        if(!broadcastIndex.TryGetValue(Canon(BaseTitle(item)),out var matches))yield break;
        foreach(var airing in matches.Where(a=>a.Show.End>now && (item.Restricted?ListingTopic(a.Show)==item.Section:!ContentCategories.Restricted(ListingTopic(a.Show)))
            && SameEpisode(item,a.Show)).OrderBy(a=>a.Show.Start).ThenBy(a=>a.Station.Name))
            yield return airing;
    }
    private IEnumerable<Airing> ParallelShows(TvStation channel,TvProgramme target)
    {
        var anchor=new Airing(channel,target);
        yield return anchor;
        foreach(var s in stations)
        {
            if(s.Radio!=channel.Radio || s.Id==channel.Id || !schedules.TryGetValue(s.Id,out var items))continue;
            foreach(var show in items)
            {
                if(show.Start>=target.End)break;
                if(show.End<=target.Start)continue;
                var other=new Airing(s,show);
                if(TvLibrary.SameEvent(anchor,other,eventGroups)){yield return other;break;}
            }
        }
    }
    private void AddProgrammes(List<Entry> items)
    {
        var now=DateTimeOffset.UtcNow;
        var groups=new Dictionary<string,List<Airing>>(StringComparer.Ordinal);
        var ids=new HashSet<string>(StringComparer.Ordinal);
        foreach(var station in stations)
        {
            if(!schedules.TryGetValue(station.Id,out var shows))continue;
            foreach(var p in shows.Where(x=>x.End>now).Take(2))
            {
                bool on=p.Start<=now;
                var airing=new Airing(station,p);
                var keys=TvLibrary.EventKeys(station,p,eventGroups);
                bool exists=keys.Any(key=>groups.TryGetValue(key,out var known) &&
                    known.Any(other=>TvLibrary.SameEvent(other,airing,eventGroups)));
                foreach(var key in keys)
                {
                    if(!groups.TryGetValue(key,out var known))groups[key]=known=[];
                    known.Add(airing);
                }
                if(exists)continue;
                string id=TvLibrary.EventName(station,p)+(on?"#now":"#"+p.Start.ToUnixTimeSeconds()/600);
                if(!ids.Add(id))id+="#"+p.Start.UtcTicks+"#"+station.Id;
                string category=ListingTopic(p)??(station.Radio?ContentCategories.Music:
                    !string.IsNullOrEmpty(p.Episode)?ContentCategories.Television:ContentCategories.Movies);
                var media=SearchMedia.FromRelease(p.Caption);
                var j=new DownloadItem("epg-"+TvLibrary.Hash(id),"",""){Kind="tv",Status=on?"Live now":"Coming up",ContentCategory=category,
                    SearchDetails=media,SearchSource=station.Name};
                string title=eventGroups.TryGetValue(TvLibrary.EventFingerprint(airing),out var linkedGroup)?
                    eventGroupNames.GetValueOrDefault(linkedGroup)??TvTitle(p):TvTitle(p);
                var card=new FilmCard(title,p.Year??"",p.Category,p.Description??p.Caption,p.Credits??"",
                    Credit:station.Name,Section:category);
                items.Add(new Entry(j,station.Radio?"music":p.Episode==null?"movie":"episode",card.Title,null,card){Broadcast=new(station,p)});
            }
        }
    }
    private static string NowLabel(Airing a)=>a.Show.Start<=DateTimeOffset.Now && a.Show.End>DateTimeOffset.Now?I18n.Get("Live now", "9135b2dadd65"):a.Show.Start.LocalDateTime.ToString("ddd dd.MM. HH:mm");
    private TvSignal? Measured(TvStation s)=>signals.TryGetValue(s.Id,out var info) && info.Seen>DateTimeOffset.UtcNow.AddMinutes(-5)?info:null;
    private IEnumerable<TvVersion> Candidates(IEnumerable<Airing> list)=>list.Where(x=>x.Station.Network!="KODI")
        .SelectMany(x=>TvLibrary.Versions(x.Station,x.Show,Measured(x.Station)));
    private void PreferencesDialog()=>_ = Configure(PreferencesDialogAsync);
    private async Task PreferencesDialogAsync()
    {
        using var win=new Form();
        ServicesWindow.Style(win,I18n.Get("Preferred languages and broadcasting countries", "ff140e219637"),new Size(620,510));
        var intro=new Label{Text=I18n.Get("From top to bottom. For movies and series, only the chosen languages apply; sport can switch to other languages if it fails.", "3e0aaabfc5a0"),
            Dock=DockStyle.Top,Height=78,Padding=new Padding(7)};
        var tabs=new TabControl{Dock=DockStyle.Fill};
        var footer=Bar(DockStyle.Bottom);
        win.Controls.AddRange([tabs,intro,footer]);
        ListBox Edit(string caption,string[] values,bool country)
        {
            var tab=new TabPage(caption);tabs.TabPages.Add(tab);
            var list=new ListBox{Dock=DockStyle.Fill,AccessibleName=caption};
            var toolbar=Bar();var edit=Bar(DockStyle.Bottom);
            var input=new ComboBox{AccessibleName=caption+(" " + I18n.Get("Complementary", "0066b1ac6c66")),Width=240,DropDownStyle=ComboBoxStyle.DropDown};
            input.Items.AddRange((country?new[]{"DE","AT","CH","TR","GB","US","FR","IT",I18n.Get("ES", "ce344a418127"),"NL"}:
                new[]{"de","tr","en","fr","it","es","nl","pl","ja","pt","ru","ar","zh","ko","sv","uk","hi"}).Cast<object>().ToArray());
            input.Text=country?"DE":"de";
            list.Items.AddRange(values.Cast<object>().ToArray());
            toolbar.Controls.Add(input);
            ActionButton(toolbar,I18n.Get("Add", "cbb95cf02b7d"),()=>{
                string code=country?input.Text.Trim().ToUpperInvariant():TvLibrary.Code(input.Text);
                if(code.Length is <2 or >3 || !code.All(char.IsAsciiLetter)){MessageBox.Show(win,I18n.Get("Enter a language or country abbreviation.", "373d9dcd648d"));return;}
                if(!list.Items.Contains(code))list.Items.Add(code);
                list.SelectedItem=code;
            });
            void MoveChoice(int step)
            {
                int i=list.SelectedIndex,n=i+step;
                if(i<0 || n<0 || n>=list.Items.Count)return;
                var x=list.Items[i];list.Items.RemoveAt(i);list.Items.Insert(n,x);list.SelectedIndex=n;
            }
            ActionButton(edit,I18n.Get("Up", "ed16527abbf5"),()=>MoveChoice(-1));ActionButton(edit,I18n.Get("Downwards", "54245735eed0"),()=>MoveChoice(1));
            ActionButton(edit,I18n.Get("Remove", "3828375a2d45"),()=>{if(list.SelectedIndex>=0)list.Items.RemoveAt(list.SelectedIndex);});
            tab.Controls.AddRange([list,toolbar,edit]);return list;
        }
        var langs=Edit(I18n.Get("Languages", "17d630275f43"),policy.Languages,false);
        var subtitles=Edit(I18n.Get("Subtitles", "7618f19c5dfa"),policy.SubtitleLanguages??policy.Languages,false);
        var countries=Edit(I18n.Get("Broadcasting countries", "865f42bf62e3"),policy.Countries,true);
        var accessibility=new TabPage("Bedienhilfen");tabs.TabPages.Add(accessibility);
        var accessibleOptions=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,
            Padding=new Padding(12)};
        var audioDescription=new CheckBox{Text=I18n.Get("Prefer Audio Description", "1876851ac064"),AutoSize=true,Checked=policy.PreferAudioDescription};
        var speech=new CheckBox{Text=I18n.Get("Prefer tone with improved speech intelligibility", "970d0184b540"),AutoSize=true,Checked=policy.PreferEnhancedSpeech};
        var hearing=new CheckBox{Text=I18n.Get("Prefer subtitles for hearing impaired", "113cff90fd1b"),AutoSize=true,Checked=policy.PreferHearingImpairedCaptions};
        var followAudio=new CheckBox{Text=I18n.Get("Adopt subtitle language order from the tone order", "d9c472d02c9a"),AutoSize=true,
            Checked=policy.SubtitleLanguages==null};
        followAudio.CheckedChanged+=(_,_)=>subtitles.Enabled=!followAudio.Checked;
        subtitles.Enabled=!followAudio.Checked;
                var mix=policy.EffectiveDescriptionMix;
        NumericUpDown Level(string label,int minimum,int maximum,int value)
        {
            var row=new FlowLayoutPanel{AutoSize=true,WrapContents=false};
            row.Controls.Add(new Label{Text=label,Width=280,TextAlign=ContentAlignment.MiddleLeft});
            var number=new NumericUpDown{Minimum=minimum,Maximum=maximum,Value=Math.Clamp(value,minimum,maximum),Width=85,AccessibleName=label};
            row.Controls.Add(number);accessibleOptions.Controls.Add(row);return number;
        }
        accessibleOptions.AutoScroll=true;
        accessibleOptions.Controls.AddRange([audioDescription,speech,hearing,followAudio]);
        var mainLevel=Level(I18n.Get("Audio description · main sound (%)", "e39e3d74b3c9"),0,150,mix.MainPercent);
        var descriptionLevel=Level(I18n.Get("Audio description · Description (%)", "4b96277f54bb"),0,200,mix.DescriptionPercent);
        var descriptionPan=Level(I18n.Get("Balance description (left/right)", "318cb1187b14"),-100,100,mix.DescriptionPan);
        var duck=Level(I18n.Get("Automatic main tone lowering (%)", "6694d855aea1"),0,100,mix.DuckPercent);
        var mixHelp=new Label{Text=I18n.Get("Acts on separate soundtracks and on the next receiver mix playback or recording.", "f186fc9cd032"),AutoSize=true,MaximumSize=new Size(460,0)};
        accessibleOptions.Controls.Add(mixHelp);accessibility.Controls.Add(accessibleOptions);
        ActionButton(footer,I18n.Get("Save", "f6b2ff39f540"),()=>{
            if(langs.Items.Count==0){MessageBox.Show(win,I18n.Get("Select at least one language.", "2f4ec8531924"));return;}
            win.DialogResult=DialogResult.OK;
        },true);
        win.CancelButton=ActionButton(footer,I18n.Get("Cancel", "f7ff1178af20"),()=>win.Close());
        if(await SettingsNavigator.Edit(this,win,I18n.Get("Playback devices", "13804fcf3664"))!=DialogResult.OK)return;
        var savedPolicy=new TvPolicy(langs.Items.Cast<string>().ToArray(),countries.Items.Cast<string>().ToArray(),
            followAudio.Checked?null:subtitles.Items.Cast<string>().ToArray(),
            audioDescription.Checked,hearing.Checked,speech.Checked,
            new TvDescriptionMixSettings((int)mainLevel.Value,(int)descriptionLevel.Value,(int)descriptionPan.Value,(int)duck.Value));
        TvLibrary.SetOrder(savedPolicy);policy=savedPolicy;
        FilterStations();
        if(library.Visible)RenderShelf();
    }
}
