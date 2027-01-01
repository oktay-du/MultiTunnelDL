using System.Diagnostics;

// Fixed cells. Only their brightness and the newly reached cell change on a tick.
internal sealed class MatrixRain:Control
{
    const string Glyphs="01ABCDEF23456789<>+/:";
    readonly System.Windows.Forms.Timer pulse=new(){Interval=110};
    readonly Font glyph=new(FontFamily.GenericMonospace,11,FontStyle.Regular,GraphicsUnit.Pixel);
    readonly List<(int speed,int offset,int seed)> columns=[];
    readonly Process process=Process.GetCurrentProcess();
    bool showing;
    long tick,stamp=Environment.TickCount64,busyUntil;
    double cpu;
    internal MatrixRain()
    {
        Dock=DockStyle.Fill;Margin=new Padding(12,0,12,0);
        SetStyle(ControlStyles.Selectable,false);
        DoubleBuffered=true;TabStop=false;AccessibleRole=AccessibleRole.None;
        pulse.Tick+=(_,_)=>{
            if(FindForm()?.WindowState==FormWindowState.Minimized)return;
            var now=Environment.TickCount64;
            if(!EnabledForView()){
                if(showing){showing=false;Invalidate();}
                return;
            }
            showing=true;
            if(now-stamp>=1000){
                process.Refresh();
                var total=process.TotalProcessorTime.TotalMilliseconds;
                if(cpu>0 && (total-cpu)/(now-stamp)>0.8)busyUntil=now+1600;
                cpu=total;stamp=now;
            }
            if(now>=busyUntil){tick++;Invalidate();}
        };
        pulse.Start();
    }
    [System.Runtime.InteropServices.DllImport("user32.dll",EntryPoint="SystemParametersInfoW")]
    static extern bool SystemParametersInfo(uint action,uint param,out int value,uint flags);
    // SPI_GETCLIENTAREAANIMATION is independent of the menu fade preference.
    static bool SystemMotion()=>!SystemParametersInfo(0x1042,0,out var enabled,0) || enabled!=0;
    static bool EffectsAllowed()=>DesktopAppearance.Current is {Style:"matrix",MatrixEffect:true,ReduceMotion:false,Contrast:false}
        && SystemMotion();
    bool EnabledForView()=>Visible && FindForm()?.WindowState!=FormWindowState.Minimized && EffectsAllowed();
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(DesktopAppearance.Current.Canvas);
        if(!EnabledForView())return;
        int rows=Height/13,cols=Width/15;
        if(rows<1)return;
        while(columns.Count<cols)columns.Add((Random.Shared.Next(1,4),Random.Shared.Next(80),Random.Shared.Next(10000)));
        for(int x=0;x<cols;x++){
            var c=columns[x];
            var step=tick/c.speed+c.offset;
            int head=(int)(step%(rows+6));
            for(int y=0;y<rows;y++){
                int age=head-y;
                if(age<0 || age>5)continue;
                var ch=Glyphs[(int)((c.seed+(step-age)*13)%Glyphs.Length)];
                int v=(int)((age==0?175:102-age*17)*Math.Min(1,Math.Min(x+1,cols-x)/6f));
                TextRenderer.DrawText(e.Graphics,ch.ToString(),glyph,new Point(x*15,y*13),Color.FromArgb(v/4,v,v*2/3),TextFormatFlags.NoPadding);
            }
        }
    }
    protected override void Dispose(bool disposing){
        if(disposing){pulse.Dispose();glyph.Dispose();process.Dispose();}
        base.Dispose(disposing);
    }
}
