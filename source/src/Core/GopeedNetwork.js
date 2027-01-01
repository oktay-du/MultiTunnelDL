(() => {
    const request = globalThis.__gopeedRead;
    const fromBase64 = globalThis.__gopeedBase64;
    delete globalThis.__gopeedRead;
    delete globalThis.__gopeedBase64;

    class Headers {
        constructor(input = {}) {
            this.values = Object.create(null);
            const items = input instanceof Headers ? Object.entries(input.values)
                : Array.isArray(input) ? input : Object.entries(input);
            for (const [name, value] of items) this.append(name, value);
        }
        set(name, value) { this.values[String(name).toLowerCase()] = String(value); }
        get(name) { return this.values[String(name).toLowerCase()] ?? null; }
        append(name, value) {
            const previous = this.get(name);
            this.set(name, previous === null ? value : previous + ", " + value);
        }
    }

    function read(url, method, headers) {
        const reply = JSON.parse(request(String(url), String(method), JSON.stringify(headers.values)));
        if (reply.Error) throw new Error(reply.Error);
        return reply;
    }

    const blockLength = 16384;
    const decodeBlock = value => new Uint8Array(JSON.parse(fromBase64(value)));

    function buffer(encoded) {
        const padding = encoded.endsWith("==") ? 2 : encoded.endsWith("=") ? 1 : 0;
        const output = new Uint8Array(encoded.length * 3 / 4 - padding);
        let written = 0;
        for (let offset = 0; offset < encoded.length; offset += blockLength) {
            const bytes = decodeBlock(encoded.slice(offset, offset + blockLength));
            output.set(bytes, written);
            written += bytes.length;
        }
        return output.buffer;
    }

    globalThis.Headers = Headers;
    globalThis.fetch = async (url, options = {}) => {
        if (options.body != null || options.credentials === "include")
            throw new Error("The preview does not accept request bodies or access data.");
        const method = String(options.method ?? "GET").toUpperCase();
        const reply = read(url, method, new Headers(options.headers ?? {}));
        let used = false;
        const hasBody = method !== "HEAD" && ![204, 205, 304].includes(reply.Status);
        function consume() {
            if (used || body?.locked) throw new TypeError("The plugin response has already been read.");
            if (hasBody) used = true;
        }
        let offset = 0;
        const body = hasBody ? new ReadableStream({
            pull(controller) {
                if (used && offset === 0) { controller.error(new TypeError("The plugin response has already been read.")); return; }
                used = true;
                if (offset >= reply.Binary.length) { controller.close(); return; }
                controller.enqueue(decodeBlock(reply.Binary.slice(offset, offset + blockLength)));
                offset += blockLength;
            },
            cancel() { used = true; }
        }) : null;
        return Object.freeze({
            status: reply.Status,
            ok: reply.Status >= 200 && reply.Status < 300,
            url: reply.Url,
            headers: new Headers(reply.Headers ?? {}),
            body,
            get bodyUsed() { return used; },
            text: async () => { consume(); return reply.Body; },
            json: async () => { consume(); return JSON.parse(reply.Body); },
            arrayBuffer: async () => { consume(); return buffer(hasBody ? reply.Binary : ""); }
        });
    };

    globalThis.XMLHttpRequest = class XMLHttpRequest {
        constructor() {
            this.readyState = 0;
            this.status = 0;
            this.response = null;
            this.responseText = "";
            this.responseURL = "";
            this.responseType = "";
            this.withCredentials = false;
            this._listeners = new Map();
            this._headers = new Headers();
            this._responseHeaders = new Headers();
            this._generation = 0;
        }
        addEventListener(type, callback) {
            const callbacks = this._listeners.get(type) ?? new Set();
            callbacks.add(callback);
            this._listeners.set(type, callbacks);
        }
        removeEventListener(type, callback) { this._listeners.get(type)?.delete(callback); }
        _emit(type) {
            const event = { type, target: this, currentTarget: this };
            if (typeof this["on" + type] === "function") this["on" + type](event);
            for (const callback of this._listeners.get(type) ?? []) callback.call(this, event);
        }
        _state(next) {
            this.readyState = next;
            this._emit("readystatechange");
        }
        open(method, url, asynchronous = true, username, password) {
            if (username != null || password != null) throw new Error("XHR access data is not supported.");
            this._method = method;
            this._url = url;
            this._async = asynchronous;
            this._sent = false;
            this._generation++;
            this._headers = new Headers();
            this._responseHeaders = new Headers();
            this.status = 0;
            this.response = null;
            this.responseText = this.responseURL = "";
            this._state(1);
        }
        setRequestHeader(name, value) {
            if (this.readyState !== 1 || this._sent) throw new Error("XHR is not open for headers.");
            this._headers.append(name, value);
        }
        getResponseHeader(name) { return this._responseHeaders.get(name); }
        getAllResponseHeaders() {
            return Object.entries(this._responseHeaders.values).map(([key, value]) => key + ": " + value + "\r\n").join("");
        }
        send(body = null) {
            if (this.readyState !== 1 || this._sent) throw new Error("XHR has not been opened.");
            if (body != null || this.withCredentials || !["", "text", "json", "arraybuffer"].includes(this.responseType))
                throw new Error("XHR Preview supports text, JSON and byte buffer without request body or credentials.");
            this._sent = true;
            const generation = this._generation;
            const current = () => this._sent && this._generation === generation;
            const execute = () => {
                if (!current()) return;
                let reply;
                try { reply = read(this._url, this._method, this._headers); }
                catch (error) {
                    this._state(4);
                    this._emit("error");
                    this._emit("loadend");
                    if (!this._async) throw error;
                    return;
                }
                this.status = reply.Status;
                this.responseURL = reply.Url;
                this._responseHeaders = new Headers(reply.Headers ?? {});
                this._state(2);
                if (!current()) return;
                this._state(3);
                if (!current()) return;
                if (this.responseType === "json") {
                    try { this.response = JSON.parse(reply.Body); }
                    catch { this.response = null; }
                } else if (this.responseType === "arraybuffer") this.response = buffer(reply.Binary);
                else this.response = this.responseText = reply.Body;
                this._state(4);
                this._emit("load");
                this._emit("loadend");
            };
            if (this._async) Promise.resolve().then(execute);
            else execute();
        }
        abort() {
            if (!this._sent || this.readyState === 4) return;
            this._sent = false;
            this._generation++;
            this._state(0);
            this._emit("abort");
            this._emit("loadend");
        }
    };
})();
