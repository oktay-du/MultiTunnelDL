using System.Drawing.Drawing2D;
using MultiTunnelDL.Core;

internal sealed class TheaterPoster : Button
{
    private Bitmap? cover;
    private string caption="",details="",badge="";
    private float fraction;
    [System.ComponentModel.DefaultValue(false)]
    internal bool Wide{get;init;}
    [System.ComponentModel.DefaultValue(false)]
    internal bool Compact{get;init;}
    [System.ComponentModel.DefaultValue(false)]
    internal bool Selected{get;set;}
    internal TheaterPoster()
    {
        DoubleBuffered=true;UseMnemonic=false;
        FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;
        Cursor=Cursors.Hand;
        AccessibleRole=AccessibleRole.PushButton;
        Margin=new Padding(5);UseVisualStyleBackColor=false;
    }
    internal void SetCaption(string title,string meta,string label,float progress)
    {
        caption=title;details=meta;badge=label;fraction=Math.Clamp(progress,0f,1f);
        AccessibleName=string.Join(" · ",new[]{title,meta,label}.Where(x=>!string.IsNullOrWhiteSpace(x)));
        AccessibleDescription=Wide?I18n.Get("Opening the selection", "d47d3ef52880"):I18n.Get("Select to view the details", "301ad00b9f0b");
        Invalidate();
    }
    internal void Cover(Bitmap? image)
    {
        cover?.Dispose();
        cover=image;Invalidate();
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing)cover?.Dispose();
        base.Dispose(disposing);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        var r=ClientRectangle;
        if(r.Width<5||r.Height<5)return;
        var theme=DesktopAppearance.Current;
        var hc=theme.Contrast;
        bool hot=Focused||Selected||ClientRectangle.Contains(PointToClient(MousePosition));
        Color color=hc?SystemColors.WindowText:theme.Accent;
        Color text=hc?SystemColors.WindowText:theme.Text;
        Color sub=hc?text:theme.Muted;
        g.Clear(BackColor);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        var small=Font;
        using var big=new Font(Font.FontFamily,Font.Size*(Wide?1.85f:1f),FontStyle.Bold);
        int strip=Compact?0:small.Height*2+18;
        Rectangle art=Wide?r:Compact?new Rectangle(0,0,r.Height,r.Height):new Rectangle(0,0,r.Width,Math.Max(4,r.Height-strip));
        if(!hc)
        {
            int seed=0;foreach(char c in caption)seed=(seed*31+c)&255;
            using var wall=new LinearGradientBrush(art,DesktopAppearance.Blend(theme.Raised,theme.Accent,.08f+seed%25/100f),theme.Surface,45f);
            g.FillRectangle(wall,art);
        }
        if(cover!=null)
        {
            float scale=Math.Max((float)art.Width/cover.Width,(float)art.Height/cover.Height);
            int w=Math.Max(1,(int)(art.Width/scale)),h=Math.Max(1,(int)(art.Height/scale));
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.DrawImage(cover,art,new Rectangle((cover.Width-w)/2,(cover.Height-h)/2,w,h),GraphicsUnit.Pixel);
        }
        else if(!Wide && caption.Length>0)
        {
            using var initials=new Font(Font.FontFamily,Font.Size*(Compact?1.65f:3f),FontStyle.Bold);
            TextRenderer.DrawText(g,System.Globalization.StringInfo.GetNextTextElement(caption),initials,art,color,
                TextFormatFlags.VerticalCenter|TextFormatFlags.HorizontalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix);
        }
        if(Wide)
        {
            using var shade=new LinearGradientBrush(r,hc?BackColor:Color.FromArgb(250,theme.Canvas),hc?BackColor:Color.FromArgb(45,theme.Canvas),0f);
            g.FillRectangle(shade,r);
        }
        int left=Wide?25:Compact?art.Right+10:6;
        int top=Wide?Math.Max(4,(Height-big.Height-2*small.Height-16)/2):Compact?6:art.Bottom+7;
        void Write(string s,Font font,Color pen,int y,int width)
        {
            TextRenderer.DrawText(g,s,font,new Rectangle(left,y,Math.Max(1,width),font.Height+3),pen,
                TextFormatFlags.NoPrefix|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
        }
        int available=r.Width-left-9;
        if(Wide){Write(badge,small,color,top,available);top+=small.Height+6;}
        else if(!Compact && badge.Length>0)
        {
            var box=new Rectangle(6,6,Math.Min(art.Width-12,TextRenderer.MeasureText(badge,small).Width+12),small.Height+7);
            using var fill=new SolidBrush(hc?SystemColors.Window:Color.FromArgb(215,theme.Canvas));
            g.FillRectangle(fill,box);
            TextRenderer.DrawText(g,badge,small,box,text,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|
                TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix|TextFormatFlags.EndEllipsis);
        }
        Write(caption,big,text,top,available);
        Write(details,small,sub,top+big.Height+3,available);
        if(fraction>0)
        {
            int y=Wide?Height-9:Compact?Height-5:art.Bottom-4;
            using var brush=new SolidBrush(color);
            g.FillRectangle(brush,0,y,Math.Max(2,(int)(Width*fraction)),4);
        }
        if(hot)
        {
            using var border=new Pen(color,Focused?3:2);
            g.DrawRectangle(border,2,2,Width-4,Height-4);
        }
    }
}