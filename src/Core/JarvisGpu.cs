using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

namespace MultiTunnelDL.Core;

public sealed class GpuJobException(string code, string message) : NotSupportedException(message)
{
    public string Code { get; } = code;
}

// One job per operation. No user input, model paths, provider keys or inference data on this channel.
internal sealed class JarvisGpu
{
    internal record Work(string Kind, int Context=0, long ModelBytes=0, string Priority="normal",
        string Resource="gpu", bool CanPause=false, string Device="auto",
        int? RequiredVramMiB=null, int? EstimatedSeconds=null);
    internal record Status(int Version, string JobId, string State, int? Position = null, string? Reason = null, int? EtaSeconds = null, bool PauseOffered = false);

    private static readonly HttpClient Client = new(new SocketsHttpHandler {
        UseProxy=false, AllowAutoRedirect=false, UseCookies=false
    }) { Timeout=TimeSpan.FromSeconds(6), MaxResponseContentBufferSize=8192 };
    internal sealed class Feedback(Action<string> report) : IProgress<string>
    {
        public void Report(string message)=>report(message);
    }
    private readonly string id = Guid.NewGuid().ToString("N");
    private readonly string secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly HttpClient http;
    private readonly Work work;
    private readonly IProgress<string>? progress;
    private readonly TimeSpan heartbeat, queueLimit;
    private string? last;

    internal JarvisGpu(Work work, IProgress<string>? progress, HttpClient? transport=null,
        TimeSpan? heartbeat=null, TimeSpan? queueLimit=null)
    {
        this.work=work;
        this.progress=progress;
        http=transport??Client;
        this.heartbeat=heartbeat??TimeSpan.FromSeconds(5);
        this.queueLimit=queueLimit??TimeSpan.FromMinutes(3);
    }

    internal static Task<T> Run<T>(Work work, IProgress<string>? progress, Func<CancellationToken,Task<T>> start,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        AiPreferences.RequireLocal();
        if(LocalUsers.Locked || OfflineTestGuard.IsSealed)throw new NotSupportedException(I18n.Diagnostic("Local AI blocked.", "6f7d8a19bb5c"));
        if(!AiPreferences.Load().UsesScheduler)return start(token);
        OfflineTestGuard.RequireLive();
        var root=Storage.Root;
        return new JarvisGpu(work,progress).Execute(ct=>{
            ct.ThrowIfCancellationRequested();
            AiPreferences.RequireLocal();
            if(root!=Storage.Root || LocalUsers.Locked || !AiPreferences.Load().UsesScheduler)
                throw new OperationCanceledException(I18n.Diagnostic("Changed local profile or GPU planning.", "b6c98f0c93b1"));
            OfflineTestGuard.RequireLive();
            return start(ct);
        },token);
    }

    private void Report(string message)
    {
        if(message==last)return;
        last=message;
        progress?.Report(message);
    }

    private async Task<Status> Send(string action,CancellationToken ct,string? outcome=null)
    {
        if(ReferenceEquals(http,Client))OfflineTestGuard.RequireLive();
        using var request=new HttpRequestMessage(HttpMethod.Post,"http://127.0.0.1:8091/v1/gpu/jobs");
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",secret);
        request.Content=JsonContent.Create(new { version=1,jobId=id,action,client="multitunneldl",
            work=action=="submit"?work:null,waitMs=action=="poll"?2000:0,outcome });
        try
        {
            using var response=await http.SendAsync(request,ct).ConfigureAwait(false);
            if(response.StatusCode==HttpStatusCode.Conflict)
                throw new GpuJobException("gpu_busy",I18n.Diagnostic("Jarvis reports a busy GPU.", "64c040836481"));
            if(response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Accepted))
                throw new GpuJobException("gpu_unavailable",I18n.Diagnostic("Jarvis does not support GPU planning on port 8091 or is not ready.", "6af6e89cf22e"));
            var status=JsonSerializer.Deserialize<Status>(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false),
                JsonSerializerOptions.Web);
            if(status is not {Version:1} || status.JobId!=id || string.IsNullOrEmpty(status.State))
                throw Invalid();
            return status;
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception ex) when(ex is HttpRequestException or OperationCanceledException or IOException or JsonException)
        {
            throw new GpuJobException("gpu_unavailable",I18n.Diagnostic("No valid response from Jarvis on port 8091.", "7149594810b3"));
        }
    }

    private static GpuJobException Invalid()=>new("gpu_protocol","Jarvis did not clearly confirm the GPU order.");

    private async Task Acquire(CancellationToken token)
    {
        using var wait=CancellationTokenSource.CreateLinkedTokenSource(token);
        wait.CancelAfter(queueLimit);
        Report("GPU requested from Jarvis …");
        try
        {
            var state=await Send("submit",wait.Token).ConfigureAwait(false);
            while(state.State=="queued")
            {
                var reason=state.Reason switch {
                    "memory"=>"Too little free storage", "cooldown"=>"Release is examined",
                    "external"=>"Other application active", _=>"GPU is occupying" };
                var estimate=state.EtaSeconds is >=0?$" · Approx. {state.EtaSeconds} s":" · Wait time unknown";
                var choice=state.PauseOffered?" · Pause the current job in Jarvis to continue":"";
                Report(reason+" · queue"+(state.Position is >0?$" · Position {state.Position}":"")+estimate+choice);
                await Task.Delay(200,wait.Token).ConfigureAwait(false);
                state=await Send("poll",wait.Token).ConfigureAwait(false);
            }
            if(state.State=="busy")throw new GpuJobException("gpu_busy",I18n.Diagnostic("Jarvis cannot currently row the GPU order.", "8eb08482000c"));
            if(state.State!="granted")throw Invalid();
            wait.Token.ThrowIfCancellationRequested();
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested)
        {
            throw new GpuJobException("gpu_timeout",I18n.Diagnostic("GPU request timed out after three minutes.", "8e5df7dd4775"));
        }
    }

    private async Task KeepAlive(CancellationTokenSource running,CancellationToken done)
    {
        try
        {
            while(true)
            {
                await Task.Delay(heartbeat,done).ConfigureAwait(false);
                if((await Send("heartbeat",done).ConfigureAwait(false)).State!="granted")throw Invalid();
            }
        }
        catch(OperationCanceledException) when(done.IsCancellationRequested){}
        catch(GpuJobException)
        {
            Report("Lost contact with Jarvis. Check GPU assignment.");
            await running.CancelAsync().ConfigureAwait(false);
            throw new GpuJobException("gpu_lost",I18n.Diagnostic("Jarvis no longer confirms the current GPU order.", "351fa97f657e"));
        }
    }

    private async Task Finish(string outcome)
    {
        Report("Jarvis is checking GPU release …");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        try
        {
            var state=await Send("finish",limit.Token,outcome).ConfigureAwait(false);
            while(state.State=="checking")
            {
                await Task.Delay(250,limit.Token).ConfigureAwait(false);
                state=await Send("poll",limit.Token).ConfigureAwait(false);
            }
            if(state.State!="released")throw Invalid();
            Report("GPU release confirmed.");
        }
        catch(Exception ex) when(ex is GpuJobException or OperationCanceledException)
        {
            throw new GpuJobException("gpu_release_pending",
                "GPU release not confirmed. Check occupancy in Jarvis and Studio.");
        }
    }

    internal async Task<T> Execute<T>(Func<CancellationToken,Task<T>> start,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try { await Acquire(token).ConfigureAwait(false); }
        catch
        {
            // Also revoke an unobserved grant when cancellation races a response.
            try
            {
                var reply=await Send("cancel",CancellationToken.None).ConfigureAwait(false);
                if(reply.State is not ("cancelled" or "released"))throw Invalid();
            }
            catch(GpuJobException){Report("Unconfirmed registration with Jarvis.");}
            throw;
        }
        using var running=CancellationTokenSource.CreateLinkedTokenSource(token);
        using var done=new CancellationTokenSource();
        var pulse=KeepAlive(running,done.Token);
        var outcome="failed";
        try
        {
            running.Token.ThrowIfCancellationRequested();
            Report("GPU assigned. Local order starts.");
            var result=await start(running.Token).ConfigureAwait(false);
            running.Token.ThrowIfCancellationRequested();
            if(result is not int exit || exit==0)outcome="completed";
            return result;
        }
        catch(OperationCanceledException){outcome="cancelled";throw;}
        finally
        {
            await done.CancelAsync().ConfigureAwait(false);
            try { await pulse.ConfigureAwait(false); }
            finally { await Finish(running.IsCancellationRequested?"cancelled":outcome).ConfigureAwait(false); }
        }
    }
}
