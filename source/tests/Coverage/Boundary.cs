using System.Net;
using System.Reflection;
using System.Text.Json;
using MultiTunnelDL.Core;

int count = 0;
void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
    Console.WriteLine("PASS boundary " + message);
    count++;
}
object Invoke(string type, string method, params object[] values)
{
    var asm = Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, type == "Files" ? "Setup.dll" : "Starter.dll"));
    return asm.GetType(type).GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, values);
}
void Reject<T>(Action action, string label) where T : Exception
{
    try { action(); }
    catch (TargetInvocationException e) when (e.InnerException is T) { Check(true, label); return; }
    throw new Exception("Expected " + typeof(T).Name + " for " + label);
}
var temp = Directory.CreateTempSubdirectory("mtdl boundaries ");
try
{
    string At(string name) => Path.Combine(temp.FullName, name);
    if (OperatingSystem.IsLinux())
    {
        var profile = At("unix profile");
        Environment.SetEnvironmentVariable("MULTITUNNELDL_DATA", profile);
        Check(!Engine.StartsWithWindows(), "no registry lookup on Linux");
        try { Engine.SetWindowsStartup("fixture", true); throw new Exception("registry write allowed"); }
        catch (PlatformNotSupportedException) { Check(!Directory.Exists(profile), "autostart refused without state changes"); }
        Check(Storage.Instance == LocalUsers.PipeFor(Storage.Root, "unix:" + Environment.UserName), "user scoped Unix instance");
        var protocol = Transport.CreatePrivateProtocolDirectory();
        Check(Path.GetDirectoryName(protocol) == Path.GetFullPath(profile)
            && File.GetUnixFileMode(protocol) == (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute),
            "owner-only protocol directory");
        Check(!PlaybackPriority.VideoActive, "no stale video marker");
        var method = typeof(LocalAiBridge).GetMethod("WindowsGpuSlot", BindingFlags.Static | BindingFlags.NonPublic);
        Reject<PlatformNotSupportedException>(() => method.Invoke(null, null), "no uncoordinated Windows GPU worker");
    }
    string Apply(string destination) => (string)Invoke("Files", "Apply", destination);
    foreach (string path in new[] { "", " ", "../somewhere", "/" })
        Reject<IOException>(() => Apply(path), "invalid root " + path);
    Directory.CreateDirectory(At("unknown"));
    File.WriteAllText(At("unknown/data"), "personal");
    Reject<IOException>(() => Apply(At("unknown")), "refuse unrelated directory");
    Check(File.ReadAllText(At("unknown/data")) == "personal", "unrelated file intact");
    var root = At("existing");
    var dir = Directory.CreateDirectory(At("existing/dist/Windows")).FullName;
    string dll = Path.Combine(dir, "MultiTunnelDL.dll");
    File.WriteAllText(dll, "old");
    File.WriteAllText(Path.ChangeExtension(dll, "exe"), "new");
    File.WriteAllText(At("existing/late"), "keep");
    Reject<IOException>(() => Apply(root), "late write failure");
    Check(File.ReadAllText(dll) == "old" && File.ReadAllText(At("existing/late")) == "keep"
        && !File.Exists(At("existing/MultiTunnelDL starten.exe"))
        && !Directory.EnumerateDirectories(root, ".install-*").Any(), "rollback of new and replaced files");
    File.Delete(At("existing/late"));
    Directory.CreateSymbolicLink(At("existing/late"), At("unknown"));
    Reject<IOException>(() => Apply(root), "linked destination");
    Check(!File.Exists(At("unknown/file")) && File.ReadAllText(dll) == "old", "no redirected writes");
    Directory.Delete(At("existing/late"));
    Check(Apply(dir).Contains("Programmsicherung") && File.ReadAllText(dll) == "new", "confirmed existing tree");
    Check(Apply(At("existing/dist")).Contains("aktuell"), "repeat via parent");
    Directory.CreateDirectory(At("existing/Windows"));
    foreach (string ext in new[] { "dll", "exe" })
        File.WriteAllText(At("existing/Windows/MultiTunnelDL." + ext), "new");
    Reject<IOException>(() => Apply(root), "ambiguous layout");
    Check(Apply(At("blank")).StartsWith("Installation abgeschlossen"), "fresh");
    Reject<IOException>(() => Apply(At("unknown/data")), "file as destination");

    var cache = At("net/runtime");
    bool Valid() => (bool)Invoke("Runtime", "Verified", cache, CancellationToken.None);
    Check(!Valid() && !(bool)Invoke("Runtime", "HasDesktop", ""), "no runtime");
    Directory.CreateDirectory(cache);
    File.WriteAllText(Path.Combine(cache, "sentinel"), "preserve");
    var mock = new LocalHandler();
    using var client = new HttpClient(mock);
    var progress = new List<int>();
    void Install(CancellationToken t) => Invoke("Runtime", "Install", cache, client,
        (Action<string, int>)((_, n) => progress.Add(n)), t);
    Reject<OperationCanceledException>(() => Install(new CancellationToken(true)), "cancelled before transfer");
    Check(mock.Count == 0, "no request on cancellation");
    using (File.Open(At("net/setup.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
        Reject<IOException>(() => Install(default), "concurrent setup excluded");
    Reject<HttpRequestException>(() => Install(default), "fake upstream failure");
    mock.HttpCode = 200;
    Reject<InvalidDataException>(() => Install(default), "truncated runtime refused");
    Check(File.ReadAllText(Path.Combine(cache, "sentinel")) == "preserve" &&
        !Directory.EnumerateDirectories(At("net"), "setup-*").Any(), "failed staging cleanup");
    if (args.Length > 0)
    {
        mock.Runtime = args[0];
        Install(default);
        Check(Valid() && progress.Last() == 95 && Directory.GetDirectories(At("net"), "runtime.alt-*").Length == 1,
              "real runtime from offline fixture");
        int calls = mock.Count;
        Install(default);
        Check(calls == mock.Count, "verified cache reuse");
        File.AppendAllText(Path.Combine(cache, "dotnet.exe"), "corrupt");
        Check(!Valid(), "damaged cache rejected");
    }
    OfflineTestGuard.Seal();
    foreach (var input in new[] { "", "null", "{", new string('X', 1048577) })
    {
        var output = new StringWriter();
        int rc = await RecoveryWorker.Run(new StringReader(input), output, default);
        using var json = JsonDocument.Parse(output.ToString());
        Check(rc == 1 && json.RootElement.GetProperty("port").GetInt32() == 0 &&
            json.RootElement.GetProperty("error").GetString().Length > 0, "bad recovery request " + input.Length);
    }
    Check((await AppUpdate.Run(default, "1.0.0")).State == "confirmation_required", "update requires confirmation");
    foreach (var (code, data, expected) in new (int, string, string)[] {
        (404, "{}", "incompatible"), (500, "{}", "unavailable"), (200, "{}", "verification_error"),
        (200, "{", "verification_error"), (200, """{"draft":true}""", "incompatible"),
        (200, """{"draft":false,"prerelease":true}""", "incompatible"),
        (200, """{"draft":false,"prerelease":false,"tag_name":"v01.2.3"}""", "verification_error") })
    {
        var handler = new LocalHandler { HttpCode = code, Json = data };
        using var fake = new HttpClient(handler);
        var reply = await AppUpdate.Execute(fake, "example/test", "0.0.1", null, null,
            _ => throw new Exception("unexpected launch"), default);
        Check(reply.State == expected && handler.Count == 1, "release response " + code + " " + data);
    }
    OfflineTestGuard.Verify();
    Console.WriteLine("Boundary checks passed " + count);
}
finally { temp.Delete(true); }

sealed class LocalHandler : HttpMessageHandler
{
    public int Count, HttpCode = 503;
    public string Runtime, Json = "{}";
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Count++;
        var url = request.RequestUri;
        if (url.Scheme != "https" || url.Host is not ("builds.dotnet.microsoft.com" or "api.github.com"))
            throw new Exception("Unexpected endpoint");
        HttpContent content = Runtime == null ? new StringContent(Json) : new StreamContent(File.OpenRead(
            Path.Combine(Runtime, url.AbsolutePath.Contains("aspnetcore") ? "aspnetcore-runtime.zip" : "windowsdesktop.zip")));
        return Task.FromResult(new HttpResponseMessage((HttpStatusCode)HttpCode) { Content = content });
    }
}
