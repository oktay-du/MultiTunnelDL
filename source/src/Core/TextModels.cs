namespace MultiTunnelDL.Core;

public sealed record TextModelOption(string Id,string Label,bool Available,string Detail,bool CanGenerate);
public sealed record TextModelReport(string Preference,string? Automatic,int WindowsState,string Permission,TextModelOption[] Models);
public sealed record TextModelOutput(string Id,string Model,string Text,bool Local=true,bool VerifiedContent=false);

public static class TextModels
{
    public const string Phi3 = "phi3-mini-4k-int4";
    public const string Phi4 = "phi4-mini";
    public const string Bilge = "dem-bilge-9b-tr";
    public const string BilgeNotice = "Built with Bilge · https://bilge.gov.tr/license";
    public static bool Turkish(string id)=>GgufModels.Catalog.Any(x=>x.Id==id && x.Turkish);
    public static string Label(string id)=>id switch
    {
        "auto" or JarvisText.Id=>"Jarvis · Automatic", "aion"=>"Aion Instruct", "phi-silica"=>"Phi Silica",
        LocalAiBridge.Phi=>"Phi Silica · RTX",LocalAiBridge.Aion=>"Aion Instruct · WebGPU",LocalAiBridge.Mini=>"Phi-3 Mini · Ollama",
        "windows"=>"Windows-Sprachmodell", Phi3=>"Phi-3 Mini", Phi4=>"Phi-4 Mini",
        _=>GgufModels.Catalog.FirstOrDefault(m=>m.Id==id)?.Name??"Unknown model"
    };

    private static string WindowsFamily(string name)
    {
        string key=new string(name.Where(char.IsAsciiLetter).ToArray()).ToLowerInvariant();
        if(key.Contains("aion"))return "aion";
        if(key.Contains("phisilica") || key.Contains("phigpu"))return "phi-silica";
        return "windows";
    }

    private static void Require()
    {
        AiPreferences.RequireLocal();
        if(LocalUsers.Locked || OfflineTestGuard.IsSealed)
            throw new NotSupportedException(I18n.Diagnostic("Local language models are blocked for this session.", "75c815bf2000"));
    }

    private static async Task<(int State,string Access,string Family,string Info)> WindowsInfo(CancellationToken token)
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,26100))
            return (15,"Unavailable","","Windows 11 from build 26100 is required.");
        if(!WindowsSilica.Installed)return (44,"Unavailable","","Windows module for this installation is missing.");
        try
        {
            var (state,access)=await WindowsSilica.DiagnosticsAsync(token).ConfigureAwait(false);
            if(state!=0 || access!="Allowed")
                return (state,access,"",state==0?WindowsSilica.PermissionDescription(access):WindowsSilica.Describe(state));
            var (code,name,version)=await WindowsSilica.IdentifyAsync(token).ConfigureAwait(false);
            if(code!=0)return (code,access,"",WindowsSilica.Describe(code));
            var info=string.IsNullOrEmpty(name)?"Windows does not provide a model name.":name;
            if(version.Length>0)info+=" · "+version;
            return (0,access,WindowsFamily(name),info);
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested)
        {return (43,"Unavailable","","Time limit for Windows model query.");}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {return (43,"Unavailable","","Windows could not open the model.");}
    }

    public static async Task<TextModelReport> Discover(CancellationToken token)
    {
        Require();
        if (OperatingSystem.IsLinux()) return (await GgufModels.LinuxReport(token)) with {Automatic=JarvisText.Id};
        var system=await WindowsInfo(token).ConfigureAwait(false);
        var options=new List<TextModelOption>();
        foreach(string id in new[]{"aion","phi-silica","windows"})
        {
            bool ready=system.Family==id;
            if(id=="windows" && !ready)continue;
            options.Add(new(id, Label(id), ready, ready||system.Family=="" ? system.Info :
                "Windows is currently only “”"+Label(system.Family)+"‘Ready.",true));
        }
        var explicitModels=await LocalAiBridge.Discover(system.State,system.Access,token).ConfigureAwait(false);
        options.AddRange(await GgufModels.Describe(token).ConfigureAwait(false));
        bool installed=SignedPhi3.Installed;
        bool verified=installed && (await SignedPhi3.Check(token).ConfigureAwait(false))
            .Any(m=>m.Id==Phi3 && m.State=="verified");
        options.Add(new(Phi3,Label(Phi3),verified,!installed?"Local model package is missing.":
            verified?"Signature and package files confirmed · CPU · Short versions":"Integrity check failed.",false));
        token.ThrowIfCancellationRequested();
        Require();
        options.InsertRange(0,explicitModels);
        return new(AiPreferences.Load().TextModel,JarvisText.Id,system.State,system.Access,options.ToArray());
    }

    // Windows decides which release is active. The application never sets system-wide overrides.
    public static Task<TextModelOutput> Apply(string text,bool generate,CancellationToken token)=>
        Apply(text,generate,token,null);

    public static async Task<TextModelOutput> Apply(string text,bool generate,CancellationToken token,IProgress<string>? progress)
    {
        Require();
        if(string.IsNullOrWhiteSpace(text) || text.Length>LocalSummary.Limit || text.Contains('\0'))
            throw new FormatException(I18n.Diagnostic("Please enter 1 to 6,000 characters.", "194f3d33cd7c"));
        var preferences=AiPreferences.Load();
        var pref=preferences.TextModel;
        if(JarvisText.Selected(pref))
            return await JarvisText.Answer(text,generate,token,progress).ConfigureAwait(false);
        if (OperatingSystem.IsLinux())
        {
            var response = await GgufModels.LinuxAnswer(text,generate,token);
            Require();
            return new("phi3-gguf",Label("phi3-gguf"),response);
        }
        string id=pref;
        if(pref is "aion" or "phi-silica" or "windows")
        {
            var system=await WindowsInfo(token).ConfigureAwait(false);
            if(system.Family!=pref)
                throw new NotSupportedException(Label(pref)+(" " + I18n.Diagnostic("is not available.", "5c717cf38a36") + " ")+system.Info);
        }
        token.ThrowIfCancellationRequested();
        Require();
        if(AiPreferences.Load().TextModel!=pref)throw new OperationCanceledException(I18n.Diagnostic("Model selection has been changed.", "060cede21b40"));
        if(preferences.UsesScheduler && id is "aion" or "phi-silica" or "windows")
            throw new GpuJobException("gpu_unavailable",PhiVideoMemory.ManagedNotice);
        string? answer;
        try{
            answer=id switch
            {
                LocalAiBridge.Phi or LocalAiBridge.Aion or LocalAiBridge.Mini=>await JarvisGpu.Run(new(id),progress,scheduled=>{
                    if(AiPreferences.Load().TextModel!=pref)throw new OperationCanceledException();
                    return PlaybackPriority.Run(scheduled,ct=>LocalAiBridge.Answer(id,text,generate,ct));
                },token).ConfigureAwait(false),
                Phi3 when !generate && SignedPhi3.Installed=>await LocalSummary.Create(new SignedPhi3(),text,token).ConfigureAwait(false),
                _ when GgufModels.Catalog.FirstOrDefault(x=>x.Id==id) is ModelEdition edition =>
                    await GgufModels.ScheduledAnswer(edition,text,generate,preferences,progress,token).ConfigureAwait(false),
                "aion" or "phi-silica" or "windows"=>await WindowsSilica.RunText(text,id,generate,token).ConfigureAwait(false),
                _=>throw new NotSupportedException(generate?I18n.Diagnostic("No model available for free responses. Check the model selection in the settings.", "0a1e6e029d02"):
                    "No language model is available, but the original shortened lines are still possible.")
            };
        }
        catch(LocalAiBridge.SelectionExpired) when(id==LocalAiBridge.Phi && !generate){
            token.ThrowIfCancellationRequested();
            Require();
            if(AiPreferences.Load().TextModel!=pref || PlaybackPriority.VideoActive)throw new OperationCanceledException();
            return new("source-extract","Original extract · Phi time limit",new PhiExtract(text).SourceExcerpt());
        }
        token.ThrowIfCancellationRequested();
        Require();
        if(AiPreferences.Load().TextModel!=pref)throw new OperationCanceledException(I18n.Diagnostic("Model selection has been changed.", "060cede21b40"));
        if(string.IsNullOrWhiteSpace(answer))throw new NotSupportedException(I18n.Diagnostic("Not a complete answer.", "5313a9b0017d"));
        return new(id,Label(id),answer);
    }
}
