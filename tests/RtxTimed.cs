// Local A/B captures at exact frame offsets. Run only on the supplied 24 fps test movie.
using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Threading;
using System.Reflection;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
static class RtxTimed {
 const int w=1280,h=720,n=w*h*4;
 const BindingFlags flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
 static readonly string output=Environment.GetEnvironmentVariable("MTDL_TEST_OUTPUT");
 static readonly Type engine=typeof(VideoRtx);
 static readonly int[] marks={67,166,322};
 static byte[][] Clip(int mark){
    var ff=new ProcessStartInfo("ffmpeg"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true};
    foreach(var a in new[]{"-loglevel","error","-nostdin","-ss",(mark-1).ToString(),"-i",Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),"big_buck_bunny_1080p_h264.mov"),"-frames:v","26","-vf","scale=1280:720:flags=lanczos","-pix_fmt","bgra","-f","rawvideo","pipe:1"})ff.ArgumentList.Add(a);
    using var child=Process.Start(ff);
    byte[][] chunk=new byte[26][];
    for(int j=0;j<chunk.Length;j++)child.StandardOutput.BaseStream.ReadExactly(chunk[j]=new byte[n]);
    child.WaitForExit();if(child.ExitCode!=0)throw new IOException();
    return chunk;
 }
 static void Save(byte[] data,string tag,int mark){
    var pin=GCHandle.Alloc(data,GCHandleType.Pinned);
    try{using var frame=new Bitmap(w,h,w*4,PixelFormat.Format32bppRgb,pin.AddrOfPinnedObject());
        frame.Save(Path.Combine(output,$"bench-{mark}-{tag}.png"),ImageFormat.Png);
    }finally{pin.Free();}
 }
 // Block luminance SSIM. Similarity to source, not a perceptual enhancement score.
 static double Similarity(byte[] a,byte[] b){
    double L(byte[] x,int i)=>(54*x[i+2]+183*x[i+1]+19*x[i])/256.0;
    double sum=0;
    for(int y=0;y<h;y+=8)for(int x=0;x<w;x+=8){
        double s=0,t=0,u=0,v=0,c=0;
        for(int j=y;j<y+8;j++)for(int k=x;k<x+8;k++){
            int i=4*(j*w+k);double p=L(a,i),q=L(b,i);
            s+=p;t+=q;u+=p*p;v+=q*q;c+=p*q;
        }
        s/=64;t/=64;u=u/64-s*s;v=v/64-t*t;c=c/64-s*t;
        sum+=((2*s*t+6.5025)*(2*c+58.5225))/((s*s+t*t+6.5025)*(u+v+58.5225));
    }
    return sum*64/(w*h);
 }
 static void Test(byte[][][] clips,string[] ids,int mode,int rh){
    bool fg=(mode&32)!=0;
    using var worker=(IDisposable)Activator.CreateInstance(engine,flags,null,new object[]{CancellationToken.None,"stack",(mode&128)!=0,ids[0][0] switch {'F'=>5,'X'=>6,_=>0}},null);
    object Get(string name)=>engine.GetProperty(name,flags).GetValue(worker);
    var wri=new BinaryWriter((Stream)Get("Writer"));var rd=new BinaryReader((Stream)Get("Reader"));
    wri.Write(w);wri.Write(h);wri.Write(42);wri.Write(mode);
    using var memory=(MemoryMappedViewAccessor)engine.GetMethod("Share",flags).Invoke(worker,new object[]{Math.Min(1920,w*((mode&16)!=0?2:1))*Math.Min(1080,h*((mode&16)!=0?2:1))*4*(fg?2:1),wri});
    wri.Flush();
    if(rd.ReadUInt32()!=0x4f58474e)throw new IOException();
    var shared=memory.SafeMemoryMappedViewHandle.DangerousGetHandle()+(int)memory.PointerOffset;
    foreach(string key in ids){
    int preset="0JKLMFX".IndexOf(key[0]), network="0AB".IndexOf(key[1]);
    if(preset<0||network<0)throw new Exception("Invalid model");
    int opts=(key.Contains("cold")?0:32768)|(rh<<16)|((key.Contains("all")||key.Contains("filter"))?6|(75<<8)|(1<<3):0);
    int size=w|(h<<16)|(preset<<11)|(network<<14)|(key.EndsWith("lite")?1<<29:0);
    var stages=Enumerable.Range(0,12).Select(_=>new List<double>()).ToArray();
    var samples=new List<double>();var scores=new List<double>();var mids=new List<double>();
    int count=0;byte[] read=new byte[n],second=new byte[n];var arm=engine.GetMethod("Arm",flags);
    bool Step(byte[] f,bool pair,bool measure){
        arm.Invoke(worker,new object[]{26000});
        var begin=Stopwatch.GetTimestamp();
        if(key.Contains("verif"))Marshal.Copy(f,0,shared,n);
        else memory.WriteArray(0,f,0,n);
        long written=Stopwatch.GetTimestamp();
        wri.Write(opts|(pair?1:0));wri.Write(size);wri.Flush();
        for(int index=0;index<10;index++){double value=rd.ReadSingle();if(measure)stages[index].Add(value);}
        int len=rd.ReadInt32();
        if(len!=n && (!fg || len!=n*2))throw new InvalidDataException();
        long ready=Stopwatch.GetTimestamp();
        if(key.Contains("verif")){
            Marshal.Copy(shared,read,0,n);
            if(len>n)Marshal.Copy(shared+n,second,0,n);
        }else{
            memory.ReadArray(0,read,0,n);
            if(len>n)memory.ReadArray(n,second,0,n);
        }
        if(measure){
            long end=Stopwatch.GetTimestamp();
            samples.Add(Stopwatch.GetElapsedTime(begin,end).TotalMilliseconds);
            stages[10].Add(Stopwatch.GetElapsedTime(begin,written).TotalMilliseconds);
            stages[11].Add(Stopwatch.GetElapsedTime(ready,end).TotalMilliseconds);if(len>n)count++;}
        return len>n;
    }
    for(int i=0;i<12;i++)Step(clips[0][i],i>0,false);
    for(int k=0;k<clips.Length;k++){
        var clip=clips[k];
        for(int i=0;i<=24;i++)Step(clip[i],i>0,i>=5);
        scores.Add(Similarity(clip[24],read));Save(read,key,marks[k]);
        if(fg){
            // Hide frame 24 and interpolate between 23 and 25.
            Step(clip[21],false,false);Step(clip[23],true,false);
            if(Step(clip[25],true,false)){
                memory.ReadArray(n,read,0,n);if(k==2)Save(read,key+"-mid",marks[k]);mids.Add(Similarity(clip[24],read));
            }
        }
    }
    samples.Sort();
    var detail=string.Join(" ",stages.Select(s=>s.Order().ElementAt(29).ToString("F3")));
    Console.WriteLine($"RESULT {key} {samples[29]:F2} {samples[56]:F2} {count} {scores.Average():F4} {(mids.Count>0?mids.Average():0):F4} {samples.Count(t=>t>20)} {detail}");
    }
 }
 static int Main(string[] args){
    CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
    var clips=marks.Select(Clip).ToArray();
    for(int k=0;k<marks.Length;k++)Save(clips[k][24],"ref",marks[k]);
    int errors=0;
    void Group(string name,int mask,int height,params string[] ids){
        if(args.Length>0 && !args.Contains(name))return;
        try{Test(clips,ids,mask,height);}
        catch(Exception e){Console.WriteLine("FAIL "+name+" "+e.GetBaseException().Message);errors++;}
    }
    foreach(char m in "ABC"){
        Group("only"+m,32,720,"00fg"+m);
        Group("pair"+m,176,360,"MBfg"+m);
    }
    Group("recheck1",176,360,"MBverifyfilter1lite");
    Group("recheck2",176,360,"MBverifyfilter2lite");
    Group("recheck3",176,360,"MBverifyfilter3lite");
    foreach(char sc in "JKLFX")Group("same"+sc,176,360,sc+"Bverifyfilterlite");
    Group("verify",176,360,"MBverified","MBverifiedlite","MBverifyfilter","MBverifyfilterlite");
    Group("cost",176,360,"MBcost","MBcostlite","MBcold","MBcoldlite");
    Group("contrast",176,480,"MBdetail","MBdetaillite");
    Group("fast",176,360,"FBfastlite");
    Group("intel",176,360,"XBfastlite");
    Group("high",176,480,"MBhiq","MBhiqlite","KBhiq","LBhiq");
    Group("nativemix",160,720,"0Bdirect","0Bdirectlite");
    Group("filters",176,360,"MBfilter","MBfilterlite");
    Group("fg",32,720,"00base","00lite","00repeat");
    foreach(char sc in "KLMJFX")Group(sc+"sr",16,360,sc+"0sr");
    Group("nr",128,720,"0Anr","0Bnr");
    foreach(char sc in "KLMJFX")Group(sc+"mix",176,360,sc+"Bfull",sc+"Blite",sc+"Afull",sc+"Alite");
    Group("nofg",144,360,"KAnofg","KBnofg");
    foreach(char sc in "KFX")Group("nonr",48,360,sc+"0full",sc+"0lite");
    return errors;
 }
}
