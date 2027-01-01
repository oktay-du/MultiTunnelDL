namespace MultiTunnelDL.Core;

// This is a launch preference, not a Windows logon or security policy. The
// engine lock serializes changes. A pending pause is visible before selecting
// a profile without reading any private settings or starting the engine.
internal sealed record PausedDesktop(int Version,string[] Profiles);

public static class DesktopStartupPause
{
    private static string PathName=>Path.Combine(LocalUsers.Home,"desktop-autostart-pause.bin");
    public static bool Pending=>File.Exists(PathName);

    public static bool ManualLaunch(string[] args)
    {
        if(args.Length>=2 && args[0]=="--local-user")args=args[2..];
        return args is [] or ["--admin"] or ["--wait-for-instance"];
    }

    public static bool Suppress(string[] args)=>!ManualLaunch(args) && Pending;

    private static string[] Read()
    {
        if(!Pending)return [];
        var info=new FileInfo(PathName);
        if(info.Length is <16 or >16384 || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException(I18n.Diagnostic("The car start break is damaged.", "c6402bff2bac"));
        var pause=Storage.ReadProtected<PausedDesktop>(PathName);
        if(pause is not {Version:1,Profiles.Length:>0 and <=32} ||
            pause.Profiles.Any(p=>!Guid.TryParseExact(p,"N",out _)))
            throw new InvalidDataException(I18n.Diagnostic("The autostart pause is invalid.", "0a09117341ad"));
        return pause.Profiles;
    }

    public static void Pause()
    {
        if(LocalUsers.Locked)throw new UnauthorizedAccessException(I18n.Diagnostic("First register.", "b72efbb0324f"));
        var id=LocalUsers.Current().Id;
        string[] profiles=Read();
        if(!profiles.Contains(id))Storage.WriteProtected(PathName,new PausedDesktop(1,[..profiles,id]));
    }

    // Invoke only when the authenticated desktop actually becomes visible.
    // Command-line, file, link and startup launches cannot consume the pause.
    public static bool ResumeAfterOpen(string[] args)
    {
        if(!ManualLaunch(args) || !Pending || LocalUsers.Locked)return false;
        var id=LocalUsers.Current().Id;
        var profiles=Read();
        if(!profiles.Contains(id))return false;
        string[] remaining=[..profiles.Where(x=>x!=id)];
        if(remaining.Length>0)Storage.WriteProtected(PathName,new PausedDesktop(1,remaining));
        else File.Delete(PathName);
        return true;
    }
}
