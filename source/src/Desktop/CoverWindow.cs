using MultiTunnelDL.Core;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

internal sealed class CoverWindow:Form
{
    private readonly TextBox title=new(){Dock=DockStyle.Fill,MaxLength=48,TabIndex=0,PlaceholderText=I18n.Get("Title of the collection", "caa4497c550c")};
    private readonly TextBox subtitle=new(){Dock=DockStyle.Fill,MaxLength=64,TabIndex=1,PlaceholderText=I18n.Get("Subtitle or band number", "37ab92154d9c")};
    private readonly ComboBox style=new(){Width=180,DropDownStyle=ComboBoxStyle.DropDownList};
    private readonly ComboBox shape=new(){Width=200,DropDownStyle=ComboBoxStyle.DropDownList};
    private readonly PictureBox preview=new(){SizeMode=PictureBoxSizeMode.Zoom,Dock=DockStyle.Fill,AccessibleRole=AccessibleRole.Graphic};
    private readonly Button create=new(){Text=I18n.Get("Create & Preview", "1a75cf585523"),Name="coverCreate",AutoSize=true};
    private readonly Button save=new(){Text=I18n.Get("Save as &PNG …", "1af61d9bddcf"),Name="coverSave",AutoSize=true,Enabled=false};
    private readonly Label note=new(){AutoSize=true,UseMnemonic=false,MaximumSize=new Size(690,0)};
    internal CoverWindow():this(null,null){}
    internal CoverWindow(string? initial,string? hint)
    {
        ServicesWindow.Style(this,I18n.Get("Design cover · Local templates", "19265844822a"),new Size(750,720));
        FormBorderStyle=FormBorderStyle.Sizable;
        MinimumSize=new Size(395,345);
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=7,Padding=new Padding(12)};
        for(int i=0;i<7;i++)root.RowStyles.Add(new RowStyle(i==4?SizeType.Percent:SizeType.AutoSize,100));
        Controls.Add(root);
        root.Controls.Add(new Label{Text=I18n.Get("The preview is made of text and shapes, and no image model is called.", "6250e1639887"),AutoSize=true,MaximumSize=new Size(640,0)},0,0);
        DesktopAccess.Identify(title,"coverTitle",I18n.Get("Title of the collection", "caa4497c550c"));
        DesktopAccess.Identify(subtitle,"coverSubtitle",I18n.Get("Subtitle or band number", "37ab92154d9c"));
        DesktopAccess.Identify(style,"coverStyle",I18n.Get("Motive", "3653ba4464d1"));
        DesktopAccess.Identify(shape,"coverShape","Format");
        DesktopAccess.Identify(preview,"coverPreview",I18n.Get("Preview of the cover image", "c6c697df72ce"));
        DesktopAccess.Status(note,"coverStatus",I18n.Get("Title image", "d9f5152ca61a"));
        root.Controls.Add(title,0,1);root.Controls.Add(subtitle,0,2);
        style.Items.AddRange([I18n.Get("Recorded record", "90f91880890c"),I18n.Get("Mountain Lake", "ef40f516c743"),I18n.Get("Book spines", "3924556d4487")]);
        shape.Items.AddRange([I18n.Get("Square · 1024 × 1024", "513c4e6f6d85"),I18n.Get("Transparent · 1600 × 900", "254cf0d48c6c")]);
        shape.SelectedIndex=style.SelectedIndex=0;
        var tools=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,TabIndex=2};
        tools.Controls.AddRange([style,shape,create]);
        root.Controls.Add(tools,0,3);
        root.Controls.Add(preview,0,4);
        root.Controls.Add(note,0,5);
        var end=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,TabIndex=3};
        var close=new Button{AutoSize=true,Text=I18n.Get("Close", "b808f6e97075"),DialogResult=DialogResult.Cancel};
        end.Controls.AddRange([save,close]);
        root.Controls.Add(end,0,6);
        DesktopAccess.Dialog(this,root,new Size(710,575),title,subtitle,tools,end);
        CancelButton=close;AcceptButton=create;
        create.Click+=(_,_)=>DrawCover();
        save.Click+=(_,_)=>{
            if(preview.Image==null)return;
            using var picker=new SaveFileDialog{Filter="PNG|*.png",FileName="Titelbild.png",DefaultExt="png"};
            if(picker.ShowDialog(this)!=DialogResult.OK)return;
            try{
                AiPreferences.RequireLocal();
                VisionWindow.WriteCopy(preview.Image,picker.FileName);
                note.Text=I18n.Get("Title image saved as a new file.", "d84b667fbf27");
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or FormatException or ArgumentException or System.Runtime.InteropServices.ExternalException)
            {note.Text=I18n.Get("Not possible to save. Check local sharing, new filenames and destination folders.", "852e8c20f664");}
        };
        void Changed(object? _,EventArgs e){
            if(preview.Image!=null){
                ClearPreview();
                note.Text=I18n.Get("Enter changed. Please re-create the preview.", "b3a2a1cf42c2");
            }
        }
        title.TextChanged+=Changed;subtitle.TextChanged+=Changed;
        style.SelectedIndexChanged+=Changed;shape.SelectedIndexChanged+=Changed;
        bool allowed=!AiPreferences.Load().LocalDisabled;
        create.Enabled=allowed;
        note.Text=allowed?I18n.Get("Enter the title and select the subject. The original remains unchanged.", "31f2ae361de3"):I18n.Get("Local AI and its templates are blocked.", "a429cee9b90f");
        if(allowed && initial!=null){
            title.Text=initial;subtitle.Text=hint??"";
            Shown+=(_,_)=>DrawCover();
        }
    }

    private void ClearPreview(){
        var old=preview.Image;
        preview.Image=null;old?.Dispose();save.Enabled=false;
        preview.AccessibleName=I18n.Get("Preview of the cover image", "c6c697df72ce");
    }

    private void DrawCover(){
        ClearPreview();
        try{
            var image=Compose(title.Text,subtitle.Text,style.SelectedIndex,shape.SelectedIndex==1);
            preview.Image=image;
            save.Enabled=true;
            preview.AccessibleName=$"{style.Text} · {title.Text} · {subtitle.Text}";
            note.Text=$"{image.Width} × {image.Height} Pixel · {style.Text} {I18n.Get("· Preview in memory.", "6ac79768834e")}";
        }
        catch(FormatException e){note.Text=I18n.Display(e.Message);}
    }

    internal static Bitmap Compose(string heading,string line,int theme,bool wide)
    {
        AiPreferences.RequireLocal();
        heading=heading.Trim();line=line.Trim();
        if(heading.Length is 0 or >48 || line.Length>64 || theme is <0 or >2 || heading.Any(char.IsControl) || line.Any(char.IsControl))
            throw new FormatException(I18n.Get("Please enter a title with 1 to 48 characters and a maximum of 64 characters as subtitles.", "3cd36e44f821"));
        int w=wide?1600:1024,h=wide?900:1024;
        var bitmap=new Bitmap(w,h,PixelFormat.Format32bppArgb);
        try{
            using var g=Graphics.FromImage(bitmap);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            var palette=theme switch{
                0=>(0x16132C,0x413484,0xFF9356,0xFEE7BF),
                1=>(0x071D38,0x166784,0xFFCE88,0x7DE4CA),
                _=>(0x311527,0x973948,0xFFC967,0xFBEDD2)
            };
            static Color Rgb(int value)=>Color.FromArgb(unchecked((int)0xff000000)|value);
            using var back=new LinearGradientBrush(new Rectangle(0,0,w,h),Rgb(palette.Item1),Rgb(palette.Item2),66f);
            using var ink=new SolidBrush(Rgb(palette.Item1));
            using var accent=new SolidBrush(Rgb(palette.Item3));
            using var secondary=new SolidBrush(Rgb(palette.Item4));
            g.FillRectangle(back,0,0,w,h);
            int side=wide?80:66,top=wide?80:64;
            if(theme==0){
                int radius=wide?485:390,cx=w-side-radius/2,cy=h-20;
                g.FillEllipse(ink,cx-radius,cy-radius,radius*2,radius*2);
                using var ring=new Pen(Color.FromArgb(115,secondary.Color),2);
                for(int r=radius-16;r>radius/3;r-=10)g.DrawEllipse(ring,cx-r,cy-r,r*2,r*2);
                int lp=radius/3;
                g.FillEllipse(accent,cx-lp,cy-lp,lp*2,lp*2);
                g.FillEllipse(ink,cx-18,cy-18,36,36);
                using var arm=new Pen(secondary.Color,14){StartCap=LineCap.Round,EndCap=LineCap.Round};
                g.DrawLines(arm,new Point[]{new(w-side,h-90),new(w-side,cy-radius+98),new(cx+80,cy-radius+166)});
            }
            else if(theme==1){
                int cx=w*74/100,cy=h*63/100;
                g.FillEllipse(accent,cx-116,cy-116,232,232);
                g.FillPolygon(secondary,new Point[]{new(0,h),new(0,h*64/100),new(w/5,h*72/100),new(w/2,h/2),new(w*68/100,h*66/100),new(w*92/100,h*55/100),new(w,h*61/100),new(w,h)});
                g.FillPolygon(ink,new Point[]{new(0,h),new(0,h*70/100),new(w/4,h*79/100),new(w*52/100,h*65/100),new(w*74/100,h*75/100),new(w,h*62/100),new(w,h)});
                for(int i=0;i<15;i++)g.FillRectangle(i%4==0?accent:secondary,(cx-148+i*53)%w,h*82/100+i*10,20+(i*37)%110,2);
            }
            else{
                int spine=(w-side*2)/12;
                for(int i=0;i<12;i++){
                    int x=side+spine*i,y=h*54/100+(i*61)%153;
                    var brush=(i%3) switch{0=>ink,1=>secondary,_=>accent};
                    g.FillRectangle(brush,x,y,spine-9,h-y);
                    var stripe=brush==ink?secondary:ink;
                    g.FillRectangle(stripe,x+9,y+14,spine-27,4);
                    g.FillRectangle(stripe,x+9,y+26,spine-27,4);
                    g.FillEllipse(stripe,x+spine/2-12,h-65,16,16);
                }
            }
            g.FillRectangle(accent,side,top,92,8);
            void DrawText(string value,float start,float height,float maxSize,Brush color,FontStyle fontStyle){
                if(value=="")return;
                var bounds=new RectangleF(side-5,start,w-side*2,height);
                using var format=new StringFormat{Trimming=StringTrimming.None,FormatFlags=StringFormatFlags.LineLimit};
                for(float size=maxSize;size>=18;size-=2){
                    using var font=new Font("Segoe UI",size,fontStyle,GraphicsUnit.Pixel);
                    var measured=g.MeasureString(value,font,bounds.Size,format,out var used,out _);
                    if(used<value.Length || measured.Height>height || measured.Width>bounds.Width)continue;
                    g.DrawString(value,font,color,bounds,format);return;
                }
                throw new FormatException(I18n.Get("For the selected format, please shorten the text.", "a1a411b27713"));
            }
            DrawText(heading,top+36,h*.25f,wide?100:92,Brushes.White,FontStyle.Bold);
            DrawText(line,top+h*.30f,h*.095f,wide?42:38,Brushes.White,FontStyle.Regular);
            return bitmap;
        }
        catch{bitmap.Dispose();throw;}
    }

    protected override void Dispose(bool disposing){
        if(disposing && !IsDisposed)ClearPreview();
        base.Dispose(disposing);
    }
}
