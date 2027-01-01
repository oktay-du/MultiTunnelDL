using MultiTunnelDL.Core;

// Fixed channel column. Navigation works even if a programme is shorter
// than one screen pixel, via the chronological list for the selected row.
internal sealed class ProgrammeGrid : Control
{
    private readonly List<(Rectangle Rect,int Row,TvProgramme? Show)> targets=[];
    private TvStation[] channels=[];
    private IReadOnlyDictionary<string,TvProgramme[]> guide=new Dictionary<string,TvProgramme[]>();
    private DateTimeOffset left, cursor;
    private TvProgramme? focusedShow;
    private bool followClock=true;
    private int first,selected;
    private readonly ToolTip tips=new();
    private int Header=>Font.Height+18;
    private int RowHeight=>Font.Height*2+13;
    private int Rows=>Math.Max(1,(Height-Header)/RowHeight);
    private int NameWidth=>Math.Min(Width/3,Font.Height*11);
    private int TrackWidth=>Math.Max(1,Width-NameWidth);
    private int Span=>TrackWidth<500?90:180;
    private int X(DateTimeOffset time)=>NameWidth+(int)(TrackWidth*(time-left).TotalMinutes/Span);
    internal event Action<TvStation,TvProgramme?>? Picked;
    internal event Action? OpenDetails;
    internal ProgrammeGrid()
    {
        DoubleBuffered=true;ResizeRedraw=true;TabStop=true;
        AccessibleName=I18n.Get("Program by time, arrow keys for transmitter and time period, input key for broadcasts.", "8e36b09037a0");
        AccessibleRole=AccessibleRole.Table;
        Today();
    }
    internal void Today()
    {
        var now=DateTimeOffset.Now;
        followClock=true;
        cursor=now;
        left=now.AddTicks(-(now.Ticks%TimeSpan.FromMinutes(30).Ticks));
        PickTime();
        Invalidate();
    }
    internal void Shift(int minutes)
    {
        var next=left.AddMinutes(minutes);
        if(Math.Abs((next-DateTimeOffset.Now).TotalDays)<62)
        {
            left=next;cursor=left;followClock=false;PickTime();
        }
        Invalidate();
    }
    internal void Bind(TvStation[] entries,IReadOnlyDictionary<string,TvProgramme[]> data,string? active)
    {
        string? old=channels.ElementAtOrDefault(selected)?.Id;
        targets.Clear();
        channels=entries;guide=data;
        selected=Math.Max(0,Array.FindIndex(entries,s=>s.Id==active));
        if(old!=active || selected<first || selected>=first+Rows)first=Math.Max(0,selected-Rows/2);
        if(Visible)
        {
            if(followClock)Today();else PickTime();
        }
        Invalidate();
    }
    private void PickTime()
    {
        if(channels.Length==0){focusedShow=null;return;}
        var row=guide.GetValueOrDefault(channels[selected].Id)??[];
        var match=row.FirstOrDefault(x=>x.Start<=cursor && x.End>cursor)
            ??row.FirstOrDefault(x=>x.Start>=cursor && x.Start<left.AddMinutes(Span));
        SelectRow(selected,match);
    }
    private void ChangeRow(int next)
    {
        if(channels.Length==0)return;
        selected=Math.Clamp(next,0,channels.Length-1);
        PickTime();
    }
    private void MoveShow(int step)
    {
        if(channels.Length==0)return;
        var row=guide.GetValueOrDefault(channels[selected].Id)??[];
        var neighbor=step>0?row.FirstOrDefault(x=>x.Start>(focusedShow?.Start??cursor)):
            row.LastOrDefault(x=>x.Start<(focusedShow?.Start??cursor));
        if(neighbor==null || Math.Abs((neighbor.Start-DateTimeOffset.Now).TotalDays)>62){Shift(30*step);return;}
        followClock=false;cursor=neighbor.Start;
        if(neighbor.Start<left || neighbor.Start>=left.AddMinutes(Span) || neighbor.End>left.AddMinutes(Span))
            left=neighbor.Start.AddTicks(-(neighbor.Start.LocalDateTime.Ticks%TimeSpan.FromMinutes(30).Ticks));
        SelectRow(selected,neighbor);
    }
    private void SelectRow(int index,TvProgramme? show)
    {
        if(channels.Length==0)return;
        selected=Math.Clamp(index,0,channels.Length-1);
        first=Math.Clamp(first,Math.Max(0,selected-Rows+1),selected);
        focusedShow=show;
        AccessibleDescription=channels[selected].Name+" · "+(show==null?I18n.Get("No entry", "6a7ab476846a"):
            $"{show.Start.LocalDateTime:g} bis {(show.EndEstimated?"ca. ":"")}{show.End.LocalDateTime:t} · {show.Caption}");
        if(Focused)AccessibilityNotifyClients(AccessibleEvents.DescriptionChange,-1);
        Picked?.Invoke(channels[selected],show);
        Invalidate();
    }
    protected override bool IsInputKey(Keys key)=>(key&Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Enter || base.IsInputKey(key);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch(e.KeyCode)
        {
            case Keys.Left:if(e.Control)Shift(-1440);else MoveShow(-1);break;
            case Keys.Right:if(e.Control)Shift(1440);else MoveShow(1);break;
            case Keys.Up:ChangeRow(selected-1);break;
            case Keys.Down:ChangeRow(selected+1);break;
            case Keys.PageUp:ChangeRow(selected-Rows);break;
            case Keys.PageDown:ChangeRow(selected+Rows);break;
            case Keys.Home:Today();break;
            case Keys.Enter:SelectRow(selected,focusedShow);OpenDetails?.Invoke();break;
            default:base.OnKeyDown(e);return;
        }
        e.SuppressKeyPress=true;
    }
    internal bool ControllerKey(Keys key)
    {
        if(key is not (Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Enter))return false;
        OnKeyDown(new KeyEventArgs(key));return true;
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        first=Math.Clamp(first-Math.Sign(e.Delta)*3,0,Math.Max(0,channels.Length-Rows));
        Invalidate();
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        foreach(var target in targets)
            if(target.Rect.Contains(e.Location))
            {
                if(target.Show==null)ChangeRow(target.Row);
                else
                {
                    cursor=left.AddMinutes(Math.Max(0,(e.X-NameWidth)*Span/(double)TrackWidth));
                    followClock=false;SelectRow(target.Row,target.Show);
                }
                return;
            }
    }
    protected override void OnDoubleClick(EventArgs e){OpenDetails?.Invoke();}
    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p=targets.FirstOrDefault(t=>t.Rect.Contains(e.Location)).Show;
        string label=p==null?"":$"{p.Start.LocalDateTime:t} – {(p.EndEstimated?"ca. ":"")}{p.End.LocalDateTime:t}   {p.Caption}";
        if(tips.GetToolTip(this)!=label)tips.SetToolTip(this,label);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;g.Clear(BackColor);targets.Clear();
        bool hc=SystemInformation.HighContrast;
        Color line=hc?SystemColors.Highlight:Color.FromArgb(181,147,251);
        using var plain=new SolidBrush(hc?SystemColors.Window:Color.FromArgb(39,36,54));
        using var live=new SolidBrush(hc?SystemColors.Highlight:Color.FromArgb(76,53,117));
        using var marker=new Pen(line,2);
        var now=DateTimeOffset.Now;
        void Label(string title,Rectangle r,Color color)=>TextRenderer.DrawText(g,title,Font,r,color,
            TextFormatFlags.NoPrefix|TextFormatFlags.EndEllipsis|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine);
        Label(left.LocalDateTime.ToString("ddd, dd. MMM"),new Rectangle(0,0,NameWidth,Header),ForeColor);
        for(int m=0;m<Span;m+=30)
        {
            var tick=left.AddMinutes(m);
            Label(tick.LocalDateTime.ToString("HH:mm"),new Rectangle(X(tick),0,TrackWidth*30/Span,Header),ForeColor);
        }
        for(int i=first;i<channels.Length && i<first+Rows;i++)
        {
            int y=Header+(i-first)*RowHeight;
            var s=channels[i];
            var name=new Rectangle(2,y,Math.Max(1,NameWidth-5),RowHeight-4);
            Label((s.Favorite?"★ ":"")+s.Name,name,i==selected?line:ForeColor);
            targets.Add((name,i,null));
            if(guide.TryGetValue(s.Id,out var shows))
            {
                foreach(var p in shows)
                {
                    if(p.End<=left)continue;
                    if(p.Start>=left.AddMinutes(Span))break;
                    int x=Math.Max(NameWidth,X(p.Start));
                    int w=Math.Min(Width,X(p.End))-x;
                    if(w<2)continue;
                    var block=new Rectangle(x,y,w-1,RowHeight-4);
                    bool on=p.Start<=now && now<p.End;
                    g.FillRectangle(on?live:plain,block);
                    if(w>20)Label(p.Title,Rectangle.Inflate(block,-3,0),on && hc?SystemColors.HighlightText:ForeColor);
                    if(i==selected && p==focusedShow && w>6)
                    {
                        using var emphasis=new Pen(hc && on?SystemColors.HighlightText:line,3);
                        g.DrawRectangle(emphasis,Rectangle.Inflate(block,-2,-2));
                    }
                    targets.Add((block,i,p));
                }
            }
            if(i==selected && Focused && focusedShow==null)g.DrawRectangle(marker,1,y,Math.Max(1,Width-3),RowHeight-4);
        }
        int xNow=X(now);
        if(xNow>=NameWidth && xNow<Width)g.DrawLine(marker,xNow,Header-3,xNow,Height);
    }
    protected override void Dispose(bool disposing){if(disposing)tips.Dispose();base.Dispose(disposing);}
}
