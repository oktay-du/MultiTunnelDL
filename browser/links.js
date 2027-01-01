function downloadKind(value, type = "") {
    if (/^magnet:\?[^\s]*\bxt=urn(?::|%3a)btih(?::|%3a)(?:[a-f0-9]{40}|[a-z2-7]{32})(?:&|$)/i.test(value)) return "Magnet";
    let url;
    try { url = new URL(value); } catch { return ""; }
    if (!/^https?:$/.test(url.protocol) || url.username || url.password) return "";
    const path = url.pathname;
    const host = url.hostname.replace(/^www\./, "");
    if (/\.torrent$/i.test(path) || /bittorrent/i.test(type)) return "Torrent";
    if (/\.nzb(?:\.gz)?$/i.test(path) || /x-nzb/i.test(type)) return "NZB";
    if (/\.m3u8$/i.test(path) || /mpegurl/i.test(type)) return "HLS";
    if (/\.mpd$/i.test(path) || /dash\+xml/i.test(type)) return "DASH";
    if (/\.(mp4|m4v|webm|mov|mkv|mp3|m4a|flac|ogg|opus|wav)$/i.test(path) || /^(video|audio)\//i.test(type)) return "Media";
    if (/\.(zip|7z|rar|gz|iso|pdf)$/i.test(path)) return "File";
    if ((["youtube.com", "m.youtube.com"].includes(host) && (path === "/watch" && url.searchParams.has("v") || path.startsWith("/shorts/"))) ||
        (host === "youtu.be" && path.length > 1)) return "YouTube";
    if ((["k2s.cc", "keep2share.cc", "k2share.cc", "keep2s.cc", "fboom.me", "fileboom.me", "tezfiles.com", "rapidgator.net", "mediafire.com"].includes(host) &&
        /^\/file\/.+/i.test(path)) || (host === "1fichier.com" && url.search.length > 1)) return "Hoster";
    return "";
}
