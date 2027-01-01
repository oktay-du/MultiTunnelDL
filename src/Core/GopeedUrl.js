(() => {
    const parseUrl = globalThis.__gopeedUrl;
    const formValue = globalThis.__gopeedFormValue;
    delete globalThis.__gopeedUrl;
    delete globalThis.__gopeedFormValue;

    const decode = value => formValue(value, false);
    const encode = value => formValue(value, true);
    const changeCallbacks = new WeakMap();
    const replacePairs = Symbol("replacePairs");

    class URLSearchParams {
        #pairs = [];

        constructor(input = "") {
            this[replacePairs](input);
        }
        [replacePairs](input) {
            this.#pairs = [];
            if (typeof input === "string") {
                for (const part of input.replace(/^\?/, "").split("&")) {
                    if (!part) continue;
                    const index = part.indexOf("=");
                    this.#pairs.push(index === -1
                        ? [decode(part), ""]
                        : [decode(part.slice(0, index)), decode(part.slice(index + 1))]);
                }
            } else if (input != null && typeof input[Symbol.iterator] === "function") {
                for (const pair of input) {
                    const items = Array.from(pair);
                    if (items.length !== 2) throw new TypeError("A search parameter needs name and value.");
                    this.#pairs.push(items.map(String));
                }
            } else if (input != null) {
                this.#pairs = Object.entries(input).map(([name, value]) => [name, String(value)]);
            }
        }

        get size() { return this.#pairs.length; }
        append(name, value) {
            this.#pairs.push([String(name), String(value)]);
            this.#notify();
        }
        get(name) {
            name = String(name);
            return this.#pairs.find(pair => pair[0] === name)?.[1] ?? null;
        }
        getAll(name) {
            name = String(name);
            return this.#pairs.filter(pair => pair[0] === name).map(pair => pair[1]);
        }
        has(name, value = undefined) {
            name = String(name);
            if (value !== undefined) value = String(value);
            return this.#pairs.some(pair => pair[0] === name && (value === undefined || pair[1] === value));
        }
        delete(name, value = undefined) {
            name = String(name);
            if (value !== undefined) value = String(value);
            this.#pairs = this.#pairs.filter(pair => pair[0] !== name || (value !== undefined && pair[1] !== value));
            this.#notify();
        }
        set(name, value) {
            name = String(name);
            value = String(value);
            const index = this.#pairs.findIndex(pair => pair[0] === name);
            if (index < 0) this.#pairs.push([name, value]);
            else {
                this.#pairs[index][1] = value;
                this.#pairs = this.#pairs.filter((pair, position) => position <= index || pair[0] !== name);
            }
            this.#notify();
        }
        sort() {
            this.#pairs.sort(([a], [b]) => a < b ? -1 : a > b ? 1 : 0);
            this.#notify();
        }
        *entries() { for (const pair of this.#pairs) yield [...pair]; }
        *keys() { for (const [key] of this.#pairs) yield key; }
        *values() { for (const [, value] of this.#pairs) yield value; }
        [Symbol.iterator]() { return this.entries(); }
        forEach(callback, receiver) {
            for (const [key, value] of this.#pairs) callback.call(receiver, value, key, this);
        }
        toString() {
            return this.#pairs.map(([name, value]) => encode(name) + "=" + encode(value)).join("&");
        }
        #notify() { changeCallbacks.get(this)?.(this.toString()); }
    }

    function urlFields(input, base = "") {
        return JSON.parse(parseUrl(String(input), String(base)));
    }

    globalThis.URLSearchParams = URLSearchParams;
    globalThis.URL = class URL {
        #fields;
        #params;

        constructor(input, base = "") {
            this.#assign(urlFields(input, base));
        }
        static canParse(input, base = "") { return urlFields(input, base) !== null; }
        get href() { return this.#fields.href; }
        set href(value) { this.#assign(urlFields(value)); }
        get origin() { return this.#fields.origin; }
        get protocol() { return this.#fields.protocol; }
        get host() { return this.#fields.host; }
        get hostname() { return this.#fields.hostname; }
        get port() { return this.#fields.port; }
        get pathname() { return this.#fields.pathname; }
        get username() { return this.#fields.username; }
        get password() { return this.#fields.password; }
        get search() { return this.#fields.search; }
        set search(value) {
            const query = String(value).replace(/^\?/, "").replaceAll("#", "%23");
            this.#assign(urlFields(this.origin + this.pathname + (query.length ? "?" + query : "") + this.hash));
        }
        get searchParams() { return this.#params; }
        get hash() { return this.#fields.hash; }
        toString() { return this.href; }
        toJSON() { return this.href; }
        #assign(fields) {
            if (fields === null) throw new TypeError("Invalid URL");
            this.#fields = fields;
            if (this.#params) {
                this.#params[replacePairs](fields.search);
                return;
            }
            this.#params = new URLSearchParams(fields.search);
            changeCallbacks.set(this.#params, query => {
                const fields = urlFields(this.origin + this.pathname + (query.length ? "?" + query : "") + this.hash);
                if (fields === null) throw new TypeError("Invalid URL parameters.");
                this.#fields = fields;
            });
        }
    };
})();
