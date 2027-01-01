using MultiTunnelDL.Core;

// All edits stay in the dialog until Apply. A per-tab bulk selection must neither disable
// a public catalogue for other tabs nor silently reactivate one that was turned off.
internal sealed class SourcePickerWindow : Form
{
    private readonly HashSet<string> active;
    private readonly Dictionary<string,bool> changes=new(StringComparer.OrdinalIgnoreCase);
    internal IReadOnlyDictionary<string,bool> Changes=>changes;
    internal bool Includes(string id)=>active.Contains(id);

    internal SourcePickerWindow(SearchSourceOption[] available,IReadOnlyDictionary<string,PublicNzbIndexer> publicSites,
        Func<SearchSourceOption,bool> selected)
    {
        ServicesWindow.Style(this,I18n.Get("Selecting search sources", "2e35b26c9f50"),new Size(796,548));
        FormBorderStyle=FormBorderStyle.Sizable;
        MinimumSize=new Size(430,320);
        active=available.Where(s=>EnabledHere(s) && selected(s)).Select(s=>s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        HashSet<string>? before=null;
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new(14),ColumnCount=1,RowCount=6};
        for(int i=0;i<6;i++)layout.RowStyles.Add(new RowStyle(i==2?SizeType.Percent:SizeType.AutoSize,100));
        Controls.Add(layout);
        var tools=MainWindow.Toolbar();
        tools.WrapContents=true;
        var find=MainWindow.Editor("");
        find.Dock=DockStyle.None;
        find.Width=208;
        find.PlaceholderText=I18n.Get("Search for source or network", "be2471ff216b");
        DesktopAccess.Identify(find,"sourcesFind",I18n.Get("Filter search source by name or network", "767c44b899d1"));
        var network=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Width=160};
        DesktopAccess.Identify(network,"sourcesNetwork",I18n.Get("Select network", "110b18187c84"));
        network.Items.Add(I18n.Get("All networks", "e5b25eb883b9"));
        network.Items.AddRange(available.Select(s=>s.Network).Distinct(StringComparer.OrdinalIgnoreCase).Order().ToArray());
        network.SelectedIndex=0;
        var reset=SelectionAccess.Button("sourcesReset",I18n.Get("Delete the filter", "476df3c7bb5a"),I18n.Get("Re-view all search sources.", "c6e68d741117"));
        var all=SelectionAccess.Button("sourcesSelect",I18n.Get("Selecting Visible", "cb2a0c715d36"),I18n.Get("Only turn on the visible, unlocked sources in this tab.", "f36ffd4d347e"));
        var none=SelectionAccess.Button("sourcesClear",I18n.Get("Select the visible", "158c190f4407"),I18n.Get("Vote for this rider only.", "fae037c8eea4"));
        var undo=SelectionAccess.Button("sourcesUndo",I18n.Get("Selection reversed", "75e2a44042ee"),I18n.Get("Remove last change of the hooks of this rider.", "0bbd0858e1e7"));
        tools.Controls.AddRange([find,network,reset,all,none,undo]);
        layout.Controls.Add(tools,0,0);
        var count=MainWindow.MakeLabel("",DesktopAppearance.Current.Muted);
        DesktopAccess.Status(count,"sourcesCount",I18n.Get("Selection of search sources", "d6b4414a171d"),announceSelection:true);
        layout.Controls.Add(count,0,1);
        var list=new CheckedListBox{Dock=DockStyle.Fill,CheckOnClick=true,HorizontalScrollbar=true,IntegralHeight=false};
        DesktopAccess.Identify(list,"sourcesList",I18n.Get("Search sources of this rider", "3db804410062"));
        list.AccessibleDescription=I18n.Get("Spacebar changes the selection for this tab. Activate permanently locked sources first under the list.", "997f8364263b");
        layout.Controls.Add(list,0,2);
        var shared=new CheckBox{AutoSize=true,Text=I18n.Get("Permitting permanent public sources", "76d7a9311c4e"),Name="sourcesAllow"};
        shared.AccessibleDescription=I18n.Get("Applies to all seekers of this profile after take-over only for NZB public indexers without an account.", "6382c24e0e41");
        layout.Controls.Add(shared,0,3);
        var info=MainWindow.MakeLabel(I18n.Get("The ticks in the list apply only to this tab, and permanent changes apply throughout the profile only after adoption.", "3e25915c76ee"),DesktopAppearance.Current.Muted);
        layout.Controls.Add(info,0,4);
        var buttons=MainWindow.Toolbar();
        buttons.WrapContents=true;
        var apply=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);
        var cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        apply.Name="sourcesApply";
        cancel.Name="sourcesCancel";
        cancel.DialogResult=DialogResult.Cancel;
        CancelButton=cancel;
        buttons.Controls.AddRange([apply,cancel]);
        layout.Controls.Add(buttons,0,5);
        bool changing=false;
        SearchSourceOption[] visible=[];
        SearchSourceOption? Current()=>list.SelectedIndex>=0 && list.SelectedIndex<visible.Length?visible[list.SelectedIndex]:null;
        bool EnabledHere(SearchSourceOption source)=>!publicSites.TryGetValue(source.Id,out var site) ||
            changes.GetValueOrDefault(site.Id,site.Enabled);
        bool Filtered()=>find.TextLength>0 || network.SelectedIndex>0;
        void Reset(){find.Clear();network.SelectedIndex=0;}
        find.TextChanged+=(_,_)=>RefreshList();
        network.SelectedIndexChanged+=(_,_)=>RefreshList();
        reset.Click+=(_,_)=>{Reset();find.Focus();};
        all.Click+=(_,_)=>SelectVisible(true);
        none.Click+=(_,_)=>SelectVisible(false);
        undo.Click+=(_,_)=>Undo();
        apply.Click+=(_,_)=>DialogResult=DialogResult.OK;
        list.SelectedIndexChanged+=(_,_)=>{if(!changing)ShowCurrent();};
        list.ItemCheck+=(_,e)=>{
            if(changing)return;
            var row=visible[e.Index];
            if(!EnabledHere(row))
            {
                e.NewValue=CheckState.Unchecked;
                count.Text=I18n.Get("This source is permanently switched off, and the release under the list applies to the entire profile.", "cc4987d64ade");
                return;
            }
            before=new(active,active.Comparer);
            if(e.NewValue==CheckState.Checked)active.Add(row.Id);else active.Remove(row.Id);
            UpdateCount();
        };
        shared.CheckedChanged+=(_,_)=>{
            if(changing || Current() is not {} row || !publicSites.TryGetValue(row.Id,out var site))return;
            bool enable=shared.Checked;
            if(site.Enabled==enable)changes.Remove(site.Id);
            else changes[site.Id]=enable;
            if(enable)active.Add(row.Id);else active.Remove(row.Id);
            before=null;
            RefreshList();
        };
        SelectionAccess.Bind(this,"sources",find,list,backward=>{
            if(visible.Length==0)return;
            int next=list.Focused?(list.SelectedIndex+(backward?-1:1)+visible.Length)%visible.Length:backward?visible.Length-1:0;
            list.SelectedIndex=next;
            list.Focus();
        },SelectVisible,()=>{
            if(list.SelectedIndex>=0)list.SetItemChecked(list.SelectedIndex,!list.GetItemChecked(list.SelectedIndex));
        },Reset,Filtered,Undo);
        DesktopAccess.Reflow(this,layout,list,6,tools,list,shared,buttons);
        RefreshList();
        Shown+=(_,_)=>find.Focus();

        void SelectVisible(bool include)
        {
            var previous=new HashSet<string>(active,active.Comparer);
            foreach(var row in visible)
                if(include && EnabledHere(row))active.Add(row.Id);else active.Remove(row.Id);
            if(!active.SetEquals(previous))before=previous;
            RefreshList();
        }
        void Undo()
        {
            if(before==null)return;
            active.Clear();
            active.UnionWith(before);
            before=null;
            RefreshList();
            list.Focus();
        }
        void RefreshList()
        {
            var focus=Current()?.Id;
            string term=find.Text.Trim();
            changing=true;
            list.BeginUpdate();
            try
            {
                visible=available.Where(s=>(network.SelectedIndex<=0 ||
                    s.Network.Equals(network.Text,StringComparison.OrdinalIgnoreCase)) &&
                    (s.Name.Contains(term,StringComparison.OrdinalIgnoreCase)||s.Network.Contains(term,StringComparison.OrdinalIgnoreCase))).ToArray();
                list.Items.Clear();
                foreach(var row in visible)
                {
                    var suffix=publicSites.ContainsKey(row.Id)?EnabledHere(row)?(" " + I18n.Get("· Without an account", "e78455172978")):(" " + I18n.Get("· Without account · Permanently out", "b84bdcc57ce8")):"";
                    list.Items.Add(row.Network+" · "+row.Name+suffix,Includes(row.Id));
                }
                if(visible.Length>0)list.SelectedIndex=Math.Max(0,Array.FindIndex(visible,s=>s.Id==focus));
            }
            finally{list.EndUpdate();changing=false;}
            ShowCurrent();
            UpdateCount();
        }
        void ShowCurrent()
        {
            changing=true;
            try
            {
                var source=Current();
                shared.Enabled=source!=null && publicSites.ContainsKey(source.Id);
                shared.Checked=shared.Enabled && EnabledHere(source!);
            }
            finally{changing=false;}
        }
        void UpdateCount()
        {
            int hidden=active.Count-visible.Count(s=>Includes(s.Id));
            count.Text=available.Length==0?I18n.Get("No search sources set up.", "b9659740a5f4"):
                $"{visible.Length} von {available.Length} Visible · {active.Count} Selected"+
                (hidden>0?$" ({hidden} hidden)":"")+(changes.Count>0?$" · Permanent changes in profile: {changes.Count}":"");
            undo.Enabled=before!=null;
            reset.Enabled=Filtered();
            all.Enabled=none.Enabled=visible.Length>0;
        }
    }
}
