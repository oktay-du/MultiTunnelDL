using System.Diagnostics;

namespace MultiTunnelDL.Core;

internal static class PythonWorker
{
    // Only an explicit local selection plus an independently approved digest may
    // replace a provider host. Inventory files and PATH are never launch sources.
    internal static string? Selection(string role)
    {
        string key = "MTDL_" + role + "_PYTHON";
        if (Environment.GetEnvironmentVariable(key) != null ||
            Environment.GetEnvironmentVariable(key + "_SHA256") != null) return key;
        if (role != "STUDIO" && (Environment.GetEnvironmentVariable("MTDL_SHARED_PYTHON") != null ||
            Environment.GetEnvironmentVariable("MTDL_SHARED_PYTHON_SHA256") != null)) return "MTDL_SHARED_PYTHON";
        return null;
    }

    internal static bool PolicyConfigured(string role)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            var policy = PythonApproval.Read();
            policy.Authorize(role, role == "STUDIO" ? policy.Training : policy.AI);
            return true;
        }
        catch { return false; }
    }

    internal static PythonLease OpenHost(string role, string fallback, string? providerHash)
    {
        string? key = Selection(role);
        PythonApproval policy;
        try { policy = PythonApproval.Read(); }
        catch { throw PythonApproval.Denied(); }
        // A clean profile never needs to inherit Python environment variables.
        string approved = role == "STUDIO" ? policy.Training : policy.AI;
        string? path = key == null ? approved : Environment.GetEnvironmentVariable(key);
        string? hash = key == null ? (approved.Equals(fallback, StringComparison.OrdinalIgnoreCase) ? providerHash : null) : Environment.GetEnvironmentVariable(key + "_SHA256");
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path) ||
            !Path.GetFileName(path).Equals("python.exe", StringComparison.OrdinalIgnoreCase) ||
            (key != null && (hash?.Length != 64 || !hash.All(char.IsAsciiHexDigit))))
            throw new NotSupportedException($"Select a trusted local python.exe and SHA-256 for {role} or clear the override to use the machine policy.");
        try { return new PythonLease(policy, role, path, hash); }
        catch { throw PythonApproval.Denied(); }
    }

    internal static void Configure(ProcessStartInfo info, string? source, PythonLease lease)
    {
        string role = lease.Role;
        PythonApproval policy;
        try
        {
            policy = lease.Approval;
            // Do not continue with stale pins after a revocation or a policy change.
            if (policy != PythonApproval.Read()) throw PythonApproval.Denied();
            PythonApproval.Exact(info.FileName, lease.Name);
            policy.Authorize(role, info.FileName);
            if (!OperatingSystem.IsWindows()) throw PythonApproval.Denied();
            ValidateBase(info.FileName, policy.Base);
        }
        catch { throw PythonApproval.Denied(); }
        if (!Path.IsPathFullyQualified(info.FileName) ||
            FileVersionInfo.GetVersionInfo(info.FileName).ProductVersion != "3.14.11")
            throw new NotSupportedException("Worker requires CPython 3.14.11 x64 GIL. Select a compatible environment.");

        if (info.Environment.Keys.Any(k => k.StartsWith("PYTHON", StringComparison.OrdinalIgnoreCase)
            || k.Equals("__PYVENV_LAUNCHER__", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Unexpected Python environment override.");
        info.Environment["PYTHON_JIT"] = !policy.FromV3 && Environment.GetEnvironmentVariable("MTDL_PYTHON_JIT") == "0" ? "0" : "1";
        info.ArgumentList.Add("-sPSB");
        info.ArgumentList.Add("-X");
        info.ArgumentList.Add("utf8");
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add(Probe + "\n" + Sites + "\n" + PackageCheck + "\n" +
            (source ?? "import runpy,sys;sys.argv.pop(0);runpy.run_path(sys.argv[0],run_name='__main__')"));
        info.ArgumentList.Add(role);
        info.ArgumentList.Add(info.FileName);
        info.ArgumentList.Add(policy.Base);
    }

    // Test the selected interpreter in a clean child without importing Torch,
    // creating a GPU context, reading user content or running site startup hooks.
    internal static async Task CheckSelected(PythonLease lease, CancellationToken token)
    {
        string host = lease.Name;
        string role = lease.Role;
        token.ThrowIfCancellationRequested();
        OfflineTestGuard.RequireLive();
        var check = new ProcessStartInfo(host) {
            UseShellExecute=false, CreateNoWindow=true, WorkingDirectory=Environment.SystemDirectory,
            RedirectStandardError=true, RedirectStandardOutput=true, RedirectStandardInput=true
        };
        check.Environment.Clear();
        check.Environment["SystemRoot"] = Environment.GetEnvironmentVariable("SystemRoot");
        check.Environment["PATH"] = Environment.SystemDirectory;
        Configure(check, "print('verified')", lease);
        token.ThrowIfCancellationRequested();
        OfflineTestGuard.RequireLive();
        using var child = Process.Start(check) ?? throw new IOException("Python validation failed.");
        child.StandardInput.Close();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            await child.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            if (child.ExitCode != 0 || child.StandardOutput.ReadToEnd().Trim() != "verified")
                throw new NotSupportedException($"Incompatible {role} Python, JIT or packages. Check the approved role. No packages changed.");
        }
        catch (OperationCanceledException)
        {
            try { child.Kill(true); } catch (InvalidOperationException) { }
            token.ThrowIfCancellationRequested();
            throw new TimeoutException("Python validation timed out. Check the approved role.");
        }
    }

    private const string Sites = """
from pathlib import Path
if not sys.flags.no_site:
    raise SystemExit('Python startup hooks enabled')
role,host,base=sys.argv[1:4]
del sys.argv[1:4]
root=Path(host).parent.parent
def same(actual,expected):
    return Path(actual).resolve(strict=True)==expected and Path(actual)==expected
if not (same(sys.executable,Path(host)) and same(sys.prefix,root)
        and same(sys.base_prefix,Path(base).parent) and same(sys._base_executable,Path(base))
        and root!=Path(base).parent):
    raise SystemExit('Python identity mismatch')
site_dir=root/'Lib'/'site-packages'
if not site_dir.is_dir() or not same(site_dir,site_dir):
    raise SystemExit('Unexpected package directory')
""";

    private const string PackageCheck = """
import importlib.metadata as md,re
from importlib.machinery import PathFinder
def check_role(role,site_dir):
    if role not in ('MEDIA','AION','STUDIO'):
        raise SystemExit('Unknown Python role')
    studio=role=='STUDIO'
    versions={}
    for d in md.distributions(path=[str(site_dir)]):
        name=re.sub(r'[-_.]+','_',d.name.lower())
        if name in versions or not d.version:
            raise SystemExit('Ambiguous package metadata')
        versions[name]=d.version
    expected={'torch':'2.14.1+cu132','unsloth':'2026.12.17','unsloth_zoo':'2026.12.14'} if studio else {'torch':'2.17.0.dev20261228+cu135','unsloth':'2024.8'}
    if any(versions.get(k)!=v for k,v in expected.items()):
        raise SystemExit('Python role package mismatch')
    if not studio and ('unsloth_zoo' in versions or PathFinder.find_spec('unsloth_zoo',[str(site_dir)])):
        raise SystemExit('Unexpected Zoo package')
    if not studio and ('numpy' not in versions or not any(k in versions for k in ('onnxruntime','onnxruntime_gpu','onnxruntime_directml'))):
        raise SystemExit('Missing media dependencies')
    for module in (*expected, *(('unsloth_cli',) if studio else ('numpy','onnxruntime'))):
        spec=PathFinder.find_spec(module,[str(site_dir)])
        if not spec or not spec.origin or not Path(spec.origin).resolve().is_relative_to(site_dir):
            raise SystemExit('Missing or external module')
check_role(role,site_dir)
sys.path.append(str(site_dir))
""";

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void ValidateBase(string host, string approvedBase)
    {
        OfflineTestGuard.RequireLive();
        if (!Path.IsPathFullyQualified(host)) throw new InvalidDataException();
        var dir = Path.GetDirectoryName(host)!;
        var cfg = Path.Combine(dir, "..", "pyvenv.cfg");
        var expected = host;
        if (Path.GetFileName(dir).Equals("Scripts", StringComparison.OrdinalIgnoreCase))
        {
            if (new FileInfo(LocalShareFiles.ValidatePath(cfg)).Length > 16384) throw new InvalidDataException("Invalid virtual environment configuration.");
            var home = File.ReadLines(cfg).Select(x => x.Split('=', 2))
                .Single(x => x.Length == 2 && x[0].Trim().Equals("home", StringComparison.OrdinalIgnoreCase))[1].Trim();
            if (!Path.IsPathFullyQualified(home)) throw new InvalidDataException();
            expected = LocalShareFiles.ValidatePath(Path.Combine(home, "python.exe"));
        }
        PythonApproval.Exact(expected, approvedBase);
        foreach (var hive in new[] { Microsoft.Win32.Registry.LocalMachine, Microsoft.Win32.Registry.CurrentUser })
        {
            using var key = hive.OpenSubKey(@"Software\Python\PythonCore\3.14\InstallPath");
            var path = key?.GetValue("ExecutablePath") as string ??
                (key?.GetValue("") is string folder ? Path.Combine(folder,"python.exe") : null);
            if (path != null && Path.IsPathFullyQualified(path) &&
                Path.GetFullPath(path).Equals(Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase) &&
                File.Exists(LocalShareFiles.ValidatePath(path)) &&
                FileVersionInfo.GetVersionInfo(LocalShareFiles.ValidatePath(path)).ProductVersion == "3.14.11") return;
        }
        throw new NotSupportedException("Register the matching CPython 3.14.11 base for this worker.");
    }

    private const string Probe = """
import os,sys,sysconfig
if (sys.implementation.name!='cpython' or sys.version_info[:3]!=(3,14,11)
    or sysconfig.get_platform()!='win-amd64' or sysconfig.get_config_var('Py_GIL_DISABLED')
    or not sys._is_gil_enabled() or not sys.flags.safe_path or not sys.flags.no_user_site):
    raise SystemExit('Unexpected Python worker ABI')
jit=getattr(sys,'_jit',None)
print('cp314 GIL=1 JIT available=%s enabled=%s'%(bool(jit and jit.is_available()),bool(jit and jit.is_enabled())),file=sys.stderr)
if bool(jit and sys._jit.is_enabled()) != (os.environ['PYTHON_JIT']=='1'):
    raise SystemExit('Unexpected Python worker JIT state')
""";
}
