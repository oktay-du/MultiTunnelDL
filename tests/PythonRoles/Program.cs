using MultiTunnelDL.Core;
using System.Security.Cryptography;

var dir = Directory.CreateTempSubdirectory("role-check-");
try
{
    string Make(string name, string content)
    {
        string p = Path.GetFullPath(Path.Combine(dir.FullName, name));
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
        return p;
    }
    string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    string setup = Make("Base/python.exe", "base");
    string dll = Make("Base/python314.dll", "library");
    string ai = Make("AI/Scripts/python.exe", "identical inert stub");
    string training = Make("Training/Scripts/python.exe", "identical inert stub");
    string foreign = Make("Other/Scripts/python.exe", "identical inert stub");
    string a = Make("AI/pyvenv.cfg", "AI");
    string t = Make("Training/pyvenv.cfg", "Training");
    var policy = new PythonApproval(setup, ai, training, Hash(setup), Hash(dll),
        Hash(ai), Hash(training), Hash(a), Hash(t));
    int count = 0;
    void Check(string role, string path, bool accept, PythonApproval? signed = null, string? digest = null)
    {
        try
        {
            using var lease = new PythonLease(signed ?? policy, role, path, digest ?? Hash(ai));
            if (!accept || lease.Name != path || lease.Role != role) throw new Exception("Unexpected approval");
        }
        catch (NotSupportedException e) when (!accept && e.Message == PythonApproval.Denied().Message) {}
        count++;
    }
    Check("MEDIA", ai, true);
    Check("AION", ai, true);
    Check("STUDIO", training, true);
    Check("MEDIA", training, false);
    Check("AION", training, false);
    Check("STUDIO", ai, false);
    Check("STUDIO", foreign, false);
    Check("MEDIA", foreign, false);
    Check("other", ai, false);
    Check("MEDIA", "python.exe", false);
    Check("MEDIA", ai, false, policy with {Training = ai});
    Check("AION", ai, false, policy with {AIHash = Hash(a)});
    Check("MEDIA", ai, false, digest: Hash(a));
    Check("MEDIA", ai, false, policy with {DllHash = Hash(a)});
    Check("STUDIO", training, false, policy with {BaseHash = Hash(a)});
    File.AppendAllText(t, "changed");
    Check("STUDIO", training, false);
    File.AppendAllText(ai, "changed");
    Check("AION", ai, false);
    Console.WriteLine($"PASS {count} host and pin checks");
}
finally { dir.Delete(true); }

// This test executable is a child process. Do not query or launch any real host.
foreach (string scope in new[] {"SHARED","MEDIA","AION","STUDIO"})
    foreach (string suffix in new[] {"", "_SHA256"})
        Environment.SetEnvironmentVariable("MTDL_" + scope + "_PYTHON" + suffix, null);
Environment.SetEnvironmentVariable("MTDL_SHARED_PYTHON","synthetic");
void Expect(string role,string? key)
{
    if (PythonWorker.Selection(role) != key) throw new Exception("Role selector mismatch");
}
Expect("MEDIA","MTDL_SHARED_PYTHON");
Expect("AION","MTDL_SHARED_PYTHON");
Expect("STUDIO",null);
Environment.SetEnvironmentVariable("MTDL_MEDIA_PYTHON_SHA256",new string('0',64));
Expect("MEDIA","MTDL_MEDIA_PYTHON");
try
{
    using var invalid = PythonWorker.OpenHost("MEDIA", "unused", null);
    throw new Exception("Partial override was accepted");
}
catch (NotSupportedException) {}
Environment.SetEnvironmentVariable("MTDL_STUDIO_PYTHON","synthetic");
Expect("STUDIO","MTDL_STUDIO_PYTHON");
Console.WriteLine("PASS 6 selection checks");

// A selector and matching digest alone must not trigger an external interpreter.
if (!OperatingSystem.IsWindows())
{
    if (LocalAiBridge.PythonPolicyConfigured) throw new Exception("False policy signal");
    var temp = Directory.CreateTempSubdirectory("denied-role-");
    try
    {
        string candidate = Path.Combine(temp.FullName, "python.exe");
        File.WriteAllText(candidate, "inert fixture");
        Environment.SetEnvironmentVariable("MTDL_MEDIA_PYTHON",candidate);
        Environment.SetEnvironmentVariable("MTDL_MEDIA_PYTHON_SHA256",
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(candidate))));
        try
        {
            using var invalid = PythonWorker.OpenHost("MEDIA", candidate, null);
            throw new Exception("Denied machine authorized a host");
        }
        catch (NotSupportedException) {}
        Console.WriteLine("PASS 2 machine denial checks");
    }
    finally { temp.Delete(true); }
}

SharedSetupTests.Run();
