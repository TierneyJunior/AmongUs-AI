from __future__ import annotations

import argparse
import hashlib
import json
import re
import urllib.request
from pathlib import Path
from typing import Any


DEFAULT_SOURCE_URL = "https://raw.githubusercontent.com/Gurge44/EndlessHostRoles/ce23f0d050f617a59507e5bb0fbfff751d4b5134/Resources/Lang/en_US.json"
DEFAULT_OUTPUT = Path(__file__).resolve().parents[1] / "bot" / "data" / "roles_encyclopedia.json"


def role_key(name: str) -> str:
    return re.sub(r"[^a-z0-9]+", "", name.casefold())


def display_name_from_lang_key(key: str) -> str:
    stem = key.removesuffix("InfoLong")
    spaced = re.sub(r"(?<=[a-z0-9])(?=[A-Z])", " ", stem)
    return spaced.strip()


def clean_text(value: object) -> str:
    text = str(value or "")
    text = re.sub(r"<[^>]*>", "", text)
    text = text.replace("\\n", "\n")
    text = re.sub(r"[ \t]+", " ", text)
    text = re.sub(r"\n{3,}", "\n\n", text)
    return text.strip()


def split_category_and_details(raw: str) -> tuple[str, str]:
    match = re.match(r"^\(([^)]+)\):\s*(.*)$", raw, re.DOTALL)
    if not match:
        return "unknown", raw
    return match.group(1).strip(), match.group(2).strip()


def sentence_chunks(text: str, *, limit: int = 3) -> list[str]:
    normalized = re.sub(r"\s+", " ", text).strip()
    if not normalized:
        return []
    chunks = re.split(r"(?<=[.!?])\s+", normalized)
    output = [chunk.strip() for chunk in chunks if chunk.strip()]
    return output[:limit]


def build_entry(key: str, raw_value: object) -> dict[str, Any]:
    raw = clean_text(raw_value)
    category, details = split_category_and_details(raw)
    sentences = sentence_chunks(details, limit=4)
    name = display_name_from_lang_key(key)
    return {
        "name": name,
        "aliases": [name.replace(" ", "")],
        "category": category,
        "summary": sentences[0] if sentences else details[:240],
        "abilities": sentences[:3],
        "limits": [],
        "strategy": "Use the official role description, current public state, and safe bridge guards before acting.",
        "details": details,
        "source": "Gurge44/EndlessHostRoles Resources/Lang/en_US.json",
        "sourceKey": key,
    }


def load_source(url: str) -> dict[str, Any]:
    with urllib.request.urlopen(url, timeout=30) as response:
        payload = json.loads(response.read().decode("utf-8-sig"))
    if not isinstance(payload, dict):
        raise RuntimeError("EHR language source was not a JSON object")
    return payload


def build_encyclopedia(source: dict[str, Any], *, source_url: str,
                       source_bytes: bytes | None = None) -> dict[str, Any]:
    roles: dict[str, Any] = {}
    for key, value in sorted(source.items(), key=lambda item: item[0].casefold()):
        if not key.endswith("InfoLong"):
            continue
        entry = build_entry(key, value)
        display = source.get(key.removesuffix("InfoLong"))
        if isinstance(display, str) and clean_text(display) and clean_text(display) not in entry["aliases"]:
            entry["aliases"].append(clean_text(display))
        normalized = role_key(entry["name"])
        if normalized:
            roles[normalized] = entry
    return {
        "version": 1,
        "source": {
            "kind": "upstream-ehr-language",
            "url": source_url,
            "license": "GPL-3.0 upstream project data",
            "revision": next(iter(re.findall(r"/([0-9a-f]{40})/", source_url)), None),
            "sha256": hashlib.sha256(source_bytes).hexdigest() if source_bytes is not None else None,
            "gitBlob": hashlib.sha1(b"blob " + str(len(source_bytes)).encode() + b"\0" + source_bytes).hexdigest()
            if source_bytes is not None else None,
        },
        "roles": roles,
    }


def main() -> None:
    parser = argparse.ArgumentParser(description="Build the local EHR role encyclopedia from upstream language data.")
    parser.add_argument("--source-url", default=DEFAULT_SOURCE_URL)
    parser.add_argument("--output", type=Path, default=DEFAULT_OUTPUT)
    parser.add_argument("--source-file", type=Path, help="offline copy of the exact source URL bytes")
    args = parser.parse_args()

    if args.source_file:
        raw = args.source_file.read_bytes()
    else:
        with urllib.request.urlopen(args.source_url, timeout=30) as response:
            raw = response.read()
    source = json.loads(raw.decode("utf-8-sig"))
    if not isinstance(source, dict):
        raise RuntimeError("EHR language source was not a JSON object")
    encyclopedia = build_encyclopedia(source, source_url=args.source_url, source_bytes=raw)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    # Frozen controller inputs use UTF-8 with LF on every build host.
    args.output.write_bytes(serialize(encyclopedia))
    print(f"Wrote {len(encyclopedia['roles'])} EHR role encyclopedia entries to {args.output}")


def serialize(encyclopedia: dict[str, Any]) -> bytes:
    return (json.dumps(encyclopedia, indent=2, sort_keys=True, ensure_ascii=False) + "\n").encode("utf-8")


if __name__ == "__main__":
    main()
