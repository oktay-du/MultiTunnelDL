"""AV-UPDATE-1, optional public release channel. Nothing calls GitHub without a local binding."""

import io
import re
import ssl
import urllib.parse
import urllib.request
import zipfile

import adapter as a
from cryptography.exceptions import InvalidSignature
from cryptography.hazmat.primitives.asymmetric.ed25519 import Ed25519PublicKey

ASSET = "mtdl-windows-x64.zip"
META = "mtdl-release.json"
LIMIT = 96 * 1024**2
hex64 = re.compile("[0-9a-f]{64}")


def version(v):
    a.require(
        type(v) == str
        and re.fullmatch(r"(?:0|[1-9][0-9]{0,7})(?:\.(?:0|[1-9][0-9]{0,7})){2}", v),
        "invalid_version",
    )
    return tuple(map(int, v.split(".")))


def binding(repo, key):
    a.require(
        re.fullmatch(
            "[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9][A-Za-z0-9._-]{0,99}", repo
        )
        and ".." not in repo
        and hex64.fullmatch(key)
        and key != "0" * 64,
        "invalid_binding",
    )
    return {"repository": repo, "key": key}


def metadata(raw, repo):
    with zipfile.ZipFile(io.BytesIO(raw)) as z:
        doc = z.read("app-update.json")
        m = a.parse(doc)
        return {
            "repository": repo,
            "app_id": "mtdl",
            "platform": "windows-x64",
            "no_start": True,
            "tag": "v" + m["version"],
            "version": m["version"],
            "build": m["build"],
            "revision": m["revision"],
            "asset": ASSET,
            "size": len(raw),
            "sha256": a.digest(raw),
            "files_sha256": a.digest(z.read("files.sha256")),
            "manifest_sha256": a.digest(doc),
        }


def authenticate(envelope, repo, key, floor=None):
    a.require(set(envelope) == {"signed", "signature"}, "release_format")
    m = envelope["signed"]
    try:
        Ed25519PublicKey.from_public_bytes(bytes.fromhex(key)).verify(
            bytes.fromhex(envelope["signature"]), a.encode(m)
        )
    except (ValueError, InvalidSignature, TypeError):
        raise a.Conflict("bad_signature") from None
    a.require(
        set(m)
        == {
            "repository",
            "app_id",
            "platform",
            "no_start",
            "tag",
            "version",
            "build",
            "revision",
            "asset",
            "size",
            "sha256",
            "files_sha256",
            "manifest_sha256",
        }
        and m["repository"] == repo
        and m["asset"] == ASSET
        and m["app_id"] == "mtdl"
        and m["platform"] == "windows-x64"
        and m["no_start"] is True
        and m["tag"] == "v" + m["version"]
        and type(m["size"]) is int
        and 0 < m["size"] <= LIMIT
        and re.fullmatch("[a-zA-Z0-9._-]{1,96}", m["build"])
        and all(
            hex64.fullmatch(m[k])
            for k in ("sha256", "files_sha256", "manifest_sha256", "revision")
        ),
        "wrong_release",
    )
    current = version(m["version"])
    if floor:
        minimum = version(floor["version"])
        a.require(current >= minimum, "downgrade")
        a.require(
            current != minimum or m["sha256"] == floor["sha256"], "version_collision"
        )
    return m


def validate(blob, m):
    a.require(len(blob) == m["size"] and a.digest(blob) == m["sha256"], "download_hash")
    a.package(blob, m["sha256"], m)
    a.require(metadata(blob, m["repository"]) == m, "metadata_hash")
    return blob, m


def safe_url(url):
    parsed = urllib.parse.urlsplit(url)
    a.require(
        parsed.scheme == "https"
        and parsed.netloc
        in {
            "api.github.com",
            "github.com",
            "release-assets.githubusercontent.com",
            "objects.githubusercontent.com",
        }
        and not parsed.fragment,
        "unexpected_url",
    )
    return url


class Redirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        a.require(
            urllib.parse.urlsplit(newurl).netloc
            in {
                "release-assets.githubusercontent.com",
                "objects.githubusercontent.com",
            },
            "unexpected_url",
        )
        return super().redirect_request(req, fp, code, msg, headers, safe_url(newurl))


def fetch(url, limit):
    opener = urllib.request.build_opener(
        urllib.request.ProxyHandler({}),
        Redirect(),
        urllib.request.HTTPSHandler(context=ssl.create_default_context()),
    )
    req = urllib.request.Request(
        safe_url(url), headers={"User-Agent": "MultiTunnelDL-Updater/1.0"}
    )
    try:
        with opener.open(req, timeout=30) as r:
            a.require(
                r.status == 200 and not r.getheader("Content-Encoding"),
                "release_unavailable",
            )
            data = r.read(limit + 1)
            a.require(len(data) <= limit, "oversized_download")
            return data
    except OSError:
        raise a.Conflict("release_unavailable") from None


def latest(config, floor, read=fetch, save=None):
    repo, key = config["repository"], config["key"]
    binding(repo, key)
    r = a.parse(
        read("https://api.github.com/repos/" + repo + "/releases/latest", 1048576)
    )
    a.require(
        r.get("draft") is False and r.get("prerelease") is False, "no_stable_release"
    )
    tag = r["tag_name"]
    a.require(tag.startswith("v"), "invalid_version")
    version(tag[1:])

    def asset(name, limit):
        matches = [x for x in r["assets"] if x.get("name") == name]
        url = "https://github.com/" + repo + "/releases/download/" + tag + "/" + name
        a.require(
            len(matches) == 1
            and matches[0]["browser_download_url"] == url
            and 0 < matches[0]["size"] <= limit,
            "unexpected_asset",
        )
        buf = read(url, limit)
        a.require(len(buf) == matches[0]["size"], "short_download")
        return buf

    envelope = a.parse(asset(META, 16384))
    m = authenticate(envelope, repo, key, floor)
    if save:
        save(envelope)
    a.require(m["tag"] == tag, "tag_mismatch")
    return validate(asset(ASSET, m["size"]), m)
