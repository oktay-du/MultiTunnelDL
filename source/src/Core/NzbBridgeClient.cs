using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MultiTunnelDL.Core;

// Each managed client has an independent, non-inherited Windows job. Closing
// its handle also stops descendants and a client blocked in its own retry loop.
internal sealed class NzbBridgeClient : IDisposable
{
    private readonly SafeFileHandle job;
    private readonly string secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly string api = Guid.NewGuid().ToString("N");
    private readonly string kind, exe, work, folder;
    private readonly TcpListener[] listeners;
    private readonly HashSet<string> articles;
    private Process? process;
    private int stopped;
    private readonly int[] counts;
    internal int[] Counts => (int[])counts.Clone();
    internal int ClientPid { get; private set; }

    internal NzbBridgeClient(string kind, string exe, string folder, int servers, HashSet<string> articles)
    {
        OfflineTestGuard.RequireLive("NCB VPN bridge");
        this.kind = kind;
        this.exe = Path.GetFullPath(exe);
        this.folder = Path.GetFullPath(folder);
        if (this.folder.StartsWith(@"\\") || this.folder.Any(c => char.IsControl(c) || c is '"' or '$' or '#'))
            throw new IOException(I18n.Diagnostic("Select a local destination folder for the NZB bridge without control or configuration marks.", "5c79c8db94a9"));
        this.articles = articles;
        counts = new int[servers];
        work = Path.Combine(this.folder, ".mtdl-nzb-" + Guid.NewGuid().ToString("N"));
        OfflineTestGuard.RequireLive();
        listeners = Enumerable.Range(0, servers).Select(_ => new TcpListener(IPAddress.Loopback, 0)).ToArray();
        job = ManagedHelperProcess.CreateJob();
        try
        {
            Directory.CreateDirectory(work);
            foreach (var listener in listeners)
            {
                listener.ExclusiveAddressUse = true;
                listener.Start(2);
            }
        }
        catch { Dispose(); throw; }
    }

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int family, int tableClass, uint reserved);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsProcessInJob(SafeProcessHandle process, SafeFileHandle job, out bool member);

    // Verify the exact connection's owner before sending the NZB or using user credentials.
    private int VerifyPeer(Socket socket)
    {
        var local = (IPEndPoint)socket.LocalEndPoint!;
        var remote = (IPEndPoint)socket.RemoteEndPoint!;
        if (!remote.Address.Equals(IPAddress.Loopback) || !local.Address.Equals(IPAddress.Loopback))
            throw new IOException(I18n.Diagnostic("The client must be local.", "a5efee569b33"));
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2, 5, 0);
        if (size is < 4 or > 16777216) throw new IOException(I18n.Diagnostic("TCP process verification not available.", "704501211b00"));
        size += 4096;
        var data = Marshal.AllocHGlobal(size);
        try
        {
            int Port(int at) => (ushort)IPAddress.NetworkToHostOrder(Marshal.ReadInt16(data, at));
            if (GetExtendedTcpTable(data, ref size, false, 2, 5, 0) != 0)
                throw new IOException(I18n.Diagnostic("TCP process verification failed.", "a5b708fbff0c"));
            for (int i = 0, k = 4; i < Marshal.ReadInt32(data) && k + 24 <= size; i++, k += 24)
            {
                // MIB_TCPROW_OWNER_PID, established 127.0.0.1 -> 127.0.0.1.
                if (Marshal.ReadInt32(data, k) != 5 || Marshal.ReadInt32(data, k + 4) != 0x0100007f ||
                    Marshal.ReadInt32(data, k + 12) != 0x0100007f ||
                    Port(k + 8) != remote.Port || Port(k + 16) != local.Port) continue;
                using var peer = Process.GetProcessById(Marshal.ReadInt32(data, k + 20));
                if (IsProcessInJob(peer.SafeHandle, job, out var owned) && owned &&
                    exe.Equals(peer.MainModule?.FileName, StringComparison.OrdinalIgnoreCase)) return peer.Id;
                break;
            }
        }
        finally { Marshal.FreeHGlobal(data); }
        throw new IOException(I18n.Diagnostic("The local port is not part of the managed NZB instance.", "0995a75b10f3"));
    }

    private async ValueTask<Stream> ConnectApi(IPEndPoint target, CancellationToken token)
    {
        OfflineTestGuard.RequireLive();
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(target, token);
            VerifyPeer(socket);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch { socket.Dispose(); throw; }
    }

    internal async Task<(Service Service, HttpClient Http)> Start(CancellationToken token, Action started)
    {
        bool nzbget = kind == "nzbget";
        int port;
        OfflineTestGuard.RequireLive();
        using (var reservation = new TcpListener(IPAddress.Loopback, 0))
        {
            reservation.Start();
            port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        }
        string config = Path.Combine(work, nzbget ? "nzbget.conf" : "sab.ini");
        File.WriteAllText(config, nzbget ? NzbGetConfig(port) : SabConfig(port), new UTF8Encoding(false));
        var info = new ProcessStartInfo(exe)
        {
            WorkingDirectory = work, UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
        };
        foreach (var arg in nzbget ? new[] { "-s", "-c", config } :
            new[] { "-f", config, "-b", "0", "-s", "127.0.0.1:" + port }) info.ArgumentList.Add(arg);
        token.ThrowIfCancellationRequested();
        process = ManagedHelperProcess.Start(info, "The external NCB client could not be started.", job);
        started();
        var origin = new Uri($"http://127.0.0.1:{port}/");
        for (int attempt = 0; attempt < 120; attempt++)
        {
            await Task.Delay(200, token);
            if (process.HasExited) throw new IOException(I18n.Diagnostic("The NZB client was terminated early.", "dcfe19ed02ab"));
            if (!System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
                .Any(ep => ep.Address.Equals(IPAddress.Loopback) && ep.Port == port)) continue;
            var http = Transport.OpenLoopbackService(origin, ConnectApi);
            http.Timeout = TimeSpan.FromSeconds(20);
            return (new(kind, kind, origin.AbsoluteUri, api, nzbget ? "bridge" : ""), http);
        }
        throw new TimeoutException(I18n.Diagnostic("The own NZB instance is not ready. check installation and ongoing instances.", "8cb8503096b8"));
    }

    private int Port(int i) => ((IPEndPoint)listeners[i].LocalEndpoint).Port;

    private string NzbGetConfig(int port)
    {
        var template = File.ReadAllLines(Path.Combine(Path.GetDirectoryName(exe)!, "nzbget.conf.template"));
        // Retain only ordinary options. Never inherit server lists, scheduler tasks or scripts.
        var settings = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in template)
        {
            int p = line.IndexOf('=');
            if (p > 0 && line[..p].All(char.IsAsciiLetterOrDigit)) settings[line[..p]] = line[(p+1)..];
        }
        settings["MainDir"] = work;
        settings["ControlIP"] = "127.0.0.1";
        settings["ControlPort"] = port.ToString();
        settings["ControlUsername"] = "bridge";
        settings["ControlPassword"] = api;
        settings["UpdateCheck"] = "none";
        settings["ParCheck"] = "manual";
        settings["NzbDirInterval"] = "0";
        foreach (var option in new[] { "Extensions", "ScriptOrder", "ExtCleanupDisk" }) settings[option] = "";
        foreach (var option in new[] { "ParRename", "RarRename", "DirectRename", "Unpack", "DirectUnpack", "SystemHealthCheck", "DupeCheck" })
            settings[option] = "no";
        for (int i = 0; i < listeners.Length; i++)
        {
            string prefix = $"Server{i+1}.";
            settings[prefix+"Active"] = "yes";
            settings[prefix+"Host"] = "127.0.0.1";
            settings[prefix+"Port"] = Port(i).ToString();
            settings[prefix+"Level"] = i.ToString();
            settings[prefix+"Username"] = "bridge";
            settings[prefix+"Password"] = secret;
            settings[prefix+"Encryption"] = "no";
            settings[prefix+"Connections"] = "1";
            settings[prefix+"JoinGroup"] = "no";
        }
        return string.Join("\r\n", settings.Select(x => x.Key + "=" + x.Value)) + "\r\n";
    }

    private string SabConfig(int port)
    {
        var config = new StringBuilder($"""
            [misc]
            host = 127.0.0.1
            port = {port}
            enable_https = 0
            launch_browser = 0
            check_new_rel = 0
            api_key = {api}
            nzb_key = {Guid.NewGuid():N}
            download_dir = "{work}\inter"
            complete_dir = "{work}\complete"
            log_dir = "{work}\logs"
            admin_dir = "{work}\admin"
            auto_disconnect = 1
            enable_quick_check = 0
            enable_unrar = 0
            enable_unzip = 0
            enable_7zip = 0
            enable_par_cleanup = 0
            download_all_par = 1
            enable_filejoin = 0
            host_whitelist = 127.0.0.1,
            [servers]
            """);
        for (int i = 0; i < listeners.Length; i++)
            config.AppendLine().Append($"""
                [[bridge{i}]]
                name = bridge{i}
                displayname = bridge{i}
                host = 127.0.0.1
                port = {Port(i)}
                username = bridge
                password = {secret}
                connections = 1
                enable = 1
                ssl = 0
                priority = {i}
                optional = 0
                retention = 0
                """);
        return config.AppendLine().AppendLine("[categories]").AppendLine("[[*]]").AppendLine("name = *").AppendLine("pp = 0").ToString();
    }

    internal async Task Serve(int i, Func<CancellationToken, Task<Usenet.Session>> open, Action validate,
        CancellationToken token, NzbConnectionTracker diagnostic)
    {
        while (true)
        {
            using var client = await listeners[i].AcceptTcpClientAsync(token);
            using var close = token.Register(client.Dispose);
            // Some clients open and close a probe before authentication.
            if (client.Client.Poll(10000, SelectMode.SelectRead) && client.Available == 0) continue;
            try { ClientPid = VerifyPeer(client.Client); }
            catch (Exception e) when (e is IOException or ArgumentException or InvalidOperationException or SocketException) { continue; }
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
            Task Send(string text) => stream.WriteAsync(Encoding.ASCII.GetBytes(text + "\r\n"), token).AsTask();
            bool user = false, authenticated = false;
            Usenet.Session? upstream = null;
            try
            {
                await Send("200 MultiTunnelDL ready");
                while (await reader.ReadLineAsync(token) is { } command)
                {
                    if (command.Length > 512) break;
                    if (command.Equals("QUIT", StringComparison.OrdinalIgnoreCase)) { await Send("205 closing"); break; }
                    if (command.Equals("MODE READER", StringComparison.OrdinalIgnoreCase)) { await Send("200 reader"); continue; }
                    if (command.Equals("CAPABILITIES", StringComparison.OrdinalIgnoreCase))
                    {
                        await Send("101 capabilities\r\nVERSION 2\r\nREADER\r\nAUTHINFO USER\r\n."); continue;
                    }
                    if (command.Equals("AUTHINFO USER bridge", StringComparison.OrdinalIgnoreCase))
                    {
                        user = true; await Send("381 password required"); continue;
                    }
                    if (command.StartsWith("AUTHINFO PASS ", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!user || command[14..] != secret) { await Send("481 denied"); break; }
                        authenticated = true; await Send("281 accepted"); continue;
                    }
                    if (!authenticated) { await Send("480 authentication required"); continue; }
                    var parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length != 2 || parts[0].ToUpperInvariant() is not ("BODY" or "ARTICLE" or "HEAD" or "STAT") ||
                        !articles.Contains(parts[1].Trim('<','>')))
                    {
                        await Send("500 unsupported"); continue;
                    }
                    validate();
                    upstream ??= await open(token);
                    diagnostic.Server(i, "article");
                    int reply = await upstream.ForwardArticle(stream, parts[0].ToUpperInvariant(), parts[1].Trim('<','>'), token);
                    diagnostic.Reply(i, reply);
                    if (reply is 222 or 220) Interlocked.Increment(ref counts[i]);
                }
            }
            catch (IOException) when (!authenticated) { }
            finally { if (upstream != null) await upstream.DisposeAsync(); }
        }
    }

    internal void Stop()
    {
        if (Interlocked.Exchange(ref stopped, 1) != 0) return;
        job.Dispose();
        foreach (var listener in listeners) listener.Stop();
    }

    internal string Commit(string id, string name)
    {
        string completed = Path.Combine(work, "complete");
        if (!Directory.Exists(completed) || (File.GetAttributes(completed) & FileAttributes.ReparsePoint) != 0 ||
            !Directory.EnumerateFiles(completed, "*", new EnumerationOptions
                { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false }).Any())
            throw new IOException(I18n.Diagnostic("The NZB client did not report a completed file in the intended destination.", "9e66db1d9535"));
        var label = Engine.SanitizeFileName(Path.GetFileNameWithoutExtension(name));
        if (label.Length > 80) label = label[..80].TrimEnd();
        var dest = Path.Combine(folder, $"NZB-{label}-{id[..12]}");
        Directory.Move(completed, dest);
        return dest;
    }

    public void Dispose()
    {
        Stop();
        try { process?.WaitForExit(2000); }
        catch (InvalidOperationException) { }
        process?.Dispose();
        // Only the unique staging area of our own job. User profiles and final output are siblings.
        try { Directory.Delete(work, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
