using MultiTunnelDL.Core;

internal sealed class TorrentFilesWindow : Form
{
    public int[] Selected { get; private set; } = [];

    public TorrentFilesWindow(TorrentFileList files, int[] selected)
    {
        ServicesWindow.Style(this,I18n.Get("Select torrent files", "414bb2bc65bc"),new Size(840,570));
        FormBorderStyle=FormBorderStyle.Sizable;
        MinimumSize=new Size(430,340);
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new(12),ColumnCount=1,RowCount=5};
        for(int i=0;i<5;i++)layout.RowStyles.Add(new RowStyle(i==2?SizeType.Percent:SizeType.AutoSize,100));
        Controls.Add(layout);
        var filters=MainWindow.Toolbar();
        filters.WrapContents=true;
        var find=MainWindow.Editor("");
        find.Dock=DockStyle.None;
        find.PlaceholderText=I18n.Get("Path or file extension", "0cc99af0256f");
        find.Width=215;
        DesktopAccess.Identify(find,"filesFind",I18n.Get("Filter torrent files by path or ending", "71feba1e346e"));
        find.AccessibleDescription=I18n.Get("Enter the list. Esc deletes the filter. Hidden hooks remain.", "57975fe1f521");
        var reset=SelectionAccess.Button("filesReset",I18n.Get("Delete the filter", "476df3c7bb5a"),I18n.Get("Shows all files with unchanged selection.", "895fbb1e87a9"));
        var all=SelectionAccess.Button("filesSelect",I18n.Get("Selecting Visible", "cb2a0c715d36"),I18n.Get("Sets the ticks on all visible files.", "9c2e4cd7873d"));
        var none=SelectionAccess.Button("filesClear",I18n.Get("Select the visible", "158c190f4407"),I18n.Get("Removes the hooks on all visible files.", "df69f3ba7ada"));
        var hidden=SelectionAccess.Button("filesClearHidden",I18n.Get("The hidden ones are dismissed", "fdc24c02e322"),I18n.Get("Removes only the ticks of hidden files.", "2a51921850c8"));
        var undo=SelectionAccess.Button("filesUndo",I18n.Get("Selection reversed", "75e2a44042ee"),I18n.Get("Recovers all the hooks before the last change.", "405d31d29cc4"));
        filters.Controls.AddRange([find,reset,all,none,hidden,undo]);
        layout.Controls.Add(filters,0,0);
        var summary=MainWindow.MakeLabel("",DesktopAppearance.Current.Muted);
        DesktopAccess.Status(summary,"filesCount",I18n.Get("File selection and download size", "0e04a04790ac"),announceSelection:true);
        layout.Controls.Add(summary,0,1);
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,CheckBoxes=true,
            HideSelection=false,MultiSelect=false,ShowItemToolTips=true,HeaderStyle=ColumnHeaderStyle.Nonclickable};
        list.Columns.Add(I18n.Get("Path", "be2fbefc5c27"),470);
        list.Columns.Add(I18n.Get("Size", "aedc3f80989a"),110,HorizontalAlignment.Right);
        DesktopAccess.Identify(list,"filesList",I18n.Get("Files in the torrent", "9e81fc054841"));
        list.AccessibleDescription=I18n.Get("Arrows change the line, spacebar changes the tick, and the full path is under the list.", "1a5545a44b45");
        layout.Controls.Add(list,0,2);
        var path=MainWindow.Editor("",true);
        path.ReadOnly=true;
        path.Height=58;
        path.Dock=DockStyle.Top;
        DesktopAccess.Identify(path,"filesPath",I18n.Get("Full path of the marked file in the torrent", "dc05661d32d8"));
        layout.Controls.Add(path,0,3);
        list.SelectedIndexChanged+=(_,_)=>{
            var row=list.SelectedItems.Count==1?list.SelectedItems[0]:null;
            path.Text=row?.Text??"";
            path.AccessibleName=row?.Tag is TorrentFileOption selectedFile?
                $"{I18n.Get("Full path of the marked file in torrent. size", "cb71589320c7")} {selectedFile.Length:N0} Byte.":
                I18n.Get("Full path of the marked file in the torrent", "dc05661d32d8");
        };
        list.Resize+=(_,_)=>{
            list.Columns[1].Width=Math.Max(94,TextRenderer.MeasureText("9999,99 MiB",list.Font).Width+16);
            list.Columns[0].Width=Math.Max(140,list.ClientSize.Width-list.Columns[1].Width-6);
        };

        var buttons=MainWindow.Toolbar();
        buttons.WrapContents=true;
        var save=MainWindow.Button(I18n.Get("Apply", "936378b371b9"),true);
        DesktopAccess.Identify(save,"filesApply",I18n.Get("Take over the file selection", "ff3ecd7dcb88"));
        save.AccessibleDescription=I18n.Get("Take over all ticked files, including hidden files.", "3aee57e4972e");
        var cancel=MainWindow.Button(I18n.Get("Cancel", "f7ff1178af20"));
        cancel.Name="filesCancel";
        cancel.DialogResult=DialogResult.Cancel;
        CancelButton=cancel;
        buttons.Controls.AddRange([save,cancel]);
        layout.Controls.Add(buttons,0,4);

        // The native list only knows about visible rows. Its index is never a torrent file ID.
        HashSet<int> chosen=files.Files.Select(f=>f.Index).Intersect(selected).ToHashSet();
        HashSet<int>? previous=null;
        bool updating=false;
        TorrentFileOption[] visible=[];
        list.ItemChecked+=(_,args)=>{
            if(updating || args.Item.Tag is not TorrentFileOption entry || args.Item.Checked==chosen.Contains(entry.Index))return;
            previous=[..chosen];
            if(args.Item.Checked)chosen.Add(entry.Index);else chosen.Remove(entry.Index);
            Summarize();
        };
        all.Click+=(_,_)=>SelectVisible(true);
        none.Click+=(_,_)=>SelectVisible(false);
        hidden.Click+=(_,_)=>SetSelection(chosen.Intersect(visible.Select(f=>f.Index)).ToHashSet());
        undo.Click+=(_,_)=>Undo();
        save.Click+=(_,_)=>{
            Selected=files.Files.Where(f=>chosen.Contains(f.Index)).Select(f=>f.Index).ToArray();
            if(Selected.Length>0)DialogResult=DialogResult.OK;
        };
        find.TextChanged+=(_,_)=>Rebuild();
        reset.Click+=(_,_)=>{find.Clear();find.Focus();};
        SelectionAccess.Bind(this,"files",find,list,backward=>KeyboardCommands.Cycle(list,backward),
            SelectVisible,()=>{if(list.FocusedItem is { } row)row.Checked=!row.Checked;},find.Clear,()=>find.TextLength!=0,Undo);
        DesktopAccess.Reflow(this,layout,list,6,filters,list,path,buttons);
        Shown+=(_,_)=>{Rebuild();list.Focus();};

        void Rebuild()
        {
            int? index=(list.FocusedItem?.Tag as TorrentFileOption)?.Index;
            string query=find.Text.Trim().Replace('\\','/');
            visible=files.Files.Where(f=>query.Length==0 || f.Path.Replace('\\','/').Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();
            updating=true;
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                path.Clear();
                list.Items.AddRange(visible.Select(file=>new ListViewItem([file.Path,DownloadIntakeWindow.FormatSize(file.Length)])
                    {Checked=chosen.Contains(file.Index),Tag=file,ToolTipText=file.Path}).ToArray());
            }
            finally{list.EndUpdate();updating=false;}
            if(visible.Length>0)
            {
                var row=list.Items[Math.Max(0,Array.FindIndex(visible,f=>f.Index==index))];
                row.Selected=true;
                row.Focused=true;
                row.EnsureVisible();
                path.Text=row.Text;
            }
            Summarize();
        }

        void SelectVisible(bool include)
        {
            var ids=visible.Select(f=>f.Index);
            SetSelection((include?chosen.Union(ids):chosen.Except(ids)).ToHashSet());
        }
        void Undo()
        {
            if(previous==null)return;
            SetSelection(previous,true);
            list.Focus();
        }
        void SetSelection(HashSet<int> next,bool restoring=false)
        {
            if(chosen.SetEquals(next))return;
            previous=restoring?null:chosen;
            chosen=next;
            updating=true;
            list.BeginUpdate();
            try
            {
                foreach(ListViewItem item in list.Items)item.Checked=chosen.Contains(((TorrentFileOption)item.Tag!).Index);
            }
            finally{list.EndUpdate();updating=false;}
            Summarize();
        }
        void Summarize()
        {
            int skipped=chosen.Count-visible.Count(f=>chosen.Contains(f.Index));
            long bytes=files.Files.Where(f=>chosen.Contains(f.Index)).Sum(f=>f.Length);
            summary.Text=$"{visible.Length} von {files.Files.Length} {I18n.Get("Visible ·", "aab88028b593")} {chosen.Count} {I18n.Get("Selected", "a5534a65429f")}"+
                (skipped>0?$" ({skipped} hidden)":"")+" · "+DownloadIntakeWindow.FormatSize(bytes);
            save.Enabled=chosen.Count!=0;
            undo.Enabled=previous!=null;
            if(skipped==0 && hidden.Focused && undo.CanFocus)undo.Focus();
            hidden.Enabled=skipped>0;
            reset.Enabled=find.TextLength>0;
            all.Enabled=none.Enabled=visible.Length>0;
        }
    }
}
