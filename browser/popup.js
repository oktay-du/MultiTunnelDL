const host = "org.multitunneldl.browser";
const status = document.getElementById("status");
const hits = document.getElementById("hits");
const scan = document.getElementById("scan");
const watch = document.getElementById("watch");
const stop = document.getElementById("stop");
const preview = document.getElementById("preview");
const target = document.getElementById("target");
const submit = document.getElementById("add-target");
const answer = document.getElementById("destination");
const field = document.getElementById("link");
const history = document.getElementById("history");
const selectVisible = document.getElementById("select-visible");
const queueSelection = document.getElementById("queue-selection");
const capture = document.getElementById("download-capture");
const captureKey = "download-capture-enabled";
const selected = new Map();
let sendingSelection = false;
let captureEnabled = false;
let tab;
let destination;

const gallery = document.getElementById("gallery");
gallery.addEventListener("change", () => refresh().catch(e => { status.textContent = e.message; }));

function pageUrls(includeImages) {
    if (includeImages) return [...document.images].filter(image => image.naturalWidth >= 240 && image.naturalHeight >= 180)
        .slice(0, 500).map(image => ({ url: image.currentSrc || image.src, type: "image", picture: true }));
    const media = [...document.querySelectorAll("video,audio,source")].slice(0, 200)
        .map(item => ({ url: item.currentSrc || item.src, type: item.type || "", media: true }));
    const links = [...document.querySelectorAll("a[href]")].slice(0, 4000).map(item => ({ url: item.href, type: "" }));
    return [{ url: location.href, type: "" }, ...media, ...links];
}

async function refresh() {
    if (!tab?.id) return;
    scan.disabled = true;
    try {
        let found = [];
        try {
            const result = await chrome.scripting.executeScript({ target: { tabId: tab.id }, func: pageUrls, args: [gallery.checked] });
            found = result[0]?.result || [];
        } catch { /* Browser-internal pages cannot be inspected. */ }
        const saved = await chrome.storage.session.get("watch:" + tab.id);
        const best = new Map();
        for (const item of [...found, ...(gallery.checked ? [] : saved["watch:" + tab.id] || [])]) {
            if (item.picture) {
                let url;
                try { url = new URL(item.url); } catch { continue; }
                if (url.protocol === "https:" && !url.username && !url.password && url.href.length <= 4096)
                    best.set(url.href, { ...item, url: url.href, kind: "Picture" });
                continue;
            }
            let kind = downloadKind(item.url, item.type);
            if (!kind && item.media && /^https?:\/\//i.test(item.url)) kind = "Media";
            if (kind && (!best.has(item.url) || !best.get(item.url).type)) best.set(item.url, { ...item, kind });
        }
        hits.replaceChildren();
        const visible = [...best.values()].slice(0, 35);
        const visibleUrls = new Set(visible.map(item => item.url));
        for (const url of selected.keys()) if (!visibleUrls.has(url)) selected.delete(url);
        for (const item of visible) render(item);
        updateSelection();
        const entries = [...best.values()].filter(item => item.kind === "Hoster" && item.url.length <= 4096);
        const savedHistory = (await chrome.storage.local.get("hoster-history"))["hoster-history"] || [];
        const merged = [...new Map([...entries, ...savedHistory.filter(item => !best.has(item.url))].map(item => [item.url, item])).values()].slice(0, 60);
        if (entries.length) await chrome.storage.local.set({ "hoster-history": merged });
        history.replaceChildren();
        for (const item of merged) render(item, history);
        status.textContent = gallery.checked ? visible.length + " of " + best.size + " HTTPS images from 240 × 180 pixels. Up to 35 per selection." :
            best.size ? best.size + " Download links found." : "No suitable download links in the current tab.";
    } finally { scan.disabled = false; }
}

function render(item, list = hits) {
    const li = document.createElement("li");
    const label = document.createElement("span");
    const url = new URL(item.url);
    label.textContent = `${item.kind} · ${item.kind === "Magnet" ? (url.searchParams.get("dn") || url.searchParams.get("xt")?.slice(-40)) : url.hostname + url.pathname.slice(-85)}`;
    label.title = item.type || item.kind;
    const action = document.createElement("button");
    if (item.kind === "YouTube") {
        const copy = document.createElement("button");
        copy.textContent = "Copy";
        copy.onclick = async () => { await navigator.clipboard.writeText(item.url); status.textContent = "Video link copied."; };
        li.append(copy);
    }
    const kind = ["Torrent", "NZB", "HLS", "DASH"].includes(item.kind) ? item.kind.toLowerCase() : undefined;
    if (list === hits) {
        const check = document.createElement("input");
        check.type = "checkbox";
        check.ariaLabel = label.textContent;
        check.checked = selected.has(item.url);
        check.addEventListener("change", () => {
            if (check.checked) selected.set(item.url, { value: item.url, ...(kind ? { kind } : {}) });
            else selected.delete(item.url);
            updateSelection();
        });
        li.append(check);
    }
    action.textContent = "↓";
    action.title = action.ariaLabel = "Add to MultiTunnelDL";
    action.addEventListener("click", () => queue(item.url, action, kind));
    li.append(label, action);
    list.append(li);
}

function updateSelection() {
    const choices = hits.querySelectorAll('input[type="checkbox"]').length;
    selectVisible.disabled = !choices || sendingSelection;
    selectVisible.checked = choices > 0 && selected.size === choices;
    selectVisible.indeterminate = selected.size > 0 && selected.size < choices;
    queueSelection.disabled = !selected.size || sendingSelection;
    queueSelection.textContent = selected.size ? `Send selected links (${selected.size})` : "Send selected links";
}

selectVisible.addEventListener("change", () => {
    const checked = selectVisible.checked;
    for (const box of hits.querySelectorAll('input[type="checkbox"]')) {
        if (box.checked === checked) continue;
        box.checked = checked;
        box.dispatchEvent(new Event("change"));
    }
});
queueSelection.addEventListener("click", async () => {
    sendingSelection = true;
    updateSelection();
    try {
        const result = await chrome.runtime.sendNativeMessage(host, { action: "queue-batch", entries: [...selected.values()] });
        if (!result?.ok) throw new Error(result?.error || "The selection could not be accepted.");
        status.textContent = "Open links and select connections.";
        for (const box of hits.querySelectorAll('input[type="checkbox"]')) box.checked = false;
        selected.clear();
    } catch (error) { status.textContent = error.message; }
    finally { sendingSelection = false; updateSelection(); }
});

async function native(action, url, kind) {
    const result = await chrome.runtime.sendNativeMessage(host, { action, url, ...(kind ? { kind } : {}) });
    if (!result?.ok) throw new Error(result?.error || "MultiTunnelDL could not process the link.");
    return result.result;
}

async function queue(url, button, kind) {
    button.disabled = true;
    try {
        await native("queue", url, kind);
        status.textContent = "Select connection in MultiTunnelDL.";
    } catch (error) { status.textContent = error.message; }
    finally { button.disabled = false; }
}

scan.addEventListener("click", refresh);
document.getElementById("clear-history").addEventListener("click", async () => {
    await chrome.storage.local.remove("hoster-history");
    history.replaceChildren();
});
document.getElementById("inline").addEventListener("click", async () => {
    try {
        const page = new URL(tab.url);
        if (!/^https?:$/.test(page.protocol)) return;
        const pattern = `${page.protocol}//${page.hostname}/*`;
        if (!await chrome.permissions.request({ origins: [pattern] })) return;
        const id = `site-${page.protocol[4] === "s" ? "s" : "h"}-${page.hostname.replace(/[^a-z0-9.-]/gi, "-")}`;
        const scripts = await chrome.scripting.getRegisteredContentScripts({ ids: [id] });
        if (!scripts.length) await chrome.scripting.registerContentScripts([{ id, matches: [pattern], js: ["links.js", "page.js"] }]);
        await chrome.scripting.executeScript({ target: { tabId: tab.id }, files: ["links.js", "page.js"] });
        status.textContent = "Download arrows for this website activated.";
    } catch (error) { status.textContent = error.message; }
});
watch.addEventListener("click", async () => {
    try {
        if (!tab?.id) return;
        if (!await chrome.permissions.request({ origins: ["http://*/*", "https://*/*"] })) return;
        await chrome.storage.session.set({ ["watch:" + tab.id]: [] });
        status.textContent = "This tab is being watched. Play the medium and scan again.";
    } catch (error) { status.textContent = error.message; }
});
stop.addEventListener("click", async () => {
    if (!tab?.id) return;
    await chrome.storage.session.remove("watch:" + tab.id);
    await refresh();
});
capture.addEventListener("click", async () => {
    capture.disabled = true;
    try {
        const enabled = captureEnabled;
        if (!enabled && !await chrome.permissions.request({ permissions: ["downloads"] })) return;
        await chrome.storage.local.set({ [captureKey]: !enabled });
        await updateCapture();
        status.textContent = enabled ? "Detection deactivated." : "The rules are in MultiTunnelDL under Browser.";
    } catch (error) { status.textContent = error.message; }
    finally { capture.disabled = false; }
});
async function updateCapture() {
    captureEnabled = (await chrome.storage.local.get(captureKey))[captureKey] === true &&
        await chrome.permissions.contains({ permissions: ["downloads"] });
    capture.textContent = captureEnabled ? "Deactivated detection" : "Activate detection";
}
capture.disabled = true;
updateCapture().catch(error => { status.textContent = error.message; }).finally(() => { capture.disabled = false; });
preview.addEventListener("submit", async event => {
    event.preventDefault();
    target.hidden = true;
    status.textContent = "Forwardings are checked via MultiTunnelDL ...";
    try {
        const result = await native("inspect", field.value);
        destination = result.target;
        answer.textContent = destination;
        target.hidden = false;
        submit.textContent = result.download ? "Download the destination" : "Copying the destination link";
        submit.onclick = async () => {
            if (result.download) {
                const detected = downloadKind(destination, result.mediaType || "");
                const kind = ["Torrent", "NZB", "HLS", "DASH"].includes(detected) ? detected.toLowerCase() : undefined;
                await queue(destination, submit, kind);
            }
            else { await navigator.clipboard.writeText(destination); status.textContent = "The destination link is copied."; }
        };
        status.textContent = result.hops.length + " URL steps checked.";
    } catch (error) { status.textContent = error.message; }
});
chrome.tabs.query({ active: true, currentWindow: true }).then(tabs => {
    tab = tabs[0];
    return refresh();
}).catch(error => { status.textContent = error.message; });
