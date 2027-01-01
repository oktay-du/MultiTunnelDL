using System.Drawing.Drawing2D;
using MultiTunnelDL.Core;

// Lazily created settings editors keep their unsaved values while users switch categories.
internal sealed partial class SettingsNavigator:UserControl
{
    readonly TreeView tree=new(){Name="settingsTree",AccessibleName="Einstellungskategorien",Dock=DockStyle.Fill,
        BorderStyle=BorderStyle.None,ShowLines=false,ShowPlusMinus=false,FullRowSelect=true,HideSelection=false,
        ItemHeight=34,Indent=16,DrawMode=TreeViewDrawMode.OwnerDrawAll,ShowNodeToolTips=true};
    readonly TextBox search=new(){Name="settingsSearch",AccessibleName=I18n.Get("Filter settings", "db9a86cf4be8"),PlaceholderText=I18n.Get("Search settings", "744537b6f373"),Dock=DockStyle.Top};
    readonly Panel content=new(){AutoScroll=true,Name="settingsContent",Padding=new Padding(6)};
    readonly Panel viewport=new(){Dock=DockStyle.Fill,AutoScroll=true};
    readonly Label heading=new(){Dock=DockStyle.Top,Height=46,Font=new Font("Segoe UI",14,FontStyle.Bold),
        TextAlign=ContentAlignment.MiddleLeft,Padding=new Padding(14,0,0,0),AutoEllipsis=true,UseMnemonic=false};
    readonly Dictionary<string,(string group,Func<Control> factory)> pages=new();
    readonly Dictionary<string,Control> loaded=new();
    readonly Panel side;
    static string Home=>I18n.Get("All settings", "bf2b434a10a1");
    readonly Button overview=MainWindow.Button(Home);
    readonly Dictionary<string,string> keywords=new(){
        [I18n.Get("Downloads", "d5fdc1af021e")]=I18n.Get("Folder Path Directory Store location queue at the same time parallelism hostlimit", "2b89ebae0610"),
        [I18n.Get("Bandwidth", "d5e18c1ec0d2")]=I18n.Get("Limit Speed Download Limit Throttling Filename", "0d7e367bc6d5"),
        [I18n.Get("Allocate bandwidth", "a38223225607")]=I18n.Get("Weight Limits Upload Priority", "b595552dfbea"),
        [I18n.Get("Video tools", "48e7d1d39c10")]="ffmpeg yt-dlp deno Videodownload Streams",
        [I18n.Get("GPU and effects", "9f7c504d5c4a")]=I18n.Get("RTX DLSS Streamline MFG video enhancement", "d64bfaf6d7ae"),
        [I18n.Get("Playback devices", "13804fcf3664")]=I18n.Get("AirPlay Cast Home cinema Media Server", "62506b54646b"),
        [I18n.Get("Devices and shares", "2c6bd717d9e9")]="Nearby LocalSend WebRTC DLNA Bluetooth AirDrop SMB Snapcast Quick Share",
        [I18n.Get("Appearance", "1da7a3b4eea2")]=I18n.Get("Design Matrix Effect Color Theme Layout", "5ba52865d190"),
        [I18n.Get("Accessibility", "4e0b1087084f")]=I18n.Get("Operational aids to reduce text size contrast", "1a1b66fb9f61"),
        [I18n.Get("AI & models", "f359fc1341b8")]=I18n.Get("Model choice Jarvis Hermes GPU Orchestrator AI and data protection", "2b35d382a1e8"),
        [I18n.Get("Interfaces", "9737c3e601d9")]=I18n.Get("CLI MCP API commands", "ea41dd240149"),
        [I18n.Get("Update", "c1c1009d3f37")]=I18n.Get("Updated version", "01785e34c76c"),
        [I18n.Get("Tools", "3f0eefe1fd3c")]="xray core Tools DNS Tunnel",
        [I18n.Get("Browser", "d31de1a5c5c8")]="Cookies"
    };
    string? active;
    readonly List<string> previous=[];
    bool restoring;
    internal event Action? Visited;
    Form? ActiveEditor=>active!=null && loaded.GetValueOrDefault(active) is Form f && editors.ContainsKey(f)?f:null;
    internal bool CanGoBack=>previous.Count>0 || ActiveEditor!=null;
    internal bool Back(){
        if(ActiveEditor is {} editor){editors[editor]();return true;}
        if(previous.Count==0 || !LocalSessionGuard.SettingsAvailable)return false;
        string name=previous[^1];previous.RemoveAt(previous.Count-1);
        restoring=true;
        try{SelectPage(name);}finally{restoring=false;}
        return true;
    }
    bool filtering;
    internal IEnumerable<string> Sections=>pages.Keys;
    internal SettingsNavigator()
    {
        var t=DesktopAppearance.Current;
        Name="settingsNavigator";AccessibleName="Einstellungsbereiche";
        BackColor=t.Canvas; ForeColor=t.Text;
        side=new Panel{Dock=DockStyle.Left,Width=260,Padding=new Padding(8,12,8,8),BackColor=t.Surface};
        tree.BackColor=t.Surface;tree.ForeColor=t.Text;
        search.BackColor=t.Raised;search.ForeColor=t.Text;
        var slot=new Panel{Dock=DockStyle.Top,Height=39};
        slot.Controls.Add(search);
        overview.Name="allSettings";overview.Dock=DockStyle.Top;
        overview.Click+=(_,_)=>SelectPage(Home);
        side.Controls.Add(tree);side.Controls.Add(slot);side.Controls.Add(overview);
        var page=new Panel{Dock=DockStyle.Fill,Padding=new Padding(12,0,0,0)};
        content.BackColor=heading.BackColor=t.Surface;
        heading.ForeColor=t.Text;
        viewport.BackColor=t.Surface;
        // AutoScroll uses a left origin. Keep that coordinate space stable for RTL text.
        if(I18n.IsArabic){viewport.RightToLeft=RightToLeft.No;content.RightToLeft=RightToLeft.No;}
        viewport.Controls.Add(content);
        viewport.ClientSizeChanged+=(_,_)=>FitContent();
        page.Controls.Add(viewport);page.Controls.Add(heading);
        Controls.Add(page);Controls.Add(side);
        tree.DrawNode+=Draw;
        tree.NodeMouseClick+=(_,e)=>{
            if(e.Button!=MouseButtons.Left || e.Node==null)return;
            if(e.Node.Parent==null)Toggle(e.Node);
            else SelectPage(e.Node.Name);
        };
        tree.AfterSelect+=(_,e)=>{if(!filtering && e.Node?.Parent!=null)SelectPage(e.Node.Name);};
        tree.KeyDown+=(_,e)=>{
            if(e.KeyCode==Keys.Enter && tree.SelectedNode is {} n){
                if(n.Parent==null)Toggle(n);else SelectPage(n.Name);
                e.SuppressKeyPress=true;
            }
        };
        tree.BeforeExpand+=(_,e)=>{
            if(!filtering && search.TextLength==0)
                foreach(TreeNode other in tree.Nodes)if(other!=e.Node && other.IsExpanded)other.Collapse();
        };
        search.TextChanged+=(_,_)=>Rebuild();
        search.KeyDown+=(_,e)=>{
            if(e.KeyCode==Keys.Escape){search.Clear();e.SuppressKeyPress=true;}
            if(e.KeyCode==Keys.Enter && tree.Nodes.Count>0 && tree.Nodes[0].FirstNode is {} first){
                SelectPage(first.Name);tree.Focus();e.SuppressKeyPress=true;
            }
        };
        tree.ItemHeight=DesktopAppearance.Current.TouchTargets?44:36;
        Resize+=(_,_)=>side.Width=Math.Clamp(ClientSize.Width/4,198,278);
    }
    bool fitting;
    void FitContent(){
        if(fitting || viewport.IsDisposed || viewport.ClientSize.Width<1)return;
        fitting=true;
        try{
            bool compact=active!=Home && active!=null;
            // Reserve room for the other axis when a scrollbar is required.
            int w=compact?LogicalToDeviceUnits(904):0,h=compact?LogicalToDeviceUnits(635):0;
            int width=viewport.ClientSize.Width+(viewport.VerticalScroll.Visible?SystemInformation.VerticalScrollBarWidth:0);
            int height=viewport.ClientSize.Height+(viewport.HorizontalScroll.Visible?SystemInformation.HorizontalScrollBarHeight:0);
            if(width<w)height-=SystemInformation.HorizontalScrollBarHeight;
            if(height<h){
                width-=SystemInformation.VerticalScrollBarWidth;
                if(width<w && !viewport.HorizontalScroll.Visible)height-=SystemInformation.HorizontalScrollBarHeight;
            }
            content.Size=new Size(Math.Max(w,width),Math.Max(h,height));
        }finally{fitting=false;}
    }
    void Toggle(TreeNode group){
        group.Toggle();
        if(group.IsExpanded){
            group.LastNode?.EnsureVisible();
            group.EnsureVisible();
        }
        tree.Invalidate();
    }
    // Build from the same registry as the tree. No editor is constructed until a link is opened.
    Control DirectoryView(){
        var t=DesktopAppearance.Current;
        var list=new Panel{Name="settingsDirectory",Margin=Padding.Empty};
        var groups=pages.GroupBy(pair=>pair.Value.group).ToList();
        var intro=MainWindow.MakeLabel($"{pages.Count} {I18n.Get("pages in", "b05d2fc45610")} {groups.Count} {I18n.Get("categories", "b9a21fe390bc")}",t.Muted);
        list.Controls.Add(intro);
        var shortcuts=new List<Button>();
        foreach(string name in new[]{I18n.Get("Downloads", "d5fdc1af021e"),I18n.Get("Bandwidth", "d5e18c1ec0d2"),"Torrent",I18n.Get("Host VPN", "10a1fafe829c"),I18n.Get("Accounts", "ce35e3a4074c"),I18n.Get("GPU and effects", "9f7c504d5c4a"),I18n.Get("Update", "c1c1009d3f37")}){
            if(!pages.ContainsKey(name))continue;
            var jump=MainWindow.Button(name);
            jump.Click+=(_,_)=>SelectPage(name);
            shortcuts.Add(jump);list.Controls.Add(jump);
        }
        var cards=new List<Panel>();
        foreach(var group in groups){
            var card=new Panel{BackColor=t.Raised,AccessibleName=group.Key};
            var title=MainWindow.Button(group.Key);
            title.Name="group"+cards.Count;title.AutoSize=false;title.TextAlign=ContentAlignment.MiddleLeft;
            title.AccessibleDescription=I18n.Get("Show every page in this category", "4cbe7b9f4179");
            title.Click+=(_,_)=>SelectPage(group.First().Key);
            card.Controls.Add(title);
            foreach(string key in group.Select(x=>x.Key)){
                var link=new Label{AutoSize=true,UseMnemonic=false,Text=key,ForeColor=t.Muted,
                    AccessibleRole=AccessibleRole.Link,Cursor=Cursors.Hand};
                link.MouseEnter+=(_,_)=>link.ForeColor=DesktopAppearance.Current.Accent;
                link.MouseLeave+=(_,_)=>link.ForeColor=DesktopAppearance.Current.Muted;
                link.Click+=(_,_)=>SelectPage(key);
                card.Controls.Add(link);
            }
            cards.Add(card);list.Controls.Add(card);
        }
        // Measure each link once per layout. Deeply nested self-sizing tables are
        // prohibitively expensive under Wine, especially on initial display.
        bool arranging=false;
        void Arrange(){
            if(arranging || list.IsDisposed || list.Width<90)return;
            arranging=true;
            list.SuspendLayout();
            try{
                int gap=LogicalToDeviceUnits(9);
                int width=list.ClientSize.Width-gap*2;
                int cols=Math.Clamp(width/LogicalToDeviceUnits(267),1,3);
                int cell=(width+gap)/cols-gap;
                intro.Location=new Point(gap,0);
                int y=intro.Bottom+gap,x=gap,bottom=y;
                foreach(var jump in shortcuts){
                    if(x>gap && x+jump.Width>width+gap){x=gap;y=bottom+gap;}
                    jump.Location=new Point(x,y);x=jump.Right+gap;bottom=Math.Max(bottom,jump.Bottom);
                }
                for(int row=0;row<cards.Count;row+=cols){
                    y=bottom+gap;
                    var line=cards.Skip(row).Take(cols).ToArray();
                    foreach(var card in line){
                        var title=card.Controls[0];
                        title.SetBounds(gap,gap,cell-2*gap,Math.Max(title.Font.Height+12,LogicalToDeviceUnits(t.TouchTargets?44:30)));
                        int left=gap,top=title.Bottom+gap,last=top;
                        foreach(Control link in card.Controls.Cast<Control>().Skip(1)){
                            link.MaximumSize=new Size(cell-2*gap,0);
                            if(left>gap && left+link.Width>cell-gap){left=gap;top=last+3;}
                            link.Location=new Point(left,top);left=link.Right+gap+4;last=Math.Max(last,link.Bottom);
                        }
                        bottom=Math.Max(bottom,y+last+gap);
                    }
                    for(int i=0;i<line.Length;i++)line[i].SetBounds(gap+i*(cell+gap),y,cell,bottom-y);
                }
                list.Height=bottom+gap;
            }finally{list.ResumeLayout(false);arranging=false;}
        }
        list.ClientSizeChanged+=(_,_)=>Arrange();
        list.FontChanged+=(_,_)=>Arrange();
        list.VisibleChanged+=(_,_)=>{if(list.Visible)Arrange();};
        return list;
    }
    void Draw(object? sender,DrawTreeNodeEventArgs e)
    {
        if(e.Node is not {} n)return;
        var t=DesktopAppearance.Current;
        bool selected=n.Parent!=null && n.Name==active;
        var rect=new Rectangle(0,e.Bounds.Y,tree.ClientSize.Width,e.Bounds.Height);
        using var brush=new SolidBrush(selected?t.Selected:t.Surface);
        e.Graphics.FillRectangle(brush,rect);
        Color color=selected?t.Accent:n.Parent==null?t.Text:t.Muted;
        if(n.Parent==null){
            using var pen=new Pen(t.Accent,1.8f){StartCap=LineCap.Round,EndCap=LineCap.Round};
            int y=rect.Top+rect.Height/2;
            e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
            e.Graphics.DrawLines(pen,n.IsExpanded?new Point[]{new(9,y-2),new(14,y+3),new(19,y-2)}:
                new Point[]{new(12,y-5),new(17,y),new(12,y+5)});
        }else if(selected){
            using var bar=new SolidBrush(color);
            e.Graphics.FillRectangle(bar,0,rect.Y+5,3,rect.Height-10);
        }
        var left=n.Parent==null?27:37;
        TextRenderer.DrawText(e.Graphics,n.Text,tree.Font,new Rectangle(left,rect.Y,Math.Max(1,rect.Width-left-4),rect.Height),
            color,TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
        if(tree.Focused && tree.SelectedNode==n)ControlPaint.DrawFocusRectangle(e.Graphics,Rectangle.Inflate(rect,-1,-1),color,t.Surface);
    }
    internal void Add(string group,string name,Func<Control> factory)=>pages.Add(name,(group,factory));
    internal void Rebuild()
    {
        filtering=true;
        tree.BeginUpdate();
        try{
            var query=search.Text.Trim();
            var terms=query.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            tree.Nodes.Clear();
            foreach(var (name,page) in pages){
                string full=page.group+" "+name+" "+keywords.GetValueOrDefault(name);
                if(!terms.All(term=>full.Contains(term,StringComparison.CurrentCultureIgnoreCase)))continue;
                var group=tree.Nodes[page.group]??tree.Nodes.Add(page.group,page.group);
                var leaf=group.Nodes.Add(name,name);
                leaf.ToolTipText=name;
                if(query.Length>0 || active==name)group.Expand();
                if(active==name)tree.SelectedNode=leaf;
            }
            if(tree.Nodes.Count==0)tree.Nodes.Add(I18n.Get("No hits", "6df7e9f71b5f"));
            overview.Text=Home+"  ("+pages.Count+")";
        }finally{tree.EndUpdate();filtering=false;}
    }
    internal void SelectPage(string name)
    {
        if(!LocalSessionGuard.SettingsAvailable)return;
        (string group,Func<Control> factory) page;
        if(name==Home){
            page=(I18n.Get("Basics", "8f27347e109a"),DirectoryView);
            search.Clear();tree.CollapseAll();tree.SelectedNode=null;
            if(tree.Nodes.Count>0)tree.TopNode=tree.Nodes[0];
        }else{
            if(!pages.TryGetValue(name,out page))return;
            if(tree.Nodes[page.group]?.Nodes[name]==null)search.Clear();
            var node=tree.Nodes[page.group]?.Nodes[name];
            if(node==null)return;
            node.Parent?.Expand();
            if(tree.SelectedNode!=node){filtering=true;tree.SelectedNode=node;filtering=false;}
            node.EnsureVisible();
        }
        if(active==name && loaded.TryGetValue(name,out var present) && !present.IsDisposed)return;
        content.SuspendLayout();
        try
        {
            if(active!=null && loaded.TryGetValue(active,out var old) && !old.IsDisposed)old.Visible=false;
            if(!content.AutoScrollPosition.IsEmpty)content.AutoScrollPosition=Point.Empty;
            if(!restoring && active!=null && active!=name){
                previous.Add(active);if(previous.Count>64)previous.RemoveAt(0);
            }
            if(!viewport.AutoScrollPosition.IsEmpty)viewport.AutoScrollPosition=Point.Empty;
            active=name;FitContent();heading.Text=page.group==I18n.Get("Basics", "8f27347e109a")?name:page.group+"   /   "+name;
            if(ActiveEditor is {} editor)heading.Text=name+"   /   "+editor.Text.Replace("MultiTunnelDL · ","");
            Visited?.Invoke();
            if(!loaded.TryGetValue(name,out var view) || view.IsDisposed){
                view=page.factory();
                if(view is Form form){
                    var minimum=form.MinimumSize;
                    form.TopLevel=false;form.FormBorderStyle=FormBorderStyle.None;
                    form.MinimumSize=Size.Empty;form.ShowInTaskbar=false;
                    form.FormClosed+=(_,_)=>{if(!Disposing && !IsDisposed && active==name && IsHandleCreated)
                        BeginInvoke(()=>{if(!IsDisposed && active==name){if(!Back())SelectPage(Home);}});};
                    if(form.CancelButton is Button cancel)cancel.Click+=(_,_)=>{
                        if(!form.IsDisposed && !form.TopLevel)form.Close();
                    };
                    if(minimum.Width>0 || minimum.Height>0)form.MinimumSize=minimum;
                    view.Dock=DockStyle.Fill;
                }else view.Dock=name==Home || view is FlowLayoutPanel or TableLayoutPanel?DockStyle.Top:DockStyle.Fill;
                loaded[name]=view;
                view.Visible=false;
                content.Controls.Add(view);
                WorkspaceStyle.Apply(view);
            }
            view.BringToFront();view.Visible=true;
        }
        catch(Exception error) when(error is not OutOfMemoryException)
        {
            System.Diagnostics.Debug.WriteLine(error);
            if(loaded.Remove(name,out var broken))broken.Dispose();
            var message=MainWindow.MakeLabel(I18n.Get("This page is not available in this environment. Back to \"All Settings\" and try again.", "6d02636a3ba2"),DesktopAppearance.Current.Muted);
            message.MaximumSize=new Size(650,0);message.Location=new Point(14,12);
            loaded[name]=message;content.Controls.Add(message);
            message.VisibleChanged+=(_,_)=>{if(!message.Visible && active!=name && !message.IsDisposed)message.Dispose();};
        }
        finally{
            content.ResumeLayout(true);
            tree.Invalidate();
            MatrixChrome.ScheduleBars(viewport);
            MatrixChrome.ScheduleBars(content);
        }
    }
}
internal static class WorkspaceStyle
{
    internal static IEnumerable<System.Globalization.RegionInfo> Regions(System.Globalization.CultureInfo culture)
    {
        if(culture.Name.Length==0)yield break;
        System.Globalization.RegionInfo region;
        try{region=new(culture.Name);}catch(ArgumentException){yield break;}
        yield return region;
    }
    internal static void Header(object? sender,DrawListViewColumnHeaderEventArgs e)
    {
        var t=DesktopAppearance.Current;
        using var bg=new SolidBrush(t.Raised);
        e.Graphics.FillRectangle(bg,e.Bounds);
        if(sender is not ListView owner)return;
        var text=e.Header?.Text??"";
        var area=Rectangle.Inflate(e.Bounds,-6,0);
        if(text.EndsWith('▾')){
            text=text.TrimEnd('▾',' ');
            DesktopIcons.Draw(e.Graphics,"down",new Rectangle(area.Right-14,area.Y,14,area.Height),t.Muted);
            area.Width-=16;
        }
        if(area.Width>0)TextRenderer.DrawText(e.Graphics,text,owner.Font,area,t.Muted,
            TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix|TextFormatFlags.EndEllipsis);
    }
    private static void DrawTab(object? sender,DrawItemEventArgs e)
    {
        if(sender is not TabControl tabs || e.Index<0 || e.Index>=tabs.TabCount)return;
        var t=DesktopAppearance.Current;
        bool active=tabs.SelectedIndex==e.Index;
        using var brush=new SolidBrush(active?t.Selected:t.Surface);
        e.Graphics.FillRectangle(brush,e.Bounds);
        TextRenderer.DrawText(e.Graphics,tabs.TabPages[e.Index].Text,e.Font,e.Bounds,active?t.Accent:t.Text,
            TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
        if(active && tabs.Focused)e.DrawFocusRectangle();
    }
    private static void DrawOption(object? sender,DrawItemEventArgs e)
    {
        if(sender is not ListControl box)return;
        var t=DesktopAppearance.Current;
        bool active=(e.State&DrawItemState.Selected)!=0;
        using var brush=new SolidBrush(active?t.Selected:t.Raised);
        e.Graphics.FillRectangle(brush,e.Bounds);
        string? text=box switch{
            ComboBox combo when e.Index>=0 && e.Index<combo.Items.Count=>combo.GetItemText(combo.Items[e.Index]),
            ListBox list when e.Index>=0 && e.Index<list.Items.Count=>list.GetItemText(list.Items[e.Index]),
            _=>box.Text
        };
        TextRenderer.DrawText(e.Graphics,text,box.Font,Rectangle.Inflate(e.Bounds,-3,0),active?t.Accent:box.Enabled?t.Text:t.Muted,
            TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
        if((e.State&DrawItemState.Focus)!=0)e.DrawFocusRectangle();
    }
    internal static void Apply(Control view)
    {
        var theme=DesktopAppearance.Current;
        void Paint(Control c){
            if(c is TextBoxBase or ComboBox or NumericUpDown or ListBox or ListView or TreeView){
                c.BackColor=theme.Raised;c.ForeColor=theme.Text;
                if(c is ListView {View:View.Details,OwnerDraw:false} table){
                    table.OwnerDraw=true;table.DrawColumnHeader+=Header;
                    table.DrawItem+=(_,e)=>e.DrawDefault=true;
                    table.DrawSubItem+=(_,e)=>e.DrawDefault=true;
                }
                if(c is ListBox {DrawMode:DrawMode.Normal} list && c is not CheckedListBox && !list.MultiColumn){
                    list.DrawItem+=DrawOption;
                    list.DrawMode=DrawMode.OwnerDrawFixed;
                    list.ItemHeight=Math.Max(list.ItemHeight,list.Font.Height+3);
                }
                if(c is ComboBox combo){
                    combo.FlatStyle=FlatStyle.Flat;
                    if(combo.DrawMode==DrawMode.Normal && combo.DropDownStyle!=ComboBoxStyle.Simple){
                        combo.DrawItem+=DrawOption;
                        combo.DrawMode=DrawMode.OwnerDrawFixed;
                        combo.ItemHeight=Math.Max(combo.ItemHeight,combo.Font.Height+3);
                    }
                }
                if(c is TextBoxBase box)box.BorderStyle=BorderStyle.FixedSingle;
            }
            else if(c is TabControl {DrawMode:TabDrawMode.Normal} tabs){
                tabs.DrawItem+=DrawTab;tabs.DrawMode=TabDrawMode.OwnerDrawFixed;
                tabs.Padding=new Point(10,5);
            }
            else if(c is TabPage tab){
                tab.UseVisualStyleBackColor=false;tab.BackColor=theme.Surface;tab.ForeColor=theme.Text;
            }
            else if(c is DateTimePicker date){
                date.CalendarMonthBackground=theme.Surface;date.CalendarForeColor=theme.Text;
                date.CalendarTitleBackColor=theme.Selected;date.CalendarTitleForeColor=theme.Accent;
            }
            else if(c is ToolStrip strip){
                strip.BackColor=theme.Surface;strip.ForeColor=theme.Text;
                strip.Renderer=new AppearanceMenuRenderer();
            }
            else if(c is Button b && b is not AccentButton && b.FlatStyle!=FlatStyle.System){
                b.FlatStyle=FlatStyle.Flat;b.FlatAppearance.BorderColor=theme.Border;
                b.BackColor=theme.Raised;b.ForeColor=theme.Text;
            }
            else if(c is Label or CheckBox or RadioButton or GroupBox){
                if(c.ForeColor==SystemColors.ControlText || c.ForeColor==SystemColors.WindowText ||
                   c.ForeColor==Color.FromArgb(235,242,246))c.ForeColor=theme.Text;
                if(c.ForeColor==Color.Silver)c.ForeColor=theme.Muted;
            }
            else if(c is Form || c is Panel && c.BackColor==SystemColors.Control){
                c.BackColor=theme.Surface;c.ForeColor=theme.Text;
            }
            if(c is not (ListView or ComboBox or NumericUpDown or TextBoxBase))
                foreach(Control child in c.Controls)Paint(child);
        }
        Paint(view);
    }
}
