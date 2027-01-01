using MultiTunnelDL.Core;

internal sealed class PlaylistPreviewWindow : Form
{
    readonly ListView rows = new() { View=View.Details, Dock=DockStyle.Fill, FullRowSelect=true, MultiSelect=false,
        AccessibleName=I18n.Get("Broadcasters and playlists", "ebbb21970060"), HideSelection=false, BackColor=DesktopAppearance.Current.Surface,
        ForeColor=DesktopAppearance.Current.Text, ShowItemToolTips=true };
    readonly TextBox origin = MainWindow.Editor("");
    readonly TextBox search = MainWindow.Editor("");
    readonly CheckBox home = new() { Text=I18n.Get("Own Home Network List", "0b08843baa98"), AutoSize=true, Anchor=AnchorStyles.Left };
    readonly Label summary = MainWindow.MakeLabel("",DesktopAppearance.Current.Text);
    readonly Label detail = MainWindow.MakeLabel("",DesktopAppearance.Current.Text);
    string contents;
    PlaylistSummary? preview;

    internal PlaylistPreviewWindow(string initial = "")
    {
        ServicesWindow.Style(this,I18n.Get("View the station list", "53baf2f977a8"),new Size(890,550));
        FormBorderStyle=FormBorderStyle.Sizable;
        MinimumSize=new(555,440);
        MaximizeBox=true;
        contents=initial;
        var layout=new TableLayoutPanel {ColumnCount=1,RowCount=7,Dock=DockStyle.Fill,Padding=new(12)};
        layout.ColumnStyles.Add(new(SizeType.Percent,100));
        for(int r=0;r<7;r++) layout.RowStyles.Add(new(r==4 ? SizeType.Percent : SizeType.AutoSize, r==4 ? 100 : 0));
        rows.Name="playlistRows";
        origin.Name="playlistOrigin";
        home.Name="playlistHome";
        search.Name="playlistSearch";
        var bar=MainWindow.Toolbar();
        bar.WrapContents=true;
        var open=MainWindow.Button(I18n.Get("Open M3U file …", "195421945004"),true);
        var paste=MainWindow.Button(I18n.Get("Insert list", "5ecfedbc3e83"));
        var refresh=MainWindow.Button(I18n.Get("Update Preview", "0af5f3466b4a"));
        open.Name="playlistOpen";
        paste.Name="playlistPaste";
        refresh.Name="playlistRefresh";
        bar.Controls.AddRange([open,paste,home,refresh]);
        origin.AccessibleName=I18n.Get("Original list address for relative entries", "c7717286b87d");
        origin.PlaceholderText=I18n.Get("Optional for relative links · original HTTP or HTTPS list address", "50bb45ccda34");
        origin.MaxLength=4096;
        search.AccessibleName=I18n.Get("Search for a channel", "32ef0a2b5fff");
        search.PlaceholderText=I18n.Get("Search name, language, group or source", "a4f3556e5662");
        rows.Columns.Add("Name",220);
        rows.Columns.Add(I18n.Get("Group", "b4c0226585b5"),130);
        rows.Columns.Add(I18n.Get("Source", "0378894a522e"),185);
        rows.Columns.Add(I18n.Get("Type", "1b024183cb33"),85);
        rows.Columns.Add("Details",165);
        summary.AccessibleName=I18n.Get("Result of list verification", "e313470890b8");
        detail.AccessibleName=I18n.Get("Information on the selected entry", "b8dac089e5fd");
        summary.UseMnemonic=detail.UseMnemonic=false;
        var footer=MainWindow.Toolbar(FlowDirection.RightToLeft);
        var close=MainWindow.Button(I18n.Get("Close", "b808f6e97075"));
        close.Name="playlistClose";
        close.DialogResult=DialogResult.Cancel;
        CancelButton=close;
        footer.Controls.Add(close);
        Control[] items=[bar,origin,summary,search,rows,detail,footer];
        for(int i=0;i<items.Length;i++) layout.Controls.Add(items[i],0,i);
        layout.AutoScroll=true;
        layout.SizeChanged+=(_,_)=>summary.MaximumSize=detail.MaximumSize=new(Math.Max(300,layout.ClientSize.Width-39),0);
        Controls.Add(layout);
        open.Click+=async (_,_)=>
        {
            using var dialog=new OpenFileDialog { Filter="Senderlisten (*.m3u, *.m3u8)|*.m3u;*.m3u8",CheckFileExists=true,RestoreDirectory=true };
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            SetBusy(true);
            try
            {
                string path=dialog.FileName;
                if(!Path.IsPathFullyQualified(path) || path.StartsWith('\\') || new DriveInfo(path[..3]).DriveType!=DriveType.Fixed ||
                    !(Path.GetExtension(path).ToLowerInvariant() is ".m3u" or ".m3u8"))
                    throw new FormatException(I18n.Get("Select a local M3U or M3U8 file.", "86b7022d03e9"));
                var file=new FileInfo(path);
                for(FileSystemInfo? f=file; f!=null; f=f is FileInfo fi ? fi.Directory : ((DirectoryInfo)f).Parent)
                    if (f.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new FormatException(I18n.Get("Select the original file without linking.", "cc3141386696"));
                await using var stream=new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,4096,true);
                byte[] data=new byte[512*1024+1];
                int n=await stream.ReadAtLeastAsync(data,data.Length,throwOnEndOfStream:false);
                if(!IsDisposed) LoadText(Engine.DecodePlaylist(data[..n]));
            }
            catch(FormatException e) { if(!IsDisposed) Fail(e.Message); }
            catch(Exception e) when(e is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
            { if(!IsDisposed) Fail(I18n.Get("The list could not be read. Select a local file with read access.", "95cbb27b5d1d")); }
            finally{ if(!IsDisposed) SetBusy(false); }
        };
        void SetBusy(bool value) => open.Enabled=paste.Enabled=refresh.Enabled=home.Enabled=origin.Enabled=!value;
        paste.Click+=(_,_)=>PasteList();
        refresh.Click+=(_,_)=>Review();
        home.CheckedChanged+=(_,_)=>Review();
        origin.TextChanged+=(_,_)=>{preview=null;Filter();summary.Text=I18n.Get("Update the preview for the changed address.", "b64b344ebfb6");};
        search.TextChanged+=(_,_)=>Filter();
        rows.SelectedIndexChanged+=(_,_)=>ShowInfo();
        Shown+=(_,_)=>Review();
        AcceptButton=refresh;
    }

    protected override bool ProcessCmdKey(ref Message message,Keys keys)
    {
        if (keys==(Keys.Control|Keys.V) && !origin.Focused && !search.Focused && origin.Enabled)
        { PasteList(); return true; }
        return base.ProcessCmdKey(ref message,keys);
    }

    void PasteList()
    {
        try { LoadText(Clipboard.GetText()); }
        catch(System.Runtime.InteropServices.ExternalException) { Fail(I18n.Get("The clipboard is occupied. Please try again.", "81473b2c99c3")); }
    }

    void LoadText(string text)
    {
        contents="";
        home.Checked=false;
        origin.Clear();
        search.Clear();
        if(text.Length>512*1024){Fail(I18n.Get("The list is larger than 512 KiB.", "584990ae7dda"));return;}
        contents=text;
        Review();
    }

    void Fail(string message) {contents="";preview=null;Filter();summary.Text=message;}

    void Review()
    {
        preview=null;
        if(string.IsNullOrWhiteSpace(contents)) { Fail(I18n.Get("Open an M3U or M3U8 file, or paste the list text.", "a64cc2a996af"));return; }
        try
        {
            preview=Engine.PreviewPlaylist(contents,origin.Text,home.Checked);
            summary.Text=$"{preview.Kind}   ·   {preview.Channels.Length} {I18n.Get("Entries ·", "2aaa6db9d835")}   {preview.Blocked} {I18n.Get("blocked offline preview", "2bc8c6727a94")}" +
                (preview.Blocked>0 && !home.Checked ? ("   " + I18n.Get("· Select “Own Home Network List” for your own Tuner list.", "6d50f54bae00")) : "");
        }
        catch(FormatException e){summary.Text=I18n.Display(e.Message);}
        Filter();
    }

    void Filter()
    {
        rows.BeginUpdate();
        try
        {
            rows.Items.Clear();
            foreach(var ch in preview?.Channels ?? [])
            {
                if(!string.Join(" ",ch.Name,ch.Group,ch.Source,ch.Language,ch.Country,ch.Id).Contains(search.Text.Trim(),StringComparison.OrdinalIgnoreCase))continue;
                rows.Items.Add(new ListViewItem(new[]{ch.Name,ch.Group,ch.Source,ch.Protocol,ch.Status}) {Tag=ch,ToolTipText=ch.Name});
            }
            if(rows.Items.Count>0)rows.Items[0].Selected=true;
        }
        finally{rows.EndUpdate();}
        ShowInfo();
    }

    void ShowInfo()
    {
        detail.Text="";
        if(rows.SelectedItems.Count==0 || rows.SelectedItems[0].Tag is not PlaylistChannel ch)return;
        detail.Text=string.Join("   ·   ",new[]{ch.Name,ch.Source,ch.Language,ch.Country,ch.Audio,ch.Id.Length>0?"ID "+ch.Id:"",
            ch.HasLogo?I18n.Get("Logo is available", "69cc0853c9da"):"",ch.HasGuide?I18n.Get("Program guides are available", "6edb6bf42bdf"):"",
            ch.OtherAttributes>0?$"{ch.OtherAttributes} Other attributes":"",ch.Status}.Where(s=>s.Length>0));
    }
}
