from __future__ import annotations

import json
import re
from functools import lru_cache
from pathlib import Path
from typing import Any


ENCYCLOPEDIA_VERSION = 1
DEFAULT_PATH = Path(__file__).resolve().parent / "data" / "roles_encyclopedia.json"

# Bound both entry count and retained input length. Cache only immutable,
# built-in text: custom objects/subclasses must keep their coercion behavior.
_ROLE_KEY_CACHE_SIZE = 1024
_ROLE_KEY_CACHE_TEXT_LIMIT = 256
# The local catalog has 685 distinct normalized names/aliases, exceeding
# the standard regex cache. Retain only bounded immutable compiled names.
_MENTION_PATTERN_CACHE_SIZE = 1024
_MENTION_PATTERN_TEXT_LIMIT = 256


def normalize_role_name(value: object) -> str:
    text = str(value or "").strip()
    lowered = text.casefold()
    if lowered.endswith("(clone)"):
        text = text[:-7].strip()
        lowered = text.casefold()
    if lowered.endswith("role"):
        text = text[:-4].strip()
    return re.sub(r"\s+", " ", text).strip()


def role_key(value: object) -> str:
    if type(value) is str and len(value) <= _ROLE_KEY_CACHE_TEXT_LIMIT:
        return _cached_text_role_key(value)
    return _uncached_role_key(value)


def _uncached_role_key(value: object) -> str:
    return re.sub(r"[^a-z0-9]+", "", normalize_role_name(value).casefold())


@lru_cache(maxsize=_ROLE_KEY_CACHE_SIZE)
def _cached_text_role_key(value: str) -> str:
    # Only a text-derived key is retained, never a book, alias match or policy.
    return _uncached_role_key(value)


def _compact_text(value: object, *, limit: int = 700) -> str:
    text = str(value or "")
    text = re.sub(r"<[^>]*>", "", text)
    text = text.replace("\\n", " ")
    text = text.replace("\n", " ")
    text = re.sub(r"\s+", " ", text).strip()
    if len(text) <= limit:
        return text
    return text[: limit - 1].rstrip() + "..."


@lru_cache(maxsize=4)
def load_encyclopedia(path: str | Path = DEFAULT_PATH) -> dict[str, Any]:
    source = Path(path)
    try:
        payload = json.loads(source.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError):
        return {"version": ENCYCLOPEDIA_VERSION, "roles": {}}
    roles = payload.get("roles") if isinstance(payload, dict) else {}
    if not isinstance(roles, dict):
        roles = {}
    return {
        # Preserve schema validity: bool/string/null/missing must not become v1.
        "version": payload.get("version")
        if isinstance(payload, dict) and type(payload.get("version")) is int
        else 0,
        "source": payload.get("source") if isinstance(payload, dict) else None,
        "roles": roles,
    }


def entry_for(role_name: object, *, encyclopedia: dict[str, Any] | None = None) -> dict[str, Any] | None:
    book = encyclopedia or load_encyclopedia()
    roles = book.get("roles") if isinstance(book, dict) else {}
    if not isinstance(roles, dict):
        return None
    key = role_key(role_name)
    entry = roles.get(key)
    if isinstance(entry, dict):
        return entry
    # Localized display names can differ from enum/source keys (e.g. JudgeEHR).
    # Ambiguous aliases must not silently select a different role.
    matches = []
    for value in roles.values():
        aliases = value.get("aliases") if isinstance(value, dict) else None
        if isinstance(aliases, list) and any(role_key(alias) == key for alias in aliases if isinstance(alias, str)):
            matches.append(value)
    return matches[0] if len(matches) == 1 else None


def entries_for_roles(role_names: list[object], *, limit: int = 8) -> list[dict[str, Any]]:
    book = load_encyclopedia()
    output: list[dict[str, Any]] = []
    seen: set[str] = set()
    for name in role_names:
        key = role_key(name)
        if not key or key in seen:
            continue
        seen.add(key)
        entry = entry_for(name, encyclopedia=book)
        if not entry:
            continue
        output.append(public_entry(entry))
        if len(output) >= limit:
            break
    return output


def mentioned_entries(texts: list[object], *, exclude: list[object] | None = None, limit: int = 6) -> list[dict[str, Any]]:
    book = load_encyclopedia()
    roles = book.get("roles") if isinstance(book, dict) else {}
    if not isinstance(roles, dict):
        return []
    excluded = {role_key(value) for value in exclude or []}
    haystack = "\n".join(str(text or "") for text in texts).casefold()
    output: list[dict[str, Any]] = []
    for key, entry in roles.items():
        if key in excluded or not isinstance(entry, dict):
            continue
        names = [entry.get("name"), *(entry.get("aliases") or [])]
        if any(_mentions_role(haystack, name) for name in names):
            output.append(public_entry(entry))
        if len(output) >= limit:
            break
    return output


def public_entry(entry: dict[str, Any]) -> dict[str, Any]:
    return {
        "name": str(entry.get("name") or ""),
        "category": str(entry.get("category") or "unknown"),
        "summary": _compact_text(entry.get("summary"), limit=260),
        "abilities": [_compact_text(item, limit=220) for item in entry.get("abilities") or []][:4],
        "limits": [_compact_text(item, limit=180) for item in entry.get("limits") or []][:4],
        "strategy": _compact_text(entry.get("strategy"), limit=260),
        "source": str(entry.get("source") or "local"),
    }


def _mentions_role(haystack: str, name: object) -> bool:
    text = normalize_role_name(name).casefold()
    if not text:
        return False
    # The key is a normalized local catalog name, never the observed text.
    # Normalize on every call so mutable aliases and custom coercion stay live.
    pattern = (_cached_mention_pattern(text) if len(text) <= _MENTION_PATTERN_TEXT_LIMIT
               else _compile_mention_pattern(text))
    return pattern.search(haystack) is not None


def _compile_mention_pattern(text: str):
    return re.compile(r"(?<![a-z0-9])" + re.escape(text) + r"(?![a-z0-9])")


@lru_cache(maxsize=_MENTION_PATTERN_CACHE_SIZE)
def _cached_mention_pattern(text: str):
    return _compile_mention_pattern(text)
