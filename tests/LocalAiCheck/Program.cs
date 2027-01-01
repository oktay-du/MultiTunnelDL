using MultiTunnelDL.Core;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
var token=CancellationToken.None;
if(args.Length!=1 || Environment.GetEnvironmentVariable("MULTITUNNELDL_DATA") is not string home ||
   !Path.GetFileName(home).StartsWith("MultiTunnelDL-AiCheck-",StringComparison.Ordinal) ||
   !Directory.Exists(home) || Directory.EnumerateFileSystemEntries(home).Any())return 5;
var failures=0;
async Task Test(string name,Func<Task<string>> run){
    try{Console.WriteLine($"{name} OK {await run()}");}
    catch(Exception e){Console.WriteLine(name+" ERROR "+e);failures++;}
}
using var bitmap=new Bitmap(args[0]);
var data=bitmap.LockBits(new Rectangle(0,0,bitmap.Width,bitmap.Height),System.Drawing.Imaging.ImageLockMode.ReadOnly,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
var raw=new byte[bitmap.Width*bitmap.Height*4];
Marshal.Copy(data.Scan0,raw,0,raw.Length);
bitmap.UnlockBits(data);
var frame=new VisionFrame(bitmap.Width,bitmap.Height,raw);
await Test("OCR",()=>{
 var text=LocalVision.Recognize(frame);
 if(!text.Contains("42"))throw new Exception(text);
 return Task.FromResult(text+" ("+string.Join(",",LocalVision.InstalledLanguages())+")");
});
foreach(string backend in new[]{"directx","winml","vsr"})await Test(backend,()=>{
 var s=MotionPreview.Compute(null,0,backend,token);
 var cnt=s.Frames.Select(f=>Convert.ToHexString(SHA256.HashData(f.After.Bgra))).Distinct().Count();
 if(cnt!=8 || s.Frames.Any(f=>f.After.Width!=480 || f.After.Height!=270))throw new Exception("missing or repeated frames");
 for(int i=0;i<8;i++)if(s.Frames[i].After.Bgra[((132*480)+2*(36+i*23))*4+2]<150)throw new Exception("moving disc not detected");
 return Task.FromResult($"{s.Backend} {s.Adapter}, {cnt} frames, {s.Sessions} sessions");
});
await Test("Qwen",async ()=>{
 var caption=await LocalAiBridge.DescribeImage(File.ReadAllBytes(args[0]),token);
 if(!caption.Contains("42"))throw new Exception("missing fixture text");
 return caption;
});
await Test("Local disabled",async ()=>{
 var pref=new AiPreferences(true,true);
 pref.Save();
 try {await LocalAiBridge.DescribeImage(File.ReadAllBytes(args[0]),token);throw new Exception("no block");}
 catch(FormatException){return "blocked";}
 finally {new AiPreferences(true,false).Save();}
});
return failures;
