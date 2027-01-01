using MultiTunnelDL.Core;
using System.Diagnostics;
using System.Reflection;
using System.Security.Principal;

if(args.Length!=2 || Environment.GetEnvironmentVariable("MULTITUNNELDL_DATA") is not string home ||
   !Path.GetFileName(home).StartsWith("MultiTunnelDL-Life-") || Directory.EnumerateFileSystemEntries(home).Any())return 5;
var token=CancellationToken.None;
var prefs=new AiPreferences(true,false){TextModel=LocalAiBridge.Phi,ParallelVideoAndText=true};
prefs.Save();
var core=typeof(LocalAiBridge);
var playback=core.Assembly.GetType("MultiTunnelDL.Core.PlaybackPriority")!;
var flags=BindingFlags.NonPublic|BindingFlags.Static;
IDisposable Scope()=>(IDisposable)core.GetMethod("OpenSurface",flags)!.Invoke(null,null)!;
IDisposable Video()=>(IDisposable)playback.GetMethod("StartVideo",flags)!.Invoke(null,[true])!;
bool Draining()=>(bool)playback.GetProperty("Draining",flags)!.GetValue(null)!;
int Cached(){
 var obj=core.GetField("spare",flags)!.GetValue(null);
 if(obj==null)return 0;
 return ((Process)obj.GetType().GetField("Child",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(obj)!).Id;
}
void Check(bool condition,string message){if(!condition)throw new Exception(message); Console.WriteLine("OK "+message);}
async Task WaitReleased(int pid){
 var timer=Stopwatch.StartNew();
 while(timer.Elapsed.TotalSeconds<5){
   try {using var p=Process.GetProcessById(pid);if(p.HasExited)break;}
   catch(ArgumentException){break;}
   await Task.Delay(75);
 }
 Check(Cached()==0 && !Process.GetProcesses().Any(x=>x.Id==pid),"Released "+pid);
}
Console.WriteLine("Start "+DateTime.Now.ToString("T"));
if(args[0]=="vram"){
 Trace.Listeners.Add(new TextWriterTraceListener(Console.Out));
 Trace.AutoFlush=true;
 int GpuMemory(){
  var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"nvidia-smi.exe"),
   "--query-gpu=memory.used --format=csv,noheader,nounits"){UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true};
  using var p=Process.Start(info)!;
  string line=p.StandardOutput.ReadLine()!;
  p.WaitForExit();
  return int.Parse(line.Trim());
 }
 using var view=Scope();
 var request="What is the capital of France? Reply with one word.";
 var first=await TextModels.Apply(request,true,token);
 Check(first.Id==LocalAiBridge.Phi && first.Text.Contains("Paris"),"Cold Phi answer");
 int before=GpuMemory();
 Console.WriteLine("VRAM before transition "+before+" MiB");
 Check(before>6144,"Phi holds dedicated VRAM");
 using(var lease=Video()){
  var wait=Stopwatch.StartNew();
  while(Draining() && wait.Elapsed<TimeSpan.FromSeconds(15))await Task.Delay(80);
  int after=GpuMemory();
  Console.WriteLine("VRAM before scaling "+after+" MiB");
  Check(!Draining(),"Local workers still draining");
  if(before-after<=5000)throw new NotSupportedException("Shared Windows GPU memory still occupied. No forced release or VSR test.");
  var video=MotionPreview.Compute(null,0,"vsr",token);
  Check(video.Frames.Length==8 && video.Frames.All(f=>f.After.Width==480&&f.After.Height==270),"VSR after release");
 }
 var again=await TextModels.Apply(request,true,token);
 Check(again.Id==LocalAiBridge.Phi && again.Text.Contains("Paris"),"Phi loaded again");
 Console.WriteLine("VRAM after reloading "+GpuMemory()+" MiB");
}else if(args[0]=="text"){
 using var view=Scope();
 var sw=Stopwatch.StartNew();
 var a=await TextModels.Apply("The satellite Aurora-17 transmitted 3,245 photographs. An independent scientific team verified the images and released the full archive on February 14, 2025.",false,token);
 int id=Cached();
 Console.WriteLine($"{id} {sw.Elapsed.TotalSeconds:F2}s {a.Text}");
 Check(a.Text.Contains("3,245")&&a.Text.Contains("February 14, 2025")&&a.Text.Contains("Aurora-17"),"Date and quantity");
 Check(id!=0 && a.Id==LocalAiBridge.Phi,"Phi selected the passage and stayed available, received "+a.Id);
 sw.Restart();
 var b=await TextModels.Apply("The download began at 09:35, and on 14 February 2025 at 12:15, 3.5 GB were stored and the transmission was subsequently confirmed.",false,token);
 Console.WriteLine($"{Cached()} {sw.Elapsed.TotalSeconds:F2}s {b.Text}");
 Check(Cached()==id&&b.Text.Contains("09:35")&&b.Text.Contains("12:15")&&b.Text.Contains("14 February 2025")&&b.Text.Contains("3,5 GB"),"Same worker and German facts");
 var video=MotionPreview.Compute(null,0,"vsr",token);
 await WaitReleased(id);
 Check(video.Frames.Count()==8 && video.Frames.All(f=>f.After.Width==480&&f.After.Height==270),"VSR after warm Phi");
 using(var v=Video()){
  try{await LocalAiBridge.DescribeImage([0],token);throw new Exception("Image race");}
  catch(FormatException e) when(e.Message.Contains("Video")){Console.WriteLine("Blocked image");}
  Check(!Draining(),"Enhancement can start");
  try{await TextModels.Apply("Blocked request",false,token);throw new Exception("Video race");}
  catch(FormatException e){Console.WriteLine("Blocked "+e.Message);}
 }
}else{
 var photo=Path.GetFullPath(args[1]);
 async Task Image(int index){
  await LocalAiBridge.Media("cutout",photo,Path.Combine(home,index+".png"),null,token);
 }
 var view=Scope();
 await Image(1);
 int id=Cached();
 await Image(2);
 Check(id!=0&&id==Cached(),"Reused image helper "+id);
 view.Dispose();
 await WaitReleased(id);
 using var other=Scope();
 await Image(3);
 int next=Cached();
 Check(next!=0&&id!=next,"Reopened after leaving tool");
 await Task.Delay(16500);
 await WaitReleased(next);
 await Image(4);
 next=Cached();
 (prefs with {LocalDisabled=true}).Save();
 try{await Image(5);throw new Exception("Privacy");}catch(FormatException){}
 await WaitReleased(next);
 prefs.Save();
 var work=LocalAiBridge.Media("erase",photo,Path.Combine(home,"stopped.png"),args[0],token);
 await Task.Delay(500);
 using(var v=Video()){
  try{await work;throw new Exception("Was not cancelled");}
  catch(FormatException e){Console.WriteLine(e.Message);}
  Check(!Draining()&&!File.Exists(Path.Combine(home,"stopped.png")),"Video preempted running LaMa job");
 }
}
return 0;
