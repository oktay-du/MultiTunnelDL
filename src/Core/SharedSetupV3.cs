using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Win32;

namespace MultiTunnelDL.Core;

// The public status deliberately contains no selectors, paths, digests or registry data.
// Reading it never starts a worker. Verification is local to the individual worker lease.
public sealed record SharedSetupStatus(int Schema, string AppId, string[] Roles, string Approval, bool Verified);

internal static class SharedSetupV3
{
    internal const string RegistryPath = @"SOFTWARE\App-Verbund\SharedSetup\v3";
    internal const string ValueName = "PythonApproval";

    internal static SharedSetupStatus Inspect() =>
        Inspect(OperatingSystem.IsWindows(), () => OperatingSystem.IsWindows() ? Read() : null);

    internal static SharedSetupStatus Inspect(bool supported, Func<PythonApproval?> read)
    {
        string state = "unsupported";
        if (supported)
        {
            try { state = read() is null ? "missing" : "approved"; }
            catch { state = "invalid"; }
        }
        return new(3, "multitunneldl", ["base", "ai", "training"], state, false);
    }

    [SupportedOSPlatform("windows")]
    internal static PythonApproval? Read()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = machine.OpenSubKey(RegistryPath);
        if (key == null) return null;
        // A present but malformed value must never be treated as an absent policy.
        if (!key.GetValueNames().Contains(ValueName, StringComparer.OrdinalIgnoreCase)) return null;
        if (key.GetValueKind(ValueName) != RegistryValueKind.String ||
            key.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string json)
            throw PythonApproval.Denied();
        return Parse(json);
    }

    internal static PythonApproval Parse(string json)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > 32767) throw PythonApproval.Denied();
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                MaxDepth = 3, AllowDuplicateProperties = false
            });
            var root = doc.RootElement;
            static void Fields(JsonElement item, params string[] names)
            {
                if (item.GetPropertyCount() != names.Length ||
                    names.Any(n => !item.TryGetProperty(n, out _))) throw PythonApproval.Denied();
            }
            static string Text(JsonElement item, string name) =>
                item.GetProperty(name).GetString() ?? throw PythonApproval.Denied();
            static string Hash(JsonElement item, string name)
            {
                var value = Text(item, name);
                if (value.Length != 64 || !value.All(char.IsAsciiHexDigitLower)) throw PythonApproval.Denied();
                return value;
            }
            static string Host(JsonElement item, bool venv)
            {
                var s = Text(item, "exe");
                if (s.Length < 4 || !char.IsAsciiLetter(s[0]) || s[1] != ':' || s[2] != '\\' ||
                    s.AsSpan(3).IndexOfAny(":/*?\"<>|") >= 0 || s.Any(char.IsControl) ||
                    !s.EndsWith(venv ? @"\Scripts\python.exe" : @"\python.exe", StringComparison.Ordinal))
                    throw PythonApproval.Denied();
                foreach (var part in s[3..].Split('\\'))
                    if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' '))
                        throw PythonApproval.Denied();
                if (OperatingSystem.IsWindows()) PythonApproval.Exact(s, s);
                return s;
            }
            Fields(root, "schema", "python", "gil", "jit", "base", "ai", "training");
            var b = root.GetProperty("base");
            var a = root.GetProperty("ai");
            var t = root.GetProperty("training");
            Fields(b, "exe", "sha256", "dll_sha256");
            Fields(a, "exe", "sha256", "cfg_sha256", "torch", "cuda");
            Fields(t, "exe", "sha256", "cfg_sha256", "torch", "cuda", "unsloth", "unsloth_zoo");
            if (root.GetProperty("schema").GetInt32() != 3 || Text(root, "python") != "3.14.11" ||
                !root.GetProperty("gil").GetBoolean() || !root.GetProperty("jit").GetBoolean() ||
                Text(a, "torch") != "2.17.0.dev20261228+cu135" || Text(a, "cuda") != "13.5" ||
                Text(t, "torch") != "2.14.1+cu132" || Text(t, "cuda") != "13.2" ||
                Text(t, "unsloth") != "2026.12.17" || Text(t, "unsloth_zoo") != "2026.12.14")
                throw PythonApproval.Denied();
            string basis = Host(b, false), ai = Host(a, true), training = Host(t, true);
            if (new HashSet<string>([basis, ai, training], StringComparer.OrdinalIgnoreCase).Count != 3)
                throw PythonApproval.Denied();
            return new(basis, ai, training, Hash(b, "sha256"), Hash(b, "dll_sha256"),
                Hash(a, "sha256"), Hash(t, "sha256"), Hash(a, "cfg_sha256"), Hash(t, "cfg_sha256"))
                { FromV3 = true };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException
            or ArgumentException or IOException or OverflowException)
        {
            throw PythonApproval.Denied();
        }
    }
}
