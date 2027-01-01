using MultiTunnelDL.Core;

internal sealed partial class MediaPlayerWindow
{
    private bool loadingChapters;
    private static string ChapterTime(int ms)=>FormattableString.Invariant($"{ms/3600000:00}:{ms/60000%60:00}:{ms/1000%60:00}.{ms%1000:000}");
    private void ChapterJump(string id,int ms,int? duration)
    {
        if(id!=trackId || LocalSessionGuard.Covered)throw new FormatException(I18n.Get("The selected title is no longer open.", "6348fea56f5e"));
        if(output==null || output is TheaterPlayer {Ready:false})
            length=Math.Max(length,Math.Max(ms+1,duration??0));
        Jump(ms);
        remember=true;
    }
    private string? AskBookmarkName(Form owner,string initial)
    {
        using var dialog=new Form();
        ServicesWindow.Style(dialog,I18n.Get("Bookmarks", "d8e6102b81ef"),new Size(520,155));
        var grid=ServicesWindow.Grid(dialog,2);
        var name=new TextBox{Text=initial,MaxLength=120,Dock=DockStyle.Fill,AccessibleName=I18n.Get("Bookmark name", "41cec665a04e")};
        ServicesWindow.Row(grid,"Name",name,0);
        var save=MainWindow.Button(I18n.Get("Save", "f6b2ff39f540"),true);save.DialogResult=DialogResult.OK;
        ServicesWindow.Actions(dialog,grid,save,1);
        dialog.Shown+=(_,_)=>{name.Focus();name.SelectAll();};
        return dialog.ShowDialog(owner)==DialogResult.OK?name.Text:null;
    }
    private void QuickBookmark()
    {
        try
        {
            if(!selected || LocalSessionGuard.Covered)return;
            string id=trackId;
            int at=position;
            var view=engine.MediaBookmarks(id);
            string? name=AskBookmarkName(this,(I18n.Get("Bookmarks", "d8e6102b81ef") + " ")+ChapterTime(at));
            if(name==null || id!=trackId)return;
            engine.SaveMediaBookmark(new(id,Name:name,PositionMs:at,Revision:view.Revision,Confirm:true));
            status.Text=I18n.Get("Bookmarks are stored.", "2f5093d39e51");
        }
        catch(Exception error) when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
    }
    private async void ShowChapterDialog()
    {
        if(loadingChapters || !selected || LocalSessionGuard.Covered)return;
        loadingChapters=true;
        string id=trackId;
        using var cancellation=new CancellationTokenSource();
        void Closed(object? sender,FormClosedEventArgs args)=>cancellation.Cancel();
        FormClosed+=Closed;
        try
        {
            status.Text=I18n.Get("Local chapters and bookmarks are read …", "425e88399ab5");
            var info=await engine.InspectMediaChapters(id,cancellation.Token);
            if(IsDisposed || LocalSessionGuard.Covered || id!=trackId)return;
            var bookmarks=engine.MediaBookmarks(id);
            using var dialog=new Form();
            ServicesWindow.Style(dialog,(I18n.Get("Chapter and bookmarks ·", "e662a3721307") + " ")+(info.Title??info.Name),new Size(760,510));
            dialog.FormBorderStyle=FormBorderStyle.Sizable;
            var tabs=new TabControl{Dock=DockStyle.Fill,AccessibleName=I18n.Get("Chapter and bookmarks", "483321d1246e")};
            var chapterPage=new TabPage(I18n.Get("Chapter 1", "401dc8c6eb60"));var markPage=new TabPage(I18n.Get("Bookmarks", "d8e6102b81ef"));
            ListView List(string name)
            {
                var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,
                    HideSelection=false,AccessibleName=name};
                list.Columns.Add(I18n.Get("Time", "74f24931f4dc"),115);list.Columns.Add("Name",440);list.Columns.Add(I18n.Get("End", "2ddcd606c872"),115);
                return list;
            }
            var chapterList=List("Medienkapitel");
            foreach(var chapter in info.Chapters)
                chapterList.Items.Add(new ListViewItem(new[]{ChapterTime(chapter.StartMs),chapter.Title,
                    chapter.EndMs is {} end?ChapterTime(end):"–"}){Tag=chapter});
            chapterPage.Controls.Add(chapterList);
            var markList=List(I18n.Get("Bookmarks stored", "3896e6f88a87"));
            markPage.Controls.Add(markList);
            tabs.TabPages.AddRange([chapterPage,markPage]);
            var actions=new FlowLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,WrapContents=true,Padding=new Padding(6)};
            var note=new Label{Dock=DockStyle.Top,Height=44,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("Media information", "b17f280bd860")};
            note.Text=string.Join(" · ",new[]{info.Artist,info.Album,info.Genre,info.Year,
                info.Evidence=="container"?I18n.Get("Embedded Chapters", "6214107fc6ef"):info.Evidence=="cue"?I18n.Get("CUE Chapter", "b225b85273fe"):info.Status}.Where(value=>!string.IsNullOrWhiteSpace(value)));
            var problem=new Label{Dock=DockStyle.Bottom,Height=30,AutoEllipsis=true,UseMnemonic=false,AccessibleName=I18n.Get("Status of bookmarks", "e08cffd1c527")};
            void RenderBookmarks(string? selectedId=null)
            {
                markList.BeginUpdate();
                try
                {
                    markList.Items.Clear();
                    foreach(var bookmark in bookmarks.Items)
                    {
                        var row=new ListViewItem(new[]{ChapterTime(bookmark.PositionMs),bookmark.Name,"–"}){Tag=bookmark};
                        markList.Items.Add(row);if(bookmark.Id==selectedId)row.Selected=true;
                    }
                    if(markList.SelectedItems.Count==0 && markList.Items.Count>0)markList.Items[0].Selected=true;
                }
                finally{markList.EndUpdate();}
                problem.Text=bookmarks.PreviousVersionBookmarks>0?
                    bookmarks.PreviousVersionBookmarks+(" " + I18n.Get("Bookmarks are part of previous files.", "ca0ff4b8b1af")):bookmarks.Items.Length+(" " + I18n.Get("Bookmarks", "d8e6102b81ef"));
            }
            MediaBookmark? SelectedBookmark()=>markList.SelectedItems.Count==1?markList.SelectedItems[0].Tag as MediaBookmark:null;
            void ConfirmCurrent(){if(trackId!=id || LocalSessionGuard.Covered)throw new FormatException(I18n.Get("The selected title is no longer open.", "6f62ef305807"));}
            Button Add(string text,Action invoke,bool primaryAction=false)
            {
                var button=MainWindow.Button(text,primaryAction);
                button.AccessibleName=text;
                button.Click+=(_,_)=>{try{invoke();}catch(Exception error) when(error is not OutOfMemoryException){problem.Text=I18n.Display(error.Message);}};
                actions.Controls.Add(button);return button;
            }
            void JumpSelected()
            {
                ConfirmCurrent();
                int? target=tabs.SelectedTab==chapterPage?
                    (chapterList.SelectedItems.Count==1?((MediaChapter)chapterList.SelectedItems[0].Tag!).StartMs:null):
                    SelectedBookmark()?.PositionMs;
                if(target==null)throw new FormatException(I18n.Get("Select a chapter or bookmark.", "b86c4a2da3e5"));
                ChapterJump(id,target.Value,info.DurationMs);
                dialog.DialogResult=DialogResult.OK;
            }
            var jump=Add(I18n.Get("Jump to position", "dbf0f59ff4ec"),JumpSelected,true);
            chapterList.ItemActivate+=(_,_)=>jump.PerformClick();markList.ItemActivate+=(_,_)=>jump.PerformClick();
            Add(I18n.Get("Recognize the current position …", "9e779c3d0634"),()=>{
                ConfirmCurrent();int at=position;
                string? name=AskBookmarkName(dialog,(I18n.Get("Bookmarks", "d8e6102b81ef") + " ")+ChapterTime(at));
                if(name==null)return;
                ConfirmCurrent();bookmarks=engine.SaveMediaBookmark(new(id,Name:name,PositionMs:at,Revision:bookmarks.Revision,Confirm:true));
                tabs.SelectedTab=markPage;RenderBookmarks();
            });
            Add(I18n.Get("Bookmark renaming …", "db9d24e35027"),()=>{
                ConfirmCurrent();
                var mark=SelectedBookmark()??throw new FormatException(I18n.Get("Select a bookmark.", "1d426e985dfd"));
                var name=AskBookmarkName(dialog,mark.Name);
                if(name==null)return;
                ConfirmCurrent();bookmarks=engine.SaveMediaBookmark(new(id,mark.Id,name,Revision:bookmarks.Revision,Confirm:true));
                RenderBookmarks(mark.Id);
            });
            Add(I18n.Get("Remove bookmarks", "905463f049af"),()=>{
                ConfirmCurrent();
                var mark=SelectedBookmark()??throw new FormatException(I18n.Get("Select a bookmark.", "1d426e985dfd"));
                if(MessageBox.Show(dialog,I18n.Get("Bookmark ‘", "420b13228bfc")+mark.Name+I18n.Get("‘Remove?’", "33d13a5c66d8"),"Bookmarks",MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                bookmarks=engine.SaveMediaBookmark(new(id,mark.Id,Remove:true,Revision:bookmarks.Revision,Confirm:true));RenderBookmarks();
            });
            dialog.CancelButton=Add(I18n.Get("Close", "b808f6e97075"),()=>dialog.Close());dialog.AcceptButton=jump;
            dialog.Controls.AddRange([tabs,actions,problem,note]);
            RenderBookmarks();
            if(chapterList.Items.Count==0)tabs.SelectedTab=markPage;
            else chapterList.Items[0].Selected=true;
            dialog.Shown+=(_,_)=>{if(tabs.SelectedTab==chapterPage)chapterList.Focus();else markList.Focus();};
            dialog.ShowDialog(this);
            if(!IsDisposed && trackId==id)status.Text=I18n.Get("Chapter and bookmarks", "483321d1246e");
        }
        catch(OperationCanceledException){}
        catch(Exception error) when(error is not OutOfMemoryException){if(!IsDisposed)status.Text=I18n.Display(error.Message);}
        finally{FormClosed-=Closed;loadingChapters=false;}
    }
}
