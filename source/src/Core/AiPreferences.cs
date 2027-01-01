using System.Text.Json;
using System.Text.Json.Serialization;

namespace MultiTunnelDL.Core;

public sealed record AiPreferences([property:JsonRequired] bool OnlineDisabled,[property:JsonRequired] bool LocalDisabled)
{
    public bool WandOverlay {get;init;}=true;
    public int VideoStrength {get;init;}=75;
    public bool VideoDenoise {get;init;}=true;
    public bool VideoSupersample {get;init;}
    public bool VideoLight {get;init;}
    public bool VideoSmooth {get;init;}
    [JsonExtensionData] public Dictionary<string,JsonElement>? AdditionalSettings {get;init;}
    public bool ScheduleGpu {get;init;}
    // An enforced machine policy must not rewrite a user's standalone preference.
    internal static bool ManagedGpu=>string.Equals(Environment.GetEnvironmentVariable("APP_CONTROL_GPU_POLICY"),
        "managed",StringComparison.OrdinalIgnoreCase);
    [JsonIgnore] internal bool UsesScheduler=>ManagedGpu || ScheduleGpu;
    public bool UseUnsloth {get;init;}
    public bool ParallelVideoAndText {get;init;}
    public bool EnhanceVideo {get;init;}
    public bool EnhancePosters {get;init;}
    public string TextModel { get; init; } = "auto";
    internal static string PolicyFile=>Path.Combine(Storage.Root,"ai-privacy.json");
    public static AiPreferences Load()
    {
        // Re-read on demand so an existing CLI, MCP or API session sees a change on its next request.
        try{
            using var stream=new FileStream(PolicyFile,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            if(stream.Length is <2 or >1024)return new(true,true);
            return JsonSerializer.Deserialize<AiPreferences>(stream,Storage.Json)??new(true,true);
        }
        catch(FileNotFoundException){return new(true,false);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or FormatException)
        {return new(true,true);}
    }

    // Only the interactive settings dialog can grant access. No automatic activation by an assistant.
    public void Save()
    {
        string path=PolicyFile;
        string next=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        bool written=false;
        try{
            using(var file=new FileStream(next,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                written=true;
                JsonSerializer.Serialize(file,this,Storage.Json);
                file.Flush(true);
            }
            File.Move(next,path,true);
            LocalAiBridge.ReleaseIdle();
            PlaybackPriority.Configure(ParallelVideoAndText);
        }
        finally{if(written && File.Exists(next))File.Delete(next);}
    }

    public static void RequireLocal()
    {
        if(Load().LocalDisabled)throw new FormatException(I18n.Diagnostic("Local AI functions are disabled in the settings.", "bbe67d200cd7"));
    }

    public static void RequireOnline()
    {
        if(Load().OnlineDisabled)throw new FormatException(I18n.Diagnostic("Online AI functions are disabled in the settings.", "01152866f6f5"));
    }
}
