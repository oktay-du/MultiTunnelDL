(() => {
    if (globalThis.multiTunnelDLPage) return;
    globalThis.multiTunnelDLPage = true;
    const buttons = new WeakMap();
    let scheduled;
    function decorate() {
        for (const anchor of document.querySelectorAll("a[href]")) {
            const previous = buttons.get(anchor);
            const kind = downloadKind(anchor.href);
            if (!previous && !["Magnet", "Torrent", "NZB", "Hoster"].includes(kind)) continue;
            if (previous?.url === anchor.href && previous.button.isConnected) continue;
            previous?.button.remove();
            if (!["Magnet", "Torrent", "NZB", "Hoster"].includes(kind)) continue;
            const url = anchor.href;
            const button = document.createElement("button");
            button.type = "button";
            button.textContent = "↓";
            button.title = `Send ${kind} to MultiTunnelDL`;
            button.setAttribute("aria-label", button.title);
            button.style.cssText = "margin-inline:4px;padding:1px 5px;border:1px solid #7897ae;border-radius:5px;background:#142538;color:#d5edff;cursor:pointer;font:600 14px system-ui";
            button.addEventListener("click", async event => {
                if (!event.isTrusted) return;
                event.preventDefault();
                event.stopPropagation();
                button.disabled = true;
                try {
                    const reply = await chrome.runtime.sendMessage({ action: "page-queue", url });
                    button.textContent = reply?.ok ? "✓" : "!";
                    if (!reply?.ok) button.title = reply?.error || "MultiTunnelDL could not take the link.";
                } catch { button.textContent = "!"; }
                finally { button.disabled = false; }
            });
            anchor.after(button);
            buttons.set(anchor, { url, button });
        }
    }
    new MutationObserver(() => {
        clearTimeout(scheduled);
        scheduled = setTimeout(decorate, 220);
    }).observe(document, { subtree: true, childList: true, attributes: true, attributeFilter: ["href"] });
    decorate();
})();
