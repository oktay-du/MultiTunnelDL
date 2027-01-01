using System.Globalization;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using MultiTunnelDL.Core;

internal sealed partial class TheaterPlayer
{
    [UnmanagedFunctionPointer(C)] private delegate nint ReadString(nint ctx,[MarshalAs(Utf8)]string key);
    [UnmanagedFunctionPointer(C)] private delegate void Free(nint ptr);
    [UnmanagedFunctionPointer(C)] private delegate int Capture(nint ctx,nint values,out Node node);
    [UnmanagedFunctionPointer(C)] private delegate void Clear(ref Node node);
    [StructLayout(LayoutKind.Sequential)] private struct Node{public long Data;public int Format;}
    [StructLayout(LayoutKind.Sequential)] private struct NodeMap{public int Count;public nint Values,Keys;}
    [StructLayout(LayoutKind.Sequential)] private struct Blob{public nint Data;public nuint Length;}
    private string Value(string key)
    {
        if(handle==0)return "";
        var ptr=Fn<ReadString>("get_property_string")(handle,key);
        if(ptr==0)return "";
        try{return TvLibrary.Title(Marshal.PtrToStringUTF8(ptr),72);}
        finally{Fn<Free>("free")(ptr);}
    }
    internal Bitmap Snapshot(bool rendered=false)
    {
        if(!HasVideo || handle==0 || LocalSessionGuard.Covered)throw new IOException(I18n.Get("No visible video image.", "d530bcd3162c"));
        if(rendered && rtx?.LiveSnapshot() is {} output)return output;
        var bytes=CapturePixels(handle,rendered || MotionBound?"window":"video",null,out int w,out int h);
        var snapshot=new Bitmap(w,h,PixelFormat.Format32bppRgb);
        try
        {
            var dst=snapshot.LockBits(new Rectangle(0,0,w,h),ImageLockMode.WriteOnly,snapshot.PixelFormat);
            try
            {
                for(int y=0;y<h;y++)Marshal.Copy(bytes,y*w*4,dst.Scan0+y*dst.Stride,w*4);
            }
            finally{snapshot.UnlockBits(dst);}
            return snapshot;
        }
        catch{snapshot.Dispose();throw;}
    }
    [DllImport("ntdll.dll",EntryPoint="RtlMoveMemory")]
    private static extern void CopyPixels(nint destination,nint source,nuint bytes);
    private static byte[] CapturePixels(nint ctx,string kind,byte[]? reuse,out int w,out int h,
        nint destination=0,int capacity=0)
    {
        string[] cmd=["screenshot-raw",kind,"bgr0"];
        nint[] args=new nint[cmd.Length+1];
        nint addr=Marshal.AllocHGlobal(IntPtr.Size*args.Length);
        Node result=default;
        try
        {
            for(int i=0;i<cmd.Length;i++)args[i]=Marshal.StringToCoTaskMemUTF8(cmd[i]);
            Marshal.Copy(args,0,addr,args.Length);
            if(Fn<Capture>("command_ret")(ctx,addr,out result)<0 || result.Format!=8 || result.Data==0)
                throw new IOException(I18n.Get("Single image is not available right now.", "b90e842e512c"));
            var map=Marshal.PtrToStructure<NodeMap>((nint)result.Data);
            if(map.Count is <4 or >24 || map.Values==0 || map.Keys==0)throw new InvalidDataException();
            w=0;h=0;int stride=0;Blob bytes=default;
            for(int i=0;i<map.Count;i++)
            {
                var key=Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(map.Keys,i*IntPtr.Size));
                var val=Marshal.PtrToStructure<Node>(map.Values+Marshal.SizeOf<Node>()*i);
                if(key=="w" && val.Format==4)w=checked((int)val.Data);
                if(key=="h" && val.Format==4)h=checked((int)val.Data);
                if(key=="stride" && val.Format==4)stride=checked((int)val.Data);
                if(key=="data" && val.Format==9 && val.Data!=0)bytes=Marshal.PtrToStructure<Blob>((nint)val.Data);
            }
            if(w is <1 or >8192 || h is <1 or >8192 || w*(long)h>33_554_432 || stride<4*w || stride>262144 ||
                bytes.Data==0 || bytes.Length<(ulong)((long)stride*(h-1)+4*w))throw new IOException(I18n.Get("Image format not supported.", "c7aae0ff1290"));
            // GDI+ can share storage with the source on Clone. Detach every row
            // before mpv_free_node_contents releases the decoder's buffer.
            if(destination!=0){
                if(w*h*4>capacity)throw new InvalidDataException();
                if(stride==4*w)CopyPixels(destination,bytes.Data,(nuint)(w*h*4));
                else for(int y=0;y<h;y++)CopyPixels(destination+y*w*4,bytes.Data+y*stride,(nuint)(w*4));
                return [];
            }
            if(reuse!=null && reuse.Length!=w*h*4)throw new InvalidDataException();
            var resultBytes=reuse??new byte[w*h*4];
            if(stride==w*4)Marshal.Copy(bytes.Data,resultBytes,0,resultBytes.Length);
            else for(int y=0;y<h;y++)Marshal.Copy(bytes.Data+y*stride,resultBytes,y*w*4,w*4);
            return resultBytes;
        }
        finally
        {
            if(result.Format==8)Fn<Clear>("free_node_contents")(ref result);
            foreach(var a in args)if(a!=0)Marshal.FreeCoTaskMem(a);
            Marshal.FreeHGlobal(addr);
        }
    }
    internal void Frame(Form owner,bool rendered=false)
    {
        var bitmap=Snapshot(rendered);
        using var viewer=new ArtworkViewer(bitmap,rendered?I18n.Get("Single image · Player view", "c0c9a7c9d119"):I18n.Get("Single image · Video", "8cdf2e3d78a0"),true);
        viewer.ShowDialog(owner);
    }

    internal static void ShowOptions(Form owner,Button anchor,TheaterPlayer? player,EnhancementWand wand,Action<string> feedback,Action? full,
        NumericUpDown? external=null,Action? captionChanged=null)
    {
        if(player==null || !player.Ready){wand.MenuOptions();return;}
        var menu=new ContextMenuStrip{ShowCheckMargin=true,ShowImageMargin=false};
        void Add(ToolStripItemCollection list,string text,Action invoke,bool check=false)
        {
            var button=new ToolStripMenuItem(text){Checked=check};
            button.Click+=(_,_)=>{
                if(player.handle==0 || owner.IsDisposed)return;
                try{invoke();}
                catch(Exception e) when(e is not OutOfMemoryException){feedback(I18n.Get("This playback option is not available here.", "53de9b7f1a49"));}
            };
            list.Add(button);
        }
        ToolStripItemCollection Sub(string text)
        {
            var item=new ToolStripMenuItem(text);menu.Items.Add(item);return item.DropDownItems;
        }
        string Describe(int index,string type,int id)
        {
            var label=player.Value($"track-list/{index}/title").Replace("&","&&");
            var lang=player.Value($"track-list/{index}/lang");
            var codec=player.Value($"track-list/{index}/codec");
            return string.Join(" · ",new[]{type+" "+id,lang,label,codec}.Where(x=>x.Length!=0));
        }
        var root=menu.Items;
        if(player.HasVideo)
        {
            Add(root,I18n.Get("Improve image F8", "f8d988c6accb"),wand.Toggle,player.Enhanced);
            if(player.CanCompare)Add(root,I18n.Get("Before and after Shift+F8", "e5e796bcbe65"),wand.Compare,player.Comparing);
            Add(root,I18n.Get("Setting up the magic wand …", "977294162726"),wand.MenuOptions);
            Add(root,I18n.Get("Single image from video …", "3c523d50c78a"),()=>player.Frame(owner));
            Add(root,I18n.Get("Image as indicated …", "96a8ecad9580"),()=>player.Frame(owner,true));
        }
        Add(root,I18n.Get("Synchronize sound and subtitles …", "6b920b0ae228"),()=>Timing(owner,player,feedback,external));
        Add(root,I18n.Get("Equalizer and sound filter …", "65d9b6922825"),()=>MediaAudioEffectsWindow.Show(owner,player.AudioContext,player,feedback));
        var audio=Sub(I18n.Get("Soundtrack", "ba69d09bb277"));
        var subtitles=Sub(I18n.Get("Subtitles", "7618f19c5dfa"));
        var liveCaptions=player.LiveCaptionStatus;
        Add(subtitles,I18n.Get("Off", "f0ce94502ed9"),()=>{player.SelectLiveCaption(0);player.Apply("sid","no");},
            player.Value("sid")=="no" && (liveCaptions?.Selected??0)==0);
        if(liveCaptions is {Tracks.Length:>0})
        {
            var status=new ToolStripMenuItem(LiveCaptionMessage(liveCaptions.State)+
                (liveCaptions.Gaps>0?$" · {liveCaptions.Gaps} Gaps":"")){Enabled=false};
            subtitles.Add(status);
            foreach(var track in liveCaptions.Tracks)
            {
                string label=string.Join(" · ",new[]{track.Name,track.Language,"Live",track.Forced?I18n.Get("Enforced", "62a5ab50a9a5"):null,
                    track.HearingImpaired?"SDH":null}.Where(value=>!string.IsNullOrEmpty(value))).Replace("&","&&");
                Add(subtitles,label,()=>player.SelectLiveCaption(track.Id),liveCaptions.Selected==track.Id);
            }
            subtitles.Add(new ToolStripSeparator());
        }
        Add(subtitles,I18n.Get("Add file …", "62469c2f143b"),()=>player.AddCaption(owner,feedback));
        Add(subtitles,I18n.Get("Appearance …", "6f727f713126"),()=>{player.CaptionOptions(owner,feedback);captionChanged?.Invoke();});
        int count=(int)Math.Clamp(player.Number("track-list/count"),0,128);
        for(int i=0;i<count;i++)
        {
            var type=player.Value($"track-list/{i}/type");
            if(type is not ("audio" or "sub"))continue;
            if(!player.LiveTrackAllowed($"track-list/{i}/",type))continue;
            int id=(int)player.Number($"track-list/{i}/id");
            if(id<=0)continue;
            bool selected=player.Flag($"track-list/{i}/selected");
            Add(type=="audio"?audio:subtitles,Describe(i,type=="audio"?"Ton":"Text",id),
                ()=>{
                    if(type=="sub")player.SelectEmbeddedCaption(id);
                    else player.SelectSingleAudio(id);
                },selected);
        }
        foreach(var mix in player.LiveMixedAudioOptions)
        {
            var chosen=mix;
            Add(audio,chosen.Name+" · "+(chosen.Language??""),()=>player.SelectReceiverMix(chosen,TvDescriptionMix.Snapshot()),
                player.SelectedReceiverMix==chosen.Selector);
        }
        if(audio.Count==0)audio.Add(new ToolStripMenuItem(I18n.Get("No soundtrack", "40429477a1e8")){Enabled=false});
        if(player.CanSeek)
        {
            var rates=Sub(I18n.Get("Speed", "8ea84bc3de5b"));
            foreach(var speed in new[]{0.5,0.75,1.0,1.25,1.5,1.75,2.0})
                Add(rates,speed.ToString("0.##")+"×",()=>player.Apply("speed",speed.ToString(CultureInfo.InvariantCulture)),
                    Math.Abs(player.Number("speed")-speed)<0.005);
        }
        var sound=Sub(I18n.Get("Volume", "3d1236b60cb9"));
        foreach(int volume in new[]{0,25,50,75,100})
            Add(sound,volume==0?I18n.Get("Silent", "d9b25d566f67"):volume+" %",()=>{player.Silent=volume==0;if(volume!=0)player.Volume=volume;},
                volume==0?player.Silent:!player.Silent && player.Volume==volume);
        if(player.HasVideo)
        {
            var ratio=Sub(I18n.Get("Aspects ratio", "0e9f31ec4b63"));
            foreach(var value in new[]{"-1","4:3","16:9","21:9"})
                Add(ratio,value=="-1"?"Original":value,()=>player.Apply("video-aspect-override",value));
            var orientation=Sub(I18n.Get("Turning", "212c09d28b0c"));
            foreach(var degrees in new[]{0,90,180,270})
                Add(orientation,degrees+"°",()=>player.Apply("video-rotate",degrees.ToString(CultureInfo.InvariantCulture)),
                    player.Number("video-rotate")==degrees);
            if(full!=null)Add(root,I18n.Get("Full screen F11", "294dc9a85f44"),full);
        }
        string decoder=player.Value("hwdec-current");
        var (w,h)=player.Resolution;
        string desc=w>0?$"{w} × {h} · "+(decoder is "" or "no"?"CPU-Decoder":decoder)+" · D3D11":"Audio";
        root.Add(new ToolStripMenuItem(desc){Enabled=false});
        // WinForms can still dispatch the command while Closed is running.
        menu.Closed+=(_,_)=>{
            if(owner.IsHandleCreated && !owner.IsDisposed)owner.BeginInvoke(new Action(menu.Dispose));
            else menu.Dispose();
        };
        menu.Show(anchor,new Point(0,0),ToolStripDropDownDirection.AboveRight);
    }
}
