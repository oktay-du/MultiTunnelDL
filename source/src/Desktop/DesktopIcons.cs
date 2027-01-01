using System.Drawing.Drawing2D;

// Single-stroke icons at any DPI, including systems without Segoe MDL2 Assets.
internal static class DesktopIcons
{
    internal static bool Draw(Graphics g,string glyph,Rectangle box,Color color)
    {
        var state=g.Save();
        try
        {
            float size=Math.Min(21,Math.Min(box.Width,box.Height));
            g.TranslateTransform(box.X+(box.Width-size)/2,box.Y+(box.Height-size)/2);
            g.ScaleTransform(size/24,size/24);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using var p=new Pen(color,1.85f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
            void Path(params Point[] points)=>g.DrawLines(p,points);
            void Circle(int x,int y,int r)=>g.DrawEllipse(p,x-r,y-r,r*2,r*2);
            switch(glyph)
            {
                case "down":Path(new(5,9),new(12,16),new(19,9));break;
                case "\uE896":case "\uE8B5":
                    g.DrawLine(p,12,3,12,15);Path(new(6,10),new(12,16),new(18,10));
                    Path(new(3,16),new(3,21),new(21,21),new(21,16));break;
                case "\uE80F":Path(new(2,11),new(12,3),new(22,11));Path(new(5,9),new(5,21),new(10,21),new(10,15),new(14,15),new(14,21),new(19,21),new(19,9));break;
                case "\uE72E":Path(new(12,2),new(3,6),new(4,14),new(7,18),new(12,22),new(17,18),new(20,14),new(21,6),new(12,2));break;
                case "\uE721":Circle(10,10,7);g.DrawLine(p,15,15,22,22);break;
                case "\uE898":g.DrawRectangle(p,3,4,5,16);g.DrawLine(p,12,4,12,20);g.DrawLine(p,16,4,21,20);break;
                case "\uE714":g.DrawRectangle(p,2,4,20,14);g.DrawLine(p,8,21,16,21);Path(new(10,8),new(15,11),new(10,14),new(10,8));break;
                case "\uE90A":Path(new(4,4),new(21,4),new(21,17),new(10,17),new(4,21),new(4,4));g.DrawLine(p,8,9,17,9);g.DrawLine(p,8,12,14,12);break;
                case "\uE774":Circle(12,12,10);g.DrawEllipse(p,8,2,8,20);g.DrawLine(p,2,12,22,12);break;
                case "\uE968":case "\uE72D":Circle(5,12,3);Circle(18,5,3);Circle(18,19,3);g.DrawLine(p,8,11,15,6);g.DrawLine(p,8,13,15,18);break;
                case "\uE74C":foreach(int x in new[]{3,14})foreach(int y in new[]{3,14})g.DrawRectangle(p,x,y,7,7);break;
                case "\uE713":Circle(12,12,7);Circle(12,12,3);g.TranslateTransform(12,12);for(int i=0;i<8;i++){g.DrawLine(p,0,7,0,10);g.RotateTransform(45);}break;
                case "\uE77B":Circle(12,7,4);g.DrawArc(p,4,14,16,14,180,180);break;
                case "\uE712":foreach(int x in new[]{5,12,19})Circle(x,12,1);break;
                case "\uE710":g.DrawLine(p,12,4,12,20);g.DrawLine(p,4,12,20,12);break;
                case "\uE769":g.DrawRectangle(p,6,4,3,16);g.DrawRectangle(p,15,4,3,16);break;
                case "\uE768":Path(new(6,3),new(20,12),new(6,21),new(6,3));break;
                case "\uE8AB":g.DrawArc(p,4,4,16,16,0,290);Path(new(15,2),new(19,6),new(13,7));break;
                case "\uE74D":g.DrawLine(p,3,6,21,6);g.DrawLine(p,9,3,15,3);Path(new(6,6),new(7,21),new(17,21),new(18,6));break;
                case "\uE8B3":g.DrawRectangle(p,3,3,18,18);Path(new(7,12),new(11,16),new(17,8));break;
                case "\uE700":foreach(int y in new[]{5,12,19})g.DrawLine(p,3,y,21,y);break;
                case "\uE77F":g.DrawRectangle(p,5,5,14,16);g.DrawRectangle(p,9,3,6,4);break;
                case "\uE711":g.DrawLine(p,5,5,19,19);g.DrawLine(p,5,19,19,5);break;
                case "\uE8A7":Path(new(6,10),new(12,4),new(18,10));g.DrawLine(p,12,4,12,17);g.DrawLine(p,4,21,20,21);break;
                case "\uE90F":g.DrawArc(p,11,2,11,11,-10,280);g.DrawLine(p,12,12,4,20);break;
                default:return false;
            }
            return true;
        }
        finally{g.Restore(state);}
    }
}
