using MultiTunnelDL.Core;

internal sealed class LocalSourceLibraryWindow : Form
{
    private readonly Engine engine;
    private readonly LocalSourceLibrary library;
    private readonly string? picker;
    private readonly ComboBox role = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220, AccessibleName = "Quellenart" };
    private readonly ComboBox mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 168, AccessibleName = I18n.Get("Comparison", "79a63c24b8cc") };
    private readonly TextBox filter = new() { Width = 197, PlaceholderText = I18n.Get("Address or source", "74f63543cdab"), AccessibleName = I18n.Get("Filtering goals", "3f405a7ac88c") };
    private readonly ListView sources = Table(I18n.Get("List statuses", "287adfb3cdd0"));
    private readonly ListView entries = Table(I18n.Get("Destinations", "ddbe8fd7d4ee"));
    private readonly Label status = MainWindow.MakeLabel("",DesktopAppearance.Current.Text);
    private readonly Label note = MainWindow.MakeLabel("",DesktopAppearance.Current.Muted);
    private readonly Button apply = MainWindow.Button(I18n.Get("Use of the choice", "a325eff7a237"),true);
    private readonly Button copy = MainWindow.Button(I18n.Get("Copy marked", "97d5e098abbd"));
    private readonly Button clear = MainWindow.Button(I18n.Get("Remove DHT specification", "fd7783b70564"));
    private readonly NumericUpDown hostLimit = new() { Minimum=1,Maximum=32,Value=1,Width=65,AccessibleName=I18n.Get("Parallel downloads per host", "64df72480b73") };
    private readonly HashSet<string> marked = new(StringComparer.Ordinal);
    private readonly Dictionary<int,string> names = AppReferenceCatalog.Find().ToDictionary(x => x.Id,x => x.Name);
    private bool updating;
    private SourceComparison? comparison;
    private string[] selectedIds = [];
    internal string[] Selection { get; private set; } = [];
    private string Role => role.SelectedItem as string ?? "";

    private static ListView Table(string name) => new()
    {
        Dock=DockStyle.Fill, CheckBoxes=true, FullRowSelect=true, View=View.Details, HideSelection=false,
        ShowItemToolTips=true, AccessibleName=name, BackColor=DesktopAppearance.Current.Surface,
        ForeColor=DesktopAppearance.Current.Text, BorderStyle=BorderStyle.FixedSingle
    };

    internal static async Task<string[]?> ShowSources(Control owner,Engine engine,string? role=null)
    {
        try
        {
            var data = await LocalSourceLibrary.Open();
            if (owner.IsDisposed) return null;
            if (data.Editions.Length == 0)
                throw new FormatException((I18n.Get("There is no source library in the local data folder.", "81a93f60497b") + " ") + LocalSourceLibrary.FileName);
            using var view = new LocalSourceLibraryWindow(engine,data,role);
            return await SettingsNavigator.Edit(owner,view)==DialogResult.OK ? view.Selection : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
        {
            if (!owner.IsDisposed) MessageBox.Show(owner,error.Message,"Quellenlisten",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            return null;
        }
    }

    internal LocalSourceLibraryWindow(Engine engine, LocalSourceLibrary library,string? picker = null)
    {
        this.engine=engine;
        this.library=library;
        this.picker=picker;
        ServicesWindow.Style(this,"MultiTunnelDL · Quellenlisten",new Size(1060,740));
        MinimumSize=new Size(790,580);
        FormBorderStyle=FormBorderStyle.Sizable;
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill, ColumnCount=1, RowCount=7,Padding=new(12)};
        grid.ColumnStyles.Add(new(SizeType.Percent,100));
        for(int i=0;i<7;i++) grid.RowStyles.Add(i is 1 or 4 ? new RowStyle(SizeType.Percent,i==1?42:58) : new RowStyle(SizeType.AutoSize));
        Controls.Add(grid);
        var header=MainWindow.Toolbar();
        header.WrapContents=true;
        string[] roles=library.Editions.Select(e=>e.Role).Distinct().OrderBy(r=>
            Array.IndexOf(LocalSourceLibrary.NativeRoles,r) is int i && i>=0?i:100).ThenBy(r=>r).ToArray();
        role.Items.AddRange(roles);
        role.Enabled=picker==null;
        var allSources=MainWindow.Button(I18n.Get("All lists", "a3d572e89c40"));
        var noSources=MainWindow.Button(I18n.Get("No list", "450b62e4f721"));
        header.Controls.AddRange([role,allSources,noSources,clear]);
        grid.Controls.Add(header,0,0);
        foreach(var (text,w) in new[]{(I18n.Get("Programme", "1968b3b25513"),185),(I18n.Get("File", "e9028a569297"),188),("Stand",104),(I18n.Get("Date", "9135882d323c"),144),(I18n.Get("Destinations", "ddbe8fd7d4ee"),62),("Listenhash",104),(I18n.Get("Origin", "514fce97d257"),500)})
            sources.Columns.Add(text,w);
        foreach(var (text,w) in new[]{(I18n.Get("Address", "79e5cf20de0b"),395),(I18n.Get("Tagged lists", "5ef9cefae89f"),122),(I18n.Get("All lists", "a3d572e89c40"),95),(I18n.Get("Usage", "947c0a678ed5"),190),(I18n.Get("Source", "0378894a522e"),350)})
            entries.Columns.Add(text,w);
        grid.Controls.Add(sources,0,1);
        note.AutoSize=true;
        note.MaximumSize=new Size(930,0);
        grid.Controls.Add(note,0,2);
        var tools=MainWindow.Toolbar();
        tools.WrapContents=true;
        mode.Items.AddRange([I18n.Get("All objectives", "6f4997bdebf8"),I18n.Get("Together", "83956a0a5db4"),I18n.Get("Only in a list", "689233e2a881"),I18n.Get("Used", "61b67d5e4065")]);
        mode.SelectedIndex=0;
        var pick=MainWindow.Button(I18n.Get("Marking of visible", "3d3b00956f39"));
        var none=MainWindow.Button(I18n.Get("Delete the marking", "67cf85bfd162"));
        tools.Controls.AddRange([mode,filter,pick,none]);
        grid.Controls.Add(tools,0,3);
        grid.Controls.Add(entries,0,4);
        status.AutoSize=true;
        status.MaximumSize=new Size(930,0);
        grid.Controls.Add(status,0,5);
        var actions=MainWindow.Toolbar();
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        close.DialogResult=DialogResult.Cancel;
        CancelButton=close;
        actions.Controls.AddRange([hostLimit,apply,copy,close]);
        grid.Controls.Add(actions,0,6);
        role.SelectedIndexChanged+=(_,_)=>ResetSources();
        allSources.Click+=(_,_)=>CheckSources(true);
        noSources.Click+=(_,_)=>CheckSources(false);
        sources.ItemChecked+=(_,_)=>{if(!updating) Rebuild();};
        entries.ItemChecked+=(_,e)=>
        {
            if(updating || e.Item.Tag is not SourceChoice address)return;
            if(e.Item.Checked)marked.Add(address.Address);
            else marked.Remove(address.Address);
            UpdateStatus();
        };
        filter.TextChanged+=(_,_)=>RefreshTargets();
        mode.SelectedIndexChanged+=(_,_)=>RefreshTargets();
        pick.Click+=(_,_)=>{
            int cap=LocalSourceLibrary.Limit(Role);
            foreach(ListViewItem row in entries.Items)
            {
                if(cap>0 && marked.Count>=cap)break;
                if(cap==0 || row.Tag is SourceChoice{Usable:true})row.Checked=true;
            }
        };
        none.Click+=(_,_)=>{marked.Clear();RefreshTargets();};
        apply.Click+=(_,_)=>Apply();
        copy.Click+=(_,_)=>{
            try {if(marked.Count>0) Clipboard.SetText(string.Join(Environment.NewLine,marked));}
            catch(System.Runtime.InteropServices.ExternalException){status.Text=I18n.Get("Intermediate storage occupied.", "c3387db67200");}
        };
        clear.Click+=(_,_)=>{
            if(MessageBox.Show(this,"Remove stored DHT default of this type? The source lists are retained.",
                "DHT specification",MessageBoxButtons.OKCancel,MessageBoxIcon.Warning)!=DialogResult.OK)return;
            try { engine.ClearLocalDhtSources(Role=="Mainline DHT");status.Text=I18n.Get("DHT specification removed.", "6232ecbf841c"); }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){status.Text=I18n.Display(ex.Message);}
        };
        role.SelectedItem=picker??roles.First();
        if(role.SelectedIndex<0)throw new FormatException(I18n.Get("There is no list status for this type of source.", "89bba2bab2b0"));
    }

    private void ResetSources()
    {
        updating=true;
        sources.BeginUpdate();
        try
        {
            sources.Items.Clear();
            mode.SelectedIndex=0;
            filter.Clear();
            clear.Visible=picker==null && Role is "Mainline DHT" or "Azureus DHT";
            foreach(var source in library.Editions.Where(x=>x.Role==Role))
                sources.Items.Add(new ListViewItem([names[source.App],Path.GetFileName(source.Source),source.Version,
                    source.Date,source.Values.Length.ToString("N0"),source.ContentHash[..10],source.Source])
                {Tag=source,ToolTipText=source.Source+("\n" + I18n.Get("Content ·", "3a37198ef671") + " ")+source.ContentHash+
                    (source.FileHash.Length==0?"":("\n" + I18n.Get("File ·", "d1e19bb451a7") + " ")+source.FileHash)});
        }
        finally{sources.EndUpdate();updating=false;}
        Rebuild();
    }

    private void CheckSources(bool value)
    {
        updating=true;
        try{foreach(ListViewItem item in sources.Items)item.Checked=value;}
        finally{updating=false;}
        Rebuild();
    }

    private void Rebuild()
    {
        marked.Clear();
        selectedIds=sources.Items.Cast<ListViewItem>().Where(x=>x.Checked).Select(x=>((SourceEdition)x.Tag!).Id).ToArray();
        comparison=selectedIds.Length>0?library.Compare(selectedIds):null;
        int cap=LocalSourceLibrary.Limit(Role);
        hostLimit.Visible=LocalSourceLibrary.IsHostList(Role);
        note.Text=LocalSourceLibrary.IsHostList(Role)
            ? I18n.Get("Select up to 128 HTTPS addresses. Set the limit for parallel downloads per domain and subdomain below.", "762509eadf34")
            : cap==0
            ? I18n.Get("These entries can be selected and copied, but the role is not suitable as a direct starting node.", "868fefcdb8b6")
            : Role==Engine.AresDhtRole
            ? I18n.Get("Ares-DHT uses UDP, store up to 200 contacts and select them individually in the Ares dialog, and the Supernode setting remains unchanged.", "3f6218369ab3")
            : Role==Engine.WinMxCacheRole
            ? I18n.Get("Up to 64 cache names, first retrieve a single cache in the WPN dialog, then select a reported primary node.", "9a5c3f363b77")
            : $"Up to {cap} Select destinations. “Together” shows the intersection of the lists marked above. The selection itself does not start a connection.";
        apply.Text=picker!=null?I18n.Get("Enter the form", "866498a6820f"):Role switch
        {
            "Tracker"=>I18n.Get("Tracker note", "9b319616fb85"),
            "Tracker · Listenverweis"=>I18n.Get("Store list addresses", "455bdac7c8fd"),
            _ when LocalSourceLibrary.IsHostList(Role)=>I18n.Get("Add host limits", "07081d200057"),
            "Mainline DHT"=>I18n.Get("Store start nodes", "6dd395d64c6d"),
            "Azureus DHT"=>I18n.Get("Pre-establish the nodes", "f3301dd13d96"),
            "Ares · Supernode"=>I18n.Get("Store supernodes", "b689ade44d35"),
            Engine.WinMxCacheRole=>I18n.Get("Save WinMX caches", "620cb8d21741"),
            Engine.AresDhtRole=>I18n.Get("Ares-DHT storage", "be33a4a36bca"),
            _=>I18n.Get("Save the choice", "f721d3b8c314")
        };
        apply.Visible=cap>0;
        RefreshTargets();
    }

    private void RefreshTargets()
    {
        if(updating)return;
        updating=true;
        entries.BeginUpdate();
        try
        {
            entries.Items.Clear();
            if(comparison==null)return;
            var originNames = library.Editions.Where(e=>selectedIds.Contains(e.Id))
                .SelectMany(e=>e.Values.Select(v=>(v,label:names[e.App]+" · "+e.Version+" · "+e.ContentHash[..8])))
                .ToLookup(x=>x.v,x=>x.label,StringComparer.Ordinal);
            var term=filter.Text.Trim();
            foreach(var a in comparison.Entries)
            {
                if(mode.SelectedIndex==1 && a.Lists!=comparison.Lists || mode.SelectedIndex==2 && a.Lists!=1 ||
                    mode.SelectedIndex==3 && !a.Usable) continue;
                var sourcesText=string.Join(", ",originNames[a.Address]);
                if(term.Length>0 && !a.Address.Contains(term,StringComparison.OrdinalIgnoreCase) &&
                    !sourcesText.Contains(term,StringComparison.OrdinalIgnoreCase))continue;
                entries.Items.Add(new ListViewItem([a.Address,$"{a.Lists}/{comparison.Lists}",a.AvailableIn.ToString(),
                    a.Usable?I18n.Get("Possible as a default", "887631497226"):I18n.Get("Comparison and copy only", "fee4835b5570"),sourcesText])
                {Tag=a,Checked=marked.Contains(a.Address),ToolTipText=sourcesText});
            }
        }
        finally{entries.EndUpdate();updating=false;UpdateStatus();}
    }

    private void UpdateStatus()
    {
        var max=LocalSourceLibrary.Limit(Role);
        copy.Enabled=marked.Count>0;
        apply.Enabled=marked.Count>0 && marked.Count<=max && comparison!=null &&
            comparison.Entries.Count(x=>x.Usable && marked.Contains(x.Address))==marked.Count;
        status.Text=comparison==null?$"{sources.Items.Count} {I18n.Get("List statuses. Tick at least one list above.", "596c27841c74")}":
            $"{comparison.Lists} Listen · {comparison.Distinct} {I18n.Get("different objectives ·", "7362c5a7985e")} {comparison.Total-comparison.Distinct} {I18n.Get("duplicate entries ·", "de1f5fba6d6d")} " +
            $"{comparison.IdenticalLists} {I18n.Get("identical lists ·", "77a5fcc601b8")} {entries.Items.Count} {I18n.Get("Visible ·", "aab88028b593")} {marked.Count} {I18n.Get("marked (incl. hidden)", "e82cdbaf8cb7")}";
    }

    private void Apply()
    {
        try
        {
            Selection=library.Select(Role,selectedIds,marked.ToArray());
            if(picker!=null){DialogResult=DialogResult.OK;return;}
            string question=Role switch
            {
                "Tracker"=>I18n.Get("Add these trackers to the manual library? The addresses remain unchecked.", "8b6d927d0d22"),
                "Tracker · Listenverweis"=>I18n.Get("Save new list addresses without automatic update?", "c6ae7ec15171"),
                _ when LocalSourceLibrary.IsHostList(Role)=>$"Limit {hostLimit.Value} Add for the selected domains and their subdomains? Existing rules are maintained.",
                "Azureus DHT"=>I18n.Get("Replace the Azureus DHT selection default for the next opening?", "bc9dd43db280"),
                "Mainline DHT"=>I18n.Get("Replace the additional launch nodes for public DHT-enabled torrent jobs?", "aee84e484c94"),
                _=>$"The current target for {Role} Replaced by the marked targets?"
            };
            if(MessageBox.Show(this,question+"\n\n"+string.Join("\n",Selection.Take(8))+
                (Selection.Length>8?$"\n... and {Selection.Length-8} weitere":""),
                $"{Selection.Length} {I18n.Get("Taking on objectives", "0df8c4a2bd81")}", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
            status.Text=engine.ApplyLocalSources(library,Role,selectedIds,marked.ToArray(),(int)hostLimit.Value);
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or FormatException or ArgumentException or InvalidOperationException)
        { status.Text=I18n.Display(ex.Message); }
    }
}
