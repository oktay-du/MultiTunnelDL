using System.Drawing.Drawing2D;
using MultiTunnelDL.Core;

internal sealed class ReaderLayoutControl:UserControl
{
    private readonly Panel scroll=new(){Dock=DockStyle.Fill,AutoScroll=true,AccessibleName="Buchlayout"};
    private readonly Panel content=new(){TabStop=true,AccessibleName=I18n.Get("Formatted page", "226ec92e31b6")};
    private readonly List<(ReaderLayoutBlock Block,Control Control)> controls=[];
    private readonly List<Font> fonts=[];
    private ReaderEmbeddedFonts? embeddedFonts;
    private Dictionary<string,Bitmap> images=new(StringComparer.Ordinal);
    private readonly Dictionary<(ReaderVectorGradient Gradient,RectangleF Area,double Opacity),Bitmap> gradients=[];
    private long gradientPixels;
    private ReaderLayoutPage? page;
    private Action<ReaderLayoutResource>? play;
    private int zoom=100;
    private bool fit=true,arranging;
    private float scale=1;
    private readonly bool contrast=DesktopAppearance.Current.Contrast||SystemInformation.HighContrast;

    internal ReaderLayoutControl()
    {
        Dock=DockStyle.Fill;Controls.Add(scroll);scroll.Controls.Add(content);
        content.Paint+=(_,args)=>{if(page?.Fixed==true)DrawFixed(args.Graphics);};
        scroll.Resize+=(_,_)=>Arrange();
        AccessibleName=I18n.Get("Formatted book page", "451e8a079090");
    }
    internal void LoadLayout(ReaderLayoutPage layout,Dictionary<string,Bitmap> assets,ReaderEmbeddedFontData[] fontAssets,Action<ReaderLayoutResource> media)
    {
        ClearPage();page=layout;images=assets;play=media;embeddedFonts=new(fontAssets);
        content.AccessibleDescription=TvLibrary.Title(layout.PlainText,16000);
        content.BackColor=layout.Fixed&&!contrast?Color.White:contrast?SystemColors.Window:BackColor;
        if(layout.Fixed)
        {
            foreach(var block in layout.Blocks.Where(block=>block.Resource?.Kind is "audio" or "video"))
                AddControl(block,MediaButton(block.Resource!));
        }
        else
        {
            foreach(var block in layout.Blocks)
            {
                Control? control=block.Kind switch
                {
                    "text"=>new RichTextBox{ReadOnly=true,BorderStyle=BorderStyle.None,DetectUrls=false,ScrollBars=RichTextBoxScrollBars.None,
                        WordWrap=true,AccessibleName="Buchtext",TabStop=true},
                    "image"=>ImageControl(block),
                    "audio" or "video" when block.Resource!=null=>MediaButton(block.Resource),
                    "shape"=>new Panel{AccessibleName=I18n.Get("Vector graphics", "c67e51c96804"),TabStop=false},
                    "rule"=>new Panel{AccessibleName=I18n.Get("Section separation", "17aa75f44881"),BackColor=ForeColor},
                    _=>null
                };
                if(control==null)continue;
                if(block.Kind=="shape")control.Paint+=(_,args)=>DrawShape(args.Graphics,block,scale);
                AddControl(block,control);
            }
        }
        Arrange();
    }
    private void AddControl(ReaderLayoutBlock block,Control control)
    {
        control.TabIndex=controls.Count;
        controls.Add((block,control));content.Controls.Add(control);
    }
    private Control ImageControl(ReaderLayoutBlock block)
    {
        if(block.Resource!=null&&images.TryGetValue(block.Resource.Id,out var bitmap))
            return new PictureBox{Image=bitmap,SizeMode=PictureBoxSizeMode.Zoom,AccessibleName=block.Alternate??block.Resource.Label,
                TabStop=false,AccessibleRole=AccessibleRole.Graphic};
        return new Label{Text=block.Alternate??I18n.Get("Picture", "375e84034b8f"),TextAlign=ContentAlignment.MiddleCenter,AutoEllipsis=true,
            UseMnemonic=false,AccessibleName=block.Alternate??I18n.Get("Picture", "375e84034b8f")};
    }
    private Button MediaButton(ReaderLayoutResource resource)
    {
        var button=MainWindow.Button((resource.Kind=="audio"?(I18n.Get("Play sound ·", "ecedc57f5b03") + " "):(I18n.Get("Play video ·", "1a2459705abd") + " "))+resource.Label);
        button.AccessibleName=button.Text;button.Click+=(_,_)=>play?.Invoke(resource);return button;
    }
    internal void SetZoom(int percent,bool fitPage)
    {
        zoom=Math.Clamp(percent,50,250);fit=fitPage;Arrange();
    }
    private void Arrange()
    {
        if(arranging||page==null||IsDisposed)return;
        arranging=true;
        content.SuspendLayout();
        try
        {
            foreach(var font in fonts)font.Dispose();fonts.Clear();
            int areaWidth=Math.Max(100,scroll.ClientSize.Width-SystemInformation.VerticalScrollBarWidth);
            int areaHeight=Math.Max(100,scroll.ClientSize.Height-SystemInformation.HorizontalScrollBarHeight);
            if(page.Fixed)
            {
                scale=fit?(float)Math.Min(areaWidth/page.Width,areaHeight/page.Height)*zoom/100f:zoom/100f*DeviceDpi/96f;
                scale=Math.Clamp(scale,0.02f,8f);
                int w=Math.Clamp((int)Math.Ceiling(page.Width*scale),1,32768),
                    h=Math.Clamp((int)Math.Ceiling(page.Height*scale),1,32768);
                content.Size=new(w,h);content.Location=new(Math.Max(0,(areaWidth-w)/2),0);
                int fallback=8;
                foreach(var entry in controls)
                {
                    var style=entry.Block.Style;
                    int x=(int)((style.Left??8)*scale),y=(int)((style.Top??fallback)*scale);
                    int bw=Math.Clamp((int)((style.Width??Math.Min(page.Width-16,380))*scale),80,Math.Max(80,w));
                    entry.Control.SetBounds(Math.Clamp(x,0,Math.Max(0,w-bw)),Math.Clamp(y,0,Math.Max(0,h-32)),bw,Math.Max(32,(int)(34*scale)));
                    fallback+=42;
                }
            }
            else
            {
                scale=zoom/100f*DeviceDpi/96f;
                int available=Math.Max(80,areaWidth-32),y=12;
                content.Width=areaWidth;content.Location=Point.Empty;
                foreach(var entry in controls)
                {
                    var style=entry.Block.Style;var control=entry.Control;
                    int left=16+Math.Clamp((int)(style.Indent*scale),0,available/3);
                    int w=Math.Max(50,available-left+16),h=36;
                    y+=Math.Clamp((int)(style.MarginTop*scale),0,300);
                    if(control is RichTextBox text)
                    {
                        text.Width=w;
                        FormatText(text,entry.Block);
                        text.Height=1000;
                        int estimated=TextRenderer.MeasureText(text.Text,text.Font,new Size(Math.Max(30,w-12),32768),
                            TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix|TextFormatFlags.TextBoxControl).Height+12;
                        Point bottom=text.GetPositionFromCharIndex(Math.Max(0,text.TextLength-1));
                        h=Math.Clamp(Math.Max(estimated,bottom.Y+text.Font.Height+10),24,32768);
                    }
                    else if(control is PictureBox picture&&picture.Image!=null)
                    {
                        double intended=style.Width is >0?style.Width.Value*scale:w;
                        w=Math.Clamp((int)intended,50,w);
                        h=Math.Clamp((int)(style.Height is >0?style.Height.Value*scale:w*(double)picture.Image.Height/picture.Image.Width),30,8192);
                    }
                    else if(entry.Block.Kind=="shape")h=Math.Clamp((int)((style.Height??240)*scale),20,2048);
                    else if(entry.Block.Kind=="rule")h=2;
                    else if(control is Button)h=Math.Max(34,(int)(34*scale));
                    control.SetBounds(left,y,w,h);
                    y+=h+Math.Clamp((int)(style.MarginBottom*scale),0,300)+3;
                    if(y>500000)break;
                }
                content.Height=Math.Max(areaHeight,y+10);
            }
            scroll.AutoScrollMinSize=content.Size;
            content.Invalidate();
        }
        finally{content.ResumeLayout(true);arranging=false;}
    }
    private Font FontFor(ReaderLayoutStyle style,float factor)
    {
        FontStyle flags=(style.Bold?FontStyle.Bold:FontStyle.Regular)|(style.Italic?FontStyle.Italic:FontStyle.Regular)|
            (style.Underline?FontStyle.Underline:FontStyle.Regular);
        string family=style.FontFamily??Font.FontFamily.Name;
        float size=Math.Clamp((float)style.FontSize*factor,6,300);
        if(embeddedFonts?.Create(style,size,flags) is {} embedded)return embedded;
        try{return new Font(family,size,flags,GraphicsUnit.Pixel);}
        catch(ArgumentException){return new Font(Font.FontFamily,size,FontStyle.Regular,GraphicsUnit.Pixel);}
    }
    private Color TextColor(string? value,Color fallback)=>contrast?SystemColors.WindowText:PaintColor(value,fallback);
    private static Color PaintColor(string? value,Color fallback)
    {
        if(value==null)return fallback;
        if(value=="transparent")return Color.Transparent;
        try{return ColorTranslator.FromHtml(value);}
        catch(ArgumentException){return fallback;}
    }
    private HorizontalAlignment Align(ReaderLayoutStyle style)=>style.Align switch
    {
        "center"=>HorizontalAlignment.Center,"right"=>HorizontalAlignment.Right,
        "end"=>style.RightToLeft?HorizontalAlignment.Left:HorizontalAlignment.Right,
        "start" when style.RightToLeft=>HorizontalAlignment.Right,_=>HorizontalAlignment.Left
    };
    private void FormatText(RichTextBox box,ReaderLayoutBlock block)
    {
        var baseFont=FontFor(block.Style,scale);fonts.Add(baseFont);box.Font=baseFont;
        box.RightToLeft=block.Style.RightToLeft?RightToLeft.Yes:RightToLeft.No;
        Color background=contrast?SystemColors.Window:PaintColor(block.Style.Background,BackColor);
        box.BackColor=background.A==0?BackColor:background;
        box.ForeColor=TextColor(block.Style.Color,ForeColor);
        box.Clear();
        foreach(var run in block.Runs)
        {
            box.SelectionStart=box.TextLength;box.SelectionLength=0;
            using var font=FontFor(run.Style,scale);
            box.SelectionFont=font;box.SelectionColor=TextColor(run.Style.Color,box.ForeColor);
            box.AppendText(run.Text);
        }
        box.SelectAll();box.SelectionAlignment=Align(block.Style);box.SelectionLength=0;box.SelectionStart=0;
    }
    private void DrawFixed(Graphics graphics)
    {
        if(page==null)return;
        graphics.SmoothingMode=SmoothingMode.AntiAlias;graphics.InterpolationMode=InterpolationMode.HighQualityBicubic;
        var saved=graphics.Save();graphics.ScaleTransform(scale,scale);
        float flowY=8;
        foreach(var block in page.Blocks)
        {
            var style=block.Style;
            float x=(float)(style.Left??8),y=(float)(style.Top??flowY);
            float w=Math.Clamp((float)(style.Width??page.Width-x-8),1,(float)page.Width),
                h=(float)(style.Height??0);
            var placement=graphics.Save();
            try
            {
            ApplyClips(graphics,style.Clips,null);
            if(!ApplyTransform(graphics,style.Transform))continue;
            if(style.Background is {} background&&h>0&&!contrast)
            {using var brush=new SolidBrush(PaintColor(background,Color.Transparent));graphics.FillRectangle(brush,x,y,w,h);}
            switch(block.Kind)
            {
                case "image" when block.Resource!=null:
                    if(images.TryGetValue(block.Resource.Id,out var bitmap))
                    {
                        if(h<=0)h=w*bitmap.Height/bitmap.Width;
                        ApplyClips(graphics,style.Clips,new RectangleF(x,y,w,h));
                        if(style.VectorPaint is {Opacity:<1} paint&&!contrast)
                        {
                            using var attributes=new System.Drawing.Imaging.ImageAttributes();
                            var color=new System.Drawing.Imaging.ColorMatrix{Matrix33=(float)paint.Opacity};
                            attributes.SetColorMatrix(color);
                            graphics.DrawImage(bitmap,Rectangle.Round(new RectangleF(x,y,w,h)),0,0,bitmap.Width,bitmap.Height,GraphicsUnit.Pixel,attributes);
                        }
                        else graphics.DrawImage(bitmap,new RectangleF(x,y,w,h));
                    }
                    else{h=Math.Max(36,h);DrawPlaceholder(graphics,block.Alternate??I18n.Get("Picture", "375e84034b8f"),x,y,w,h);}
                    break;
                case "text":
                    h=DrawFixedText(graphics,block,x,y,w,h);break;
                case "shape":
                    var shapeState=graphics.Save();graphics.TranslateTransform(x,y);DrawShape(graphics,block,1);graphics.Restore(shapeState);
                    break;
                case "rule":
                    using(var pen=new Pen(TextColor(style.Color,Color.Black)))graphics.DrawLine(pen,x,y,x+w,y);
                    h=3;break;
            }
            }
            finally{graphics.Restore(placement);}
            if(!style.Positioned)flowY=y+Math.Max(h,4)+(float)style.MarginBottom;
        }
        graphics.Restore(saved);
    }
    private void DrawPlaceholder(Graphics graphics,string text,float x,float y,float w,float h)
    {
        using var brush=new SolidBrush(TextColor(null,Color.Black));using var font=new Font(Font.FontFamily,15,GraphicsUnit.Pixel);
        graphics.DrawString(text,font,brush,new RectangleF(x,y,w,h));
    }
    private float DrawFixedText(Graphics graphics,ReaderLayoutBlock block,float x,float y,float w,float h)
    {
        var state=graphics.Save();
        if(h>0)graphics.SetClip(new RectangleF(x,y,w,h),CombineMode.Intersect);
        float rowY=y,rowX=0,lineHeight=0;
        var lines=new List<(string Text,ReaderLayoutStyle Style,float Width,float Height)>();
        using var typographic=(StringFormat)StringFormat.GenericTypographic.Clone();
        typographic.FormatFlags|=StringFormatFlags.MeasureTrailingSpaces;
        void FinishLine()
        {
            float left=Align(block.Style) switch
            {HorizontalAlignment.Right=>w-rowX,HorizontalAlignment.Center=>(w-rowX)/2,_=>0};
            foreach(var fragment in lines)
            {
                using var font=FontFor(fragment.Style,1);
                using var brush=new SolidBrush(VectorColor(fragment.Style.Color,Color.Black,fragment.Style.VectorPaint?.Opacity??1));
                graphics.DrawString(fragment.Text,font,brush,new PointF(x+Math.Max(0,left),rowY),typographic);
                left+=fragment.Width;
            }
            rowY+=Math.Max(lineHeight,(float)block.Style.FontSize*1.2f);
            lines.Clear();rowX=0;lineHeight=0;
        }
        foreach(var run in block.Runs)
        {
            using var font=FontFor(run.Style,1);
            foreach(string piece in System.Text.RegularExpressions.Regex.Split(run.Text,"(\\r\\n|\\n|[ \\t]+)").Where(piece=>piece.Length>0))
            {
                if(piece.Contains('\n')){FinishLine();continue;}
                float size=graphics.MeasureString(piece,font,0,typographic).Width;
                if(rowX+size>w&&rowX>0)FinishLine();
                lines.Add((piece,run.Style,size,font.GetHeight(graphics)));rowX+=size;lineHeight=Math.Max(lineHeight,font.GetHeight(graphics));
            }
        }
        if(lines.Count>0)FinishLine();
        graphics.Restore(state);
        return h>0?h:Math.Max(rowY-y,12);
    }
    private static bool ApplyTransform(Graphics graphics,ReaderAffine? value)
    {
        if(value==null)return true;
        using var matrix=new Matrix((float)value.A,(float)value.B,(float)value.C,(float)value.D,(float)value.X,(float)value.Y);
        if(!matrix.IsInvertible)return false;graphics.MultiplyTransform(matrix,MatrixOrder.Prepend);return true;
    }
    private Color VectorColor(string? source,Color fallback,double opacity)
    {
        var value=TextColor(source,fallback);
        return contrast?value:Color.FromArgb((int)Math.Clamp(Math.Round(value.A*opacity),0,255),value);
    }
    private static void RoundedRectangle(GraphicsPath path,RectangleF area,float radiusX,float radiusY)
    {
        float rx=Math.Clamp(radiusX,0,area.Width/2),ry=Math.Clamp(radiusY,0,area.Height/2);
        if(rx==0&&ry>0)rx=Math.Min(ry,area.Width/2);if(ry==0&&rx>0)ry=Math.Min(rx,area.Height/2);
        if(rx<=0||ry<=0){path.AddRectangle(area);return;}
        float w=rx*2,h=ry*2;
        path.AddArc(area.Left,area.Top,w,h,180,90);
        path.AddArc(area.Right-w,area.Top,w,h,270,90);
        path.AddArc(area.Right-w,area.Bottom-h,w,h,0,90);
        path.AddArc(area.Left,area.Bottom-h,w,h,90,90);path.CloseFigure();
    }
    private Brush ShapeBrush(ReaderVectorGradient? gradient,string? color,RectangleF area,double opacity)
    {
        if(contrast||gradient==null||area.Width<=0||area.Height<=0)return new SolidBrush(VectorColor(color,Color.Black,opacity));
        var key=(gradient,area,opacity);
        if(!gradients.TryGetValue(key,out var texture))
        {
            long estimate=(long)Math.Clamp((int)Math.Ceiling(area.Width),2,256)*Math.Clamp((int)Math.Ceiling(area.Height),2,256);
            if(gradientPixels+estimate>4_000_000)
            {
                Color fallback=Color.FromArgb(unchecked((int)gradient.Stops[^1].Color));
                return new SolidBrush(Color.FromArgb((int)Math.Round(fallback.A*opacity),fallback));
            }
            texture=ReaderGradientRaster.Render(gradient,area,opacity);gradients.Add(key,texture);gradientPixels+=estimate;
        }
        return ReaderGradientRaster.Brush(texture,area);
    }
    private static GraphicsPath? VectorPath(string kind,double[] coordinates,string? data)
    {
        var path=kind=="path"?ReaderSvgPath.Parse(data):new GraphicsPath();
        if(path==null)return null;
        var p=coordinates.Select(value=>(float)value).ToArray();
        try
        {
            switch(kind)
            {
                case "rect" when p.Length>=4:
                    if(p[2]>0&&p[3]>0)RoundedRectangle(path,new RectangleF(p[0],p[1],p[2],p[3]),p.Length>4?p[4]:0,p.Length>5?p[5]:0);break;
                case "circle" when p.Length==3:
                    if(p[2]>0)path.AddEllipse(p[0]-p[2],p[1]-p[2],2*p[2],2*p[2]);break;
                case "ellipse" when p.Length==4:
                    if(p[2]>0&&p[3]>0)path.AddEllipse(p[0]-p[2],p[1]-p[3],2*p[2],2*p[3]);break;
                case "line" when p.Length==4:path.AddLine(p[0],p[1],p[2],p[3]);break;
                case "polyline":case "polygon":
                    if(p.Length>=4&&p.Length%2==0)
                    {
                        var points=Enumerable.Range(0,p.Length/2).Select(i=>new PointF(p[2*i],p[2*i+1])).ToArray();
                        if(kind=="polygon"&&points.Length>=3)path.AddPolygon(points);else path.AddLines(points);
                    }
                    break;
            }
            return path;
        }
        catch(ArgumentException){path.Dispose();return null;}
    }
    private static void ApplyClips(Graphics graphics,ReaderVectorClip[]? clips,RectangleF? bounds)
    {
        foreach(var clip in clips??[])
        {
            if(clip.ObjectBounds!=bounds.HasValue)continue;
            using var region=new Region();region.MakeEmpty();
            if(bounds is {Width:<=0} or {Height:<=0}){graphics.SetClip(region,CombineMode.Intersect);continue;}
            foreach(var shape in clip.Shapes)
            {
                using var path=VectorPath(shape.Kind,shape.Coordinates,shape.Path);
                if(path==null||path.PointCount==0)continue;
                path.FillMode=shape.Rule=="evenodd"?FillMode.Alternate:FillMode.Winding;
                path.CloseAllFigures();
                using var transform=new Matrix((float)clip.Transform.A,(float)clip.Transform.B,(float)clip.Transform.C,
                    (float)clip.Transform.D,(float)clip.Transform.X,(float)clip.Transform.Y);
                using var local=new Matrix((float)shape.Transform.A,(float)shape.Transform.B,(float)shape.Transform.C,
                    (float)shape.Transform.D,(float)shape.Transform.X,(float)shape.Transform.Y);
                transform.Multiply(local,MatrixOrder.Prepend);
                if(bounds is {} box)
                {
                    using var units=new Matrix(box.Width,0,0,box.Height,box.X,box.Y);
                    transform.Multiply(units,MatrixOrder.Append);
                }
                if(!transform.IsInvertible)continue;
                try{path.Transform(transform);region.Union(path);}
                catch(ArgumentException){}
            }
            graphics.SetClip(region,CombineMode.Intersect);
        }
    }
    private void DrawShape(Graphics graphics,ReaderLayoutBlock block,float factor)
    {
        if(block.Shape is not {} shape)return;
        var saved=graphics.Save();graphics.ScaleTransform(factor,factor);
        if(page?.Fixed!=true)
        {
            ApplyClips(graphics,block.Style.Clips,null);
            if(!ApplyTransform(graphics,block.Style.Transform)){graphics.Restore(saved);return;}
            graphics.TranslateTransform((float)(block.Style.Left??0),(float)(block.Style.Top??0));
        }
        using var path=VectorPath(shape.Kind,shape.Coordinates,shape.Path);
        if(path==null){graphics.Restore(saved);return;}
        try
        {
            if(path.PointCount>0)
            {
                ApplyClips(graphics,block.Style.Clips,path.GetBounds());
                var paint=shape.Paint??new();
                path.FillMode=paint.Rule=="evenodd"?FillMode.Alternate:FillMode.Winding;
                if((shape.Fill!=null||shape.FillGradient!=null)&&shape.Kind!="line"&&paint.Opacity*paint.FillOpacity>0)
                {
                    using var brush=ShapeBrush(shape.FillGradient,shape.Fill,path.GetBounds(),paint.Opacity*paint.FillOpacity);
                    graphics.FillPath(brush,path);
                }
                if((shape.Stroke!=null||shape.StrokeGradient!=null)&&shape.StrokeWidth>0&&paint.Opacity*paint.StrokeOpacity>0)
                {
                    var bounds=path.GetBounds();bounds.Inflate((float)shape.StrokeWidth/2,(float)shape.StrokeWidth/2);
                    using var stroke=ShapeBrush(shape.StrokeGradient,shape.Stroke,bounds,paint.Opacity*paint.StrokeOpacity);
                    using var pen=new Pen(stroke,(float)shape.StrokeWidth)
                    {
                        LineJoin=paint.Join switch{"round"=>LineJoin.Round,"bevel"=>LineJoin.Bevel,_=>LineJoin.Miter},
                        StartCap=paint.Cap switch{"round"=>LineCap.Round,"square"=>LineCap.Square,_=>LineCap.Flat},
                        EndCap=paint.Cap switch{"round"=>LineCap.Round,"square"=>LineCap.Square,_=>LineCap.Flat}
                    };
                    graphics.DrawPath(pen,path);
                }
            }
        }
        catch(ArgumentException){}
        finally{graphics.Restore(saved);}
    }
    internal void ClearPage()
    {
        page=null;
        foreach(var item in controls){content.Controls.Remove(item.Control);item.Control.Dispose();}
        controls.Clear();foreach(var font in fonts)font.Dispose();fonts.Clear();
        embeddedFonts?.Dispose();embeddedFonts=null;
        foreach(var image in images.Values)image.Dispose();images.Clear();
        foreach(var texture in gradients.Values)texture.Dispose();gradients.Clear();gradientPixels=0;
        scroll.AutoScrollPosition=Point.Empty;content.Invalidate();
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing)ClearPage();base.Dispose(disposing);
    }
}
