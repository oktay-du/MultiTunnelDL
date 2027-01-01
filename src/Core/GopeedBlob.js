const pluginBlobRuntime = (() => {
    const encode = globalThis.__gopeedUtf8;
    const decode = globalThis.__gopeedText;
    const register = globalThis.__gopeedBlob;
    const delay = globalThis.__gopeedDelay;
    delete globalThis.__gopeedUtf8;
    delete globalThis.__gopeedText;
    delete globalThis.__gopeedBlob;
    delete globalThis.__gopeedDelay;
    const maximum = 65536;
    const bytes = new WeakMap();
    const json = value => JSON.stringify(Array.from(value));

    function view(value) {
        if (ArrayBuffer.isView(value)) return new Uint8Array(value.buffer, value.byteOffset, value.byteLength);
        if (value instanceof ArrayBuffer) return new Uint8Array(value);
        throw new TypeError("Bytes are expected as ArrayBuffer or Typed Array.");
    }

    class TextEncoder {
        get encoding() { return "utf-8"; }
        encode(value = "") { return new Uint8Array(JSON.parse(encode(String(value)))); }
    }

    class TextDecoder {
        #tail = new Uint8Array();
        #beginning = true;
        #fatal;
        #ignoreBOM;
        constructor(label = "utf-8", options = {}) {
            if (!["utf-8", "utf8", "unicode-1-1-utf-8"].includes(String(label).trim().toLowerCase()))
                throw new RangeError("For plugin text, UTF-8 is supported.");
            this.#fatal = !!options.fatal;
            this.#ignoreBOM = !!options.ignoreBOM;
        }
        get encoding() { return "utf-8"; }
        get fatal() { return this.#fatal; }
        get ignoreBOM() { return this.#ignoreBOM; }
        decode(input = new Uint8Array(), options = {}) {
            const next = view(input);
            if (next.length + this.#tail.length > maximum) throw new RangeError("Plugin text is too big.");
            const inputBytes = new Uint8Array(this.#tail.length + next.length);
            inputBytes.set(this.#tail);
            inputBytes.set(next, this.#tail.length);
            let end = inputBytes.length;
            if (options.stream && end) {
                let start = end - 1;
                while (start > Math.max(0, end - 4) && (inputBytes[start] & 0xc0) === 0x80) start--;
                const lead = inputBytes[start];
                const width = lead >= 0xc2 && lead <= 0xdf ? 2 : lead >= 0xe0 && lead <= 0xef ? 3
                    : lead >= 0xf0 && lead <= 0xf4 ? 4 : 1;
                if (end - start < width) end = start;
            }
            this.#tail = inputBytes.slice(end);
            let result = decode(json(inputBytes.subarray(0, end)), this.#fatal);
            if (result && this.#beginning) {
                this.#beginning = false;
                if (!this.#ignoreBOM && result.charCodeAt(0) === 0xfeff) result = result.slice(1);
            }
            if (!options.stream) this.#beginning = true;
            return result;
        }
    }

    class ReadableStream {
        #source;
        #controller;
        #chunks = [];
        #size = 0;
        #started = false;
        #closed = false;
        #failure;
        #failed = false;
        #wake = null;
        #locked = false;
        constructor(source = {}) {
            this.#source = source;
            this.#controller = Object.freeze({
                enqueue: data => {
                    if (this.#closed) throw new TypeError("The plugin stream is closed.");
                    const chunk = view(data);
                    if (this.#size + chunk.length > maximum || this.#chunks.length >= 256)
                        throw new RangeError("The plugin stream buffer is full.");
                    if (chunk.length) { this.#chunks.push(chunk.slice()); this.#size += chunk.length; }
                    this.#signal();
                },
                close: () => { this.#closed = true; this.#signal(); },
                error: reason => this.#fail(reason)
            });
            Promise.resolve(source.start?.(this.#controller)).then(() => {
                this.#started = true;
                this.#signal();
            }, reason => this.#fail(reason));
        }
        #signal() { this.#wake?.(); this.#wake = null; }
        #fail(reason) {
            this.#failed = true;
            this.#failure = reason;
            this.#closed = true;
            this.#chunks = [];
            this.#size = 0;
            this.#signal();
        }
        async #read() {
            for (;;) {
                if (this.#failed) throw this.#failure;
                if (this.#chunks.length) {
                    const value = this.#chunks.shift();
                    this.#size -= value.length;
                    return { value, done: false };
                }
                if (this.#closed) return { value: undefined, done: true };
                if (this.#started && typeof this.#source.pull === "function") {
                    try { await this.#source.pull(this.#controller); }
                    catch (error) { this.#fail(error); }
                    if (this.#chunks.length || this.#closed) continue;
                }
                await new Promise(resolve => { this.#wake = resolve; });
            }
        }
        get locked() { return this.#locked; }
        getReader() {
            if (this.#locked) throw new TypeError("The plugin stream is already being read.");
            this.#locked = true;
            let active = true, reading = false;
            return Object.freeze({
                read: async () => {
                    if (!active || reading) throw new TypeError("The plugin stream allows a reading process at the moment.");
                    reading = true;
                    try { return await this.#read(); }
                    finally { reading = false; }
                },
                releaseLock: () => {
                    if (reading) throw new TypeError("A reading process is still active.");
                    if (active) this.#locked = active = false;
                },
                cancel: async reason => {
                    if (!active) throw new TypeError("The plugin stream is no longer read.");
                    this.#closed = true;
                    this.#chunks = [];
                    this.#size = 0;
                    this.#signal();
                    await this.#source.cancel?.(reason);
                }
            });
        }
    }

    class Blob {
        constructor(parts = [], options = {}) {
            const chunks = [];
            let size = 0;
            for (const part of parts) {
                const chunk = bytes.get(part) ?? (ArrayBuffer.isView(part)
                    ? new Uint8Array(part.buffer, part.byteOffset, part.byteLength)
                    : part instanceof ArrayBuffer ? new Uint8Array(part) : new Uint8Array(JSON.parse(encode(String(part)))));
                size += chunk.length;
                if (size > maximum || chunks.length >= 256) throw new RangeError("Locally generated plugin file is too large.");
                chunks.push(chunk);
            }
            const content = new Uint8Array(size);
            let offset = 0;
            for (const chunk of chunks) {
                content.set(chunk, offset);
                offset += chunk.length;
            }
            bytes.set(this, content);
            const type = String(options.type ?? "");
            Object.defineProperty(this, "type", { value: /^[ -~]{0,200}$/.test(type) ? type.toLowerCase() : "" });
        }
        get size() { return bytes.get(this).length; }
        async arrayBuffer() { return bytes.get(this).slice().buffer; }
        async text() { return new TextDecoder().decode(bytes.get(this)); }
        slice(start, end, type = "") { return new Blob([bytes.get(this).slice(start, end)], { type }); }
        stream() {
            const content = bytes.get(this);
            let offset = 0;
            return new ReadableStream({ pull(controller) {
                if (offset >= content.length) { controller.close(); return; }
                const end = Math.min(offset + 16384, content.length);
                controller.enqueue(content.subarray(offset, end));
                offset = end;
            } });
        }
    }

    const timers = new Set();
    let timerId = 0;
    function setTimeout(callback, duration = 0, ...args) {
        if (typeof callback !== "function") throw new TypeError("Plugin timers need a function.");
        if (timers.size >= 16 || timerId >= 128) throw new RangeError("Too many plugin timers.");
        const milliseconds = Number(duration);
        if (!Number.isFinite(milliseconds) || milliseconds > 1000)
            throw new RangeError("Plugin timers can wait a maximum of one second.");
        const id = ++timerId;
        timers.add(id);
        delay(Math.max(0, Math.trunc(milliseconds))).then(() => {
            if (timers.delete(id)) callback(...args);
        }, () => timers.delete(id));
        return id;
    }
    const clearTimeout = id => { timers.delete(Number(id)); };
    Object.assign(globalThis, { Blob, ReadableStream, TextEncoder, TextDecoder, setTimeout, clearTimeout });
    return Object.freeze({
        async createObjectURL(source, options = {}) {
            if (bytes.has(source)) return register(json(bytes.get(source)));
            if (options.size !== undefined && (!Number.isSafeInteger(options.size) || options.size < 0 || options.size > maximum))
                throw new RangeError("Locally generated plugin files must be at most 64 KiB in size.");
            if (typeof source === "function") source = await source({ offset: 0, end: -1 });
            if (!(source instanceof ReadableStream)) throw new TypeError("Locally generated files require a blob or byte stream.");
            let size = 0;
            const chunks = [];
            const reader = source.getReader();
            try {
                for (;;) {
                    const { value, done } = await reader.read();
                    if (done) break;
                    size += value.length;
                    if (size > maximum || chunks.length >= 256) throw new RangeError("Locally generated plugin file is too large.");
                    chunks.push(value);
                }
            } catch (error) {
                try { await reader.cancel(error); } catch { }
                throw error;
            } finally { reader.releaseLock(); }
            if (options.size !== undefined && options.size !== size)
                throw new RangeError("The plugin file size does not match the data stream.");
            return register(json(bytes.get(new Blob(chunks))));
        }
    });
})();
