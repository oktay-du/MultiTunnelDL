using MultiTunnelDL.Core;

// Shared operations are a subset. Discover the full desktop catalog via schema or tools/list.
internal static class AppControl
{
    internal sealed record Operation(string Cli, string Mcp, string Input);
    internal static readonly Operation[] Shared =
    [
        new("app.update.status","app.update.status","none"),
        new("app.update.check","app.update.check","none"),
        new("app.update.install","app.update.install","target review_id --confirmed"),
        new("capabilities", "capabilities", "none"),
        new("model-list", "model_list", "none"),
        new("model-answer", "model_answer", "stdin"),
        new("model-summary", "model_summary", "stdin"),
        new("playlist-preview", "playlist_preview", "stdin"),
        new("search-text-preview", "search_text_preview", "argument")
    ];

    internal static bool Supported(string[] args) =>
        args is [] or ["--help"] or ["-h"] or ["schema"] or ["mcp"] ||
        Shared.Any(op => op.Input switch
        {
            "none" => args.Length == 1 && args[0] == op.Cli,
            "stdin" => args.Length == 2 && args[0] == op.Cli && args[1] == "-",
            "argument" => args.Length == 2 && args[0] == op.Cli,
            "target review_id --confirmed" => args is ["app.update.install",_,_,"--confirmed"],
            _ => false
        });

    internal static object Capabilities() => Capabilities(LocalAiBridge.PythonConfiguration());

    private static object Capabilities((SharedSetupStatus Status, bool Configured) pythonConfig) => new
    {
        app = "multitunneldl",
        appVersion = typeof(AppControl).Assembly.GetName().Version!.ToString(3),
        contractVersion = 1,
        platform = DesktopPlatform.Name,
        runtime = DesktopPlatform.Wine ? "wine" : "native",
        windowsHostFeatures = DesktopPlatform.NativeWindows,
        profile = OperatingSystem.IsWindows() ? "desktop" : "portable-preview",
        transports = new[] { "cli-json", "mcp-stdio" },
        modelRouting = new { automatic="jarvis", selection="auto", localOnly=true, hermesOptional=true },
        sharedSetupV3 = pythonConfig.Status,
        systemCapabilities = new
        {
            schemaVersion = 1,
            python = new
            {
                optional = true, requiredVersion = "3.14.11", architecture = "x64",
                gilRequired = true, jitDefault = true, activation = "unverified",
                policy = pythonConfig.Status.Approval is "approved" or "invalid" ? "windows-machine-v3" : "windows-machine-v1",
                policyConfigured = pythonConfig.Configured,
                ai = new { roles = new[] { "MEDIA", "AION" }, torch = "2.17.0.dev20261228+cu135", unsloth = "2024.8", zooAllowed = false },
                training = new { roles = new[] { "STUDIO" }, torch = "2.14.1+cu132", unsloth = "2026.12.17", zoo = "2026.12.14" }
            },
            gpu = new { coordinator = "jarvis", cuda = "unverified", triton = "unverified", deviceProbe = false },
            installer = new { family = "SharedSetup", generation = 2, compatibleApprovalSchemas = new[] { 1, 3 }, target = "win-x64" }
        },
        operations = Shared,
        discovery = new { cli = "schema", mcp = "tools/list" }
    };
}
