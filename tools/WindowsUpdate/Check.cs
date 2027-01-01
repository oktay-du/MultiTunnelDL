// Offline test. No release service and no updater process are started.
using MultiTunnelDL.Core;
using System.Reflection;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
var exe=Path.GetFullPath(args[0]);
var name=Path.GetFileName(exe);
var version=name.Split('-')[1];
var binary=File.ReadAllBytes(exe);
var size=binary.Length;
string Sha()=>Convert.ToHexStringLower(SHA256.HashData(binary));
string hash=Sha();
int starts=0;
void Assert(bool success,string label){
    if(!success)throw new Exception(label);
    Console.WriteLine("PASS "+label);
}
async Task<UpdateResult> Run(string installed="0.8.9",string review=null,string digest=null,string filename=null,bool down=false,int delta=0){
    string file=filename??name;
    var release=new {tag_name="v"+version,draft=false,prerelease=false,assets=new[]{new{name=file,size=size+delta,digest="sha256:"+(digest??hash),
        browser_download_url="https://github.com/test/mtdl/releases/download/v"+version+"/"+file}}};
    using var client=new HttpClient(new Fake(JsonSerializer.Serialize(release),binary,down));
    return await AppUpdate.Execute(client,"test/mtdl",installed,review==null?null:version,review,f=>{
        starts++;
        if(!File.ReadAllBytes(f).SequenceEqual(binary))return false;
        return true;
    },default);
}
Assert(name=="MultiTunnelDL-"+version+"-x64.exe", "single-version installer filename");
Assert((await Run(filename:"MultiTunnelDL-"+version+"-arm64.exe")).State=="incompatible","wrong architecture");
Assert((await Run(filename:"MultiTunnelDL-0.8.37-x64.exe")).State=="incompatible","wrong file version");
Assert((await Run(filename:"mtdl-"+version+"-Matrix-Updater-1.1.3-win-x64.exe")).State=="incompatible","legacy pattern for a new release");
var result=await Run();
Assert(result.State=="available" && result.Size==size,"numeric version + size");
Assert((await Run(version)).State=="current","current");
Assert((await Run("999.0.0")).State=="current","no downgrade");
Assert((await Run(down:true)).State=="unavailable","source unavailable");
Assert((await Run(filename:"phi.exe")).State=="incompatible","wrong app");
Assert((await Run(digest:"bad")).State=="verification_error","invalid digest");
Assert((await Run(review:result.review_id,delta:1)).State=="changed","review changed");
var wrong=await Run(delta:1);
Assert((await Run(review:wrong.review_id,delta:1)).State=="verification_error","length mismatch");
binary[999]^=1;
Assert((await Run(review:result.review_id)).State=="verification_error","payload changed");
Assert(!AppUpdate.Verify(new MemoryStream(binary),Sha(),version,default),"inner digest");
binary[999]^=1;binary[^1]^=1;
Assert(!AppUpdate.Verify(new MemoryStream(binary),Sha(),version,default),"invalid signature");
binary[^1]^=1;
Assert(!AppUpdate.Verify(new MemoryStream(binary),Sha(),"0.8.36",default),"target mismatch");
Assert(starts==0 && (await Run(review:result.review_id)).State=="handoff" && starts==1,"verified handoff callback");
var files=Assembly.LoadFile(exe).GetType("Files");
string Install(string path)=>(string)files.GetMethod("Apply",BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,[path]);
var root=Path.GetFullPath(args[1]);
string app=Path.Combine(root,"dist/Windows/MultiTunnelDL.dll");
string user=Path.Combine(root,"my.txt");
File.WriteAllText(user,"keep");
var old=File.ReadAllBytes(app);
var done=Install(root);
Assert(!old.SequenceEqual(File.ReadAllBytes(app)) && File.ReadAllText(user)=="keep","upgrade + user data");
Assert(old.SequenceEqual(File.ReadAllBytes(Directory.GetFiles(root,"MultiTunnelDL.dll",SearchOption.AllDirectories).Single(p=>p.Contains("Safety")))),"backup");
Assert(Install(root).Contains("aktuell"),"repeat");
Assert(Install(Path.Combine(root,"dist","Windows")).Contains("aktuell"),"legacy subfolder resolved");
File.WriteAllText(app,"local");
try{Install(root);throw new Exception("overwrite");}catch(TargetInvocationException e)when(e.InnerException is IOException){}
Assert(File.ReadAllText(app)=="local","modified file protected");
if(args.Length>=3)
{
    string flat=Path.GetFullPath(args[2]);
    var windows=Path.Combine(flat,"Windows");
    var gui=Path.Combine(windows,"MultiTunnelDL.dll");
    var protectedFile=Path.Combine(windows,"state.bin");
    var personal=Path.Combine(flat,"private settings","options.json");
    Directory.CreateDirectory(Path.GetDirectoryName(personal));
    File.WriteAllText(personal,"fixture");
    File.WriteAllBytes(protectedFile,[1,8,7,3]);
    var previous=File.ReadAllBytes(gui);
    var changed=Path.Combine(windows,"multitunneldl-cli.dll");
    var cli=File.ReadAllBytes(changed);
    File.WriteAllText(changed,"my custom program");
    try{Install(windows);throw new Exception("conflict ignored");}catch(TargetInvocationException e)when(e.InnerException is IOException){}
    Assert(previous.SequenceEqual(File.ReadAllBytes(gui)) && !Directory.EnumerateDirectories(flat,"Safety*").Any(),"preflight conflict without changes");
    File.WriteAllBytes(changed,cli);
    using(var locked=File.Open(changed,FileMode.Open,FileAccess.Read,FileShare.None)){
        try{Install(flat);throw new Exception("in use ignored");}catch(TargetInvocationException e)when(e.InnerException is IOException){}
    }
    Assert(previous.SequenceEqual(File.ReadAllBytes(gui)),"locked program protected");
    Install(windows);
    Assert(!previous.SequenceEqual(File.ReadAllBytes(gui)) && !Directory.Exists(Path.Combine(flat,"dist")),"flat installation, no second tree");
    Assert(File.ReadAllText(personal)=="fixture" && File.ReadAllBytes(protectedFile).SequenceEqual(new byte[]{1,8,7,3}),"custom settings and state preserved");
    Assert(Install(flat).Contains("aktuell"),"flat repeat");
    Assert(Directory.EnumerateDirectories(flat,"Safety*").Count()==1,"one flat backup");

}
var fresh = Directory.CreateTempSubdirectory("mtdl-install-");
try{
    Assert(Install(fresh.FullName).StartsWith("Installation abgeschlossen"),"clean installation");
    Assert(File.Exists(Path.Combine(fresh.FullName,"MultiTunnelDL starten.exe")) &&
        File.Exists(Path.Combine(fresh.FullName,"dist","Windows","runtime","dotnet.exe")) &&
        !fresh.GetDirectories("Safety*").Any(),"offline runtime and launcher, no empty backup");
    Assert(Install(fresh.FullName).Contains("aktuell"),"fresh repeat");
}finally{fresh.Delete(true);}
class Fake(string json,byte[] bytes,bool down):HttpMessageHandler{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token){
        if(down)throw new HttpRequestException();
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=req.RequestUri.Host=="api.github.com"?
            new StringContent(json):new ByteArrayContent(bytes)});
    }
}
