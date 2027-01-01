using System.Security.Cryptography;
using Microsoft.Win32;

namespace MultiTunnelDL.Core;

// The selector is a request. Only an independently provisioned machine policy
// can authorize a host. Never bootstrap trust from the selected environment.
internal sealed record PythonApproval(string Base, string AI, string Training,
    string BaseHash, string DllHash, string AIHash, string TrainingHash,
    string AIConfigHash, string TrainingConfigHash)
{
    internal bool FromV3 { get; init; }

    internal static PythonApproval Read()
    {
        if (!OperatingSystem.IsWindows()) throw Denied();
        return SharedSetupV3.Read() ?? ReadLegacy();
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static PythonApproval ReadLegacy()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = machine.OpenSubKey(@"SOFTWARE\MultiTunnelDL\PythonRoles\v1");
        string Value(string name) =>
            key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string s &&
            key.GetValueKind(name) == RegistryValueKind.String ? s : throw Denied();
        return new(Value("Base"), Value("AI"), Value("Training"), Value("BaseHash"),
            Value("DllHash"), Value("AIHash"), Value("TrainingHash"),
            Value("AIConfigHash"), Value("TrainingConfigHash"));
    }

    internal static NotSupportedException Denied() =>
        new("Python role or machine approval is invalid. No automatic fallback.");

    internal static void Exact(string supplied, string approved)
    {
        if (!Path.IsPathFullyQualified(approved) || approved != Path.GetFullPath(approved) ||
            !string.Equals(supplied, approved, StringComparison.Ordinal)) throw Denied();
    }

    internal string Authorize(string role, string candidate)
    {
        if (role is not ("MEDIA" or "AION" or "STUDIO")) throw Denied();
        Exact(Base, Base);
        Exact(AI, AI);
        Exact(Training, Training);
        if (AI.Equals(Training, StringComparison.OrdinalIgnoreCase)) throw Denied();
        string expected = role == "STUDIO" ? Training : AI;
        Exact(candidate, expected);
        if (Path.GetFileName(Base) != "python.exe" || Path.GetFileName(expected) != "python.exe" ||
            Path.GetFileName(Path.GetDirectoryName(expected)) != "Scripts") throw Denied();
        return expected;
    }

    internal static void Verify(FileStream file, string sha)
    {
        file.Position = 0;
        if (sha.Length != 64 || !sha.All(char.IsAsciiHexDigit) ||
            !CryptographicOperations.FixedTimeEquals(SHA256.HashData(file), Convert.FromHexString(sha)))
            throw Denied();
    }
}

internal sealed class PythonLease : IDisposable
{
    private readonly List<FileStream> locks = new();
    internal string Role { get; }
    internal PythonApproval Approval { get; }
    public string Name => locks[0].SafeFileHandle.IsClosed ? throw PythonApproval.Denied() : locks[0].Name;
    public void Dispose() { foreach (var file in locks) file.Dispose(); }
    internal PythonLease(PythonApproval policy, string role, string path, string? requestedHash)
    {
        Role = role;
        Approval = policy;
        void Pin(string name, string hash)
        {
            var stream = LocalShareFiles.Open(name);
            locks.Add(stream);
            PythonApproval.Verify(stream, hash);
        }
        try
        {
            policy.Authorize(role, path);
            bool studio = role == "STUDIO";
            Pin(path, studio ? policy.TrainingHash : policy.AIHash);
            if (requestedHash != null) PythonApproval.Verify(locks[0], requestedHash);
            Pin(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(path))!, "pyvenv.cfg"),
                studio ? policy.TrainingConfigHash : policy.AIConfigHash);
            Pin(policy.Base, policy.BaseHash);
            Pin(Path.Combine(Path.GetDirectoryName(policy.Base)!, "python314.dll"), policy.DllHash);
        }
        catch { Dispose(); throw PythonApproval.Denied(); }
    }
}
