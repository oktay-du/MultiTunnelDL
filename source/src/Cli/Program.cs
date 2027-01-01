using System.Text;
using System.Text.Json;
using MultiTunnelDL.Core;

Console.OutputEncoding = new UTF8Encoding(false);
Console.InputEncoding = new UTF8Encoding(false);
if (!OperatingSystem.IsWindows() && (!OperatingSystem.IsLinux() || !AppControl.Supported(args)))
{
    Console.WriteLine(JsonSerializer.Serialize(new Reply(false,null,
        "Command not available in this platform preview.","unsupported_platform"),Storage.Json));
    return 1;
}
if(args is ["--local-action-embedding",string searchLanguage])
    return await GgufModels.LocalActionEmbedding(searchLanguage);
try {args=LocalUsers.SelectFromArguments(args);}
catch(Exception error)
{
    Console.WriteLine(JsonSerializer.Serialize(new Reply(false,null,error.Message,"local_user_invalid"),Storage.Json));
    return 1;
}
if (args is [] or ["schema"] or ["--help"] or ["-h"])
{
    Console.WriteLine(JsonSerializer.Serialize(OperatingSystem.IsLinux() ? AppControl.Capabilities() : Commands.Schema, new JsonSerializerOptions(Storage.Json) { WriteIndented = true }));
    return 0;
}

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, key) => { key.Cancel = true; stop.Cancel(); };
try
{
    if (args.Length > 0 && args[0] == BrowserBridge.Origin)
        return await BrowserBridge.Run(stop.Token);
    if(args is ["hermes-local"] or ["hermes-local","--test"])
        return await GgufModels.HermesCoding(args.Length==2,stop.Token);
    if (args is ["mcp"] or ["mcp","--studio"])
    {
        await Mcp.Listen(stop.Token,args.Length==2);
        return 0;
    }
    if (args is ["serve"])
    {
        using var ownership = Storage.TryOwn() ?? throw new IOException(I18n.Diagnostic("A multitunnelDL instance is already running.", "965fe217bafa"));
        await using var engine = new Engine(false);
        using var control = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        var server = Commands.Listen(engine, control.Token);
        Console.WriteLine(JsonSerializer.Serialize(new Reply(true, new { serving = true }), Storage.Json));
        try
        {
            var input = Console.OpenStandardInput().CopyToAsync(Stream.Null, control.Token);
            await await Task.WhenAny(server, input);
        }
        finally
        {
            await control.CancelAsync();
            await server;
        }
        return 0;
    }
    if (args is ["torrent-route-audit", var reportFile, .. var ids])
    {
        using var ownership = Storage.TryOwn() ?? throw new IOException(I18n.Diagnostic("The test entity is already executed.", "28f3bd2a642d"));
        await using var engine = new Engine(false);
        await using var report = new StreamWriter(new FileStream(reportFile, FileMode.CreateNew, FileAccess.Write, FileShare.Read),
            new UTF8Encoding(false)) { AutoFlush = true };
        await engine.AuditTorrentRoutes(ids, result => new ValueTask(report.WriteLineAsync(
            JsonSerializer.Serialize(result, Storage.Json).AsMemory(), stop.Token)), stop.Token);
        return 0;
    }
    if (args is ["torrent-adopt-audit", var measuredFile])
    {
        using var ownership = Storage.TryOwn() ?? throw new IOException(I18n.Diagnostic("MultiTunnelDL is already running.", "a9ec6fff949d"));
        await using var engine = new Engine(false);
        await using var file = File.OpenRead(measuredFile);
        var lines = (await Profiles.ReadAsync(file, stop.Token)).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var results = lines.Select(line => JsonSerializer.Deserialize<TorrentRouteAudit>(line, Storage.Json)
            ?? throw new FormatException(I18n.Diagnostic("Invalid measuring line.", "5310c81c0ecb"))).ToArray();
        Console.WriteLine(JsonSerializer.Serialize(new Reply(true, new { selected = engine.AdoptTorrentChecks(results) }), Storage.Json));
        return 0;
    }
    if (args is ["tor-serve"])
    {
        using var ownership = Storage.TryOwn() ?? throw new IOException(I18n.Diagnostic("MultiTunnelDL is already running.", "a9ec6fff949d"));
        await using var engine = new Engine(false);
        if (engine.LauncherVpnStatus().ProfileId.Length > 0 && !(await engine.CheckLauncherVpn(stop.Token)).Ready)
            throw new IOException(I18n.Diagnostic("For the Tor session, a verified launcher VPN must be ready.", "5cc36e6924f0"));
        engine.InitializeTorRuntime();
        Console.WriteLine(JsonSerializer.Serialize(new Reply(true, engine.StartPortableTor()), Storage.Json));
        using var control = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        var controlServer = Commands.Listen(engine, control.Token);
        try { await Console.OpenStandardInput().CopyToAsync(Stream.Null, stop.Token); }
        finally { control.Cancel(); await controlServer; }
        return 0;
    }
    if (args is ["opennap-serve", var indexPort, var dataPort, .. var files])
    {
        if (!ushort.TryParse(indexPort, out var index) || !ushort.TryParse(dataPort, out var data))
            throw new FormatException(I18n.Diagnostic("Enter OpenNap ports as numbers between 0 and 65535.", "0917a756816f"));
        using var ownership = Storage.TryOwn() ?? throw new IOException(I18n.Diagnostic("MultiTunnelDL is already running.", "a9ec6fff949d"));
        await using var engine = new Engine(false);
        engine.OpenNapStart("127.0.0.1", index, data, "");
        foreach (var file in files) await engine.OpenNapShareFile(file, stop.Token);
        Console.WriteLine(JsonSerializer.Serialize(new Reply(true, engine.OpenNapView()), Storage.Json));
        await Commands.Listen(engine, stop.Token);
        return 0;
    }

    if (args is ["app-serve"])
    {
        using var ownership = Storage.TryOwn() ?? throw new IOException(I18n.Diagnostic("The running desktop app already provides the app proxy.", "560e4cc5ea94"));
        await using var engine = new Engine(false);
        engine.StartAppGateways(startup: false);
        Console.WriteLine(JsonSerializer.Serialize(new Reply(true, engine.Apps()), Storage.Json));
        await Console.OpenStandardInput().CopyToAsync(Stream.Null, stop.Token);
        return 0;
    }
    if (args is ["app-wfp-relay", _] or ["app-wfp-relay", _, _])
    {
        int port = 0;
        if (args.Length == 3 && (!int.TryParse(args[2], out port) || port is < 1024 or > 65535))
            throw new FormatException(I18n.Diagnostic("The relay port must be between 1024 and 65535.", "1553d7a626d1"));
        using var ownership = Storage.TryOwn() ?? throw new IOException(I18n.Diagnostic("MultiTunnelDL is already running.", "a9ec6fff949d"));
        await using var engine = new Engine(false);
        await engine.RunAppWfpRelay(args[1], binding =>
            Console.WriteLine(JsonSerializer.Serialize(new Reply(true, binding), Storage.Json)), stop.Token, port);
        return 0;
    }
    if (args is ["host-vpn", .. var hostVpn])
    {
        object result = hostVpn switch
        {
            ["status"] => HostVpn.Status(),
            ["audit-programs"] => HostVpn.AuditPrograms(),
            ["protect-current", var expected] => HostVpn.ProtectCurrent(expected),
            ["protect-byedpi", var adapter] => await HostVpn.ProtectByeDpi(adapter, stop.Token),
            ["protect-youtube", var adapter, var executable] => HostVpn.ProtectYouTube(adapter, executable),
            ["configure", "auto" or "manual", var adapter, "protect" or "--allow-public-ip", .. var excluded] =>
                HostVpn.Configure(hostVpn[1], adapter, excluded, hostVpn[3] == "--allow-public-ip"),
            ["enable", var adapter, .. var programs] => HostVpn.Enable(adapter, programs),
            ["disable"] => HostVpn.Disable(),
            ["test-block", var adapter] => await HostVpn.CheckBlockedInterface(adapter, stop.Token),
            ["test-block", var adapter, "--ipv6"] => await HostVpn.CheckBlockedInterface(adapter, stop.Token, ipv6: true),
            ["test-block", var adapter, "--ipv6", "--udp"] => await HostVpn.CheckBlockedInterface(adapter, stop.Token, ipv6: true, udp: true),
            _ => throw new FormatException("host-vpn status | host-vpn audit-programs | host-vpn configure <auto|manual> <Adapter-ID|-> <protect|--allow-public-ip> [gesperrte Adapter-IDs ...] | host-vpn enable <Adapter> [Programm.exe ...] | host-vpn disable | host-vpn test-block <Adapter> [--ipv6 [--udp]]")
        };
        Console.WriteLine(JsonSerializer.Serialize(new Reply(true, result), Storage.Json));
        return 0;
    }
    if(args is ["playlist-preview",..])
    {
        if(args is not ["playlist-preview","-"]) throw new FormatException(I18n.Diagnostic("Sender list with playlist-preview - passed via the standard input.", "ff0e9bcb02df"));
        using var stdin=Console.OpenStandardInput();
        byte[] data=new byte[512*1024+1];
        int length=await stdin.ReadAtLeastAsync(data,data.Length,throwOnEndOfStream:false,cancellationToken:stop.Token);
        args=["playlist-preview",Engine.DecodePlaylist(data[..length])];
        Array.Clear(data);
    }
    if(args is ["ai-summary" or "silica-summary" or "local-auto-summary" or "model-summary" or "model-answer",..] && args is not ["ai-summary" or "silica-summary" or "local-auto-summary" or "model-summary" or "model-answer","-"])
        throw new FormatException(I18n.Diagnostic("Text only via the standard input with - passed.", "c2d246710ad9"));
    if(args is ["ocr-find" or "ai-summary" or "silica-summary" or "local-auto-summary" or "model-summary" or "model-answer","-"])
    {
        using var input=Console.OpenStandardInput();
        byte[] bytes=new byte[65537];
        try
        {
            int count=await input.ReadAtLeastAsync(bytes,bytes.Length,throwOnEndOfStream:false,cancellationToken:stop.Token);
            if(count>65536)throw new FormatException(I18n.Diagnostic("Maximum 65536 bytes for input.", "fbb19d003586"));
            args=[args[0],new UTF8Encoding(false,true).GetString(bytes,0,count).TrimStart('\uFEFF')];
        }
        finally{Array.Clear(bytes);}
    }
    if (args is ["import", "-"])
    {
        using var stdin = Console.OpenStandardInput();
        args = ["import-text", await Profiles.ReadAsync(stdin, stop.Token)];
    }
    else if (args is ["import" or "torrent" or "par2-repair", .. var paths])
        args = [args[0], .. paths.Select(Path.GetFullPath)];
    else if (args is ["ed2k-shares" or "gnutella-shares", "add", .. var shareFiles])
        args = [args[0], args[1], .. shareFiles.Select(Path.GetFullPath)];
    else if (args is ["ed2k-shares", "preview" or "remove" or "link", var sharePath])
        args = [args[0], args[1], Path.GetFullPath(sharePath)];
    else if (args is ["metadata-via", var route, .. var metadata])
        args = [args[0], route, .. metadata.Select(Path.GetFullPath)];
    else if (args is ["deluge-plugin-install", var service, var pluginFile])
        args = [args[0], service, Path.GetFullPath(pluginFile)];
    else if (args is ["opennap", "send", _, _, _, _, var openNapSecret])
        args[6] = Path.GetFullPath(openNapSecret);
    else if (args is ["btsearch-import" or "btsearch-install", var templatePath, ..])
        args[1] = Path.GetFullPath(templatePath);
    else if (args is ["package-rules", "validate" or "apply", var rulesFile])
        args[2] = Path.GetFullPath(rulesFile);
    else if (args is ["set", "folder" or "core" or "xray", var value] && value.Length > 0)
        args[2] = Path.GetFullPath(value);
    else if (args is ["nzb-file", _, _] or ["app-assign", _, _, ..])
    {
        int position = args[0] == "app-assign" ? 1 : 2;
        args[position] = Path.GetFullPath(args[position]);
    }
    else if (args is ["service-add", _, _, _, var credential, ..] && credential != "-")
        args[4] = Path.GetFullPath(credential);
    else if (args is ["account-add", _, _, _, var accountCredential, ..] && accountCredential != "-")
        args[4] = Path.GetFullPath(accountCredential);
    else if (args is ["tor-install", var archive] && archive is not ("--official" or "--bootstrap-direct"))
        args[1] = Path.GetFullPath(archive);

    var exportFile = args is ["export", _, "--file", var filename] ? Path.GetFullPath(filename) : null;
    if (exportFile is not null) args = ["export", args[1]];
    Reply reply = await LocalEngine.Run(args, stop.Token);
    if (exportFile is not null && reply.Ok)
    {
        var data = reply.Result is JsonElement json ? json.Deserialize<ProfileExport>(Storage.Json)! : (ProfileExport)reply.Result!;
        using var stream = new FileStream(exportFile, FileMode.CreateNew);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        await writer.WriteAsync(data.Text);
        reply = new(true, new { path = exportFile, data.Extension });
    }
    Console.WriteLine(JsonSerializer.Serialize(reply, Storage.Json));
    return reply.Ok ? 0 : 1;
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
    return 130;
}
catch (GpuJobException ex)
{
    Console.WriteLine(JsonSerializer.Serialize(new Reply(false,null,ex.Message,ex.Code),Storage.Json));
    return 1;
}
catch (Exception error)
{
    if (args is ["mcp"]) Console.Error.WriteLine(error.Message);
    else Console.WriteLine(JsonSerializer.Serialize(new Reply(false, null, error.Message,
        error is ArgumentException or FormatException ? "invalid_arguments" : "operation_failed"), Storage.Json));
    return 1;
}
