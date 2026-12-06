# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 umineko73
#
# This file is part of MarkPortO.
#
# MarkPortO is free software: you can redistribute it and/or modify it under the terms of
# the GNU General Public License, version 3 only, as published by the Free Software Foundation.
#
# MarkPortO is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY;
# without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.
# See the GNU General Public License for more details.
#
# You should have received a copy of the GNU General Public License along with MarkPortO.
# If not, see <https://www.gnu.org/licenses/gpl-3.0.html>.

"""Reading a *_chunks.jsonl: the lines that are chunks of MarkPortO, their keys, and the words of the keyword search."""
from __future__ import annotations

import json
import re
from pathlib import Path

from .config import SCHEMA_VERSION


def tokens(s: str) -> list[str]:
    """Pairs of characters (for Japanese, which has no spaces) and words (for English)."""
    low = s.lower()
    compact = re.sub(r"\s+", "", low)
    pairs = [compact[i:i + 2] for i in range(len(compact) - 1)]
    words = ["w:" + w for w in re.findall(r"[a-z0-9_]{2,}", low)]
    return pairs + words


def is_str_list(v) -> bool:
    return isinstance(v, list) and all(isinstance(x, str) for x in v)


def usable(c: dict) -> bool:
    """A line has what the server reads, of the right types: an id, a source, a Markdown, headings, a kind and a text; pages, page images,
    prev / next, path and sheet when they are there. A line that does not is skipped (with a warning), so that it cannot stop a search."""
    optional_str = ("prev", "next", "path", "sheet", "searchText")
    return (isinstance(c.get("id"), str) and c["id"] != "" and isinstance(c.get("source"), str) and isinstance(c.get("markdown"), str)
            and is_str_list(c.get("headings")) and isinstance(c.get("kind"), str) and isinstance(c.get("text"), str)
            and (c.get("pages") is None
                 or (isinstance(c["pages"], list) and all(isinstance(p, int) and not isinstance(p, bool) for p in c["pages"])))
            and is_str_list(c.get("pageImages", []))
            and all(c.get(k) is None or isinstance(c[k], str) for k in optional_str))


def inside_folder(reference: str, plain_name: bool = False) -> bool:
    """A file of the folder of a document, as a chunk names it: a relative path without ".." (a plain name, for the Markdown)."""
    if not reference or reference.strip() != reference:
        return False
    p = reference.replace("\\", "/")
    if p.startswith("/") or re.match(r"^[A-Za-z]:", p) or any(part in ("", ".", "..") for part in p.split("/")):
        return False
    return "/" not in p if plain_name else True


def where(c: dict) -> str:
    """The path of the document in the folder that was converted ("v1.2/設計書.docx"). A chunk written before MarkPortO kept it has none:
    then the place of its file in the searched folder, which follows the folders that were converted (the default layout)."""
    if isinstance(c.get("path"), str) and c["path"]:
        return c["path"].replace("\\", "/")
    return c["rel"]


def parse(path: Path, lines: list[str], base: str, rel: str) -> tuple[list[dict], list[str]]:
    """The chunks of the lines of a *_chunks.jsonl (with their keys and where they are) and the warnings about the lines left out."""
    warnings: list[str] = []
    chunks: list[dict] = []
    bad = 0
    ids = set()
    for line in lines:
        if not line.strip():
            continue
        try:
            c = json.loads(line)
        except (ValueError, RecursionError):  # not JSON, or nested too deep: that line alone
            bad += 1
            continue
        if not isinstance(c, dict):
            bad += 1
            continue
        version = c.get("schemaVersion", 0)
        if not isinstance(version, int) or isinstance(version, bool):
            bad += 1
            continue
        if version > SCHEMA_VERSION:
            warnings.append(f"{path}: schemaVersion {version} is newer than this server ({SCHEMA_VERSION}); skipped")
            break
        if not usable(c) or c["id"] in ids:
            bad += 1
            continue
        ids.add(c["id"])
        c["base"] = base
        c["rel"] = rel
        c["key"] = f"{base}#{c['id']}"
        c["file"] = str(path)
        c["folder"] = str(path.parent)
        chunks.append(c)
    if bad:
        warnings.append(f"{path}: {bad} line(s) that are not chunks of MarkPortO were skipped")
    unsafe = 0
    for c in chunks:
        c["_where"] = where(c).lower()
        c["_source"] = c["source"].lower()
        # The Markdown and the page images are in the folder of the document: a reference out of it is not given as a source.
        c["_markdown_ok"] = inside_folder(c["markdown"], plain_name=True)
        images = [p for p in c.get("pageImages", []) if inside_folder(p)]
        unsafe += (not c["_markdown_ok"]) + len(c.get("pageImages", [])) - len(images)
        c["pageImages"] = images
    if unsafe:
        warnings.append(f"{path}: {unsafe} reference(s) to a Markdown or a page image out of the folder of the document were left out")
    return chunks, warnings
