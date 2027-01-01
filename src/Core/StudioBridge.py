"""MultiTunnelDL bridge, embedded in Core.dll. Run only in the installed Studio venv."""

import json
import os
import subprocess
import sys
import threading
import time
import urllib.error
import urllib.request
import uuid
from importlib import import_module
from pathlib import Path
from typing import Protocol


class StudioClient(Protocol):
    def verify_studio_identity(self, base: str) -> bool: ...
    def _agent_api_key(self, base: str, session: None, *, minted_only: bool) -> str: ...


studio: StudioClient

home = Path.home() / ".unsloth" / "studio"
base = "http://127.0.0.1:8888"
coding = len(sys.argv) > 1 and sys.argv[1] == "coding"
stop = threading.Event()


class Notice(Exception):
    pass


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args):
        return None


opener = urllib.request.build_opener(urllib.request.ProxyHandler({}), NoRedirect())


def require(test, text):
    if not test:
        raise Notice(text)


def check():
    require(not stop.is_set(), "Question cancelled.")


def identify():
    # Use the installed CLI's local desktop handshake before using its scoped key.
    return studio.verify_studio_identity(base)


def request(route, body=None, timeout=20, stream=False):
    require(identify(), "The local Unsloth instance has changed.")
    data = json.dumps(body).encode() if body is not None else None
    req = urllib.request.Request(
        base + route,
        data=data,
        headers={"Content-Type": "application/json", "Authorization": "Bearer " + key},
    )
    response = opener.open(req, timeout=timeout)
    if stream:
        return response
    with response:
        return json.loads(response.read(8 * 1024 * 1024))


def loaded(timeout=20):
    inventory = request("/api/inference/loaded-models", timeout=timeout)
    rows = inventory.get("data") if isinstance(inventory, dict) else None
    require(
        isinstance(rows, list)
        and all(
            isinstance(row, dict) and isinstance(row.get("id"), str) and row["id"]
            for row in rows
        ),
        "Studio does not report a clear model stock.",
    )
    return rows


def link(folder, parts):
    require(
        folder.parent == home and not folder.is_symlink() and not folder.is_junction(),
        "The local studio model folder is linked.",
    )
    folder.mkdir(exist_ok=True)
    for part in parts:
        src, name = Path(part["source"]), part["name"]
        require(
            Path(name).name == name
            and name.lower().endswith(".gguf")
            and src.is_file()
            and not src.is_symlink(),
            "Unexpected GGUF file.",
        )
        dst = folder / name
        if not dst.exists():
            try:
                dst.hardlink_to(src)
            except FileExistsError:
                pass
            except OSError:
                raise Notice(
                    "For space-saving import, the studio and model must be on the same NTFS drive."
                )
        require(
            not dst.is_symlink() and dst.samefile(src),
            "Another file already has this name in Unsloth.",
        )
    request("/api/models/scan-folders", {"path": str(folder), "recursive": False})


def pick(job):
    if not coding:
        folder = home / "MultiTunnelDL-GGUF"
        link(folder, job["parts"])
    inv = request("/api/models/local")["models"]
    if coding:
        repo = "mradermacher/Qwen3.8-9B-Distill-uncensored-heretic-GGUF"
        matches = [
            m
            for m in inv
            if m.get("source") == "lmstudio" and m.get("model_id") == repo
        ]
    else:
        title = Path(job["parts"][0]["name"]).stem
        # Inventory handles are per session. Resolve them anew after every Studio restart.
        matches = [
            m
            for m in inv
            if m.get("source") == "custom" and m.get("display_name") == title
        ]
    require(
        len(matches) == 1
        and matches[0].get("model_format") == "gguf"
        and not matches[0].get("partial")
        and matches[0]["id"].startswith("ref:"),
        "Do not check a unique local GGUF in Unsloth. model folder in Studio.",
    )
    return matches[0]


def complete(job, mid):
    check()
    req = {
        "model": mid,
        "messages": [
            {"role": "system", "content": job["role"]},
            {"role": "user", "content": job["text"]},
        ],
        "max_tokens": job["limit"],
        "stream": True,
        "temperature": job["temp"],
        "top_p": job["topP"],
        "top_k": job["topK"],
        "enable_tools": False,
        "enable_thinking": False,
        "tool_choice": "none",
    }
    req["min_p"] = job.get("minP", 0)
    if job.get("fixedSeed"):
        req["seed"] = 42
    chunks = []
    with request("/v1/chat/completions", req, 120, True) as res:
        for line in res:
            check()
            if not line.startswith(b"data:"):
                continue
            raw = line[5:].strip()
            if raw == b"[DONE]":
                break
            obj = json.loads(raw)
            require("error" not in obj, "Unsloth has canceled the answer.")
            for choice in obj.get("choices", []):
                require(
                    choice.get("finish_reason")
                    not in ("length", "tool_calls", "error"),
                    "The answer was incomplete and I would ask you to cut the question short.",
                )
                chunks.append(choice.get("delta", {}).get("content") or "")
                require(
                    len(chunks) <= 8192, "Studio has provided too many partial answers."
                )
        else:
            raise Notice("Connection to Studio interrupted during response.")
    result = "".join(chunks).strip()
    require(result, "Unsloth did not provide any text.")
    return result


def hermes(mid, window):
    import yaml

    root = Path(os.environ["LOCALAPPDATA"]) / "hermes"
    ph = root / "profiles" / "mtdl-code"
    config = ph / "config.yaml"
    require(
        config.is_file() and window >= 64000,
        "The local coding profile needs 64,000 context places.",
    )
    cfg = yaml.safe_load(config.read_text(encoding="utf-8"))
    provider = cfg.get("providers", {}).get("unsloth-studio", {})
    require(
        cfg["model"]["provider"] == "custom:unsloth-studio"
        and cfg["model"]["default"].split("/")[-1] == mid.split("/")[-1]
        and provider.get("base_url") == base + "/v1"
        and provider.get("key_env") == "UNSLOTH_API_KEY"
        and not cfg.get("fallback_providers"),
        "The local Hermes profile has been changed.",
    )
    env = {
        k: v
        for k, v in os.environ.items()
        if k.upper()
        in {
            "LOCALAPPDATA",
            "APPDATA",
            "PROGRAMFILES",
            "PROGRAMDATA",
            "COMSPEC",
            "SYSTEMROOT",
            "TEMP",
            "TMP",
            "PATHEXT",
            "USERNAME",
            "USERPROFILE",
            "WINDIR",
            "PATH",
            "HOMEDRIVE",
            "HOMEPATH",
            "NUMBER_OF_PROCESSORS",
            "PROCESSOR_ARCHITECTURE",
            "TERM",
            "COLORTERM",
            "WT_SESSION",
        }
    }
    env.update(
        HERMES_HOME=str(ph),
        NO_PROXY="localhost,127.0.0.1",
        HERMES_SKIP_UPDATE_CHECK="1",
        HF_HUB_OFFLINE="1",
        HERMES_DISABLE_TELEMETRY="1",
        HERMES_DISABLE_AUTO_UPDATE="1",
        PYTHONUTF8="1",
        UNSLOTH_API_KEY=key,
    )
    cmd = [str(root / "bin" / "hermes.exe"), "chat"]
    if sys.argv[2:] == ["test"]:
        cmd += [
            "-Q",
            "--oneshot",
            "--ignore-rules",
            "-t",
            "clarify",
            "-q",
            "Only output a C# method for calculating the square of an integer.",
        ]
    require(
        subprocess.call(cmd, env=env) == 0, "Hermes could not complete the meeting."
    )
    return "OK"


def validate_profile(model, job):
    # Validate effective values, not just the requested settings.
    context = model.get("context_length")
    require(
        type(context) is int and context == (65536 if coding else job["context"]),
        "Studio did not confirm the requested context size.",
    )
    require(
        type(model.get("n_parallel")) is int and model["n_parallel"] == 1,
        "Studio must confirm exactly one slot.",
    )
    if not coding:
        for field in ("quant", "cache_type_kv"):
            if job.get(field) is not None:
                require(
                    model.get(field) == job[field],
                    "The loaded model differs from the requested profile.",
                )
    if coding:
        require(
            model.get("quant") == "Q4_K_M"
            and model.get("cache_type_kv") == "q4_0"
            and type(model.get("n_parallel")) is int
            and model["n_parallel"] == 1,
            "Hermes requires Q4_K_M, KV q4_0 and a slot. Profile deviating or not testable.",
        )


def unmount(names, request_id):
    # An accepted unload request is not evidence that the worker has stopped.
    end = time.monotonic() + 20
    sent = False
    while time.monotonic() < end:
        rows = loaded(timeout=3)
        if not rows:
            return
        require(
            len(rows) == 1
            and rows[0]["id"] in names
            and rows[0].get("owned_by") == "unsloth-studio"
            and rows[0].get("load_request_id") == request_id,
            "Studio loading not clearly assigned. No unloading. Check occupancy in studio.",
        )
        if not sent:
            try:
                request(
                    "/api/inference/unload",
                    {"model_path": rows[0]["id"], "force_cancel_active": False},
                    timeout=3,
                )
                sent = True
            except urllib.error.HTTPError as e:
                e.close()
                if e.code != 409:
                    raise
        time.sleep(0.35)
    raise Notice("Studio did not confirm the unload. No session was forcibly stopped.")


def run(job):
    global key
    check()
    require(identify(), "Open Unsloth Desktop and start local service on port 8888.")
    key = studio._agent_api_key(base, None, minted_only=True)
    check()
    if job.get("probe"):
        return "Unsloth Desktop Connected · Only this PC"
    row = pick(job)
    if job.get("register"):
        return row["display_name"]
    check()
    names = {row["display_name"], row.get("model_id") or row["display_name"]}
    before = loaded()
    require(
        not before or (len(before) == 1 and before[0]["id"] in names),
        "In Unsloth, another model is active, unloading first or selecting the appropriate output in MultiTunnelDL.",
    )
    own = None
    try:
        if not before:
            request_id = "mtdl-" + uuid.uuid4().hex
            args = {
                "model_path": row["id"],
                "require_idle": True,
                "load_request_id": request_id,
                "max_seq_length": 65536 if coding else job["context"],
                "n_parallel": 1,
                "trust_remote_code": False,
                "disable_vision": True,
                "use_saved_settings": False,
            }
            if coding:
                args.update(gguf_variant="Q4_K_M", cache_type_kv="q4_0")
            elif job.get("quant") or job.get("cache_type_kv"):
                if job.get("quant"):
                    args["gguf_variant"] = job["quant"]
                if job.get("cache_type_kv"):
                    args["cache_type_kv"] = job["cache_type_kv"]
            # Even an HTTP timeout can leave a late worker. Never infer ownership by name.
            res = request("/api/inference/load", args, 165)
            require(
                res.get("is_gguf") and res.get("status") == "loaded",
                "The local GGUF could not be loaded.",
            )
            own = request_id
        active = loaded()
        require(
            len(active) == 1
            and active[0]["id"] in names
            and active[0].get("owned_by") == "unsloth-studio",
            "The requested local model is not active.",
        )
        mid = active[0]["id"]
        if own:
            require(
                active[0].get("load_request_id") == own,
                "Studio does not confirm the load ID. Check occupancy.",
            )
        validate_profile(active[0], job)
        check()
        if coding:
            return hermes(mid, active[0]["context_length"])
        return complete(job, mid)
    finally:
        if own:
            unmount(names, own)


def watch():
    try:
        os.read(sys.stdin.fileno(), 1)
    finally:
        stop.set()


def dispatch():
    global studio
    try:
        # Only a live bridge process should initialize the optional Studio client.
        studio = import_module("unsloth_cli.commands.start")
        job = {} if coding else json.loads(sys.stdin.buffer.readline())
        if not coding:
            threading.Thread(target=watch, daemon=True).start()
        return run(job)
    except Notice:
        raise
    except urllib.error.HTTPError as exc:
        exc.close()
        raise Notice(
            f"Unsloth lokal: HTTP {exc.code}. Modell und lokale API in Studio prüfen."
        ) from exc
    except (Exception, SystemExit) as exc:
        # Never put a provider exception, request body or local path on stdout.
        raise Notice(
            "Unsloth Desktop unreachable or incompatible. Studio and local API check."
        ) from exc


def main():
    os.environ.update(
        NO_PROXY="127.0.0.1,localhost", HF_HUB_OFFLINE="1", HF_HUB_DISABLE_TELEMETRY="1"
    )
    urllib.request.install_opener(opener)
    try:
        response = {"answer": dispatch()}
    except Notice as exc:
        response = {"error": str(exc)}
    if coding:
        if response.get("error"):
            print(response["error"], file=sys.stderr)
            return 1
    else:
        print(json.dumps(response), flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
