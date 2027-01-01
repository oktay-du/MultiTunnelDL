"""Offline source checks. No application imports, process launches, DNS or network I/O."""

import ast
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
TEST = ROOT / "tests" / "DownloadIntake"
project = ET.parse(TEST / "DownloadIntake.csproj")
errors = []


def check(condition, detail):
    if not condition:
        errors.append(str(detail))


check(
    project.findtext(".//EnableDefaultCompileItems") == "false",
    "implicit test compilation",
)
included = [e.attrib["Include"] for e in project.findall(".//Compile")]
check(
    "Program.cs" in included and "OfflinePolicies.cs" in included,
    "missing offline entry",
)
for name in included:
    if not re.fullmatch(r"\w+\.cs", name):
        errors.append("test globs, lab files and external paths are forbidden: " + name)
        continue
    source = (TEST / name).read_text(encoding="utf-8-sig")
    for match in re.finditer(
        r"\b(?:Socket|TcpListener|TcpClient|UdpClient|ClientWebSocket|Dns|WebClient|HttpListener|HttpWebRequest|"
        r"WebRequest|NamedPipeClientStream|NamedPipeServerStream|SocketsHttpHandler|HttpClientHandler|ProcessStartInfo|NetworkInterface|DllImport|LibraryImport)\b"
        r"|\b(?:Process\s*\.|Registry\s*\.|LocalTaskApi\.Listen|TaskWebhooks\.Deliver|Commands\.(?:Listen|Send))"
        r"|\bnew\s+HttpClient\s*\(\s*\)|\.ConnectAsync\s*\(|\.Bind\s*\(|\.Listen\s*\("
        r"|\bnew\s+Engine\s*\((?![^;]{0,160}offlineFixture:\s*true)"
        r"|\bMULTITUNNELDL_TEST_\w+",
        source,
    ):
        # DownloadPacer.Bind selects a bandwidth policy, it does not bind a network socket.
        if (
            match.group(0) == ".Bind("
            and name == "BandwidthChecks.cs"
            and source[: match.start()].endswith("new DownloadPacer(parent)")
        ):
            continue
        errors.append(
            f"{name}:{source.count(chr(10), 0, match.start()) + 1}: {match.group(0)}"
        )

# Catch new direct exits in the common code. Custom in-memory HTTP transports are
# checked at the transport factory instead of blocking HttpMessageHandler itself.
sink = re.compile(
    r"\bnew (?:System\.Net\.Sockets\.)?(?:Socket|TcpClient|UdpClient|TcpListener|HttpListener|ClientWebSocket|NamedPipeClientStream|NamedPipeServerStream)\("
    r"|\b(?:Dns\.GetHost|NetworkInterface\.GetAllNetworkInterfaces|Process\.Start|process\.Start|"
    r"FwpmTransactionBegin0|FwpmEngineOpen0|GetBestInterfaceEx|ConvertInterfaceGuidToLuid|Registry\.(?:CurrentUser|LocalMachine)\.(?:CreateSubKey|OpenSubKey))\("
    r"|\bDns\.GetHost\w+\(|\bipv[46] = new\(IPAddress\.|new HttpClient\(new SocketsHttpHandler"
)
common = [p for d in ("Core", "Api") for p in (ROOT / "src" / d).glob("*.cs")]
for path in common:
    lines = path.read_text(encoding="utf-8-sig").splitlines()
    for i, line in enumerate(lines):
        if sink.search(line) and "extern " not in line:
            before = "\n".join(lines[max(0, i - 5) : i])
            check(
                "OfflineTestGuard.RequireLive(" in before,
                f"{path.name}:{i + 1}: unguarded I/O",
            )
for file, sentinel in (
    (
        "Core/Engine.RouteServices.cs",
        "Transport.OpenWindowsLauncher(expectedAdapter: adapter)",
    ),
    ("Core/Engine.cs", 'if (!offlineFixture) OfflineTestGuard.RequireLive("Engine")'),
    (
        "Core/Transport.cs",
        "if (connect is null && numericProxy is null) OfflineTestGuard.RequireLive",
    ),
    (
        "Core/Transport.WindowsVpn.cs",
        "if (fixtureConnect is null) OfflineTestGuard.RequireLive",
    ),
    ("Core/NativeWindowsVpn.cs", "OfflineTestGuard.RequireLive()"),
    ("Api/LocalTaskApi.cs", "OfflineTestGuard.RequireLive()"),
    ("Api/TaskWebhooks.cs", "OfflineTestGuard.RequireLive()"),
):
    check(sentinel in (ROOT / "src" / file).read_text(encoding="utf-8-sig"), file)
# The former test hosts must never import the live client or start a helper.
for p in TEST.parent.glob("*.py"):
    if p.name == "check_offline.py":
        continue
    body = ast.parse(p.read_text(encoding="utf-8-sig")).body
    check(
        len(body) == 2
        and isinstance(body[0], ast.Expr)
        and isinstance(body[0].value, ast.Constant)
        and isinstance(body[1], ast.If)
        and len(body[1].body) == 1
        and isinstance(body[1].body[0], ast.Raise)
        and not body[1].orelse
        and not any(
            isinstance(node, ast.Call)
            and not (isinstance(node.func, ast.Name) and node.func.id == "SystemExit")
            for node in ast.walk(body[1])
        ),
        f"{p.name} is not an inactive test entry",
    )
for p in TEST.parent.glob("Test-WindowsSplit*.ps1"):
    check(
        re.fullmatch(r"throw '[^'\n]+'\s*", p.read_text(encoding="utf-8-sig")), p.name
    )
go = (TEST.parent / "AwgLoopback" / "main.go").read_text(encoding="utf-8-sig")
check(
    "os.Exit(2)" in go and not re.search(r"\b(net|http|exec|syscall)\b", go),
    "live Go fixture",
)
fixture = ET.parse(TEST.parent / "FixtureCli" / "FixtureCli.csproj")
check(
    fixture.findtext(".//EnableDefaultCompileItems") == "false"
    and [e.attrib.get("Include") for e in fixture.findall(".//Compile")]
    == ["Inactive.cs"]
    and not fixture.findall(".//ProjectReference"),
    "integration CLI is active",
)
sandbox = ET.parse(TEST.parent / "WindowsSandbox-Offline.wsb.example").getroot()
check(
    sandbox.tag == "Configuration"
    and len(sandbox) == 6
    and all(
        sandbox.findtext(name) == "Disable"
        for name in (
            "Networking",
            "ClipboardRedirection",
            "AudioInput",
            "VideoInput",
            "PrinterRedirection",
            "vGPU",
        )
    ),
    "sandbox example unsafe",
)
entry = (TEST / "Program.cs").read_text(encoding="utf-8-sig")
check(
    re.search(r"\A(?:using [^;]+;|\s+|//[^\n]*)*OfflineTestGuard\.Seal\(\);", entry),
    "guard is not first",
)
check(
    "OfflineTestGuard.Verify();" in entry and "offline-sentinel" in entry,
    "no guard check",
)
if "--built" in sys.argv:
    path = TEST / "bin" / "Release" / "net10.0-windows"
    # Secondary stale-build check. Not a substitute for compiling reviewed sources.
    for output, sources in [
        (
            "DownloadIntake.dll",
            [TEST / n for n in included] + [TEST / "DownloadIntake.csproj"],
        ),
        ("Core.dll", [p for p in common if p.parent.name == "Core"]),
        ("multitunneldl-api.dll", [p for p in common if p.parent.name == "Api"]),
    ]:
        check(
            (path / output).stat().st_mtime_ns
            >= max(p.stat().st_mtime_ns for p in sources),
            f"Rebuild before use: {output}",
        )
    image = (path / "DownloadIntake.dll").read_bytes()
    for word in ("OfflineTestGuard", "Seal", "Verify", "OfflinePolicies"):
        check(word.encode() + b"\0" in image, "missing " + word)
    for word in (
        "Socket",
        "TcpListener",
        "TcpClient",
        "UdpClient",
        "HttpListener",
        "FtpChecks",
        "LoopbackHttpChecks",
        "ProcessStartInfo",
        "SocketsHttpHandler",
        "WebApplication",
    ):
        check(
            word.encode() + b"\0" not in image, "forbidden assembly reference: " + word
        )
    for name in ("Core.dll", "multitunneldl-api.dll"):
        check(b"OfflineTestGuard\0" in (path / name).read_bytes(), "stale " + name)
# Project-wide review index. Only filenames and line numbers, never profile or log content.
extensions = {".cs", ".c", ".h", ".go", ".js", ".patch", ".java", ".py", ".ps1"}
production = sorted(
    [
        p
        for d in ("src", "browser")
        for p in (ROOT / d).rglob("*")
        if p.suffix.lower() in extensions
        and not {"bin", "obj"}.intersection(p.relative_to(ROOT).parts)
    ]
    + [p for p in ROOT.iterdir() if p.suffix.lower() in extensions]
)
rules = {
    "VPN": r"HostVpn|VpnAdapter|NativeWindowsVpn|LauncherVpn|AppVpn|WireGuard|Wintun|sing-box|rasapi32",
    "DNS": r"\bDns\.|dns_mode|DnsClient|DnsQuery|dns-query|DnsAddress|DnsServer|ResolveWithAdapterDns|GetHostByName|IsOnion\(|IsI2p\(",
    "WFP": r"Fwpm|Fwps|FWP_|WfpAppRelay|ALE_AUTH_CONNECT|FirewallRule",
    "Routing": r"RouteId|RoutingSafety|Underlay|OpenThroughAppVpn|AppTunnelHostReady|TunnelStartApproval|RoutesThroughSelection|auto_route|InterfaceLuid|UnicastInterface|GetBestInterface|SelectAppBootstrapAdapter|WindowsDownloadAdapter|PhysicalUnderlay",
    "Transport": r"\b(?:TcpListener|HttpListener|TcpClient|UdpClient|Socket|SocketsHttpHandler|HttpClientHandler|WebApplication|ClientWebSocket|NamedPipe\w+Stream)\b|\.ConnectAsync\(|\.Listen\(|net\.(?:Listen|Dial)|\b(?:bind|connect|socket|fetch)\(",
    "System": r"Registry\.|Process\.Start\(|ProcessStartInfo|ManagedHelperProcess.Start|Start-Process|Invoke-WebRequest|Invoke-RestMethod|\.SetValue\(|RunAs|PInvoke|DllImport|CreateProcess",
    "HostCommands": r"\b(?:netsh|Set-DnsClient\w*|(?:New|Set|Remove|Disable|Enable)-(?:NetFirewall|NetRoute|NetIP|NetAdapter|VpnConnection)\w*|rasdial(?:\.exe)?|bcdedit|WinHttpSetDefaultProxyConfiguration|(?:Set|Create|Delete)IpForwardEntry\w*|SetInterfaceDnsSettings)\b",
}
compiled = {k: re.compile(v, re.IGNORECASE) for k, v in rules.items()}
reviewed = []
for path in production:
    relative = path.relative_to(ROOT).as_posix()
    text = path.read_text(encoding="utf-8-sig")
    rows = text.splitlines()
    hits = {
        key: [str(i) for i, line in enumerate(rows, 1) if pattern.search(line)]
        for key, pattern in compiled.items()
        if pattern.search(text)
    }
    if "HostCommands" in hits:
        errors.append("Review Windows network management in " + relative)
    if re.search(
        r"\b(?:Fwpm|Fwps)\w*(?:Add|Delete|Begin|Commit|Register|Unregister|Redirect|Pend|Complete)\w*\(",
        text,
    ):
        check(
            relative
            in (
                "src/Core/HostVpn.cs",
                "src/Core/HostVpn.Native.cs",
                "src/Core/HostVpn.AppTun.cs",
                "src/WindowsSplitDriver/Driver.c",
                "src/WindowsSplitDriver/Guard.c",
                "src/WindowsSplitDriver/Scope.c",
            ),
            "new WFP entry: " + relative,
        )
    reviewed.append((relative, hits))
if "--inventory" in sys.argv:
    print("\t".join(["Source", *rules]))
    for name, hits in reviewed:
        print("\t".join([name, *[", ".join(hits.get(k, [])) for k in rules]]))
if errors:
    raise SystemExit("\n".join(errors))
if "--inventory" not in sys.argv:
    print(
        f"Offline audit OK: {len(included)} fixture sources, {len(common)} Core/API sources, {len(reviewed)} project sources."
    )
