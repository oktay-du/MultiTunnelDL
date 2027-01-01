"""Native GTK 3 window. The private transfer worker and the public CLI use the same .NET core."""

import json
import os
import queue
import subprocess
import sys
import tempfile
import threading
import time
from pathlib import Path
from urllib.parse import urlsplit

HERE = Path(__file__).resolve().parent
os.umask(0o077)
CONFIG = Path(os.getenv("XDG_CONFIG_HOME") or Path.home() / ".config") / "multitunneldl"
LANGUAGES = ("en", "de", "tr", "ar")
WORDS = json.loads((HERE / "labels.json").read_text(encoding="utf-8"))


def install_menu():
    folder = (
        Path(os.getenv("XDG_DATA_HOME") or Path.home() / ".local/share")
        / "applications"
    )
    folder.mkdir(mode=0o700, parents=True, exist_ok=True)
    if any(c in str(HERE) for c in "\r\n%"):
        raise ValueError("Unsupported path for a desktop entry")
    root = (
        HERE.parent
        if HERE.name == "Native"
        and (HERE.parent / "Windows/MultiTunnelDL.exe").is_file()
        else HERE
    )
    command = str(root / "MultiTunnelDL")
    for char in ("\\", '"', "`", "$"):
        command = command.replace(char, "\\" + char)
    file = folder / "multitunneldl.desktop"
    entry = (
        "[Desktop Entry]\nType=Application\nName=MultiTunnelDL\nTerminal=false\n"
        "Categories=Network;FileTransfer;\nStartupWMClass=MultiTunnelDL\n"
        'Exec="'
        + command.replace("\\", "\\\\")
        + '"\nIcon='
        + str(HERE / "multitunneldl.svg").replace("\\", "\\\\")
        + "\n"
    )
    with tempfile.NamedTemporaryFile(
        mode="w", dir=folder, delete=False, encoding="utf-8"
    ) as f:
        f.write(entry)
    os.replace(f.name, file)
    print(file)


if __name__ == "__main__" and sys.argv[1:] == ["--install-menu"]:
    install_menu()
    sys.exit(0)

try:
    import gi

    gi.require_version("Gtk", "3.0")
    gi.require_version("Gdk", "3.0")
    from gi.repository import Gdk, Gio, GLib, Gtk, Pango
except (ImportError, ValueError):
    sys.exit(
        "Install GTK 3 and PyGObject, e.g. python3-gi gir1.2-gtk-3.0 on Debian/Ubuntu."
    )


def load_settings():
    path = CONFIG / "desktop.json"
    default = GLib.get_user_special_dir(GLib.UserDirectory.DIRECTORY_DOWNLOAD) or str(
        Path.home() / "Downloads"
    )
    prefs = {
        "language": "en",
        "folder": str(Path(default) / "MultiTunnelDL"),
        "parallel": 3,
        "limit": 0,
        "connections": 2,
        "contrast": False,
    }
    try:
        saved = json.loads(path.read_text(encoding="utf-8"))
        for k, v in prefs.items():
            if isinstance(saved, dict) and type(saved.get(k)) is type(v):
                prefs[k] = saved[k]
    except (OSError, ValueError):
        pass
    if prefs["language"] not in LANGUAGES:
        prefs["language"] = "en"
    if not os.path.isabs(prefs["folder"]):
        prefs["folder"] = str(Path(default) / "MultiTunnelDL")
    for k, minimum, maximum in (
        ("parallel", 1, 8),
        ("limit", 0, 1000000),
        ("connections", 1, 8),
    ):
        prefs[k] = max(minimum, min(maximum, prefs[k]))
    return prefs


def write_settings(prefs):
    CONFIG.mkdir(mode=0o700, parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(
        mode="w", dir=CONFIG, delete=False, encoding="utf-8"
    ) as f:
        json.dump(prefs, f)
    os.replace(f.name, CONFIG / "desktop.json")


def size(value):
    for unit in ("B", "KiB", "MiB", "GiB", "TiB"):
        if value < 1024 or unit == "TiB":
            return f"{value:.1f} {unit}" if unit != "B" else f"{value} B"
        value /= 1024


def row(spacing=10):
    return Gtk.Box(orientation=Gtk.Orientation.HORIZONTAL, spacing=spacing)


def col(spacing=12):
    return Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=spacing)


def label(text, style="", wrap=False):
    item = Gtk.Label(label=text, xalign=0, wrap=wrap)
    if style:
        item.get_style_context().add_class(style)
    if wrap:
        item.set_line_wrap_mode(Pango.WrapMode.WORD_CHAR)
        item.set_max_width_chars(65)
    return item


def icon(name, pixels=18):
    image = Gtk.Image.new_from_icon_name(name + "-symbolic", Gtk.IconSize.BUTTON)
    image.set_pixel_size(pixels)
    return image


def button(text, action, style="", glyph=None):
    b = Gtk.Button(label=text)
    if glyph:
        image = icon(glyph)
        image.set_margin_end(7)
        b.set_image(image)
        b.set_always_show_image(True)
    if style:
        b.get_style_context().add_class(style)
    b.connect("clicked", lambda _: action())
    return b


def panel():
    box = col(12)
    box.get_style_context().add_class("panel")
    return box


def scroll(content):
    s = Gtk.ScrolledWindow()
    s.set_policy(Gtk.PolicyType.NEVER, Gtk.PolicyType.AUTOMATIC)
    s.add(content)
    return s


def dropdown(values, selected=0):
    choice = Gtk.ComboBoxText()
    for value in values:
        choice.append_text(value)
    choice.set_active(selected)
    return choice


CSS = b"""
* {font-family: "Noto Sans",sans-serif; font-size: 14px; color: #ebfff5; text-shadow:none; box-shadow:none;}
window, .background, viewport, scrolledwindow {background-color:#050b09;}
.side {background:#091411; border-right:1px solid #244035; padding:22px 12px;}
.brand {font-size:18px; font-weight:800; letter-spacing:-0.6px;}
.muted {color:#b0cbbf; font-size:13px;}
.title {font-size:27px; font-weight:800; letter-spacing:-0.5px;}
.heading {font-size:16px; font-weight:700;}
.accent {color:#72ffba; font-weight:700;}
.counter {font-size:23px; font-weight:700;}
.panel {background:#0c1915;border:1px solid #234538;border-radius:12px;padding:16px;}
button, combobox button {background:#11251e; border:1px solid #345b4c; border-radius:7px;padding:7px 13px; min-height:23px;}
button:hover, combobox button:hover {background:#19392c;border-color:#58ad87;}
button:disabled, button:disabled label {color:#809a8e;}
button.primary {background:#72ffba;border-color:#72ffba;}
button.primary:hover {background:#a7ffd6;}
button.primary:disabled {background:#5f9d80;border-color:#5f9d80;}
button.primary * {color:#062014;font-weight:bold;}
button.nav {background:transparent; border:1px solid transparent; padding:11px 12px;}
button.nav:hover {background:#11251e;}
button.selected {background:#113b2c;border:1px solid #2d7556;}
button.selected * {color:#72ffba;font-weight:bold;}
button:focus, entry:focus, combobox:focus {border-color:#72ffba;outline-color:#72ffba;}
entry, spinbutton, textview, textview text, treeview, menu, popover, list, list row, tooltip, dialog {
background:#08130f; color:#ebfff5; border-color:#345b4c; caret-color:#72ffba;}
entry {min-height:28px;padding:6px 12px;border-radius:7px;}
entry placeholder {color:#91ac9e;}
treeview {padding:6px;}
treeview header button {border-radius:0;background:#11251e;}
treeview:selected, selection, menuitem:hover, list row:selected {background:#196346; color:#ffffff;}
progressbar trough, scrollbar trough, scrollbar {background:#162d24;border:none;}
progressbar progress, scrollbar slider {background:#5fe1a6; border:none; border-radius:6px;}
progressbar trough, progressbar progress {min-height:6px;}
scrollbar slider {min-width:7px;min-height:24px;}
separator {background:#264237;}
switch:checked {background:#258859;}
"""


class Desktop(Gtk.Window):
    def __init__(self):
        super().__init__(title="MultiTunnelDL")
        self.set_default_size(1130, 735)
        self.set_size_request(830, 540)
        self.set_icon_from_file(str(HERE / "multitunneldl.svg"))
        self.prefs = load_settings()
        self.language = os.getenv("MULTITUNNELDL_UI_LANGUAGE", self.prefs["language"])
        if self.language not in LANGUAGES:
            self.language = "en"
        Gtk.Widget.set_default_direction(
            Gtk.TextDirection.RTL if self.language == "ar" else Gtk.TextDirection.LTR
        )
        self.css = Gtk.CssProvider()
        Gtk.StyleContext.add_provider_for_screen(
            self.get_screen(), self.css, Gtk.STYLE_PROVIDER_PRIORITY_APPLICATION
        )
        self.theme()
        self.tasks = []
        self.events = queue.Queue()
        self.busy = set()
        self.closing = False
        self.children = set()
        self.child_lock = threading.Lock()
        self.connect("delete-event", self.shutdown)
        self.connect(
            "destroy", lambda *_: Gtk.main_quit() if Gtk.main_level() else None
        )
        self.connect("key-press-event", self.key)
        root = row(0)
        self.add(root)
        side = col(7)
        side.set_size_request(211, -1)
        side.get_style_context().add_class("side")
        root.pack_start(side, False, False, 0)
        brand = row(7)
        brand.pack_start(
            Gtk.Image.new_from_file(str(HERE / "multitunneldl.svg")), False, False, 0
        )
        brand.pack_start(label("MultiTunnelDL", "brand"), False, False, 0)
        brand.set_margin_bottom(23)
        side.add(brand)
        self.stack = Gtk.Stack()
        self.stack.set_homogeneous(False)
        self.nav = {}
        self.body = col(14)
        self.body.set_border_width(22)
        root.pack_start(self.body, True, True, 0)
        head = row()
        self.title = label("", "title")
        head.pack_start(self.title, True, True, 0)
        self.version = label("Linux", "muted")
        head.add(self.version)
        self.body.add(head)
        self.body.pack_start(self.stack, True, True, 0)
        self.note = label("", "muted", True)
        self.body.add(self.note)
        for key, glyph in [
            ("downloads", "folder-download"),
            ("routes", "network-wired"),
            ("playlists", "media-playback-start"),
            ("models", "system-run"),
            ("settings", "preferences-system"),
        ]:
            nav = Gtk.Button()
            nav.get_style_context().add_class("nav")
            nav.connect("clicked", lambda _, k=key: self.go(k))
            nav.get_accessible().set_name(self.t(key))
            line = row(12)
            line.add(icon(glyph))
            line.pack_start(label(self.t(key)), True, True, 0)
            nav.add(line)
            side.add(nav)
            self.nav[key] = nav
            self.stack.add_named(getattr(self, key + "_page")(), key)
        side.pack_start(Gtk.Box(), True, True, 0)
        side.add(label("CLI   /   MCP", "accent"))
        self.service = label(self.t("checking"), "muted", True)
        side.add(self.service)
        self.show_all()
        self.go("downloads")
        self.route_changed()
        self.refresh()
        self.timer = GLib.timeout_add(120, self.tick)
        self.call("capabilities", [], None, self.connected)

    def t(self, key):
        return WORDS[key][LANGUAGES.index(self.language)]

    def theme(self):
        self.css.load_from_data(
            CSS
            if not self.prefs["contrast"]
            else CSS
            + b"""
        * {color:white;} window,.side,.panel,viewport,entry,button {background:black;border-color:white;}
        .muted {color:white;} button.primary,button.selected {background:#72ffba;}
        button.selected * {color:black;}"""
        )

    def go(self, name):
        for key, nav in self.nav.items():
            style = nav.get_style_context()
            (style.add_class if key == name else style.remove_class)("selected")
        self.title.set_text(self.t(name))
        self.stack.set_visible_child_name(name)
        self.note.set_text("")
        if name == "models":
            self.call("model-list", [], None, self.model_info)
        if name == "downloads":
            self.url.grab_focus()

    def key(self, _, event):
        if event.state & Gdk.ModifierType.CONTROL_MASK:
            if event.keyval in (Gdk.KEY_l, Gdk.KEY_L):
                self.go("downloads")
                return True
            if event.keyval == Gdk.KEY_comma:
                self.go("settings")
                return True
        return False

    def connected(self, info):
        self.version.set_text("Linux   /   " + info["appVersion"])
        self.service.set_text(str(len(info["operations"])) + " " + self.t("tools"))
        self.commands.set_text(
            "\n".join(x["cli"] + "   →   " + x["mcp"] for x in info["operations"])
        )

    def call(self, command, args, data, callback):
        if self.closing or command in self.busy:
            return
        self.busy.add(command)

        def run():
            try:
                with self.child_lock:
                    if self.closing:
                        return
                    proc = subprocess.Popen(
                        ["dotnet", str(HERE / "multitunneldl-cli.dll"), command, *args],
                        stdin=subprocess.PIPE,
                        stdout=subprocess.PIPE,
                        stderr=subprocess.DEVNULL,
                    )
                    self.children.add(proc)
                try:
                    raw, _ = proc.communicate(
                        data or b"", timeout=180 if command.startswith("model-") else 30
                    )
                except subprocess.TimeoutExpired:
                    proc.kill()
                    proc.communicate()
                    raise
                finally:
                    with self.child_lock:
                        self.children.discard(proc)
                reply = json.loads(raw)
                result = reply["result"] if reply["ok"] else None
            except (ValueError, KeyError, OSError, subprocess.TimeoutExpired):
                result = None
            self.events.put(("cli", (command, callback, result)))

        threading.Thread(target=run, daemon=True).start()

    def downloads_page(self):
        body = col(16)
        stats = row(12)
        self.stats = []
        for key in ["running", "waiting", "finished", "speed"]:
            cell = panel()
            cell.add(label(self.t(key), "muted"))
            value = label("0", "counter")
            cell.add(value)
            self.stats.append(value)
            stats.pack_start(cell, True, True, 0)
        stats.set_homogeneous(True)
        body.add(stats)
        compose = panel()
        compose.add(label(self.t("add"), "heading"))
        fields = row()
        self.url = Gtk.Entry(placeholder_text="https://example.org/file.zip")
        self.url.set_max_length(8192)
        self.url.connect("activate", lambda _: self.enqueue())
        fields.pack_start(self.url, True, True, 0)
        self.add_button = button(self.t("enqueue"), self.enqueue, "primary", "list-add")
        fields.add(self.add_button)
        compose.add(fields)
        route = row()
        self.hint = label("", "muted", True)
        route.pack_start(self.hint, True, True, 0)
        route.add(button(self.t("route"), lambda: self.go("routes")))
        compose.add(route)
        body.add(compose)
        toolbar = row()
        toolbar.pack_start(label(self.t("queue"), "heading"), True, True, 0)
        self.filter = Gtk.SearchEntry(placeholder_text=self.t("filter"), width_chars=14)
        self.filter.connect("search-changed", lambda _: self.refresh())
        toolbar.add(self.filter)
        toolbar.add(button(self.t("folder"), self.open_folder, glyph="folder-open"))
        body.add(toolbar)
        self.listbox = col(9)
        self.empty = panel()
        self.empty.pack_start(icon("folder-download", 32), False, False, 6)
        for text, style in [("empty", "heading"), ("emptyHint", "muted")]:
            title = label(self.t(text), style, True)
            title.set_xalign(0.5)
            self.empty.add(title)
        self.listbox.add(self.empty)
        body.pack_start(scroll(self.listbox), True, True, 0)
        return body

    def open_folder(self):
        try:
            folder = Path(self.prefs["folder"])
            folder.mkdir(mode=0o700, parents=True, exist_ok=True)
            Gio.AppInfo.launch_default_for_uri(folder.as_uri(), None)
        except (OSError, GLib.Error, ValueError):
            self.note.set_text(self.t("folderError"))

    def routes_page(self):
        body = col()
        box = panel()
        box.add(label(self.t("route"), "heading"))
        box.add(label(self.t("routingHint"), "muted", True))
        self.route = dropdown([self.t("blocked"), self.t("direct"), "HTTP / SOCKS5"])
        box.add(self.route)
        self.proxy = Gtk.Entry(placeholder_text="socks5://127.0.0.1:1080")
        self.proxy.set_max_length(512)
        box.add(self.proxy)
        self.warning = label("", "muted", True)
        box.add(self.warning)
        self.route.connect("changed", lambda _: self.route_changed())
        body.add(box)
        body.add(button(self.t("downloads"), lambda: self.go("downloads"), "primary"))
        return scroll(body)

    def route_changed(self):
        selected = self.route.get_active()
        self.proxy.set_visible(selected == 2)
        detail = self.t(("choose", "directHint", "proxyHint")[selected])
        self.warning.set_text(detail)
        self.hint.set_text(
            detail
            if selected == 0
            else self.t("route") + "  ·  " + self.route.get_active_text()
        )

    def enqueue(self):
        url = self.url.get_text().strip()
        mode = self.route.get_active()
        try:
            dest = urlsplit(url)
            if (
                dest.scheme not in ("http", "https")
                or not dest.hostname
                or dest.username is not None
            ):
                raise ValueError
            _ = dest.port
        except ValueError:
            self.note.set_text(self.t("invalid"))
            return
        if mode == 0:
            self.go("routes")
            return
        proxy = self.proxy.get_text().strip() if mode == 2 else None
        if mode == 2:
            try:
                from ipaddress import ip_address

                endpoint = urlsplit(proxy)
                if (
                    endpoint.scheme not in ("http", "socks5")
                    or not endpoint.port
                    or endpoint.username is not None
                    or endpoint.path not in ("", "/")
                    or endpoint.query
                    or endpoint.fragment
                ):
                    raise ValueError
                ip_address(endpoint.hostname)
            except (TypeError, ValueError):
                self.go("routes")
                self.note.set_text(self.t("proxyHint"))
                return
        if any(
            x.request["url"] == url and x.state in ("running", "waiting", "paused")
            for x in self.tasks
        ):
            self.note.set_text(self.t("duplicate"))
            return
        request = {k: self.prefs[k] for k in ("folder", "limit", "connections")}
        request.update(url=url, proxy=proxy, route="direct" if mode == 1 else "proxy")
        task = Job(self, request, dest.hostname)
        self.tasks.append(task)
        self.listbox.add(task.view)
        task.view.show_all()
        self.filter.set_text("")
        self.url.set_text("")
        self.note.set_text("")
        self.refresh()

    def refresh(self):
        states = [x.state for x in self.tasks]
        for i, state in enumerate(("running", "waiting", "finished")):
            self.stats[i].set_text(str(states.count(state)))
        self.stats[3].set_text(
            size(sum(x.rate for x in self.tasks if x.state == "running")) + "/s"
        )
        text = self.filter.get_text().strip().casefold()
        for task in self.tasks:
            task.view.set_visible(text in (task.name + " " + task.host).casefold())
        self.empty.set_visible(not self.tasks)

    def tick(self):
        changed = False
        while not self.events.empty():
            kind, message = self.events.get_nowait()
            if kind == "cli":
                command, callback, result = message
                self.busy.remove(command)
                if result is not None:
                    callback(result)
                else:
                    self.note.set_text(self.t("unavailable"))
                    if command == "capabilities":
                        self.service.set_text(self.t("failed"))
                self.ask_button.set_sensitive(
                    not self.busy.intersection({"model-answer", "model-summary"})
                )
            else:
                task, data = message
                task.receive(data)
                changed = True
        slots = self.prefs["parallel"] - sum(t.proc is not None for t in self.tasks)
        if self.closing:
            if all(t.proc is None for t in self.tasks):
                self.destroy()
                return False
        else:
            for task in self.tasks:
                if slots > 0 and task.state == "waiting":
                    task.start()
                    slots -= 1
                    changed = True
        if changed:
            self.refresh()
        return True

    def playlists_page(self):
        body = col()
        top = row()
        top.pack_start(label(self.t("playlistHint"), "muted", True), True, True, 0)
        top.add(
            button(self.t("openList"), self.select_playlist, "primary", "document-open")
        )
        body.add(top)
        self.station_filter = Gtk.SearchEntry(placeholder_text=self.t("filter"))
        body.add(self.station_filter)
        self.stations = Gtk.ListStore(str, str, str, str)
        filtered = self.stations.filter_new()
        filtered.set_visible_func(
            lambda store, it, _: (
                self.station_filter.get_text().casefold()
                in " ".join(store[it]).casefold()
            )
        )
        self.station_filter.connect("search-changed", lambda _: filtered.refilter())
        tree = Gtk.TreeView(model=filtered)
        for i, k in enumerate(("channel", "group", "protocol", "country")):
            renderer = Gtk.CellRendererText(ellipsize=Pango.EllipsizeMode.END)
            column = Gtk.TreeViewColumn(self.t(k), renderer, text=i)
            column.set_expand(True)
            column.set_resizable(True)
            column.set_sizing(Gtk.TreeViewColumnSizing.FIXED)
            column.set_fixed_width([170, 130, 90, 78][i])
            tree.append_column(column)
        body.pack_start(scroll(tree), True, True, 0)
        return body

    def select_playlist(self):
        dialog = Gtk.FileChooserNative.new(
            self.t("openList"), self, Gtk.FileChooserAction.OPEN, None, None
        )
        if dialog.run() == Gtk.ResponseType.ACCEPT:
            self.read_playlist(Path(dialog.get_filename()))
        dialog.destroy()

    def read_playlist(self, path):
        try:
            if not path.is_file():
                raise ValueError
            with path.open("rb") as f:
                payload = f.read(524289)
            if len(payload) > 524288:
                raise ValueError
        except (OSError, ValueError):
            self.note.set_text(self.t("listError"))
            return
        self.stations.clear()
        self.call("playlist-preview", ["-"], payload, self.show_stations)

    def show_stations(self, result):
        for item in result["channels"]:
            self.stations.append(
                [item.get(k) or "—" for k in ("name", "group", "protocol", "country")]
            )
        self.note.set_text(
            f"{result['kind']}   ·   {len(self.stations)}   ·   {self.t('blockedCount')} {result['blocked']}"
        )

    def models_page(self):
        body = col()
        header = panel()
        header.add(label("Jarvis   /   " + self.t("auto"), "heading"))
        self.models = label(self.t("checking"), "muted", True)
        header.add(self.models)
        body.add(header)
        self.prompt = Gtk.TextView(
            wrap_mode=Gtk.WrapMode.WORD_CHAR,
            left_margin=12,
            right_margin=12,
            top_margin=12,
            bottom_margin=12,
        )
        self.prompt.get_accessible().set_name(self.t("question"))
        body.add(label(self.t("question"), "heading"))
        prompt = scroll(self.prompt)
        prompt.set_min_content_height(100)
        body.add(prompt)
        controls = row()
        self.mode = dropdown([self.t("ask"), self.t("summarize")])
        controls.add(self.mode)
        self.ask_button = button(self.t("send"), self.ask, "primary")
        controls.add(self.ask_button)
        body.add(controls)
        self.answer = Gtk.TextView(
            editable=False,
            wrap_mode=Gtk.WrapMode.WORD_CHAR,
            left_margin=12,
            right_margin=12,
            top_margin=12,
            bottom_margin=12,
        )
        body.pack_start(scroll(self.answer), True, True, 0)
        return body

    def model_info(self, result):
        models = [m["label"] for m in result["models"] if m.get("available")]
        self.models.set_text(
            self.t("local") + "  ·  " + (", ".join(models) or self.t("noModel"))
        )

    def ask(self):
        buf = self.prompt.get_buffer()
        text = buf.get_text(*buf.get_bounds(), False).strip()
        if not text:
            self.prompt.grab_focus()
            return
        self.ask_button.set_sensitive(False)
        self.answer.get_buffer().set_text("")
        self.note.set_text(self.t("checking"))

        def show(result):
            self.answer.get_buffer().set_text(result.get("text", ""))
            self.note.set_text(result.get("id", ""))

        self.call(
            ("model-answer", "model-summary")[self.mode.get_active()],
            ["-"],
            text.encode(),
            show,
        )

    def settings_page(self):
        body = col()

        def section(key, expanded=False):
            box = panel()
            reveal = Gtk.Expander(label=self.t(key), expanded=expanded)
            inner = col()
            inner.set_margin_top(12)
            reveal.add(inner)
            box.add(reveal)
            body.add(box)
            return inner

        def option(box, key, widget):
            line = row()
            line.pack_start(label(self.t(key), "muted", True), True, True, 0)
            widget.get_accessible().set_name(self.t(key))
            line.add(widget)
            box.add(line)

        general = section("general", True)
        self.language_menu = dropdown(
            ["English", "Deutsch", "Türkçe", "العربية"], LANGUAGES.index(self.language)
        )
        option(general, "language", self.language_menu)
        self.contrast = Gtk.Switch(active=self.prefs["contrast"])
        option(general, "contrast", self.contrast)
        transfer = section("downloads", True)
        self.location = Gtk.Entry(text=self.prefs["folder"], width_chars=24)
        folder = row(6)
        folder.pack_start(self.location, True, True, 0)
        folder.add(button(self.t("browse"), self.pick_folder))
        option(transfer, "destination", folder)
        self.numbers = {}
        for k, low, high in (
            ("parallel", 1, 8),
            ("connections", 1, 8),
            ("limit", 0, 1000000),
        ):
            box = Gtk.SpinButton.new_with_range(low, high, 1)
            box.set_value(self.prefs[k])
            option(transfer, k, box)
            self.numbers[k] = box
        body.add(button(self.t("save"), self.save, "primary"))
        interface = section("interface")
        interface.add(label(self.t("stdio"), "muted", True))
        self.commands = label("", "accent")
        self.commands.set_selectable(True)
        interface.add(self.commands)
        updates = section("update")
        updates.add(label(self.t("updateHint"), "muted", True))
        self.update_label = label("", "muted", True)
        updates.add(self.update_label)
        updates.add(
            button(
                self.t("checkUpdate"),
                lambda: self.call("app.update.status", [], None, self.update_status),
            )
        )
        about = section("about")
        about.add(
            label("MultiTunnelDL   ·   Linux x64   ·   GTK 3   ·   .NET 10", "accent")
        )
        about.add(label(self.t("aboutText"), "muted", True))
        return scroll(body)

    def update_status(self, info):
        self.update_label.set_text(
            f"{info['installed']}   ·   {info['source']}   ·   {info['message']}"
        )

    def pick_folder(self):
        dialog = Gtk.FileChooserNative.new(
            self.t("destination"), self, Gtk.FileChooserAction.SELECT_FOLDER, None, None
        )
        if dialog.run() == Gtk.ResponseType.ACCEPT:
            self.location.set_text(dialog.get_filename())
        dialog.destroy()

    def save(self):
        folder = Path(self.location.get_text().strip())
        if not folder.is_absolute() or (folder.exists() and not folder.is_dir()):
            self.note.set_text(self.t("folderError"))
            return
        settings = dict(
            folder=str(folder),
            language=LANGUAGES[self.language_menu.get_active()],
            contrast=self.contrast.get_active(),
            **{k: w.get_value_as_int() for k, w in self.numbers.items()},
        )
        try:
            write_settings(settings)
        except OSError:
            self.note.set_text(self.t("folderError"))
            return
        self.prefs = settings
        self.theme()
        self.note.set_text(self.t("saved"))

    def shutdown(self, *_):
        if self.closing:
            return True
        if any(t.proc is not None or t.state == "waiting" for t in self.tasks):
            confirm = Gtk.MessageDialog(
                transient_for=self,
                modal=True,
                message_type=Gtk.MessageType.QUESTION,
                buttons=Gtk.ButtonsType.YES_NO,
                text=self.t("close"),
            )
            confirm.set_default_response(Gtk.ResponseType.NO)
            result = confirm.run()
            confirm.destroy()
            if result != Gtk.ResponseType.YES:
                return True
        with self.child_lock:
            self.closing = True
            for proc in self.children:
                proc.terminate()
        self.set_sensitive(False)
        for task in self.tasks:
            task.command("cancel")
        return True


class Job:
    def __init__(self, app, request, host):
        self.app, self.request, self.host = app, request, host
        self.name = host
        self.state = "waiting"
        self.proc = None
        self.rate = 0
        self.last = (0, time.monotonic())
        self.view = panel()
        top = row()
        self.caption = label(host, "heading")
        self.caption.set_ellipsize(Pango.EllipsizeMode.MIDDLE)
        top.pack_start(self.caption, True, True, 0)
        self.action = button(app.t("pause"), self.toggle)
        self.remove = button(app.t("remove"), self.dismiss)
        top.add(self.action)
        top.add(self.remove)
        self.view.add(top)
        self.bar = Gtk.ProgressBar()
        self.view.add(self.bar)
        self.status = label("", "muted", True)
        self.view.add(self.status)
        self.received = 0
        self.total = None
        self.code = None
        self.render()

    def render(self):
        t = self.app.t
        self.caption.set_text(self.name)
        self.action.set_label(
            t(
                "pause"
                if self.state in ("waiting", "running")
                else "resume"
                if self.state == "paused"
                else "retry"
            )
        )
        self.action.set_visible(self.state != "finished")
        self.remove.set_label(t("cancel" if self.proc else "remove"))
        self.remove.set_sensitive(True)
        self.action.set_sensitive(True)
        self.bar.set_fraction(
            1
            if self.state == "finished"
            else min(1, self.received / self.total)
            if self.total
            else 0
        )
        if self.state == "running" and not self.total:
            self.bar.pulse()
        message = t("folderError" if self.state == "folder" else self.state)
        if self.code:
            message += f" (HTTP {self.code})"
        details = size(self.received) + (
            " / " + size(self.total) if self.total is not None else ""
        )
        if self.state == "running":
            details += "   ·   " + size(self.rate) + "/s"
        self.status.set_text(
            "   ·   ".join([message, t(self.request["route"]), details])
        )

    def start(self):
        self.state = "running"
        self.received, self.total, self.code, self.rate = 0, None, None, 0
        self.last = (0, time.monotonic())
        try:
            self.proc = subprocess.Popen(
                ["dotnet", str(HERE / "multitunneldl-transfer.dll")],
                stdin=subprocess.PIPE,
                stdout=subprocess.PIPE,
                stderr=subprocess.DEVNULL,
                text=True,
                encoding="utf-8",
                bufsize=1,
            )
        except OSError:
            self.state = "failed"
            self.render()
            return
        self.render()
        self.command(json.dumps(self.request))
        threading.Thread(target=self.listen, args=(self.proc,), daemon=True).start()

    def command(self, command):
        if self.proc:
            try:
                self.proc.stdin.write(command + "\n")
                self.proc.stdin.flush()
            except (OSError, ValueError):
                pass

    def listen(self, proc):
        result = {"state": "failed"}
        try:
            for line in proc.stdout:
                event = json.loads(line)
                if event["state"] == "running":
                    self.app.events.put(("progress", (self, event)))
                else:
                    result = event
        except (OSError, ValueError, KeyError):
            pass
        finally:
            proc.stdout.close()
            proc.wait()
            proc.stdin.close()
            self.app.events.put(("done", (self, result)))

    def receive(self, event):
        if event["state"] != "running":
            self.state, self.code = event["state"], event.get("status")
            self.proc = None
            if self.state == "finished":
                self.request["url"] = self.request["proxy"] = None
        self.name = event.get("name", self.name)
        self.received = event.get("bytes", self.received)
        self.total = event.get("total", self.total)
        now = time.monotonic()
        if now - self.last[1] >= 0.25:
            self.rate = max(0, (self.received - self.last[0]) / (now - self.last[1]))
            self.last = self.received, now
        self.render()

    def toggle(self):
        if self.state in ("running", "waiting"):
            self.command("pause")
            self.state = "paused"
        elif self.proc:
            self.last = self.received, time.monotonic()
            self.command("resume")
            self.state = "running"
        else:
            self.state = "waiting"
        self.render()
        self.app.refresh()

    def dismiss(self):
        if self.proc:
            self.command("cancel")
            self.action.set_sensitive(False)
            self.remove.set_sensitive(False)
        else:
            self.app.tasks.remove(self)
            self.view.destroy()
            self.app.refresh()


if __name__ == "__main__":
    GLib.set_prgname("MultiTunnelDL")
    GLib.set_application_name("MultiTunnelDL")
    if not Gtk.init_check()[0]:
        sys.exit(
            "MultiTunnelDL needs a graphical session. For terminal mode, use --cli or --mcp."
        )
    window = Desktop()
    Gtk.main()
