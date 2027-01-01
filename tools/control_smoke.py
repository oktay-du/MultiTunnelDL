"""Usage: python tools/control_smoke.py <path to CLI dll> [--model]"""

import argparse
import hashlib
import json
import os
import subprocess as sp

parser = argparse.ArgumentParser()
parser.add_argument("dll", help="CLI DLL or extracted launcher")
parser.add_argument(
    "--launcher",
    choices=["linux", "windows", "wine", "native"],
    help="Use a packaged entry point",
)
parser.add_argument(
    "--inventory", action="store_true", help="Fingerprint both command catalogs"
)
parser.add_argument(
    "--model", action="store_true", help="Also run real, local model inference"
)
args = parser.parse_args()
cli = {
    None: ["dotnet", args.dll],
    "linux": [args.dll, "--cli"],
    "native": [args.dll, "--native", "--cli"],
    "windows": [args.dll],
    "wine": ["wine64", args.dll],
}[args.launcher]
mcp = cli + ["mcp"]
if args.launcher in ("linux", "native"):
    mcp = cli[:-1] + ["--mcp"]
full = args.launcher in ("linux", "windows", "wine") or (
    not args.launcher and os.name == "nt"
)
if "MULTITUNNELDL_DATA" in os.environ and args.launcher != "wine":
    os.makedirs(os.environ["MULTITUNNELDL_DATA"], exist_ok=True)


def invoke(*cmd, data=None, fail=False):
    res = sp.run(
        cli + list(cmd),
        input=data,
        capture_output=True,
        encoding="utf-8",
        timeout=320,
        check=False,
    )
    assert res.returncode == int(fail), (res.stdout[:500], res.stderr[:500])
    reply = json.loads(res.stdout)
    assert reply["ok"] == (not fail), reply
    return reply


caps = invoke("capabilities")
status = caps["result"]["sharedSetupV3"]
assert status == {
    "schema": 3,
    "appId": "multitunneldl",
    "roles": ["base", "ai", "training"],
    "approval": status["approval"],
    "verified": False,
}
assert status["approval"] in (
    ("missing", "approved", "invalid") if full else ("unsupported",)
)
if status["approval"] == "invalid":
    assert not caps["result"]["systemCapabilities"]["python"]["policyConfigured"]
ops = caps["result"]["operations"]
assert len(ops) == len({o["mcp"] for o in ops}) == 9
assert (
    invoke("app.update.status")["result"]["installed"] == caps["result"]["appVersion"]
)
if args.launcher in ("linux", "wine"):
    assert caps["result"]["platform"] == "linux" and caps["result"]["runtime"] == "wine"
    assert caps["result"]["windowsHostFeatures"] is False
if not full:
    assert invoke("serve", fail=True)["errorCode"] == "unsupported_platform"
playlist = (
    "#EXTM3U\n#EXTINF:-1,Nachrichten\nhttps://example.org/test.m3u8?token=hidden_test\n"
)
preview = invoke("playlist-preview", "-", data=playlist)
assert (
    "hidden_test" not in json.dumps(preview)
    and preview["result"]["channels"][0]["name"] == "Nachrichten"
)
text = "Search for nature 1080p"
search = invoke("search-text-preview", text)
assert search["result"]["request"]["media"]["height"] == 1080


def request(i, method, params):
    return (
        json.dumps({"jsonrpc": "2.0", "id": i, "method": method, "params": params})
        + "\n"
    )


def tool(name, **kwargs):
    return {"name": name, "arguments": kwargs}


calls = [
    tool("capabilities"),
    tool("playlist_preview", text=playlist),
    tool("search_text_preview", text=text),
    tool("model_list"),
    tool("capabilities", extra=True),
    tool("no_such_tool"),
]
if args.model:
    prompt = "What is the capital of France? Answer in a word."
    answer = invoke("model-answer", "-", data=prompt)["result"]
    assert answer["local"] and "paris" in answer["text"].lower(), answer
    calls += [
        tool("model_answer", text=prompt),
        tool(
            "model_summary",
            text="On Saturday the train will start for Berlin. On Sunday it will arrive.",
        ),
    ]
calls += [
    tool("app.update.status"),
    tool("app.update.install", target="0.0.0", review_id="test", confirmed=False),
]
stream = request(
    1,
    "initialize",
    {
        "protocolVersion": "2025-11-25",
        "capabilities": {},
        "clientInfo": {"name": "smoke", "version": "1"},
    },
)
stream += '{"jsonrpc":"2.0","method":"notifications/initialized"}\n'
stream += request(2, "tools/list", {})
stream += "".join(request(i, "tools/call", p) for i, p in enumerate(calls, 3))
res = sp.run(
    mcp, input=stream, encoding="utf-8", capture_output=True, timeout=680, check=True
)
rows = [json.loads(line) for line in res.stdout.splitlines()]
results = {r["id"]: r["result"] for r in rows}
assert len(results) == len(rows) == len(calls) + 2
assert results[1]["serverInfo"]["name"] == caps["result"]["app"]
tools = {item["name"] for item in results[2]["tools"]}
shared = {op["mcp"] for op in ops}
assert shared <= tools and (len(tools) > 1000 if full else tools == shared)
assert len(tools) == len(results[2]["tools"])
if args.inventory:
    schema = json.loads(sp.check_output(cli + ["schema"], timeout=90))
    assert schema["sharedSetupV3"] == status
    raw = json.dumps(
        [schema, results[2]["tools"]], sort_keys=True, separators=(",", ":")
    ).encode()
    print("CLI/MCP catalog SHA-256", hashlib.sha256(raw).hexdigest())
for i, expected in enumerate([caps, preview, search], 3):
    assert results[i]["structuredContent"] == expected
for i in range(3, len(calls) + 3):
    item = results[i]
    assert json.loads(item["content"][0]["text"]) == item["structuredContent"]
    assert item["isError"] == (i in (7, 8, len(calls) + 2)), (i, item)
assert (
    results[len(calls) + 1]["structuredContent"]["result"]["installed"]
    == caps["result"]["appVersion"]
)
if args.model:
    assert "paris" in results[9]["structuredContent"]["result"]["text"].lower()
    assert results[10]["structuredContent"]["result"]["text"].strip()
    print(
        "Local model",
        answer["id"],
        answer["text"],
        results[10]["structuredContent"]["result"]["text"][:160],
    )
print(
    "PASS CLI/MCP",
    caps["result"]["appVersion"],
    len(tools),
    "tools",
    len(calls),
    "calls",
)
