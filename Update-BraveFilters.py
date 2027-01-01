"""Add Brave's filter sources to an existing MultiTunnelDL filter archive."""

import argparse
import concurrent.futures
import hashlib
import json
import os
import re
import tempfile
from pathlib import Path
from urllib.request import Request, urlopen
from zipfile import ZIP_DEFLATED, ZipFile

CATALOG = "https://raw.githubusercontent.com/brave/adblock-resources/master/filter_lists/list_catalog.json"
SIMPLE_BLOCK = re.compile(
    rb"\|\|((?:[a-z0-9](?:[a-z0-9-]*[a-z0-9])?\.)+[a-z0-9-]+)\^", re.IGNORECASE
)
LIMIT = 48 * 1024 * 1024


def download(url):
    if not url.startswith("https://"):
        raise ValueError(f"HTTPS required: {url}")
    with urlopen(
        Request(url, headers={"User-Agent": "MultiTunnelDL filter updater"}), timeout=28
    ) as response:
        data = response.read(LIMIT + 1)
    if (
        not data.strip()
        or len(data) > LIMIT
        or data.lstrip().startswith((b"<!DOCTYPE", b"<!doctype", b"<html"))
    ):
        raise ValueError(f"Unexpected filter response: {url}")
    data.decode("utf-8-sig")
    return data


def source_entry(url):
    return f"brave/sources/{hashlib.sha256(url.encode()).hexdigest()}.txt"


def write_package(package, dns_catalog):
    catalog = json.loads(download(CATALOG))
    urls = {source["url"] for group in catalog for source in group["sources"]}
    with tempfile.NamedTemporaryFile(
        dir=package.parent, suffix=".zip", delete=False
    ) as stage:
        staged = Path(stage.name)
    try:
        with (
            ZipFile(package) as previous,
            ZipFile(staged, "w", compression=ZIP_DEFLATED) as output,
        ):
            manifest = json.loads(previous.read("manifest.json").decode("utf-8-sig"))
            manifest = [
                row for row in manifest if not row["Id"].startswith("brave-dns-")
            ]
            for entry in previous.namelist():
                if entry != "manifest.json" and not entry.startswith(
                    ("brave/", "brave-dns-")
                ):
                    output.writestr(entry, previous.read(entry))

            domains = {}
            metadata = {}
            missing = {}
            previous_files = set(previous.namelist())
            with concurrent.futures.ThreadPoolExecutor(max_workers=8) as pool:
                pending = {
                    pool.submit(download, url): url
                    for url in urls
                    if source_entry(url) not in previous_files
                }
                results = (
                    (url, previous.read(source_entry(url)))
                    for url in urls
                    if source_entry(url) in previous_files
                )
                for url, data in results:
                    record_source(output, metadata, domains, url, data)
                for future in concurrent.futures.as_completed(pending):
                    url = pending[future]
                    try:
                        data = future.result()
                    except (OSError, ValueError) as error:
                        missing[url] = str(error)
                        continue
                    record_source(output, metadata, domains, url, data)

            browser_lists = []
            dns_count = 0
            for group in catalog:
                group_urls = [source["url"] for source in group["sources"]]
                options = {
                    key: group[key] for key in ("uuid", "title", "desc", "langs")
                }
                options["sources"] = [
                    {"url": url, "error": missing[url]}
                    if url in missing
                    else metadata[url]
                    for url in group_urls
                ]
                browser_lists.append(options)
                if (
                    group["title"].startswith("Allow ")
                    or "exceptions" in group["title"].lower()
                    or any(url in missing for url in group_urls)
                ):
                    continue
                hosts = set().union(*(domains[url] for url in group_urls))
                if not hosts:
                    continue
                identifier = "brave-dns-" + group["uuid"].lower()
                payload = (
                    b"\n".join(b"||" + host + b"^" for host in sorted(hosts)) + b"\n"
                )
                output.writestr(identifier + ".txt", payload)
                manifest.append(
                    {
                        "Id": identifier,
                        "Name": "Brave · " + group["title"],
                        "Region": "",
                        "DefaultEnabled": False,
                        "Source": CATALOG,
                        "Homepage": CATALOG,
                        "License": "Source list at brave/catalog.json",
                        "Sha256": hashlib.sha256(payload).hexdigest(),
                    }
                )
                dns_count += 1
            extra_dns = add_dns_sources(output, manifest, dns_catalog)
            output.writestr(
                "manifest.json",
                json.dumps(manifest, ensure_ascii=False, indent=2).encode(),
            )
            output.writestr(
                "brave/catalog.json",
                json.dumps(
                    {"source": CATALOG, "lists": browser_lists},
                    ensure_ascii=False,
                    indent=2,
                ).encode(),
            )
        with ZipFile(staged) as built:
            if built.testzip() is not None:
                raise ValueError("The resulting filter archive is damaged")
        os.replace(staged, package)
        print(
            f"{len(browser_lists)} Brave lists, {len(metadata)} source files, "
            f"{dns_count} optional Brave DNS lists, {extra_dns} additional DNS subscriptions"
        )
        for url, failure in sorted(missing.items()):
            print(f"Unavailable: {url} ({failure})")
    finally:
        staged.unlink(missing_ok=True)


def record_source(output, metadata, domains, url, data):
    entry = source_entry(url)
    output.writestr(entry, data)
    metadata[url] = {
        "url": url,
        "file": entry,
        "sha256": hashlib.sha256(data).hexdigest(),
    }
    domains[url] = {
        match[1].lower()
        for line in data.splitlines()
        if (match := SIMPLE_BLOCK.fullmatch(line.strip()))
    }


def add_dns_sources(output, manifest, catalog_path):
    if catalog_path is None:
        return 0
    sources = {row["Source"] for row in manifest}
    count = 0
    for row in json.loads(catalog_path.read_bytes()):
        url = row["url"]
        if url in sources:
            continue
        data = download(url)
        identifier = "dns-option-" + hashlib.sha256(url.encode()).hexdigest()[:16]
        output.writestr(identifier + ".txt", data)
        manifest.append(
            {
                "Id": identifier,
                "Name": row["name"],
                "Region": "",
                "DefaultEnabled": False,
                "Source": url,
                "Homepage": url,
                "License": "Source list",
                "Sha256": hashlib.sha256(data).hexdigest(),
            }
        )
        sources.add(url)
        count += 1
    return count


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "package", type=Path, help="Existing dns-filters.zip to extend in place"
    )
    parser.add_argument(
        "--dns-catalog",
        type=Path,
        help="AdGuard Home filter export to add as optional lists",
    )
    args = parser.parse_args()
    write_package(args.package.resolve(), args.dns_catalog)
