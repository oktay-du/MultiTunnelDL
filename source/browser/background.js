importScripts("links.js");
const native = "org.multitunneldl.browser";
const mediaType = /^(?:video\/|audio\/|application\/(?:vnd\.apple\.mpegurl|x-mpegurl|dash\+xml))/i;
const mediaPath = /\.(?:mp4|m4v|webm|mov|mkv|mp3|m4a|ogg|opus|wav|m3u8|mpd|torrent|nzb(?:\.gz)?)$/i;
let changes = Promise.resolve();
let policy = null;
let policyUntil = 0;
let policyRequest = null;
const captureKey = "download-capture-enabled";
const captureAttempts = new Map();
let captureSessionRequest = null;

function captureSession() {
    if (!captureSessionRequest) captureSessionRequest = (async () => {
        const key = "capture-session-id";
        const stored = (await chrome.storage.session.get(key))[key];
        if (typeof stored === "string") return stored;
        const id = crypto.randomUUID();
        await chrome.storage.session.set({ [key]: id });
        return id;
    })().catch(error => { captureSessionRequest = null; throw error; });
    return captureSessionRequest;
}

function key(tabId) { return "watch:" + tabId; }

chrome.webRequest.onHeadersReceived.addListener(details => {
    if (details.tabId < 0 || details.statusCode < 200 || details.statusCode >= 300) return;
    const type = details.responseHeaders?.find(item => item.name.toLowerCase() === "content-type")?.value ?? "";
    if (!mediaType.test(type) && !mediaPath.test(new URL(details.url).pathname) && !/bittorrent|x-nzb/i.test(type)) return;
    changes = changes.catch(() => {}).then(async () => {
        const name = key(details.tabId);
        const saved = (await chrome.storage.session.get(name))[name];
        if (!saved) return;
        const entries = [{ url: details.url, type }, ...saved.filter(item => item.url !== details.url)].slice(0, 35);
        await chrome.storage.session.set({ [name]: entries });
    });
}, { urls: ["http://*/*", "https://*/*"] }, ["responseHeaders"]);

chrome.tabs.onRemoved.addListener(tabId => chrome.storage.session.remove(key(tabId)));
chrome.tabs.onUpdated.addListener((tabId, change) => {
    if (!change.url) return;
    chrome.storage.session.remove(key(tabId));
});
chrome.runtime.onInstalled.addListener(() => {
    chrome.contextMenus.removeAll(() => {
        chrome.contextMenus.create({ id: "queue-media", title: "Send to MultiTunnelDL", contexts: ["link", "video", "audio"] });
    });
});
chrome.contextMenus.onClicked.addListener((info, tab) => {
    if (info.menuItemId !== "queue-media") return;
    const link = info.srcUrl || info.linkUrl;
    if (!link || !/^(?:https?:\/\/|magnet:\?)/i.test(link)) return;
    chrome.runtime.sendNativeMessage(native, { action: "queue", url: link }, reply => {
        const success = !chrome.runtime.lastError && reply?.ok;
        chrome.action.setBadgeText({ tabId: tab.id, text: success ? "✓" : "!" });
        setTimeout(() => chrome.action.setBadgeText({ tabId: tab.id, text: "" }), 4000);
    });
});

chrome.runtime.onMessage.addListener((message, sender, reply) => {
    if (message?.action !== "page-queue" || !sender.tab || typeof message.url !== "string" ||
        !["Hoster", "Torrent", "NZB", "Magnet"].includes(downloadKind(message.url))) return;
    chrome.runtime.sendNativeMessage(native, { action: "queue", url: message.url }, result => {
        const error = chrome.runtime.lastError?.message;
        reply(error ? { ok: false, error } : result);
    });
    return true;
});

function registerDownloadCapture() {
    const downloads = chrome.downloads;
    if (!downloads) return;
    if (!downloads.onCreated.hasListener(captureDownload)) downloads.onCreated.addListener(captureDownload);
    if (!downloads.onChanged.hasListener(captureUpdatedDownload)) downloads.onChanged.addListener(captureUpdatedDownload);
}
registerDownloadCapture();
chrome.permissions.onAdded.addListener(registerDownloadCapture);
chrome.storage.onChanged.addListener((fields, area) => {
    if (area === "local" && fields[captureKey]) policyUntil = 0;
});

async function currentCapturePolicy() {
    if (policyUntil > Date.now()) return policy;
    if (!policyRequest) policyRequest = chrome.runtime.sendNativeMessage(native, { action: "capture-policy" })
        .then(reply => {
            policy = reply?.ok && reply.result?.enabled ? reply.result : null;
            return policy;
        })
        .catch(() => { policy = null; return null; })
        .finally(() => { policyUntil = Date.now() + 15000; policyRequest = null; });
    return policyRequest;
}

async function captureDownload(item) {
    if (!item.finalUrl || item.incognito || captureAttempts.has(item.id)) return;
    try {
        if (!(await chrome.storage.local.get(captureKey))[captureKey]) return;
        const url = new URL(item.finalUrl);
        if (url.protocol !== "https:" || url.username || url.password || url.href.length > 16384) return;
        if (await automaticIntakePaused(item)) return;
        const rules = await currentCapturePolicy();
        if (!rules) return;
        const host = url.hostname.toLowerCase().replace(/\.$/, "");
        if (!rules.hosts.some(domain => host === domain || host.endsWith("." + domain)) ||
            rules.extensions.length && !rules.extensions.some(extension => url.pathname.toLowerCase().endsWith(extension))) return;
        const session = await captureSession();
        if (captureAttempts.has(item.id)) return;
        if (await automaticIntakePaused(item) || captureAttempts.has(item.id)) return;
        const attempt = { running: true };
        captureAttempts.set(item.id, attempt);
        try {
            const reply = await stageCapture(url.href, session + "-" + item.id);
            if (reply?.ok && (reply.result?.receipt?.status === "route-selection" || reply.result?.added > 0)) {
                await chrome.action.setBadgeText({ text: "+" });
                setTimeout(() => chrome.action.setBadgeText({ text: "" }), 4000);
            }
        } finally {
            attempt.running = false;
            while (captureAttempts.size > 256) {
                const completed = Array.from(captureAttempts).find(([, value]) => !value.running);
                if (!completed) break;
                captureAttempts.delete(completed[0]);
            }
        }
    } catch { /* Chrome owns the original download regardless of the handoff result. */ }
}

async function stageCapture(url, captureId) {
    const request = { action: "queue-auto", url, captureId };
    try { return await chrome.runtime.sendNativeMessage(native, request); }
    catch {
        await new Promise(resolve => setTimeout(resolve, 350));
        return await chrome.runtime.sendNativeMessage(native, request);
    }
}

async function captureUpdatedDownload(change) {
    if (!(change.finalUrl?.current || change.state?.current === "complete") || captureAttempts.has(change.id)) return;
    try {
        if (!(await chrome.storage.local.get(captureKey))[captureKey]) return;
        const [item] = await chrome.downloads.search({ id: change.id });
        if (item) await captureDownload(item);
    } catch { /* The download can disappear from history while the change event is being processed. */ }
}

async function automaticIntakePaused(item) {
    const keys = new Set();
    for (const source of [item.referrer, item.url, item.finalUrl]) {
        if (!source) continue;
        try {
            const url = new URL(source);
            if (["http:", "https:"].includes(url.protocol))
                keys.add("paused-site:" + url.hostname.toLowerCase().replace(/\.$/, ""));
        } catch { /* An invalid referrer supplies no site information. */ }
    }
    if (!keys.size) return false;
    const state = await chrome.storage.session.get([...keys]);
    return [...keys].some(key => state[key] === true);
}
