using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using MultiTunnelDL.Core;

internal sealed class LiveCaptionImageOverlay:Form
{
    [StructLayout(LayoutKind.Sequential)]private struct PointNative{internal int X,Y;}
    [StructLayout(LayoutKind.Sequential)]private struct SizeNative{internal int Width,Height;}
    [StructLayout(LayoutKind.Sequential,Pack=1)]private struct Blend{internal byte Operation,Flags,Alpha,Format;}
    [StructLayout(LayoutKind.Sequential)]private struct BitmapInfo
    {
        internal uint Size;
        internal int Width,Height;
        internal ushort Planes,Bits;
        internal uint Compression,SizeImage;
        internal int X,Y;
        internal uint ColorsUsed,ColorsImportant;
    }
    [DllImport("user32.dll")]private static extern nint GetDC(nint window);
    [DllImport("user32.dll")]private static extern int ReleaseDC(nint window,nint dc);
    [DllImport("gdi32.dll")]private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")]private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")]private static extern nint CreateDIBSection(nint dc,ref BitmapInfo info,uint usage,out nint bits,nint section,uint offset);
    [DllImport("gdi32.dll")]private static extern nint SelectObject(nint dc,nint value);
    [DllImport("gdi32.dll")]private static extern bool DeleteObject(nint value);
    [DllImport("user32.dll",SetLastError=true)]private static extern bool UpdateLayeredWindow(nint window,nint destination,
        ref PointNative position,ref SizeNative size,nint source,ref PointNative origin,uint color,ref Blend blend,uint flags);

    private readonly Control host;
    private BroadcastCaptionCue[] previous=[];
    private Rectangle lastArea;
    private string? alternative;
    internal LiveCaptionImageOverlay(Control host)
    {
        this.host=host;
        FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;StartPosition=FormStartPosition.Manual;
        AccessibleName=I18n.Get("Live subtitles", "515175212080");AccessibleRole=AccessibleRole.StaticText;
    }
    protected override bool ShowWithoutActivation=>true;
    protected override CreateParams CreateParams
    {
        get{var value=base.CreateParams;value.ExStyle|=0x00080000|0x08000000|0x00000020|0x00000080;return value;}
    }
    internal void ShowCues(BroadcastCaptionCue[] cues,(int Width,int Height) resolution)
    {
        if(IsDisposed||host.IsDisposed||!host.Visible||host.FindForm() is not {Visible:true,WindowState:not FormWindowState.Minimized} owner||
            LocalSessionGuard.Covered||!owner.ContainsFocus||cues.Length==0){Hide();return;}
        var area=host.ClientRectangle;
        if(resolution.Width>0&&resolution.Height>0)
        {
            double scale=Math.Min(area.Width/(double)resolution.Width,area.Height/(double)resolution.Height);
            int w=Math.Max(1,(int)Math.Round(resolution.Width*scale)),h=Math.Max(1,(int)Math.Round(resolution.Height*scale));
            area=new((area.Width-w)/2,(area.Height-h)/2,w,h);
        }
        if(area.Width<1||area.Height<1||area.Width>8192||area.Height>8192||(long)area.Width*area.Height>16777216)
        {Hide();return;}
        CaptionBitmap[] images=cues.Where(cue=>cue.Image!=null).Select(cue=>cue.Image!).Distinct().Take(8).ToArray();
        if(images.Length==0&&!cues.Any(cue=>cue.Image==null&&cue.Text.Length>0)){Hide();return;}
        Point screen=host.PointToScreen(area.Location);
        string alt=string.Join("\n",cues.Select(cue=>cue.Text).Where(text=>text.Length>0).Distinct(StringComparer.Ordinal));
        if(alt!=alternative)
        {
            alternative=alt;AccessibleDescription=alt.Length==0?I18n.Get("Image-based subtitles", "498cbbc0b470"):alt;
            if(IsHandleCreated)AccessibilityNotifyClients(AccessibleEvents.DescriptionChange,-1);
        }
        if(previous.SequenceEqual(cues)&&lastArea.Size==area.Size&&IsHandleCreated)
        {
            Location=screen;if(!Visible)Show(owner);lastArea=area;return;
        }
        using var canvas=new Bitmap(area.Width,area.Height,PixelFormat.Format32bppPArgb);
        using(var graphics=Graphics.FromImage(canvas))
        {
            graphics.Clear(Color.Transparent);graphics.CompositingMode=CompositingMode.SourceOver;
            graphics.InterpolationMode=InterpolationMode.HighQualityBilinear;
            long decodedPixels=0;
            foreach(var image in images)
            {
                byte[] png=Convert.FromBase64String(image.Png);var size=CaptionPng.Dimensions(png);
                decodedPixels+=(long)size.Width*size.Height;
                if(decodedPixels>12582912)throw new FormatException(I18n.Get("Too many subtitle images visible at the same time.", "330d6419f099"));
                var raster=CaptionPng.Decode(png);
                using var source=BitmapFrom(raster);
                var target=new Rectangle((int)Math.Round(image.X*area.Width/(double)image.CanvasWidth),
                    (int)Math.Round(image.Y*area.Height/(double)image.CanvasHeight),
                    Math.Max(1,(int)Math.Round(image.Width*area.Width/(double)image.CanvasWidth)),
                    Math.Max(1,(int)Math.Round(image.Height*area.Height/(double)image.CanvasHeight)));
                graphics.DrawImage(source,target);
            }
            graphics.SmoothingMode=SmoothingMode.AntiAlias;
            foreach(var text in cues.Where(cue=>cue.Image==null&&cue.Text.Length>0).Take(4))
                DrawText(graphics,text,area.Size);
        }
        Draw(canvas,screen);previous=cues;lastArea=area;
        if(!Visible)Show(owner);
    }
    private static void DrawText(Graphics graphics,BroadcastCaptionCue cue,Size canvas)
    {
        var style=cue.Layout??new CaptionTextStyle(5,5,90,90,4.5,"Segoe UI","center","after",
            false,false,false,false,0xffffffff,0x99000000,0xff000000,0.2);
        var region=new RectangleF((float)(style.X*canvas.Width/100),(float)(style.Y*canvas.Height/100),
            (float)(style.Width*canvas.Width/100),(float)(style.Height*canvas.Height/100));
        float pixels=(float)Math.Clamp(style.FontPercent*canvas.Height/100,8,Math.Max(8,canvas.Height/3));
        using var font=new Font(style.Font,pixels,FontStyle.Regular,GraphicsUnit.Pixel);
        var family=font.FontFamily;
        FontStyle face=FontStyle.Regular;
        if(style.Bold)face|=FontStyle.Bold;if(style.Italic)face|=FontStyle.Italic;if(style.Underline)face|=FontStyle.Underline;
        if(!family.IsStyleAvailable(face& (FontStyle.Bold|FontStyle.Italic)))face=FontStyle.Regular;
        using var format=new StringFormat(StringFormat.GenericDefault)
        {
            Alignment=style.Align switch{"left"=>style.RightToLeft?StringAlignment.Far:StringAlignment.Near,"right"=>style.RightToLeft?StringAlignment.Near:StringAlignment.Far,
                "start"=>StringAlignment.Near,
                "end"=>StringAlignment.Far,_=>StringAlignment.Center},
            LineAlignment=style.DisplayAlign switch{"before"=>StringAlignment.Near,"center"=>StringAlignment.Center,_=>StringAlignment.Far},
            Trimming=StringTrimming.Word
        };
        if(style.RightToLeft)format.FormatFlags|=StringFormatFlags.DirectionRightToLeft;
        using var path=new GraphicsPath();
        path.AddString(cue.Text,family,(int)face,pixels,region,format);
        if(path.PointCount==0)return;
        var actual=path.GetBounds();actual.Inflate(pixels*0.15f,pixels*0.08f);
        actual=RectangleF.Intersect(actual,region);
        var old=graphics.Save();
        try
        {
            graphics.SetClip(region);
            if((style.Background>>24)!=0)
            {
                using var background=new SolidBrush(Color.FromArgb(unchecked((int)style.Background)));
                graphics.FillRectangle(background,actual);
            }
            if(style.OutlinePercent>0)
            {
                using var outline=new Pen(Color.FromArgb(unchecked((int)style.Outline)),
                    (float)Math.Clamp(style.OutlinePercent*canvas.Height/100,0.7,pixels/3)){LineJoin=LineJoin.Round};
                graphics.DrawPath(outline,path);
            }
            using var foreground=new SolidBrush(Color.FromArgb(unchecked((int)style.Foreground)));
            graphics.FillPath(foreground,path);
        }
        finally{graphics.Restore(old);}
    }
    private static Bitmap BitmapFrom(CaptionRaster raster)
    {
        var result=new Bitmap(raster.Width,raster.Height,PixelFormat.Format32bppArgb);
        try
        {
            var data=result.LockBits(new Rectangle(0,0,result.Width,result.Height),ImageLockMode.WriteOnly,PixelFormat.Format32bppArgb);
            try
            {
                var row=new byte[raster.Width*4];
                for(int y=0;y<raster.Height;y++)
                {
                    raster.Rgba.AsSpan(y*row.Length,row.Length).CopyTo(row);
                    for(int x=0;x<row.Length;x+=4)(row[x],row[x+2])=(row[x+2],row[x]);
                    Marshal.Copy(row,0,data.Scan0+y*data.Stride,row.Length);
                }
            }
            finally{result.UnlockBits(data);}
            return result;
        }
        catch{result.Dispose();throw;}
    }
    private void Draw(Bitmap canvas,Point screen)
    {
        nint desktop=GetDC(0),memory=0,bitmap=0,previousObject=0;
        try
        {
            if(desktop==0)throw new IOException(I18n.Get("Subtitle image cannot be displayed.", "8b7de3f87509"));
            memory=CreateCompatibleDC(desktop);
            if(memory==0)throw new IOException(I18n.Get("Subtitle image missing.", "3b03d34d9aa8"));
            var info=new BitmapInfo{Size=(uint)Marshal.SizeOf<BitmapInfo>(),Width=canvas.Width,Height=-canvas.Height,Planes=1,Bits=32};
            bitmap=CreateDIBSection(memory,ref info,0,out nint bits,0,0);
            if(bitmap==0||bits==0)throw new IOException(I18n.Get("Subtitle image missing.", "3b03d34d9aa8"));
            previousObject=SelectObject(memory,bitmap);
            if(previousObject==0||previousObject==-1)throw new IOException(I18n.Get("Subtitle image cannot be selected.", "e5cbf052079c"));
            var data=canvas.LockBits(new Rectangle(0,0,canvas.Width,canvas.Height),ImageLockMode.ReadOnly,PixelFormat.Format32bppPArgb);
            try
            {
                byte[] row=new byte[canvas.Width*4];
                for(int y=0;y<canvas.Height;y++)
                {
                    Marshal.Copy(data.Scan0+y*data.Stride,row,0,row.Length);Marshal.Copy(row,0,bits+y*row.Length,row.Length);
                }
            }
            finally{canvas.UnlockBits(data);}
            var position=new PointNative{X=screen.X,Y=screen.Y};var size=new SizeNative{Width=canvas.Width,Height=canvas.Height};
            var origin=new PointNative();var blend=new Blend{Alpha=255,Format=1};
            if(!UpdateLayeredWindow(Handle,desktop,ref position,ref size,memory,ref origin,0,ref blend,2))
                throw new IOException(I18n.Get("Windows could not display the transparent subtitle image.", "23982269ea49"));
        }
        finally
        {
            if(memory!=0&&previousObject!=0&&previousObject!=-1)SelectObject(memory,previousObject);
            if(bitmap!=0)DeleteObject(bitmap);if(memory!=0)DeleteDC(memory);if(desktop!=0)ReleaseDC(0,desktop);
        }
    }
}
