using System.Drawing.Drawing2D;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// Keep the actual Windows controls for scrolling, capture, keyboard navigation
// and accessibility. Paint only the system-owned chrome after native painting.
internal static class MatrixChrome
{
    // NativeWindow only keeps weak references. Retain the hooks for the
    // lifetime of the current HWND, even across page switches and GC.
    static readonly ConditionalWeakTable<Control,List<Skin>> watched=new();
    static bool Enabled=>DesktopAppearance.Current.Style=="matrix" && !DesktopAppearance.Current.Contrast;

    internal static void Watch(Control root)
    {
        if(root.IsDisposed || !watched.TryAdd(root,new()))return;
        if(root is CheckBox {Appearance:Appearance.Normal,CheckAlign:ContentAlignment.MiddleLeft,AutoSize:true} check &&
           check.RightToLeft!=RightToLeft.Yes && check.FlatStyle!=FlatStyle.System)check.Paint+=Check;
        if(root is ComboBox box){
            box.DropDown+=FitPopup;
            box.VisibleChanged+=(_,_)=>RefreshButton(box);
            box.SizeChanged+=(_,_)=>RefreshButton(box);
            box.DropDown+=RefreshAncestors;
            box.DropDownClosed+=RefreshAncestors;
            box.HandleCreated+=Bind;
        }
        else if(root is ScrollableControl or ListView or TreeView or ListBox or TextBoxBase or TrackBar or ProgressBar or DateTimePicker or TabControl or UpDownBase)
            root.HandleCreated+=Bind;
        if(root is ScrollableControl panel){
            panel.Layout+=(_,_)=>ScheduleBars(panel);
            panel.Scroll+=(_,_)=>ScheduleBars(panel);
        }
        if(root.IsHandleCreated)Bind(root,EventArgs.Empty);
        root.ControlAdded+=(_,e)=>{if(e.Control!=null)Watch(e.Control);};
        foreach(Control c in root.Controls)Watch(c);
    }

    // AutoScroll can update the system scroll range after WM_NCPAINT.
    // Coalesce layout passes and repaint just the bars after that update.
    internal static void ScheduleBars(ScrollableControl c)
    {
        if(c.AutoScroll && c.IsHandleCreated && c.Visible && Enabled &&
           watched.TryGetValue(c,out var hooks) && hooks.Count>0)hooks[0].SchedulePaint();
    }

    static void RefreshButton(ComboBox box)
    {
        if(box.IsHandleCreated && box.Visible && Enabled &&
           watched.TryGetValue(box,out var hooks) && hooks.Count>0)hooks[0].SchedulePaint();
    }

    static void RefreshAncestors(object? sender,EventArgs e)
    {
        for(var c=(sender as Control)?.Parent;c!=null;c=c.Parent)
            if(c is ScrollableControl sc)ScheduleBars(sc);
    }

    static void FitPopup(object? sender,EventArgs args)
    {
        if(sender is not ComboBox box || !Enabled)return;
        int max=Screen.FromControl(box).WorkingArea.Width-24;
        int width=Math.Max(box.Width,box.DropDownWidth);
        int extra=SystemInformation.VerticalScrollBarWidth+box.LogicalToDeviceUnits(16);
        foreach(var item in box.Items.Cast<object>().Take(1024)){
            var size=TextRenderer.MeasureText(box.GetItemText(item),box.Font,Size.Empty,TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix);
            width=Math.Max(width,size.Width+extra);
            if(width>=max)break;
        }
        box.DropDownWidth=Math.Min(width,max);
    }

    static void Bind(object? sender,EventArgs e)
    {
        if(sender is not Control c || !c.IsHandleCreated)return;
        if(c is UpDownBase number){
            foreach(Control child in number.Controls)
                if(child is not TextBoxBase){child.Paint-=Spinner;child.Paint+=Spinner;}
            return;
        }
        if(c is not (ComboBox or ScrollableControl or ListView or TreeView or ListBox or TextBoxBase or TrackBar or ProgressBar or DateTimePicker or TabControl))return;
        var hooks=watched.GetOrCreateValue(c);
        if(hooks.Count>0 && hooks[0].Handle==c.Handle)return;
        hooks.Clear();
        hooks.Add(new Skin(c.Handle,c));
        if(c is ListView list && list.View==View.Details){
            var header=SendMessage(list.Handle,0x101f,0,0); // LVM_GETHEADER
            if(header!=0)hooks.Add(new Skin(header,list,header:true));
        }
        if(c is ComboBox combo){
            RefreshButton(combo);
            var info=new ComboInfo{Size=Marshal.SizeOf<ComboInfo>()};
            if(GetComboBoxInfo(combo.Handle,ref info) && info.List!=0)hooks.Add(new Skin(info.List,null));
        }
    }

    static void Check(object? sender,PaintEventArgs e)
    {
        if(!Enabled || sender is not CheckBox c || c.Image!=null)return;
        int side=Math.Min(c.ClientSize.Height,c.LogicalToDeviceUnits(14));
        if(side<9)return;
        var r=new Rectangle(c.Padding.Left,(c.ClientSize.Height-side)/2,side,side);
        DrawCheck(e.Graphics,r,c.CheckState,c.Enabled);
    }

    static void DrawCheck(Graphics g,Rectangle r,CheckState state,bool enabled)
    {
        int side=r.Width;
        var t=DesktopAppearance.Current;
        using var bg=new SolidBrush(state!=CheckState.Unchecked?t.Selected:t.Raised);
        using var stroke=new Pen(!enabled?t.Muted:state!=CheckState.Unchecked?t.Accent:t.Border);
        g.FillRectangle(bg,r);
        g.DrawRectangle(stroke,r.X,r.Y,r.Width-1,r.Height-1);
        if(state==CheckState.Unchecked)return;
        stroke.Width=Math.Max(1.6f,side/8f);
        var old=g.SmoothingMode;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        if(state==CheckState.Indeterminate)
            g.DrawLine(stroke,r.Left+3,r.Top+side/2,r.Right-3,r.Top+side/2);
        else g.DrawLines(stroke,new Point[]{new(r.Left+3,r.Top+side/2),
            new(r.Left+side*2/5,r.Bottom-4),new(r.Right-3,r.Top+3)});
        g.SmoothingMode=old;
    }

    static void Spinner(object? sender,PaintEventArgs e)
    {
        if(!Enabled || sender is not Control c)return;
        var area=c.ClientRectangle;
        area.Height/=2;
        Arrow(e.Graphics,area,0,c.Enabled);
        area.Y+=area.Height;area.Height=c.Height-area.Y;
        Arrow(e.Graphics,area,1,c.Enabled);
    }

    static void Arrow(Graphics g,Rectangle r,int direction,bool active)
    {
        if(r.Width<3 || r.Height<3)return;
        var t=DesktopAppearance.Current;
        using var b=new SolidBrush(t.Selected);
        g.FillRectangle(b,r);
        var center=new Point(r.Left+r.Width/2,r.Top+r.Height/2);
        int n=Math.Clamp(Math.Min(r.Width,r.Height)/4,2,6);
        int sign=direction%2==0?-1:1;
        var old=g.SmoothingMode;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using var pen=new Pen(active?t.Accent:t.Muted,Math.Max(1.4f,n*.42f));
        Point P(int i,int j)=>direction<2?new Point(center.X+i,center.Y+j*sign):new Point(center.X+j*sign,center.Y+i);
        g.DrawLines(pen,new Point[]{P(-n,-n/2),P(0,n/2),P(n,-n/2)});
        g.SmoothingMode=old;
    }

    sealed class Skin:NativeWindow
    {
        readonly Control? target;
        readonly bool header;
        bool painting;
        internal Skin(nint handle,Control? control,bool header=false)
        {
            target=control;this.header=header;
            AssignHandle(handle);
        }

        bool pending;
        internal void SchedulePaint()
        {
            if(pending || target==null || target.IsDisposed || Handle==0)return;
            pending=true;
            target.BeginInvoke((Action)(()=>{
                pending=false;
                if(Handle==0 || target.IsDisposed || !target.Visible || !Enabled)return;
                // During resizes the system can preserve the previous right edge.
                if(target is ComboBox)target.Invalidate();
                else PaintChrome(0x85);
            }));
        }

        protected override void WndProc(ref Message m)
        {
            int msg=m.Msg;
            base.WndProc(ref m);
            if(painting || Handle==0 || target is {IsDisposed:true} ||
               msg is not (0xf or 0x85 or 0x114 or 0x115 or 0x20a or 0x20e or 0x5 or 0x7 or 0x8 or 0x2a2 or 0x2a3 or 0xa0 or 0xa1 or 0xa2 or 0x202 or 0x201 or 0x14f or 0x402 or 0x403 or 0x405) ||
               !Enabled || !IsWindowVisible(Handle))return;
            PaintChrome(msg);
        }

        void PaintChrome(int msg)
        {
            if(painting)return;
            painting=true;
            try{
                if(header)Header(Handle);
                else if(target is ComboBox box)Button(box);
                else if(target is DateTimePicker {ShowUpDown:true,ShowCheckBox:false} time && !time.ContainsFocus){
                    var style=DesktopAppearance.Current;
                    using var g=Graphics.FromHwnd(Handle);
                    var r=time.ClientRectangle;
                    int w=SystemInformation.VerticalScrollBarWidth;
                    g.Clear(style.Raised);
                    TextRenderer.DrawText(g,time.Text,time.Font,new Rectangle(0,0,Math.Max(0,r.Width-w),r.Height),
                        time.Enabled?style.Text:style.Muted,TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix);
                    Arrow(g,new Rectangle(r.Right-w,0,w,r.Height/2),0,time.Enabled);
                    Arrow(g,new Rectangle(r.Right-w,r.Height/2,w,r.Height-r.Height/2),1,time.Enabled);
                }
                else if(target is TrackBar {Orientation:Orientation.Horizontal,TickStyle:TickStyle.None} slider)
                    Slider(slider);
                else if(target is ProgressBar {Style:not ProgressBarStyle.Marquee} progress){
                    using var g=Graphics.FromHwnd(Handle);
                    var style=DesktopAppearance.Current;
                    g.Clear(style.Raised);
                    using var brush=new SolidBrush(style.Accent);
                    double fraction=(double)(progress.Value-progress.Minimum)/Math.Max(1,progress.Maximum-progress.Minimum);
                    g.FillRectangle(brush,0,0,(int)(progress.Width*fraction),progress.Height);
                }
                else if(target is TabControl tabs)Tabs(tabs);
                else {
                    if(msg is 0xf or 0x114 or 0x115 or 0x20a or 0x202 or 0x201){
                        if(target is ListView {View:View.Details,CheckBoxes:true,VirtualMode:false,StateImageList:null} rows)ListChecks(rows);
                        else if(target is CheckedListBox checks)ListChecks(checks);
                    }
                    Scrollbars();
                    if(target is ListView {View:View.Details} && msg is 0xf or 0x5)
                        Header(SendMessage(Handle,0x101f,0,0));
                }
            }
            catch(Exception error) when(error is ArgumentException or ExternalException or InvalidOperationException){
                System.Diagnostics.Debug.WriteLine(error);
            }
            finally{painting=false;}
        }

        // Native item geometry keeps the hit area and keyboard behaviour intact.
        void ListChecks(ListView rows)
        {
            if(rows.Items.Count==0 || rows.Columns.Count==0 || rows.Columns[0].DisplayIndex!=0)return;
            int start=(int)SendMessage(Handle,0x1027,0,0); // LVM_GETTOPINDEX
            if(start<0)return;
            using var g=Graphics.FromHwnd(Handle);
            int size=rows.LogicalToDeviceUnits(14);
            for(int i=start;i<rows.Items.Count;i++){
                var item=rows.GetItemRect(i,ItemBoundsPortion.Entire);
                if(item.Height<1 || item.Y>=rows.ClientSize.Height)break;
                int side=Math.Min(size+1,item.Height);
                var r=new Rectangle(item.X+rows.LogicalToDeviceUnits(2),item.Y+(item.Height-side)/2,side,side);
                DrawCheck(g,r,rows.Items[i].Checked?CheckState.Checked:CheckState.Unchecked,rows.Enabled);
            }
        }

        void ListChecks(CheckedListBox checks)
        {
            if(checks.RightToLeft==RightToLeft.Yes || checks.MultiColumn)return;
            using var g=Graphics.FromHwnd(Handle);
            for(int i=Math.Max(0,checks.TopIndex);i<checks.Items.Count;i++){
                var item=checks.GetItemRectangle(i);
                if(item.Height<1 || item.Y>=checks.ClientSize.Height)break;
                int side=Math.Min(checks.LogicalToDeviceUnits(14),item.Height);
                DrawCheck(g,new Rectangle(item.X+checks.LogicalToDeviceUnits(1),item.Y+(item.Height-side)/2,side,side),
                    checks.GetItemCheckState(i),checks.Enabled);
            }
        }

        void Slider(TrackBar bar)
        {
            SendMessage(Handle,0x419,0,out var thumb); // TBM_GETTHUMBRECT
            SendMessage(Handle,0x41a,0,out var channel); // TBM_GETCHANNELRECT
            if(thumb.Right<=thumb.Left || channel.Right<=channel.Left)return;
            var t=DesktopAppearance.Current;
            using var g=Graphics.FromHwnd(Handle);
            using var fill=new SolidBrush(bar.Enabled?t.Accent:t.Muted);
            using var rail=new SolidBrush(t.Border);
            int y=(thumb.Top+thumb.Bottom)/2;
            g.Clear(bar.BackColor);
            g.FillRectangle(rail,channel.Left,y-2,channel.Right-channel.Left,4);
            g.FillRectangle(fill,thumb);
            if(bar.Focused)ControlPaint.DrawFocusRectangle(g,bar.ClientRectangle,t.Accent,bar.BackColor);
        }

        void Button(ComboBox box)
        {
            if(box.DropDownStyle==ComboBoxStyle.Simple)return;
            var info=new ComboInfo{Size=Marshal.SizeOf<ComboInfo>()};
            if(!GetComboBoxInfo(Handle,ref info))return;
            var r=info.Button;
            if(r.Width<3 || r.Right>box.Width || (box.RightToLeft!=RightToLeft.Yes && box.Width-r.Right>4) || r.Height<3)
                r=new Rectangle(box.Width-SystemInformation.VerticalScrollBarWidth-1,1,SystemInformation.VerticalScrollBarWidth,box.Height-2);
            using var g=Graphics.FromHwnd(Handle);
            Arrow(g,r,box.DroppedDown?0:1,box.Enabled);
            var t=DesktopAppearance.Current;
            using var pen=new Pen(box.ContainsFocus?t.Accent:t.Border);
            g.DrawRectangle(pen,0,0,box.Width-1,box.Height-1);
        }

        void Header(nint hwnd)
        {
            if(hwnd==0 || target is not ListView list || !GetClientRect(hwnd,out var rect))return;
            int used=0;
            foreach(ColumnHeader column in list.Columns)used+=Math.Max(0,column.Width);
            if(used>=rect.Right)return;
            using var g=Graphics.FromHwnd(hwnd);
            using var paint=new SolidBrush(DesktopAppearance.Current.Raised);
            g.FillRectangle(paint,used,0,rect.Right-used,rect.Bottom);
        }

        void Tabs(TabControl tabs)
        {
            if(tabs.Alignment!=TabAlignment.Top || tabs.TabCount==0 || tabs.DrawMode!=TabDrawMode.OwnerDrawFixed)return;
            var t=DesktopAppearance.Current;
            using var g=Graphics.FromHwnd(Handle);
            using var fill=new SolidBrush(t.Surface);
            using var border=new Pen(t.Border);
            var page=tabs.DisplayRectangle;
            var state=g.Save();
            for(int i=0;i<tabs.TabCount;i++)g.ExcludeClip(tabs.GetTabRect(i));
            g.ExcludeClip(page);
            g.FillRectangle(fill,tabs.ClientRectangle);
            g.Restore(state);
            g.DrawRectangle(border,Rectangle.Inflate(page,1,1));
            for(int i=0;i<tabs.TabCount;i++){
                var rect=tabs.GetTabRect(i);
                rect.Width--;rect.Height--;
                g.DrawRectangle(border,rect);
            }
        }

        void Scrollbars()
        {
            int style=GetWindowLong(Handle,-16);
            bool v=(style&0x200000)!=0,h=(style&0x100000)!=0;
            if(!v && !h || !GetWindowRect(Handle,out var win))return;
            var dc=GetWindowDC(Handle);
            if(dc==0)return;
            try{
                using var g=Graphics.FromHdc(dc);
                var t=DesktopAppearance.Current;
                using var track=new SolidBrush(t.Surface);
                using var slider=new SolidBrush(DesktopAppearance.Blend(t.Border,t.Accent,.42f));
                Rectangle right=v?Bar(true):Rectangle.Empty;
                Rectangle bottom=h?Bar(false):Rectangle.Empty;
                if(!right.IsEmpty && !bottom.IsEmpty)
                    g.FillRectangle(track,right.Left,bottom.Top,right.Width,bottom.Height);
                Rectangle Bar(bool vertical){
                    var info=new BarInfo{Size=Marshal.SizeOf<BarInfo>()};
                    if(!GetScrollBarInfo(Handle,vertical?-5:-6,ref info) || (info.State&0x8000)!=0)return Rectangle.Empty;
                    var r=info.Bounds;
                    r.Offset(-win.Left,-win.Top);
                    int length=vertical?r.Height:r.Width,thickness=vertical?r.Width:r.Height;
                    if(length<=0 || thickness<=0 || thickness>80)return Rectangle.Empty;
                    // Wine can report the entire track length as dxyLineButton.
                    int edge=info.Arrow>0 && info.Arrow<=thickness*2 ? info.Arrow : thickness;
                    edge=Math.Min(edge,length/2);
                    Rectangle Part(int start,int size)=>vertical?new Rectangle(r.X,r.Y+start,r.Width,size):new Rectangle(r.X+start,r.Y,size,r.Height);
                    g.FillRectangle(track,r);
                    Arrow(g,Part(0,edge),vertical?0:2,true);
                    Arrow(g,Part(length-edge,edge),vertical?1:3,true);
                    int top=Math.Clamp(info.Start,edge,length-edge),end=Math.Clamp(info.End,top,length-edge);
                    if(end<=top || info.Arrow!=edge || top==0){
                        var range=new ScrollInfo{Size=Marshal.SizeOf<ScrollInfo>(),Mask=7};
                        if(GetScrollInfo(Handle,vertical?1:0,ref range)){
                            long total=Math.Max(1L,(long)range.Max-range.Min+1);
                            int trackSize=length-2*edge;
                            int size=(int)Math.Clamp(trackSize*(long)range.Page/total,Math.Min(8,trackSize),trackSize);
                            long max=Math.Max(1,total-Math.Max(1L,range.Page));
                            top=edge+(int)((trackSize-size)*Math.Clamp((long)range.Pos-range.Min,0,max)/max);
                            end=top+size;
                        }
                    }
                    if(end>top){
                        var thumb=Part(top,end-top);
                        int inset=Math.Max(2,thickness/5);
                        thumb.Inflate(vertical?-inset:0,vertical?0:-inset);
                        g.FillRectangle(slider,thumb);
                    }
                    return r;
                }
            }
            finally{ReleaseDC(Handle,dc);}
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ScrollInfo
    {
        public int Size,Mask,Min,Max;
        public uint Page;
        public int Pos,TrackPos;
    }
    [DllImport("user32.dll")]static extern bool GetScrollInfo(nint window,int bar,ref ScrollInfo info);
    [StructLayout(LayoutKind.Sequential)]
    struct Rect
    {
        public int Left,Top,Right,Bottom;
        public static implicit operator Rectangle(Rect r)=>Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct ComboInfo
    {
        public int Size;
        public Rect Item,ButtonRect;
        public int State;
        public nint Combo,Edit,List;
        public Rectangle Button=>ButtonRect;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct BarInfo
    {
        public int Size;
        public Rect Screen;
        public int Arrow,Start,End,Reserved,State,Up,Before,Thumb,After,Down;
        public Rectangle Bounds=>Screen;
    }
    [DllImport("user32.dll")]static extern bool GetScrollBarInfo(nint window,int id,ref BarInfo info);
    [DllImport("user32.dll")]static extern bool GetComboBoxInfo(nint window,ref ComboInfo info);
    [DllImport("user32.dll")]static extern bool GetWindowRect(nint window,out Rect rect);
    [DllImport("user32.dll")]static extern bool GetClientRect(nint window,out Rect rect);
    [DllImport("user32.dll")]static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")]static extern int GetWindowLong(nint window,int index);
    [DllImport("user32.dll")]static extern nint SendMessage(nint window,int msg,nint w,nint l);
    [DllImport("user32.dll")]static extern nint SendMessage(nint window,int msg,nint w,out Rect l);
    [DllImport("user32.dll")]static extern nint GetWindowDC(nint window);
    [DllImport("user32.dll")]static extern int ReleaseDC(nint window,nint dc);
}
