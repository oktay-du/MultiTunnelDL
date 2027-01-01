"""Check an exact export or Windows ZIP offline. Never print matched values."""

from __future__ import annotations

import argparse
import hashlib
import io
import json
import re
import stat
import sys
import zipfile
from pathlib import Path, PurePosixPath

ROOT = Path(__file__).resolve().parents[1]
DENIED = re.compile(
    r"(?i)(?:^|/)(?:\.env(?:\..*)?|home-dns-rules\.txt|home\.txt|browser-github-sources\.txt|github-sources\.txt|state\.bin.*|ui-language\.txt|engine\.lock|cookies(?:\.txt)?|credentials?|logins?|accounts?\.json|profiles?|secrets?|backups?|\.git|\.ssh|\.aws|\.codex|appdata|userdata|history|session\.json)(?:/|$)|\.(?:pem|ovpn|wg|conf|key|pfx|p12|npv\w+|nzb|torrent|sqlite\d*|db|log|dmp|pdb|har|user|bak|part|7z|rar|tar|gz|kdbx|rdp|ppk)$"
)
INDICATORS = {
    "personal VPN endpoint": rb"(?i)(?:[a-z]{2}-[a-z]{3}\d*\.(?:prod\.)?surfshark\.com|(?:de[-_]fra|ch[-_]zur)[-. _()\d]*(?:\.conf|\.ovpn|[-_](?:de[-_]fra|ch[-_]zur)))",
    "private key": rb"-----BEGIN (?:RSA |EC |OPENSSH |DSA |ENCRYPTED )?PRIVATE KEY-----|(?im:^\s*PrivateKey\s*=\s*[A-Za-z0-9+/]{42,}=)",
    "credential": rb"(?<![a-zA-Z])(?:gh[pousr]_|github_pat_|sk-proj-|hf_)[A-Za-z0-9_-]{24,}|AKIA[A-Z0-9]{16}|eyJhbGciOi[A-Za-z0-9._-]{50,}",
    "user directory": rb'(?i)[a-z]:[\\/]+Users[\\/]+(?!Public\b|Default\b|All Users\b)[^\s\\/"<>]{2,}[\\/]|/home/(?:agent|laptop)/|/workspace/(?:scratch|MultiTunnelDL|\.mtdl-build)/',
    "provider credential": rb'(?i)(?:(?<![.\w])(?:api[_-]?key|passkey|api[_-]?token|access_token|privatekey|client_secret|refresh_token|password|auth_token)["\x27\s]{0,4}[:=]\s*["\x27][a-z0-9._+/-]{8,}["\x27]|[?&](?:apikey|api_key|key|passkey|token|auth|password)=[a-z0-9_+-]{8,})|(?:https?|nntps?|ftp)://[^\s:/@"\x27]+:[^/@"\x27\s]{5,}@|/announce[/?][a-f0-9]{24,}|/[a-f0-9]{28,}/announce',
}
RULES = {k: re.compile(p) for k, p in INDICATORS.items()}
APPROVED = ROOT / "tools" / "reviewed-fixtures.json"
PUBLIC = ROOT / "Update-BundledProfiles.ps1"


def feed_sources():
    return dict(
        re.findall(
            r"^    '([^']+)' = '(https://raw\.githubusercontent\.com/[^']+)'",
            PUBLIC.read_text(encoding="utf-8"),
            re.MULTILINE,
        )
    )


def bootstrap(blob):
    feeds = feed_sources()
    entries = json.loads(blob.decode("utf-8-sig"))
    if not feeds or not isinstance(entries, list) or not 0 < len(entries) <= len(feeds):
        return False
    names = set()
    for item in entries:
        if not isinstance(item, dict) or set(item) != {
            "Name",
            "Landing",
            "Nodes",
            "Audience",
        }:
            return False
        name = item["Name"]
        if (
            name in names
            or name not in feeds
            or item["Landing"] != feeds[name]
            or item["Audience"] not in (None, "ir", "ru", "cn")
        ):
            return False
        names.add(name)
        if not isinstance(item["Nodes"], list) or not 1 <= len(item["Nodes"]) <= 16:
            return False
        for node in item["Nodes"]:
            if not isinstance(node, str) or not re.fullmatch(
                r"(?:vless|vmess|ss|trojan|hy2|hysteria2|tuic|anytls|https?|socks4a?|socks5)://\S{1,3000}",
                node,
                re.IGNORECASE,
            ):
                return False
            if re.search(r"(?i)surfshark|wireguard|openvpn|\.(?:ovpn|conf)\b", node):
                return False
    return True


class Guard:
    def __init__(self):
        self.issues = []
        self.count = 0
        self.total = 0
        self.reviewed = json.loads(APPROVED.read_text()) if APPROVED.exists() else {}

    def reject(self, name, why):
        self.issues.append((name, why))

    def inspect(self, name, blob, depth=0, package=False):
        self.count += 1
        n = name.replace("\\", "/")
        if re.fullmatch(
            r"(?i)(?:nvngx_.*|sl\..*|MFGUnlocker|amd_fidelityfx.*)\.dll",
            PurePosixPath(n).name,
        ):
            self.reject(n, "optional GPU binary requires distribution review")
            return
        if (
            ".mono" in n.casefold().split("/")
            or DENIED.search(n)
            or ".." in n.split("/")
            or n.startswith("/")
            or ":" in n
        ):
            self.reject(n, "private or invalid path")
            return
        if n.lower().endswith("tunnel-bootstrap.json") and (
            not package
            or n.lower()
            not in (
                "windows/tunnel-bootstrap.json",
                "multitunneldl/dist/windows/tunnel-bootstrap.json",
            )
            or not bootstrap(blob)
        ):
            self.reject(n, "unverified profile data")
        if n.lower().endswith(".zip") or blob.startswith(b"PK\x03\x04"):
            if depth >= 4:
                raise ValueError("archive depth")
            with zipfile.ZipFile(io.BytesIO(blob)) as z:
                names = set()
                for f in z.infolist():
                    if f.filename.lower() in names or stat.S_ISLNK(
                        f.external_attr >> 16
                    ):
                        raise ValueError("duplicate or link")
                    names.add(f.filename.lower())
                    self.total += f.file_size
                    if self.total > 2**31 or f.file_size > 300 * 1024**2:
                        raise ValueError("inspection limit")
                    if not f.is_dir():
                        self.inspect(
                            f.filename, z.read(f), depth + 1, package and depth == 0
                        )
            return
        if not blob:
            return
        for text in [blob] + (
            [
                b"\n".join(
                    x.replace(b"\x00", b"")
                    for x in re.findall(rb"(?:[ -~]\x00){5,}", blob)
                )
            ]
            if b"\x00" in blob
            else []
        ):
            for why, rule in RULES.items():
                for match in rule.finditer(text):
                    # An exception covers one exact reviewed synthetic value at one path only.
                    fingerprint = hashlib.sha256(match.group()).hexdigest()
                    if fingerprint not in self.reviewed.get(n, []):
                        self.reject(n, why)
                        break

    def source(self, root):
        for path in sorted(root.rglob("*")):
            rel = path.relative_to(root)
            if rel.parts[0] == ".git":
                continue
            if path.is_symlink():
                self.reject(str(rel), "link")
            elif path.is_file():
                self.inspect(rel.as_posix(), path.read_bytes())


def main():
    parser = argparse.ArgumentParser()
    group = parser.add_mutually_exclusive_group(required=True)
    group.add_argument("--archive", type=Path)
    group.add_argument("--source", type=Path)
    opts = parser.parse_args()
    g = Guard()
    if opts.source:
        if not opts.source.is_dir():
            raise ValueError("missing source")
        g.source(opts.source)
    else:
        g.inspect(opts.archive.name, opts.archive.read_bytes(), package=True)
    if not g.count:
        raise ValueError("empty input")
    print(f"Inspected {g.count} files and archive entries. Findings: {len(g.issues)}")
    for name, why in g.issues[:35]:
        print(why, hashlib.sha256(name.encode()).hexdigest()[:12])
    return int(bool(g.issues))


if __name__ == "__main__":
    try:
        sys.exit(main())
    except Exception as error:
        print(
            "Release blocked. Could not inspect input.",
            type(error).__name__,
            file=sys.stderr,
        )
        raise SystemExit(2) from error
