using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

// D3D11 presents to its own child HWND. A transparent WinForms button would
// redraw the parent panel's background instead of compositing over the video.
internal sealed partial class EnhancementWand
{
    private readonly System.Windows.Forms.Timer overlayClock=new(){Interval=90};
    private WandLayer? layer;
    private bool useLayer,layerBroken;
    private void SetupLayer()
    {
        useLayer=Parent==viewport && (player!=null || imageToggle!=null) && !layerBroken && !DesktopAppearance.Current.Contrast;
        if(!useLayer)
        {
            if(!metricsEnabled)overlayClock.Stop();
            layer?.Dispose();layer=null;
        }
        if(Region!=null)Region=null;
        if(useLayer)
        {
            // Keep the real buttons as accessible keyboard targets.
            Region=new Region(Rectangle.Empty);
            overlayClock.Start();
        }
    }
    private void KeepLayer(object? sender,EventArgs args)
    {
        if(IsDisposed)return;
        if(metricsEnabled)RefreshMeter();
        if(!useLayer)return;
        if(DesktopAppearance.Current.Contrast){SetupLayer();return;}
        // The embedded theater is itself a Form. Only the outer window can
        // own an overlay across docking, fullscreen and miniplayer changes.
        var host=TopLevelControl as Form;
        if(!Visible || !IsHandleCreated || !viewport.IsHandleCreated || host==null || !host.Visible ||
            host.IsDisposed || !host.Enabled || host.WindowState==FormWindowState.Minimized ||
            LocalSessionGuard.Covered || !host.ContainsFocus && Form.ActiveForm!=host && !menu.Visible)
        {
            layer?.Hide();
            return;
        }
        try
        {
            if(layer is {IsDisposed:false} && layer.Owner!=host)layer.Dispose();
            if(layer==null || layer.IsDisposed)layer=new WandLayer(this);
            layer.Sync(host);
        }
        catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception or ExternalException)
        {
            // An environment which does not composite layered windows still has
            // the original keyboard, menu and dockable WinForms controls.
            layerBroken=true;
            SetupLayer();
        }
    }
    private sealed class WandLayer : Form
    {
        private readonly EnhancementWand owner;
        private readonly ToolTip tip=new();
        private int side,hover=-1;
        private long keepOpen;
        private string lastKey="";
        private bool expanded;
        private const int ExLayered=0x80000,ExNoActivate=0x08000000,ExToolWindow=0x80;
        internal WandLayer(EnhancementWand owner)
        {
            this.owner=owner;
            FormBorderStyle=FormBorderStyle.None;
            ShowInTaskbar=false;StartPosition=FormStartPosition.Manual;
            AutoScaleMode=AutoScaleMode.None;
            Cursor=Cursors.Hand;
            AccessibleName="Bildverbesserung";
        }
        protected override bool ShowWithoutActivation=>true;
        protected override CreateParams CreateParams
        {
            get{var cp=base.CreateParams;cp.ExStyle|=ExLayered|ExNoActivate|ExToolWindow;return cp;}
        }
        internal void Sync(Form host)
        {
            var view=owner.viewport;
            side=Math.Max(36,(DesktopAppearance.Current.TouchTargets?50:42)*view.DeviceDpi/96);
            var bounds=view.RectangleToScreen(view.ClientRectangle);
            var full=Rectangle.Intersect(bounds,host.RectangleToScreen(host.ClientRectangle));
            if(full.Height<side || full.Width<side+8){Hide();return;}
            var box=new Rectangle(full.Left+Math.Max(4,side/6),full.Top+(full.Height-side)/2,side,side);
            bool mid=box.Contains(MousePosition);
            if(mid || owner.ContainsFocus || owner.menu.Visible)keepOpen=Environment.TickCount64+1050;
            bool video=owner.imageToggle==null;
            if(expanded && Bounds.Contains(MousePosition))keepOpen=Environment.TickCount64+1050;
            expanded=Environment.TickCount64<keepOpen && full.Height>=3*side;
            if(expanded){box.Y-=side;box.Height=side*3;}
            int hit=box.Contains(MousePosition)?(expanded?(MousePosition.Y-box.Top)/side:1):-1;
            if(hit!=hover)
            {
                hover=hit;
                tip.SetToolTip(this,hover switch {
                    0 when video=>I18n.Get("Intermediate images · Ctrl+F8", "26e80c6bafca"),
                    0=>I18n.Get("Before and After · Switchover+F8", "cd8af7892664"),
                    1=>"Bildverbesserung · F8",
                    2=>I18n.Get("Setting up image and movement", "5d7da252b5ad"),
                    _=>""
                });
            }
            var key=$"{side}/{expanded}/{owner.active}/{owner.busy}/{owner.wand.Enabled}/{hover}/{owner.ContainsFocus}/{owner.MotionOn}/{owner.Comparing}";
            if(!Visible || Bounds!=box || lastKey!=key)
            {
                using var bmp=PaintGlyph(side,expanded,owner.active,owner.busy,hover,owner.wand.Enabled,
                    video,video?owner.MotionOn:owner.Comparing,owner.ContainsFocus);
                Composite(Handle,bmp,box.Location);
                if(!Visible){Owner=host;Show();}
                lastKey=key;
            }
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if(!Visible || owner.IsDisposed || LocalSessionGuard.Covered)return;
            var part=expanded?e.Y/side:1;
            if(e.Button==MouseButtons.Right || part==2)owner.MenuOptions();
            else if(e.Button==MouseButtons.Left)
            {
                if(part==1)owner.Toggle();
                else if(owner.imageToggle!=null)owner.Compare();
                else owner.ToggleMotion();
            }
            lastKey="";
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing)tip.Dispose();
            base.Dispose(disposing);
        }

        internal static Bitmap PaintGlyph(int side,bool open,bool active,bool busy,int hover,bool enabled,
            bool video,bool extra,bool focus)
        {
            var bmp=new Bitmap(side,open?side*3:side,PixelFormat.Format32bppPArgb);
            using var g=Graphics.FromImage(bmp);
            // Alpha 1 keeps the entire touch target clickable without a visible tile.
            g.Clear(Color.FromArgb(1,0,0,0));
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.ScaleTransform(side/44f,side/44f);
            if(open)
            {
                using var bg=new SolidBrush(Color.FromArgb(174,14,15,22));
                using var path=new GraphicsPath();
                path.AddArc(1,1,16,16,180,90);path.AddArc(27,1,16,16,270,90);
                path.AddArc(27,115,16,16,0,90);path.AddArc(1,115,16,16,90,90);path.CloseFigure();
                g.FillPath(bg,path);
                using var border=new Pen(Color.FromArgb(70,255,255,255),.8f);
                g.DrawPath(border,path);
                if(hover>=0)
                {
                    using var hot=new SolidBrush(Color.FromArgb(48,221,214,255));
                    g.FillEllipse(hot,4,4+hover*44,36,36);
                }
                using var light=new SolidBrush(extra?Color.FromArgb(83,255,204):Color.WhiteSmoke);
                using var type=new Font("Segoe UI",video?14:20,FontStyle.Bold,GraphicsUnit.Pixel);
                using var center=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center};
                g.DrawString(video?"FG":"◫",type,light,new RectangleF(0,0,44,44),center);
                using var slider=new Pen(Color.WhiteSmoke,1.7f){StartCap=LineCap.Round,EndCap=LineCap.Round};
                for(int i=0;i<3;i++)
                {
                    int x=14+i*8,y=i==1?114:106;
                    g.DrawLine(slider,x,101,x,119);
                    g.DrawLine(slider,x-2.7f,y,x+2.7f,y);
                }
                g.TranslateTransform(0,44);
            }
            using var shape=new GraphicsPath();
            shape.AddPolygon([new PointF(9,31),new PointF(12,34),new PointF(29,17),new PointF(26,14)]);
            void Line(float x,float y,float u,float v){shape.StartFigure();shape.AddLine(x,y,u,v);}
            Line(21,19,24,22);
            void Star(int x,int y,int r){Line(x-r,y,x+r,y);Line(x,y-r,x,y+r);}
            Star(32,10,3);Star(16,12,2);Star(32,25,2);
            void Stroke(Color color,float width)
            {
                using var pen=new Pen(color,width){LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round};
                g.DrawPath(pen,shape);
            }
            Stroke(Color.FromArgb(active?118:75,2,3,9),4);
            if(active)
            {
                Stroke(Color.FromArgb(34,80,255,197),13);
                Stroke(Color.FromArgb(65,69,255,188),8);
                Stroke(Color.FromArgb(145,64,250,188),4);
            }
            Stroke(Color.FromArgb(!enabled?70:open || focus || active?250:122,active?216:255,255,active?244:255),1.85f);
            if(focus || busy)
            {
                using var circle=new Pen(Color.WhiteSmoke,1.5f);
                g.DrawArc(circle,3,3,38,38,40,busy?240:360);
            }
            return bmp;
        }
        [StructLayout(LayoutKind.Sequential,Pack=1)]
        private struct Blend{internal byte Op,Flags,Alpha,Format;}
        [DllImport("user32.dll",SetLastError=true)]static extern bool UpdateLayeredWindow(nint handle,nint target,ref Point pt,ref Size size,
            nint source,ref Point origin,uint key,ref Blend blend,uint flags);
        [DllImport("gdi32.dll")]static extern nint CreateCompatibleDC(nint dc);
        [DllImport("gdi32.dll")]static extern nint SelectObject(nint dc,nint obj);
        [DllImport("gdi32.dll")]static extern bool DeleteObject(nint obj);
        [DllImport("gdi32.dll")]static extern bool DeleteDC(nint dc);
        private static void Composite(nint handle,Bitmap image,Point position)
        {
            var hBmp=image.GetHbitmap(Color.FromArgb(0));
            var dc=CreateCompatibleDC(0);
            var old=SelectObject(dc,hBmp);
            try
            {
                var size=image.Size;
                var zero=Point.Empty;
                var blend=new Blend{Alpha=255,Format=1};
                if(!UpdateLayeredWindow(handle,0,ref position,ref size,dc,ref zero,0,ref blend,2))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            }
            finally{SelectObject(dc,old);DeleteObject(hBmp);DeleteDC(dc);}
        }
    }
}
