(() => {
    const byId = id => document.getElementById(id);
    const indicator = byId("connection");
    const pause = byId("site-pause");
    const filter = byId("task-filter");
    const search = byId("find-task");
    const hide = byId("hide-finished");
    const dismissed = new Set();
    let jobs = [];
    let fetching = false;
    let connected = false;
    byId("preview-place").append(byId("preview"), byId("target"));
    for (const button of document.querySelectorAll("[data-panel]")) {
        button.addEventListener("click", () => {
            for (const option of document.querySelectorAll("[data-panel]")) {
                option.setAttribute("aria-pressed", String(option === button));
                byId(option.dataset.panel).hidden = option !== button;
            }
            if (button.dataset.panel === "downloads") load();
        });
    }
    async function site() {
        const [current] = await chrome.tabs.query({ active: true, currentWindow: true });
        if (!current?.url || current.incognito) return;
        const url = new URL(current.url);
        if (!["http:", "https:"].includes(url.protocol)) return;
        const host = url.hostname.toLowerCase().replace(/\.$/, "");
        const key = "paused-site:" + host;
        function show(paused) {
            pause.hidden = false;
            pause.textContent = host + (paused ? " · Continue automatic" : " · Automatic pause");
            pause.setAttribute("aria-pressed", String(paused));
        }
        show(!!(await chrome.storage.session.get(key))[key]);
        pause.onclick = async () => {
            pause.disabled = true;
            try {
                const paused = !(await chrome.storage.session.get(key))[key];
                if (paused) await chrome.storage.session.set({ [key]: true });
                else await chrome.storage.session.remove(key);
                show(paused);
            } catch { pause.textContent = "Pause could not be saved"; }
            finally { pause.disabled = false; }
        };
    }
    function group(status) {
        if (status === "Finished") return "done";
        if (status === "Error") return "failed";
        if (["Waiting", "Paused", "Conflict", "Skipped"].includes(status)) return "waiting";
        return "running";
    }
    function renderJobs() {
        const list = byId("tasks");
        list.replaceChildren();
        const term = search.value.trim().toLowerCase();
        const visible = jobs.filter(row => !(dismissed.has(row.id) && group(row.status) === "done") &&
            (filter.value === "all" || group(row.status) === filter.value) &&
            (row.name + " " + row.kind).toLowerCase().includes(term));
        for (const row of visible) {
            const item = document.createElement("li");
            const title = document.createElement("span");
            title.textContent = row.name;
            const status = document.createElement("small");
            status.textContent = row.status + " · " + row.kind + " · " + (row.bytes / 1048576).toFixed(1) + " MiB";
            item.append(title, status);
            if (row.total > 0) {
                const bar = document.createElement("progress");
                bar.max = row.total;
                bar.value = row.bytes;
                bar.setAttribute("aria-label", row.name);
                item.append(bar);
            }
            list.append(item);
        }
        byId("task-count").textContent = connected ? visible.length + " of " + jobs.length +
            " Browser jobs · up to 150 last downloads" : "Open MultiTunnelDL and check the browser connection.";
        hide.disabled = dismissed.size === 0 && !jobs.some(row => group(row.status) === "done");
        hide.textContent = dismissed.size ? "Prepared displays" : "Prepared hides";
    }
    async function load() {
        if (fetching) return;
        fetching = true;
        try {
            const reply = await chrome.runtime.sendNativeMessage("org.multitunneldl.browser", { action: "downloads" });
            if (!reply?.ok || !Array.isArray(reply.result?.downloads)) throw new Error();
            jobs = reply.result.downloads;
            connected = true;
            indicator.textContent = (reply.result.desktop ? "Related" : "Service · Desktop is missing") + " · " + reply.result.version;
        } catch {
            connected = false;
            jobs = [];
            indicator.textContent = "Disconnected";
        } finally {
            fetching = false;
            indicator.dataset.active = String(connected);
            renderJobs();
        }
    }
    search.oninput = filter.onchange = renderJobs;
    hide.onclick = () => {
        if (dismissed.size) dismissed.clear();
        else for (const item of jobs) if (group(item.status) === "done") dismissed.add(item.id);
        renderJobs();
    };
    byId("reload-tasks").onclick = load;
    site().catch(() => { pause.hidden = true; });
    load();
})();
