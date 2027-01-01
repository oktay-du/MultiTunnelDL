internal sealed partial class TheaterWindow
{
    private void FitShelves()
    {
        if(!rails && !compact && shelfFilter.SelectedIndex!=2)return;
        int width=Math.Max(180,posters.ClientSize.Width-SystemInformation.VerticalScrollBarWidth-15);
        foreach(Control line in posters.Controls)if((compact || line is Panel) && line.Width!=width)line.Width=width;
    }

    private Control AddShelfLine(string title,int height)
    {
        var line=new FlowLayoutPanel{AutoScroll=true,WrapContents=false,Dock=DockStyle.Fill,AccessibleName=title,
            FlowDirection=FlowDirection.LeftToRight,Margin=Padding.Empty,TabStop=false};
        var head=new Panel{Dock=DockStyle.Top,Height=Math.Max(36,Font.Height+18)};
        var name=new Label{Text=title,ForeColor=ink,UseMnemonic=false,Dock=DockStyle.Fill,
            AccessibleRole=AccessibleRole.StaticText,TextAlign=ContentAlignment.MiddleLeft,Padding=new Padding(6,0,0,0)};
        var row=new Panel{Width=Math.Max(180,posters.ClientSize.Width-SystemInformation.VerticalScrollBarWidth-15),
            Margin=new Padding(0,0,0,10),Height=height+head.Height+SystemInformation.HorizontalScrollBarHeight+14};
        var left=MainWindow.Button("‹");var right=MainWindow.Button("›");
        void Move(int direction)
        {
            if(line.Controls.Count==0)return;
            int step=line.Controls[0].Width+line.Controls[0].Margin.Horizontal;
            int delta=Math.Max(1,line.ClientSize.Width/step)*step;
            line.AutoScrollPosition=new Point(Math.Max(0,-line.AutoScrollPosition.X+direction*delta),0);
        }
        foreach(var button in new[]{left,right})
        {
            button.Dock=DockStyle.Right;button.AutoSize=false;button.Width=46;
            button.AccessibleName=title+(button==left?(" " + I18n.Get("Backslides", "3aba5a699586")):(" " + I18n.Get("Further information", "26cece330bee")));
            button.Click+=(_,_)=>Move(button==left?-1:1);
        }
        void Paging()
        {
            left.Enabled=-line.AutoScrollPosition.X>0;
            right.Enabled=-line.AutoScrollPosition.X+line.ClientSize.Width<line.DisplayRectangle.Width;
        }
        line.Scroll+=(_,_)=>Paging();
        line.Layout+=(_,_)=>Paging();
        left.Click+=(_,_)=>Paging();right.Click+=(_,_)=>Paging();
        head.Controls.AddRange([name,left,right]);
        row.Controls.AddRange([line,head]);posters.Controls.Add(row);
        return line;
    }

    private void ListVersions(Entry? choice)
    {
        if(variants.Length==0)return;
        if(variants.Length==1){DescribeEntry(variants[0]);return;}
        var season=seasonFilter.SelectedItem as Choice;
        var list=variants.Where(x=>(season==null || x.Track?.Season?.ToString()==season.Id)
                && (qualityFilter.SelectedIndex<=0 || x.Resolution==qualityFilter.Text))
            .OrderBy(x=>x.Track?.Season).ThenBy(x=>x.Track?.Episodes.FirstOrDefault()?.From)
            .ThenByDescending(x=>x.Format.Height).ThenByDescending(x=>x.Job.Bytes).ToArray();
        var selection=list.FirstOrDefault(x=>x.Job.Id==choice?.Job.Id)??list.FirstOrDefault();
        bool series=variants[0].Kind=="episode";
        episodes.AccessibleName=series?I18n.Get("Consequences and playback status", "a37591eede1d"):I18n.Get("Film versions and playback status", "bff3393e5416");
        episodes.Columns[0].Text=series?I18n.Get("Episode", "a742ba3865c8"):I18n.Get("Size", "aedc3f80989a");
        episodes.BeginUpdate();
        try
        {
            episodes.Items.Clear();
            foreach(var item in list)
            {
                string label=series?(item.Episode==""?I18n.Get("Episode", "a742ba3865c8"):item.Episode):
                    item.Job.Bytes>0?$"{item.Job.Bytes/1048576d:0.#} MB":"–";
                var progress=item.Job.MediaPositionMs>0?
                    item.Track?.Seconds>0?$"{Math.Clamp(item.Progress,0,1):P0} gesehen":
                    TimeSpan.FromMilliseconds(item.Job.MediaPositionMs).ToString(@"hh\:mm\:ss"):item.Job.Status;
                var data=new[]{label,item.Variant is ""?Path.GetFileName(item.Job.File):item.Variant,progress};
                var row=new ListViewItem(data){Tag=item,ToolTipText=Path.GetFileName(item.Job.File)+" · "+item.Detail};
                episodes.Items.Add(row);
                if(item==selection)row.Selected=true;
            }
        }
        finally{episodes.EndUpdate();}
        if(selection!=null)
        {
            if(episodes.SelectedItems.Count>0)episodes.SelectedItems[0].EnsureVisible();
            if(showing!=selection)DescribeEntry(selection);
            return;
        }
        showing=null;
        playEntry.Enabled=bookmark.Enabled=restart.Visible=false;
        featureGeneration++;
        feature.Cover(null);
        feature.SetCaption(variants[0].Title,I18n.Get("Select Other Season or Image Quality", "0c7dd8ca4f5c"),I18n.Get("NO MATCHING", "be2afa96b766"),0);
    }
}
