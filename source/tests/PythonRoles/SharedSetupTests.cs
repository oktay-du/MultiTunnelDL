using MultiTunnelDL.Core;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class SharedSetupTests
{
    internal static void Run()
    {
        const string basis = @"C:\CPython\python.exe", ai = @"C:\Common AI\Scripts\python.exe",
            training = @"C:\Training\Scripts\python.exe";
        string Hash(char value) => new(value, 64);
        var json = JsonSerializer.Serialize(new
        {
            schema = 3, python = "3.14.11", gil = true, jit = true,
            @base = new { exe = basis, sha256 = Hash('a'), dll_sha256 = Hash('b') },
            ai = new { exe = ai, sha256 = Hash('c'), cfg_sha256 = Hash('d'), torch = "2.17.0.dev20261228+cu135", cuda = "13.5" },
            training = new { exe = training, sha256 = Hash('c'), cfg_sha256 = Hash('f'), torch = "2.14.1+cu132", cuda = "13.2",
                unsloth = "2026.12.17", unsloth_zoo = "2026.12.14" }
        });
        var parsed = SharedSetupV3.Parse(json);
        if (parsed != new PythonApproval(basis, ai, training, Hash('a'), Hash('b'), Hash('c'), Hash('c'),
            Hash('d'), Hash('f')) { FromV3 = true }) throw new Exception("Mapping");
        int count = 1;
        void Reject(string text)
        {
            try { SharedSetupV3.Parse(text); throw new Exception("Accepted case " + count); }
            catch (NotSupportedException e) when (e.Message == PythonApproval.Denied().Message) { count++; }
        }
        foreach (var item in new[] { "", " ", "[]", "true", "null", "{}", "{", json + json, json + new string(' ',32768),
            json.Replace("{\"schema\"", "{\"schema\":3,\"schema\""), json.Replace("\"exe\":", "\"exe\":false,\"exe\":"),
            json.Replace("\"jit\"", "\"Jit\""), json.Replace("3.14.11", "3.14.10"), json.Replace("13.5","13.2"),
            json.Replace("13.2","13.5"), json.Replace("2026.12.14","2026.12.13"), json.Replace("2026.12.17","2026.12.16"),
            json.Replace("cu135","cu132"), json.Replace("cu132","cu135"), json.Replace("true","false"),
            json.Replace("\"schema\":3", "\"schema\":3.0") }) Reject(item);
        JsonObject Copy() => JsonNode.Parse(json)!.AsObject();
        foreach (string section in new[] {"", "base", "ai", "training"})
        {
            var obj = Copy();
            var node = section == "" ? obj : obj[section]!.AsObject();
            node.Add("unknown", "never accepted");
            Reject(obj.ToJsonString());
            node.Remove("unknown");
            foreach (var key in node.Select(p => p.Key).ToArray())
            {
                JsonNode? saved = node[key];
                node.Remove(key);
                Reject(obj.ToJsonString());
                node[key] = null;
                Reject(obj.ToJsonString());
                node[key] = key.EndsWith("sha256") ? Hash('A') : "wrong";
                Reject(obj.ToJsonString());
                if (key.EndsWith("sha256"))
                    foreach (var hash in new[]{Hash('x'), Hash('0')[..63], Hash('1')+"2"})
                    {
                        node[key] = hash;
                        Reject(obj.ToJsonString());
                    }
                node[key] = saved;
            }
        }
        foreach (var name in new[] { @"\bad\Scripts\python.exe", @"\\host\a\Scripts\python.exe",
            @"\\?\C:\env\Scripts\python.exe", @"C:\..\Scripts\python.exe", @"C:\dir.\Scripts\python.exe",
            @"C:\dir \Scripts\python.exe", @"C:\dir\\Scripts\python.exe", @"C:\dir:alt\Scripts\python.exe",
            @"C:\dir\python.exe", @"C:/dir/Scripts/python.exe", "C:\0\\Scripts\\python.exe", training.ToLowerInvariant() })
        {
            var obj = Copy();
            obj["ai"]!["exe"] = name;
            Reject(obj.ToJsonString());
        }
        void State(string expected, bool supported, Func<PythonApproval?> read)
        {
            var state = SharedSetupV3.Inspect(supported, read);
            if (state.Approval != expected || state.Verified || state.Schema != 3 ||
                state.AppId != "multitunneldl" || !state.Roles.SequenceEqual(["base","ai","training"]))
                throw new Exception("Status " + expected);
            var view = JsonSerializer.SerializeToElement(state, Storage.Json);
            if (view.GetPropertyCount()!=5 || view.GetProperty("verified").GetBoolean() ||
                view.GetProperty("approval").GetString()!=expected || view.GetRawText().Contains("C:"))
                throw new Exception("Private field leaked");
            count++;
        }
        State("unsupported", false, () => throw new Exception("Unexpected access"));
        State("missing", true, () => null);
        State("invalid", true, () => throw new UnauthorizedAccessException("C:"));
        State("invalid", true, () => SharedSetupV3.Parse("bad"));
        State("approved", true, () => parsed);
        Console.WriteLine($"PASS {count} SharedSetup v3 checks");
        string Session(PythonApproval? policy = null, string action = "scale", string jit = "1",
            string script = "code", string cache = "models", string profile = "first") =>
            LocalAiBridge.MediaSessionKey(policy ?? parsed, action, jit, script, cache, profile);
        string current = Session();
        if (current.Length != 64 || Session(SharedSetupV3.Parse(json)) != current)
            throw new Exception("Invalid worker identity");
        string[] changed = [Session(parsed with { FromV3 = false }), Session(parsed with { AIConfigHash = Hash('e') }),
            Session(parsed with { DllHash = Hash('d') }), Session(parsed with { AI = training }),
            Session(action: "speech"), Session(jit: "0"), Session(script: "new"), Session(cache: "new"),
            Session(profile: "second")];
        if (changed.Contains(current) || changed.Distinct().Count() != changed.Length)
            throw new Exception("Stale worker reused");
        Console.WriteLine("PASS 10 media session checks");
    }
}
