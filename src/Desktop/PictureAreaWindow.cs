using MultiTunnelDL.Core;

internal sealed class PictureAreaWindow:Form
{
    private readonly NumericUpDown x=new(),y=new(),w=new(),h=new(),threshold=new();
    private readonly ComboBox effect=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=225};
    private readonly Label status=new(){AutoSize=true,MaximumSize=new Size(710,0)};
    private readonly PictureBox view=new(){Dock=DockStyle.Fill,SizeMode=PictureBoxSizeMode.Zoom,BackColor=Color.DimGray};
    private Point? origin;
    private bool editing;
    internal PixelBox Area=>new((int)x.Value,(int)y.Value,(int)w.Value,(int)h.Value);
    internal int Tolerance=>(int)threshold.Value;
    internal string Operation=>effect.SelectedIndex switch{1=>"cover",2=>"isolate",_=>"crop"};
    internal PictureAreaWindow(VisionFrame frame):this(frame,false,null){}
    internal PictureAreaWindow(VisionFrame frame,bool forId,PixelBox? initial):this(frame,forId,initial,false){}
    internal static PictureAreaWindow ForText(VisionFrame frame)=>new(frame,false,null,true);
    private PictureAreaWindow(VisionFrame frame,bool forId,PixelBox? initial,bool forText)
    {
        ServicesWindow.Style(this,I18n.Get("Image detail", "10370c280c3e"),new Size(795,600));
        FormBorderStyle=FormBorderStyle.Sizable;
        MinimumSize=new Size(420,320);
        var root=new TableLayoutPanel{ColumnCount=1,RowCount=5,Dock=DockStyle.Fill,Padding=new Padding(12)};
        for(int i=0;i<5;i++)root.RowStyles.Add(new RowStyle(i==2?SizeType.Percent:SizeType.AutoSize,100));
        Controls.Add(root);
        FlowLayoutPanel Row(int i){
            var row=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,TabIndex=i};
            root.Controls.Add(row,0,i);return row;
        }
        var options=Row(0);
        effect.Items.AddRange([I18n.Get("Cutting", "a7ee0740f7f1"),I18n.Get("Black cover", "37ff6217ae9e"),I18n.Get("Insulating the colored area", "ec609ade7a0f")]);
        DesktopAccess.Identify(effect,"areaMode",I18n.Get("Processing", "d0ead1cdd527"));
        effect.SelectedIndex=0;
        if(forId || forText){
            Text=forText?I18n.Get("Select text area in the original", "61fc48a61714"):I18n.Get("Select the original identifier", "816b0693aae2");
            effect.Visible=false;
            effect.Enabled=false;
        }
        options.Controls.Add(effect);
        options.Controls.Add(new Label{Text=I18n.Get("Drag into the image or change the four pixel values.", "61584fedff44"),AutoSize=true,Padding=new Padding(0,6,0,0)});
        var fields=Row(1);
        void Add(NumericUpDown box,string id,string title,int from,int to,int value){
            var group=new FlowLayoutPanel{FlowDirection=FlowDirection.TopDown,AutoSize=true,WrapContents=false};
            DesktopAccess.Identify(box,id,title+(" " + I18n.Get("In pixels", "a7bc164d035a")));
            box.Minimum=from;box.Maximum=to;box.Value=value;box.Width=98;
            group.Controls.Add(new Label{Text=title,AutoSize=true});group.Controls.Add(box);
            fields.Controls.Add(group);
            box.ValueChanged+=(_,_)=>UpdateArea();
        }
        Add(x,"areaX","Links",0,frame.Width-1,0);
        Add(y,"areaY",I18n.Get("Above", "0d7d94fb8e09"),0,frame.Height-1,0);
        Add(w,"areaWidth",I18n.Get("Width", "28240c279df6"),1,frame.Width,frame.Width);
        Add(h,"areaHeight",I18n.Get("Height", "a4d8c3470ca7"),1,frame.Height,frame.Height);
        Add(threshold,"areaTolerance","Farbtoleranz",0,96,24);
        if(forId || forText)threshold.Parent!.Visible=false;
        threshold.AccessibleName=I18n.Get("Colour tolerance 0 to 96", "fb55a7414401");
        var all=new Button{Text=I18n.Get("Full picture", "c0f3e76504a0"),Name="areaAll",AutoSize=true,Anchor=AnchorStyles.Bottom|AnchorStyles.Left};
        fields.Controls.Add(all);
        all.Click+=(_,_)=>SelectArea(new(0,0,frame.Width,frame.Height));
        view.Image=VisionWindow.BitmapFrom(frame);
        view.AccessibleName=I18n.Get("Selection with frame and center", "b6768a491118");
        view.AccessibleRole=AccessibleRole.Graphic;
        root.Controls.Add(view,0,2);
        DesktopAccess.Status(status,"areaStatus",I18n.Get("Marked region", "9cfd2a5367c3"));
        root.Controls.Add(status,0,3);
        var actions=Row(4);
        var apply=new Button{AutoSize=true,Name="areaApply",Text=forText?I18n.Get("Recognize text in the area", "5d4df5ca388c"):forId?I18n.Get("Reading identifier", "77838b06b951"):I18n.Get("Take over the preview", "e467b0facfd5"),DialogResult=DialogResult.OK};
        var close=new Button{AutoSize=true,Name="areaCancel",Text=I18n.Get("Cancel", "f7ff1178af20"),DialogResult=DialogResult.Cancel};
        actions.Controls.AddRange([apply,close]);CancelButton=close;
        DesktopAccess.Dialog(this,root,new Size(744,565),options,fields,actions);
        effect.SelectedIndexChanged+=(_,_)=>UpdateArea();
        Rectangle Display(){
            double scale=Math.Min((double)view.ClientSize.Width/frame.Width,(double)view.ClientSize.Height/frame.Height);
            int width=Math.Max(1,(int)(frame.Width*scale)),height=Math.Max(1,(int)(frame.Height*scale));
            return new((view.ClientSize.Width-width)/2,(view.ClientSize.Height-height)/2,width,height);
        }
        Point Pixel(Point p){
            var box=Display();
            return new((int)Math.Clamp(Math.Floor((p.X-box.X)*(double)frame.Width/box.Width),0,frame.Width-1),
                (int)Math.Clamp(Math.Floor((p.Y-box.Y)*(double)frame.Height/box.Height),0,frame.Height-1));
        }
        void Mark(Point p){
            if(origin is not Point first)return;
            var end=Pixel(p);
            SelectArea(new(Math.Min(first.X,end.X),Math.Min(first.Y,end.Y),Math.Abs(first.X-end.X)+1,Math.Abs(first.Y-end.Y)+1));
        }
        view.MouseDown+=(_,e)=>{
            if(e.Button!=MouseButtons.Left || !Display().Contains(e.Location))return;
            origin=Pixel(e.Location);view.Capture=true;Mark(e.Location);
        };
        view.MouseMove+=(_,e)=>{if(e.Button==MouseButtons.Left)Mark(e.Location);};
        view.MouseUp+=(_,e)=>{if(e.Button==MouseButtons.Left){Mark(e.Location);origin=null;view.Capture=false;}};
        view.MouseCaptureChanged+=(_,_)=>{if(!view.Capture)origin=null;};
        view.Paint+=(_,e)=>{
            var r=Display();var a=Area;
            int left=r.Left+a.X*r.Width/frame.Width,top=r.Top+a.Y*r.Height/frame.Height;
            int width=Math.Max(1,a.Width*r.Width/frame.Width),height=Math.Max(1,a.Height*r.Height/frame.Height);
            if(Operation=="cover")e.Graphics.FillRectangle(Brushes.Black,left,top,width,height);
            using var edge=new Pen(Color.Black,3);
            e.Graphics.DrawRectangle(edge,left,top,width-1,height-1);
            e.Graphics.DrawRectangle(Pens.White,left,top,width-1,height-1);
            if(Operation=="isolate"){
                int cx=left+width/2,cy=top+height/2;
                e.Graphics.DrawEllipse(edge,cx-5,cy-5,10,10);
                e.Graphics.DrawEllipse(Pens.White,cx-5,cy-5,10,10);
            }
        };
        void SelectArea(PixelBox b){
            editing=true;
            x.Value=b.X;y.Value=b.Y;w.Maximum=frame.Width-b.X;h.Maximum=frame.Height-b.Y;
            w.Value=b.Width;h.Value=b.Height;
            editing=false;UpdateArea();
        }
        void UpdateArea(){
            if(editing)return;
            editing=true;
            w.Maximum=frame.Width-x.Value;h.Maximum=frame.Height-y.Value;
            threshold.Enabled=Operation=="isolate";
            var a=Area;
            status.Text=$"{I18n.Get("Ab", "7b5091c54cc9")}{a.X}, {a.Y}) · {a.Width} × {a.Height} von {frame.Width} × {frame.Height} {I18n.Get("pixels.", "275b8904cd64")} "+(Operation switch{
                "cover"=>I18n.Get("The result is that the rectangle becomes black overlappingly and carefully checked before storage.", "3875571b3821"),
                "isolate"=>I18n.Get("Keep only connected pixels of similar color as in the frame center.", "8a050b0632ef"),
                _=>forText?I18n.Get("Only recognize text within the frame. Select the border around the lines.", "7ff8eafd3139"):
                    forId?I18n.Get("Mark a line with capitals, numerals and hyphens.", "e9f3725c1b57"):I18n.Get("Only the marked part in the preview.", "af62657a5c0a")
            });
            view.Invalidate();editing=false;
        }
        if(initial!=null)SelectArea(initial);else UpdateArea();
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing && !IsDisposed){var b=view.Image;view.Image=null;b?.Dispose();}
        base.Dispose(disposing);
    }
}
