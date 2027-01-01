// Local navigation for long, potentially private diagnostic text. No history,
// UIA status or reading dialog contains the query, the selected text or a path.
internal sealed class DetailSearch : FlowLayoutPanel
{
    private readonly TextBox query=new(){Width=185,PlaceholderText=I18n.Get("Search in the text", "5e0d47b4ea54"),MaxLength=256,TabIndex=0};
    private readonly Button back=new(){Text=I18n.Get("Back", "548611ce58f7"),AutoSize=true,TabIndex=1};
    private readonly Button next=new(){Text=I18n.Get("Next", "1e14bdf34c3b"),AutoSize=true,TabIndex=2};
    private readonly Label status=new(){AutoSize=true,UseMnemonic=false,Padding=new Padding(4,6,0,0)};
    private readonly TextBox content;
    private int offset=-1;

    internal DetailSearch(Form window,TextBox target,string prefix,Action refresh)
    {
        Dock=DockStyle.Fill;
        AutoSize=true;
        TabIndex=0;
        content=target;
        target.HideSelection=false;
        DesktopAccess.Identify(query,prefix+"Find",I18n.Get("Search in the text", "5e0d47b4ea54"));
        query.AccessibleDescription=I18n.Get("Enter or F3 for the next hit, switch and F3 for the previous hit.", "1870701b8e83");
        DesktopAccess.Identify(back,prefix+"Previous",I18n.Get("Previous hit", "7caa22a24df2"));
        DesktopAccess.Identify(next,prefix+"Next",I18n.Get("Next results", "b3971962d15b"));
        // Search result announcements are independent of the download status.
        DesktopAccess.Identify(status,prefix+"Hits",I18n.Get("Search result", "b93437fef5e3"));
        status.AccessibleRole=AccessibleRole.StatusBar;
        status.LiveSetting=System.Windows.Forms.Automation.AutomationLiveSetting.Polite;
        Controls.AddRange([query,back,next,status]);
        query.TextChanged+=(_,_)=>{if(offset>=0)content.Select(0,0);offset=-1;Find(false);};
        target.TextChanged+=(_,_)=>{offset=-1;Find(false);};
        next.Click+=(_,_)=>Find(false);
        back.Click+=(_,_)=>Find(true);
        query.PreviewKeyDown+=(_,e)=>{
            if((e.KeyData==Keys.Escape && query.TextLength>0) || e.KeyData==Keys.Enter || e.KeyData==(Keys.Shift|Keys.Enter))
                e.IsInputKey=true;
        };
        window.KeyPreview=true;
        window.KeyDown+=(_,e)=>{
            if(e.Handled)return;
            string? action=KeyboardCommands.Resolve("details",e.KeyData);
            if(action=="help")KeyboardCommands.Help(window,"details");
            else if(action=="refresh")refresh();
            else if(action=="filter"){query.Focus();query.SelectAll();}
            else if(action is "next-match" or "previous-match" || (query.Focused && e.KeyCode==Keys.Enter && !e.Control && !e.Alt))
                Find(e.Shift);
            else if(e.KeyData==Keys.Escape && query.Focused && query.TextLength!=0){query.Clear();target.Focus();}
            else return;
            e.SuppressKeyPress=true;
        };
        Find(false);
    }

    private void Find(bool previous)
    {
        string input=query.Text;
        var found=new List<int>();
        if(!string.IsNullOrWhiteSpace(input)){
            string source=content.Text;
            for(int at=0;at<=source.Length-input.Length;){
                int index=source.IndexOf(input,at,StringComparison.OrdinalIgnoreCase);
                if(index<0)break;
                found.Add(index);
                at=index+input.Length;
            }
        }
        back.Enabled=next.Enabled=found.Count!=0;
        if(found.Count==0){
            if(offset>=0 || input.Length>0)content.Select(0,0);
            offset=-1;
            status.Text=string.IsNullOrWhiteSpace(input)?I18n.Get("Ctrl+F · F3", "107a31a010dd"):I18n.Get("No hit", "d5de4c722845");
        }else{
            offset=offset<0?(previous?found.Count-1:0):(offset+(previous?-1:1)+found.Count)%found.Count;
            content.Select(found[offset],input.Length);
            content.ScrollToCaret();
            status.Text=$"{I18n.Get("Results", "35e122b84ca2")} {offset+1} von {found.Count}";
        }
        status.AccessibleName=(I18n.Get("Search ·", "eadb4def2b7b") + " ")+status.Text;
        if(status.IsHandleCreated && status.Visible)status.AccessibilityObject.RaiseLiveRegionChanged();
    }
    internal bool HasQuery=>!string.IsNullOrWhiteSpace(query.Text);
}
