"use strict";
const fs = require("node:fs");
const vm = require("node:vm");
const assert = require("node:assert/strict");
const path = require("node:path");
const browser = process.argv[2] || path.join(__dirname, "../browser");
const source = name => fs.readFileSync(path.join(browser, name), "utf8");
const manifest = JSON.parse(source("manifest.json"));
assert.equal(manifest.optional_permissions.includes("downloads"), true);
const html = source("popup.html");
const scripts = Array.from(html.matchAll(/<script src="([^"]+)"/g), m => m[1]);
for (const file of [...scripts, "page.js", "background.js"]) new vm.Script(source(file), { filename: file });
const noop = () => {};
const event = { addListener: noop, hasListener: () => false };
const state = {};
const session = {
    async get(keys) {
        return Object.fromEntries([].concat(keys).map(k => [k, state[k]]));
    },
    async set(patch) { Object.assign(state, patch); },
    async remove(key) { delete state[key]; }
};
let sent = [];
const chrome = {
    storage: { session, onChanged: event, local: { get: async k => ({ [k]: true }) } },
    tabs: { query: async () => [{ url: "https://site.example/page" }], onRemoved: event, onUpdated: event },
    webRequest: { onHeadersReceived: event }, permissions: { onAdded: event },
    contextMenus: { onClicked: event }, action: { setBadgeText: noop },
    runtime: { onInstalled: event, onMessage: event, sendNativeMessage: async (name, req) => {
        if (req.action === "downloads") return { ok: true, result: { desktop: true, version: "test", downloads: [
            { id: "1", name: "a.bin", bytes: 4, total: 4, status: "Finished", kind: "http" },
            { id: "2", name: "b.bin", bytes: 2, total: 4, status: "Downloading", kind: "torrent" },
            { id: "3", name: "c.bin", bytes: 0, status: "Error", kind: "ftp" }
        ] } };
        if (req.action === "capture-policy") return { ok: true, result: { enabled: true, hosts: ["files.example"], extensions: [] } };
        assert.equal(req.action, "queue-auto");
        sent.push(req); return { ok: true, result: { staged: true } };
    } }
};
function element() {
    return { dataset: {}, children: [], value: "", addEventListener(k, fn) { this[k] = fn; },
        append(...children) { this.children.push(...children); }, replaceChildren() { this.children = []; },
        setAttribute(k, v) { this[k] = v; } };
}
const picker = source("popup.js").split("function pageUrls(")[1].split("async function refresh()")[0];
const pages = { document: { images: [
    { currentSrc:"https://img.example/wide.jpg", naturalWidth:800, naturalHeight:450 },
    { src:"https://img.example/pixel.png", naturalWidth:1, naturalHeight:1 }
] } };
vm.runInNewContext("function pageUrls(" + picker, pages);
assert.equal(pages.pageUrls(true).length, 1);
assert.equal(pages.pageUrls(true)[0].url, "https://img.example/wide.jpg");
const parts = Object.fromEntries(Array.from(html.matchAll(/\bid="([^"]+)"/g), m => [m[1], element()]));
parts["task-filter"].value = "all";
const document = { getElementById: id => parts[id], querySelectorAll: () => [], createElement: element };
const bg = { chrome, URL, importScripts: noop, crypto: require("node:crypto").webcrypto, setTimeout: noop };
vm.runInNewContext(source("background.js"), bg);
vm.runInNewContext(source("overview.js"), { document, chrome, URL });
(async () => {
    await new Promise(setImmediate);
    assert.equal(parts.tasks.children.length, 3);
    parts["task-filter"].value = "running";
    parts["task-filter"].onchange();
    assert.equal(parts.tasks.children.length, 1);
    parts["task-filter"].value = "all";
    parts["find-task"].value = "ftp";
    parts["find-task"].oninput();
    assert.equal(parts.tasks.children.length, 1);
    parts["find-task"].value = "";
    parts["hide-finished"].onclick();
    assert.equal(parts.tasks.children.length, 2);
    const item = { id: 1, referrer: "https://site.example/page", finalUrl: "https://files.example/demo.bin" };
    await parts["site-pause"].onclick();
    await bg.captureDownload(item);
    assert.equal(sent.length, 0);
    await parts["site-pause"].onclick();
    await bg.captureDownload(item);
    await bg.captureDownload(item);
    assert.equal(sent.length, 1);
    await bg.captureDownload({ ...item, id: 2, incognito: true });
    assert.equal(sent.length, 1);
    console.log("PASS extension scripts, image selection, task status, search, hiding, site pause with CDN, resume, deduplication and private window");
})().catch(error => { console.error(error); process.exitCode = 1; });
