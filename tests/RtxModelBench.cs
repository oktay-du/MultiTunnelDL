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
static class RtxBench {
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
        frame.Save(Path.Combine(output,$"model-{mark}-{tag}.png"),ImageFormat.Png);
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
    using var worker=(IDisposable)Activator.CreateInstance(engine,flags,null,new object[]{CancellationToken.None,"stack",(mode&128)!=0,0},null);
    object Get(string name)=>engine.GetProperty(name,flags).GetValue(worker);
    var wri=new BinaryWriter((Stream)Get("Writer"));var rd=new BinaryReader((Stream)Get("Reader"));
    wri.Write(w);wri.Write(h);wri.Write(42);wri.Write(mode);
    using var memory=(MemoryMappedViewAccessor)engine.GetMethod("Share",flags).Invoke(worker,new object[]{Math.Min(1920,w*((mode&16)!=0?2:1))*Math.Min(1080,h*((mode&16)!=0?2:1))*4*(fg?2:1),wri});
    wri.Flush();
    if(rd.ReadUInt32()!=0x4f58474e)throw new IOException();
    foreach(string key in ids){
    int preset="0JKLM".IndexOf(key[0]), network="0AB".IndexOf(key[1]);
    if(preset<0||network<0)throw new Exception("Invalid model");
    int opts=32768|(rh<<16);
    int size=w|(h<<16)|(preset<<11)|(network<<14);
    var samples=new List<double>();var scores=new List<double>();var mids=new List<double>();
    int count=0;byte[] read=new byte[n],second=new byte[n];var arm=engine.GetMethod("Arm",flags);
    bool Step(byte[] f,bool pair,bool measure){
        arm.Invoke(worker,new object[]{26000});
        var begin=Stopwatch.GetTimestamp();
        memory.WriteArray(0,f,0,n);wri.Write(opts|(pair?1:0));wri.Write(size);wri.Flush();
        int len=rd.ReadInt32();
        if(len!=n && (!fg || len!=n*2))throw new InvalidDataException();
        memory.ReadArray(0,read,0,n);
        if(len>n)memory.ReadArray(n,second,0,n);
        if(measure){samples.Add(Stopwatch.GetElapsedTime(begin).TotalMilliseconds);if(len>n)count++;}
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
    Console.WriteLine($"RESULT {key} {samples[29]:F2} {samples[56]:F2} {count} {scores.Average():F4} {(mids.Count>0?mids.Average():0):F4} {samples.Count(t=>t>20)}");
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
    Group("sr",16,360,"00sr","J0sr","K0sr","L0sr","M0sr","K0repeat");
    Group("nr",128,720,"00nr","0Anr","0Bnr","0Arepeat");
    Group("combined",176,360,"00all","KA","LA","MA","YES","JB","MB","LB","KB","KArepeat");
    Group("fg",32,720,"00fg");
    Group("srfg",48,360,"K0fg","L0fg","M0fg","J0fg");
    Group("srnr",144,360,"KAsrnr","KBsrnr");
    return errors;
 }
}