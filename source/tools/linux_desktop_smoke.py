"""Run the built GTK desktop against synthetic loopback data in an isolated profile."""

import json
import os
import sys
import tempfile
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

root = Path(sys.argv[1]).resolve()
tmp = tempfile.TemporaryDirectory(prefix="MultiTunnelDL GTK ")
base = Path(tmp.name)
os.environ.update(
    HOME=str(base),
    XDG_CONFIG_HOME=str(base / "config"),
    XDG_DATA_HOME=str(base / "local"),
    MULTITUNNELDL_DATA=str(base / "data"),
    MULTITUNNELDL_UI_LANGUAGE="de",
)
if (root / "runtime/dotnet").is_file():
    os.environ["PATH"] = str(root / "runtime") + os.pathsep + os.environ["PATH"]
    os.environ["DOTNET_ROOT"] = str(root / "runtime")
sys.path.insert(0, str(root))
import desktop as ui

assert all(len(v) == 4 and all(v) for v in ui.WORDS.values())
payload = bytes(range(256)) * 18000
hits: list[tuple[str, str | None]] = []


class Server(BaseHTTPRequestHandler):
    def log_message(self, *_):
        pass

    def do_GET(self):
        hits.append((self.path.split("?")[0], self.headers.get("Range")))
        data = payload
        if self.path.startswith("/missing"):
            self.send_error(404)
            return
        if self.headers.get("Range"):
            assert self.headers["If-Range"] == '"fixture"'
            begin, end = map(int, self.headers["Range"][6:].split("-"))
            data = payload[begin : end + 1]
            self.send_response(206)
            self.send_header("Content-Range", f"bytes {begin}-{end}/{len(payload)}")
        else:
            self.send_response(200)
        self.send_header("Accept-Ranges", "bytes")
        self.send_header("ETag", '"fixture"')
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        try:
            for i in range(0, len(data), 65536):
                self.wfile.write(data[i : i + 65536])
                if self.path.startswith("/slow"):
                    time.sleep(0.023)
        except (BrokenPipeError, ConnectionResetError):
            pass


def until(condition, seconds=15):
    deadline = time.monotonic() + seconds
    while not condition():
        if time.monotonic() > deadline:
            raise AssertionError("Desktop response timed out")
        ui.GLib.MainContext.default().iteration(False)
        time.sleep(0.004)


def settle():
    end = time.monotonic() + 0.3
    until(lambda: time.monotonic() > end)


def capture(name):
    if not os.getenv("MTDL_TEST_SHOTS"):
        return
    settle()
    shot = ui.Gdk.pixbuf_get_from_window(app.get_window(), 0, 0, *app.get_size())
    shot.savev(
        str(Path(os.environ["MTDL_TEST_SHOTS"]) / (name + ".png")), "png", [], []
    )


server = ThreadingHTTPServer(("127.0.0.1", 0), Server)
threading.Thread(target=server.serve_forever, daemon=True).start()
address = "http://127.0.0.1:" + str(server.server_port)
app = ui.Desktop()
folder = base / "target folder ü"
try:
    until(lambda: not app.busy)
    assert app.service.get_text().startswith("9 ")
    capture("downloads")
    app.url.set_text(address + "/sample.bin?token=demo123")
    app.add_button.clicked()
    assert not hits and not app.tasks and app.stack.get_visible_child_name() == "routes"
    app.route.set_active(1)
    capture("routes")
    app.nav["settings"].clicked()
    app.location.set_text(str(folder))
    app.numbers["connections"].set_value(2)
    app.save()
    assert ui.load_settings()["folder"] == str(folder)
    capture("settings")
    app.nav["downloads"].clicked()
    folder.mkdir()
    (folder / "sample.bin").write_bytes(b"existing")
    app.add_button.clicked()
    task = app.tasks[-1]
    until(lambda: task.state not in ("running", "waiting"))
    assert task.state == "finished", task.state
    assert (folder / "sample.bin").read_bytes() == b"existing"
    assert (folder / "sample (1).bin").read_bytes() == payload
    assert len([r for _, r in hits if r]) == 2
    capture("complete")
    print(
        "PASS route consent, parallel HTTP, byte integrity, collision protection",
        flush=True,
    )
    app.prefs["connections"] = 1
    app.url.set_text(address + "/slow.bin")
    app.enqueue()
    task = app.tasks[-1]
    until(lambda: task.received > 0)
    task.action.clicked()
    settle()
    previous = task.received
    settle()
    assert (
        task.state == "paused"
        and task.received == previous
        and not (folder / "slow.bin").exists()
    )
    task.action.clicked()
    until(lambda: task.state == "finished")
    assert (folder / "slow.bin").read_bytes() == payload
    app.url.set_text(address + "/slow2.bin")
    app.enqueue()
    task = app.tasks[-1]
    until(lambda: task.received > 0)
    task.remove.clicked()
    until(lambda: task.state == "cancelled")
    assert not (folder / "slow2.bin").exists() and not list(folder.glob(".mtdl-*"))
    task.remove.clicked()
    assert task not in app.tasks
    print("PASS pause, resume, cancel and staging cleanup", flush=True)
    app.url.set_text(address + "/missing")
    app.enqueue()
    until(lambda: app.tasks[-1].code == 404)
    count = len(hits)
    app.route.set_active(2)
    app.proxy.set_text("http://127.0.0.1:1")
    app.url.set_text(address + "/denied.bin")
    app.enqueue()
    until(lambda: app.tasks[-1].state == "network")
    assert len(hits) == count
    app.save()
    prefs = (ui.CONFIG / "desktop.json").read_text()
    assert "127.0.0.1" not in prefs and "demo123" not in prefs
    print("PASS HTTP 404, no direct fallback and no sensitive history", flush=True)
    app.nav["playlists"].clicked()
    playlist = base / "demo.m3u"
    playlist.write_text(
        "#EXTM3U\n#EXTINF:-1,News\nhttps://example.org/news.m3u8?token=hidden\n"
    )
    app.read_playlist(playlist)
    until(lambda: not app.busy)
    assert len(app.stations) == 1 and app.stations[0][0] == "News"
    assert "hidden" not in json.dumps(list(app.stations[0]))
    capture("playlists")
    app.nav["models"].clicked()
    until(lambda: not app.busy)
    assert app.models.get_text().startswith(app.t("local"))
    capture("models")
    assert len([w for w in ui.Gtk.Window.list_toplevels() if w.get_visible()]) == 1
    print(
        "PASS playlist privacy, model discovery and single-window navigation",
        flush=True,
    )
finally:
    for item in app.tasks:
        if item.proc:
            item.command("cancel")
    app.destroy()
    server.shutdown()
    server.server_close()
