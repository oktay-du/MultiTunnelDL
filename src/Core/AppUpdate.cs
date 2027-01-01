using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace MultiTunnelDL.Core;

public sealed record UpdateResult(string State,string Message,string Installed,string Source,
    string? Target=null,long Size=0,string? review_id=null);

public static class AppUpdate
{
    const string Key="4ffa059d872e5c2bf6ff5556e9740279b31dc95790aedb25386129d605609b74";
    public static readonly string Installed=typeof(AppUpdate).Assembly.GetName().Version!.ToString(3);
    static string? Repository {
        get {
            var value=Environment.GetEnvironmentVariable("MULTITUNNELDL_UPDATE_REPOSITORY");
            return value!=null && Regex.IsMatch(value,@"\A[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9][A-Za-z0-9_.-]{0,99}\z")?value:null;
        }
    }
    public static UpdateResult Status()=>new("status",DesktopPlatform.Wine ? I18n.Get("To update on Linux, extract the new Linux package into a separate folder. Your profile stays in your user directory.", "4690718b9894") : "Not checked yet.",Installed,
        Repository is {} repo?"GitHub · "+repo+" · Stable":"Private build · no release source configured");

    public static async Task<UpdateResult> Run(CancellationToken token,string? target=null,string? review=null,bool confirmed=false)
    {
        var initial=Status();
        if(target!=null && (!confirmed || string.IsNullOrEmpty(review)))
            return initial with{State="confirmation_required",Message="Confirm the target version and test."};
        if(!DesktopPlatform.NativeWindows || RuntimeInformation.ProcessArchitecture!=Architecture.X64)
            return initial with{State="incompatible",Message="This package is for Windows x64."};
        if(OfflineTestGuard.IsSealed || Repository is not {} repo)
            return initial with{State="unavailable",Message="No active update source. The separate Windows updater remains usable."};
        OfflineTestGuard.RequireLive();
        using var handler=new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false};
        using var client=new HttpClient(handler){Timeout=TimeSpan.FromMinutes(3)};
        return await Execute(client,repo,Installed,target,review,Launch,token).ConfigureAwait(false);
    }

    static bool Launch(string file)
    {
        var bin=new DirectoryInfo(AppContext.BaseDirectory);
        if(!bin.Name.Equals("Windows",StringComparison.OrdinalIgnoreCase) ||
           !string.Equals(bin.Parent?.Name,"dist",StringComparison.OrdinalIgnoreCase) || bin.Parent?.Parent is not {} root)
            return false;
        var info=new ProcessStartInfo(file){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(file)!};
        info.ArgumentList.Add("--root");info.ArgumentList.Add(root.FullName);
        OfflineTestGuard.RequireLive();
        using var child=Process.Start(info);
        return child!=null;
    }

    internal static async Task<UpdateResult> Execute(HttpClient client,string repo,string installed,string? target,
        string? review,Func<string,bool> launch,CancellationToken token)
    {
        UpdateResult Result(string state,string text)=>new(state,text,installed,"GitHub · "+repo+" · Stable");
        var invalid=Result("verification_error","Check failed. Please check again for updates.");
        var missing=Result("incompatible","There is no suitable Windows x64 package.");
        var unavailable=Result("unavailable","Unavailable source. Check connection and release source.");
        string? folder=null;
        try{
            client.DefaultRequestHeaders.UserAgent.ParseAdd("MultiTunnelDL/"+installed);
            using var response=await client.GetAsync($"https://api.github.com/repos/{repo}/releases/latest",HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            if(response.StatusCode==HttpStatusCode.NotFound)return missing;
            if(!response.IsSuccessStatusCode)return unavailable;
            await response.Content.LoadIntoBufferAsync(2_000_000,token).ConfigureAwait(false);
            using var json=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
            var data=json.RootElement;
            if(data.GetProperty("draft").GetBoolean() || data.GetProperty("prerelease").GetBoolean())return missing;
            var tag=data.GetProperty("tag_name").GetString()??"";
            if(!Regex.IsMatch(tag,@"\Av(0|[1-9]\d{0,5})(\.(0|[1-9]\d{0,5})){2}\z") ||
                !Version.TryParse(tag[1..],out var version))return invalid;
            if(version<=Version.Parse(installed))return Result("current",version.ToString()==installed?"MultiTunnelDL is current.":"The installed version is newer than the stable release.");
            // Only accept the exact asset name for this tag. Older releases used a second version.
            var pattern = version >= new Version(0, 8, 38)
                ? @"\AMultiTunnelDL-" + Regex.Escape(tag[1..]) + @"-x64\.exe\z"
                : @"\Amtdl-" + Regex.Escape(tag[1..]) + @"-Matrix-Updater-[0-9]+\.[0-9]+\.[0-9]+-win-x64\.exe\z";
            var candidates=data.GetProperty("assets").EnumerateArray().Where(a=>Regex.IsMatch(a.GetProperty("name").GetString()??"",pattern)).ToArray();
            if(candidates.Length==0)return missing;
            if(candidates.Length!=1)return invalid;
            var asset=candidates[0];
            var name=asset.GetProperty("name").GetString()!;
            var address=$"https://github.com/{repo}/releases/download/{tag}/{name}";
            var size=asset.GetProperty("size").GetInt64();
            var digest=asset.GetProperty("digest").GetString()??"";
            if(size is <=320 or >536870912 || address!=asset.GetProperty("browser_download_url").GetString() ||
               !Regex.IsMatch(digest,@"\Asha256:[0-9a-fA-F]{64}\z"))return invalid;
            var id=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{address}\n{size}\n{digest}")));
            if(target==null)return new("available",$"Version {version} Available · {size/1048576.0:N1} MiB",installed,
                "GitHub · "+repo+" · Stable",tag[1..],size,id);
            if(target!=tag[1..] || review!=id)return Result("changed","Changed offer. Please re-check and confirm.");

            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromMinutes(5));
            folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MultiTunnelDL","Updates",Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var file=Path.Combine(folder,name);
            using(var download=await Fetch(client,new Uri(address),deadline.Token).ConfigureAwait(false)){
                if(!download.IsSuccessStatusCode)return unavailable;
                if(download.Content.Headers.ContentLength is long count && count!=size)return invalid;
                using var stream=await download.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
                using var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                var buffer=new byte[81920];
                int n;
                while((n=await stream.ReadAsync(buffer,deadline.Token).ConfigureAwait(false))!=0){
                    if(output.Length+n>size)return invalid;
                    await output.WriteAsync(buffer.AsMemory(0,n),deadline.Token).ConfigureAwait(false);
                }
            }
            using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(input.Length!=size || !Verify(input,digest[7..],target,token))return invalid;
            token.ThrowIfCancellationRequested();
            if(!launch(file))return Result("launch_failed","Updater could not be started. Check installation folder.");
            folder=null;
            return Result("handoff","Updater started. Confirm installation in the updater.");
        }catch(OperationCanceledException) when(token.IsCancellationRequested){return Result("cancelled","Canceled.");}
        catch(Exception e) when(e is HttpRequestException or OperationCanceledException){return unavailable;}
        catch(Exception e) when(e is not OutOfMemoryException){return invalid;}
        finally{if(folder!=null)try{Directory.Delete(folder,true);}catch(IOException){}catch(UnauthorizedAccessException){}}
    }
    static async Task<HttpResponseMessage> Fetch(HttpClient client,Uri uri,CancellationToken token)
    {
        for(int i=0;i<4;i++){
            var response=await client.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            if((int)response.StatusCode is <300 or >=400)return response;
            var next=response.Headers.Location;
            response.Dispose();
            if(next is not {IsAbsoluteUri:true,Scheme:"https",IsDefaultPort:true,UserInfo:""} ||
               next.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))throw new InvalidDataException();
            uri=next;
        }
        throw new InvalidDataException();
    }
    internal static bool Verify(Stream input,string digest,string target,CancellationToken token)
    {
        if(input.Length<=320 || input.ReadByte()!='M' || input.ReadByte()!='Z')return false;
        input.Position=0;
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] block=new byte[81920],message=new byte[256],signature=new byte[64];
        while(input.Position<input.Length-320){
            token.ThrowIfCancellationRequested();
            int n=(int)Math.Min(block.Length,input.Length-320-input.Position);
            input.ReadExactly(block,0,n);hash.AppendData(block,0,n);
        }
        var content=Convert.ToHexStringLower(hash.GetCurrentHash());
        input.ReadExactly(message);input.ReadExactly(signature);
        hash.AppendData(message);hash.AppendData(signature);
        if(!Convert.ToHexString(hash.GetHashAndReset()).Equals(digest,StringComparison.OrdinalIgnoreCase))return false;
        var verifier=new Ed25519Signer();
        verifier.Init(false,new Ed25519PublicKeyParameters(Convert.FromHexString(Key),0));
        verifier.BlockUpdate(message,0,message.Length);
        if(!verifier.VerifySignature(signature))return false;
        using var doc=JsonDocument.Parse(message);
        var root=doc.RootElement;
        return root.GetProperty("format").GetString()=="AV-WIN64-1" && root.GetProperty("app").GetString()=="multitunneldl" &&
            root.GetProperty("version").GetString()==target && content==root.GetProperty("sha256").GetString();
    }
}
