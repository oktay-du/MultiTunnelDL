using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MultiTunnelDL.Core;

// All HTTP goes through a deterministic fake. No GPU, service or global settings required.
class Program
{
    static int count;
    static void Check(bool ok) { if(!ok)throw new Exception("GPU contract failed"); }
    static async Task Until(Func<bool> ok)
    {
        using var limit=new CancellationTokenSource(3000);
        while(!ok())await Task.Delay(10,limit.Token);
    }
    sealed class Server(string first="granted") : HttpMessageHandler
    {
        internal readonly ConcurrentQueue<string> Actions=new();
        internal string? Outcome,Kind,Device,Priority;
        internal string Next="granted", Pulse="granted", Finish="released";
        string? id,secret;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
        {
            Check(req.Method==HttpMethod.Post && req.RequestUri!.ToString()=="http://127.0.0.1:8091/v1/gpu/jobs");
            var bearer=req.Headers.Authorization;
            Check(bearer?.Scheme=="Bearer" && bearer.Parameter?.Length==64);
            secret??=bearer!.Parameter;
            Check(secret==bearer!.Parameter);
            using var body=JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct));
            var j=body.RootElement;
            id??=j.GetProperty("jobId").GetString();
            Check(id?.Length==32 && id==j.GetProperty("jobId").GetString() &&
                  j.GetProperty("client").GetString()=="multitunneldl" && j.GetProperty("version").GetInt32()==1);
            var a=j.GetProperty("action").GetString()!;
            Check(j.GetProperty("waitMs").GetInt32()==(a=="poll"?2000:0));
            var work=j.GetProperty("work");
            if(a=="submit")
            {
                Kind=work.GetProperty("kind").GetString();
                Device=work.GetProperty("device").GetString();
                Priority=work.GetProperty("priority").GetString();
                Check(!work.GetProperty("canPause").GetBoolean() && work.GetProperty("resource").GetString()=="gpu");
                Check(!work.TryGetProperty("text",out _) && !work.TryGetProperty("path",out _));
            }
            else Check(work.ValueKind==JsonValueKind.Null);
            if(a=="finish")Outcome=j.GetProperty("outcome").GetString();
            Actions.Enqueue(a);
            var state=a switch{
                "submit"=>first,"poll"=>Next,"cancel"=>"cancelled","heartbeat"=>Pulse,"finish"=>Finish,
                _=>throw new Exception("unexpected action")};
            if(state=="unreachable")throw new HttpRequestException();
            if(state=="conflict")return new(HttpStatusCode.Conflict);
            return new(state=="queued"?HttpStatusCode.Accepted:HttpStatusCode.OK){
                Content=JsonContent.Create(new{version=1,jobId=state=="wrong"?"foreign":id,state,
                    position=2,etaSeconds=40,pauseOffered=true,reason="external"})};
        }
    }
    static async Task Case(string name, Func<Task> test)
    {
        await test().WaitAsync(TimeSpan.FromSeconds(5));
        Console.WriteLine("OK "+name);
        count++;
    }
    sealed class Chat(string mode) : HttpMessageHandler
    {
        internal int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct)
        {
            Calls++;
            Check(r.Method==HttpMethod.Post && r.RequestUri!.ToString()=="http://127.0.0.1:8091/v1/chat/completions");
            Check(!r.Headers.Contains("Authorization") && r.Headers.GetValues("X-App-Local-Only").Single()=="1");
            var task=r.Headers.GetValues("X-App-Task").Single();
            Check(task==(mode=="summary"?"summary":"answer"));
            var j=JsonDocument.Parse(await r.Content!.ReadAsStringAsync(ct)).RootElement;
            Check(j.GetProperty("model").GetString()=="auto" && !j.GetProperty("stream").GetBoolean());
            var messages=j.GetProperty("messages");
            Check(messages[1].GetProperty("content").GetString()=="Test" &&
                messages[0].GetProperty("content").GetString()!.Contains("Summarize")== (task=="summary"));
            if(mode=="offline")throw new HttpRequestException();
            if(mode=="busy")return new(HttpStatusCode.TooManyRequests);
            if(mode=="redirect")return new(HttpStatusCode.Redirect);
            if(mode=="bad")return new(HttpStatusCode.OK){Content=JsonContent.Create(new{error=true})};
            return new(HttpStatusCode.OK){Content=JsonContent.Create(new{model="qwen-test",
                choices=new[]{new{finish_reason=mode=="partial"?"length":"stop",
                    message=new{role="assistant",content="Result",tool_calls=mode=="tool"?new[]{1}:Array.Empty<int>()}}}})};
        }
    }
    static async Task Main()
    {
        await Case("default and direct models",()=>{
            Check(JarvisText.Selected(new AiPreferences(true,false).TextModel));
            Check(!JarvisText.Selected("phi3-gguf") && !JarvisText.Selected("hermes-local"));
            return Task.CompletedTask;
        });
        foreach(var (mode,error) in new[]{("answer",""),("summary",""),("offline","jarvis_unavailable"),
            ("redirect","jarvis_rejected"),("busy","jarvis_busy"),("bad","jarvis_protocol"),
            ("partial","jarvis_protocol"),("tool","jarvis_protocol")})
        {
            await Case("Jarvis "+mode,async ()=>{
                var transport=new Chat(mode);
                using var http=new HttpClient(transport);
                try{
                    var answer=await JarvisText.Request(http,"Test",mode!="summary",default);
                    Check(error=="" && answer.Local && answer.Id=="jarvis" && answer.Text=="Result" && answer.Model.Contains("qwen-test"));
                }catch(GpuJobException e){Check(error==e.Code);}
                Check(transport.Calls==1);
            });
        }
        await Case("queue + ETA + confirmed release",async ()=>{
            var s=new Server("queued"){Finish="checking"};
            using var http=new HttpClient(s);
            var log=new List<string>();
            var result=await new JarvisGpu(new("hermes"),new JarvisGpu.Feedback(log.Add),http)
                .Execute(_=>{Check(s.Actions.Last()=="poll");s.Next="released";return Task.FromResult(0);},default);
            Check(result==0 && s.Outcome=="completed" && s.Actions.SequenceEqual(["submit","poll","finish","poll"]));
            Check(log.Any(x=>x.Contains("Position 2") && x.Contains("40 s") && x.Contains("Pause")));
        });
        foreach(var (reply,code) in new[]{("busy","gpu_busy"),("conflict","gpu_busy"),("wrong","gpu_protocol"),
            ("released","gpu_protocol"),("unreachable","gpu_unavailable"),("queued","gpu_timeout")})
        {
            await Case(reply,async ()=>{
                var s=new Server(reply);
                using var http=new HttpClient(s);
                try{
                    await new JarvisGpu(new("studio"),null,http,queueLimit:TimeSpan.FromMilliseconds(100))
                        .Execute<int>(_=>throw new Exception("early start"),default);
                    throw new Exception("missing refusal");
                }catch(GpuJobException e){Check(e.Code==code && s.Actions.Last()=="cancel");}
            });
        }
        await Case("failed process",async ()=>{
            var s=new Server();
            using var http=new HttpClient(s);
            await new JarvisGpu(new("gguf"),null,http).Execute(_=>Task.FromResult(1),default);
            Check(s.Outcome=="failed");
        });
        await Case("failed confirmation",async ()=>{
            var s=new Server(){Finish="busy"};
            using var http=new HttpClient(s);
            try{
                await new JarvisGpu(new("video-preview"),null,http).Execute(_=>Task.FromResult(true),default);
                throw new Exception("false success");
            }catch(GpuJobException e){Check(e.Code=="gpu_release_pending");}
        });
        await Case("heartbeat loss",async ()=>{
            var s=new Server(){Pulse="busy"};
            using var http=new HttpClient(s);
            try{
                await new JarvisGpu(new("gguf"),null,http,TimeSpan.FromMilliseconds(15))
                    .Execute(async ct=>{await Task.Delay(-1,ct);return true;},default);
                throw new Exception("missing abort");
            }catch(GpuJobException e){Check(e.Code=="gpu_lost" && s.Outcome=="cancelled");}
        });
        await Case("F8 cancel pending",async ()=>{
            var s=new Server("queued"){Next="queued"};
            using var http=new HttpClient(s);
            var live=new VideoGpuSession("intel",http);
            await Until(()=>live.Message.Contains("Position"));
            Check(!live.Ready);
            live.End(Task.CompletedTask);
            await live.Completion;
            Check(s.Actions.Last()=="cancel" && live.Error==null);
        });
        foreach(bool lose in new[]{false,true})
        await Case("renderer drain, heartbeat loss="+lose,async ()=>{
            var s=new Server("queued");
            using var http=new HttpClient(s);
            var live=new VideoGpuSession("nvidia",http,TimeSpan.FromMilliseconds(25));
            await Until(()=>live.Ready);
            Check(s.Kind=="video-live" && s.Device=="nvidia" && s.Priority=="interactive");
            if(lose){s.Pulse="busy";await Until(()=>live.Error!=null);Check(!live.Ready);}
            var stopped=new TaskCompletionSource();
            live.End(stopped.Task);
            live.End(Task.CompletedTask);
            await Task.Delay(80);
            Check(s.Actions.Contains("heartbeat") && !s.Actions.Contains("finish"));
            stopped.SetResult();
            await live.Completion;
            Check(s.Outcome==(lose?"cancelled":"completed") && s.Actions.Count(a=>a=="finish")==1);
        });
        foreach(var cleared in new[]{true,false})
        await Case("AV-GED-1 Hermes, confirmed unload="+cleared,async ()=>{
            var s=new Server("queued"){Next="queued",Finish="checking"};
            using var http=new HttpClient(s);
            var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var bridge=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var job=new JarvisGpu(new("hermes",65536),null,http).Execute(_=>{
                entered.SetResult();
                return bridge.Task;
            },default);
            await Until(()=>s.Actions.Contains("poll"));
            Check(!entered.Task.IsCompleted);
            s.Next="granted";
            await entered.Task;
            Check(!s.Actions.Contains("finish"));
            s.Next="checking";
            var polls=s.Actions.Count(a=>a=="poll");
            bridge.SetResult(cleared?0:1);
            await Until(()=>s.Actions.Count(a=>a=="poll")>polls);
            Check(!job.IsCompleted && s.Outcome==(cleared?"completed":"failed"));
            s.Next=cleared?"released":"busy";
            try{Check(await job==0 && cleared);}
            catch(GpuJobException e){Check(!cleared && e.Code=="gpu_release_pending");}
        });
        await Case("managed policy preserves user settings",()=>{
            const string key="APP_CONTROL_GPU_POLICY";
            var prior=Environment.GetEnvironmentVariable(key);
            try{
                var old=JsonSerializer.Deserialize<AiPreferences>(
                    """{"onlineDisabled":true,"localDisabled":false,"custom":{"id":"fixture"}}""",Storage.Json)!;
                Environment.SetEnvironmentVariable(key,"managed");
                Check(old.UsesScheduler && !old.ScheduleGpu && old.OnlineDisabled && !old.LocalDisabled);
                var saved=JsonSerializer.SerializeToElement(old with{VideoLight=true},Storage.Json);
                Check(!saved.GetProperty("scheduleGpu").GetBoolean() &&
                    saved.GetProperty("custom").GetProperty("id").GetString()=="fixture");
                Environment.SetEnvironmentVariable(key,null);
                Check(!old.UsesScheduler && (old with{ScheduleGpu=true}).UsesScheduler);
                return Task.CompletedTask;
            }finally{Environment.SetEnvironmentVariable(key,prior);}
        });
        Console.WriteLine($"{count} tests passed");
    }
}
