"""Validate catalog integrity offline. Does not measure translation quality."""

import json
import re
from pathlib import Path

root = Path(__file__).resolve().parents[1] / "src"
catalogs = root / "Core" / "Locales"


def unique(items):
    result = dict(items)
    if len(result) != len(items):
        raise ValueError("Duplicate locale ID")
    return result


def load(language):
    data = json.loads(
        (catalogs / (language + ".json")).read_text(encoding="utf8"),
        object_pairs_hook=unique,
    )
    if not data or any(
        not re.fullmatch("[a-f0-9]{12}", k) or not isinstance(v, str) or not v
        for k, v in data.items()
    ):
        raise ValueError(f"Invalid entry in {language}")
    return data


english = load("en")
for code in ("de", "tr", "ar"):
    if load(code).keys() != english.keys():
        raise ValueError(f"Catalog IDs differ in {code}")
used = set()
references = 0
pattern = re.compile(
    r'(?:I18n|UiText)\.(?:Get|Diagnostic)\(("(?:[^"\\]|\\.)*"), "([0-9a-f]{12})"\)'
)
for path in root.rglob("*.cs"):
    if {"obj", "bin"}.intersection(path.parts):
        continue
    for match in pattern.finditer(path.read_text(encoding="utf-8-sig")):
        fallback, key = match.groups()
        if english.get(key) != json.loads(fallback):
            raise ValueError(f"{path.name} inconsistent English fallback for {key}")
        used.add(key)
        references += 1
if not references:
    raise ValueError("Missing localized calls")
print(
    f"4 catalogs, {len(english)} keys each, {references} verified references to {len(used)} keys."
)
