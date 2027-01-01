using System.Runtime.InteropServices;

internal sealed partial class TheaterPlayer
{
    private readonly nint videoParent;
    // At 50 Hz, two blocking mpv overlay commands compete with screenshot-raw
    // for the video thread. Present the enhanced frames on a separate child.
    private sealed class FastVideoSurface : Control
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Dib {
            internal uint size;
            internal int width,height;
            internal ushort planes,bits;
            internal uint compression,bytes;
            internal int x,y;
            internal uint used,important;
        }
        [DllImport("user32.dll")] static extern nint GetDC(nint window);
        [DllImport("user32.dll")] static extern int ReleaseDC(nint window,nint dc);
        [DllImport("gdi32.dll")] static extern int StretchDIBits(nint dc,int x,int y,int w,int h,int sx,int sy,int sw,int sh,nint pixels,ref Dib info,uint mode,uint op);
        [DllImport("user32.dll")] static extern bool SetWindowPos(nint hwnd,nint top,int x,int y,int w,int h,uint flags);
        private readonly object gate=new();
        private nint target;
        private volatile bool desired;
        private volatile RectangleBox? next;
        private sealed record RectangleBox(Rectangle Region);
        internal FastVideoSurface(Control host){
            SetStyle(ControlStyles.Opaque|ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint,true);
            SetStyle(ControlStyles.Selectable,false);
            TabStop=false;Enabled=false;Visible=false;
            host.Controls.Add(this);
            _=Handle;
        }
        protected override void OnHandleCreated(EventArgs e){
            base.OnHandleCreated(e);
            lock(gate)target=Handle;
        }
        protected override void OnHandleDestroyed(EventArgs e){
            lock(gate)target=0;
            base.OnHandleDestroyed(e);
        }
        protected override void OnPaint(PaintEventArgs e){}
        private void RefreshLayer(){
            if(IsDisposed || Disposing)return;
            var box=next;
            if(!desired || box==null || LocalSessionGuard.Covered){Visible=false;return;}
            Bounds=box.Region;
            Visible=true;
            SetWindowPos(Handle,0,0,0,0,0,0x13);
        }
        internal void HideFrame(){
            if(!desired)return;
            desired=false;
            if(IsHandleCreated)BeginInvoke(RefreshLayer);
        }
        internal void ShowNative(Rectangle region){
            if(desired && next?.Region==region)return;
            next=new(region);desired=true;
            if(IsHandleCreated)BeginInvoke(RefreshLayer);
        }
        internal bool DrawFrame(nint data,int width,int height,Rectangle region){
            if(!desired || next?.Region!=region){
                next=new(region);desired=true;
                if(!IsHandleCreated)return false;
                BeginInvoke(RefreshLayer);
            }
            lock(gate){
                if(target==0 || LocalSessionGuard.Covered)return false;
                nint dc=GetDC(target);
                if(dc==0)return false;
                try{
                    var info=new Dib{size=40,width=width,height=-height,planes=1,bits=32};
                    return StretchDIBits(dc,0,0,region.Width,region.Height,0,0,width,height,data,ref info,0,0x00cc0020)>0;
                }finally{ReleaseDC(target,dc);}
            }
        }
    }
}