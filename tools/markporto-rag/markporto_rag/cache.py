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

"""The vectors kept in cacheDir: one binary file for each chunks file and configuration."""
from __future__ import annotations

import hashlib
import json
import math
import os
import contextlib
import sys
import tempfile
import time
from array import array
from pathlib import Path

from .config import CACHE, EMB, log, passage_overlap
from .vectors import answered_name, as_rows, normalized, np, rows_dim, valid_vectors


KEEP_ERRORS: list[str] = []  # kept files that could not be written (--build-cache does not end as a success then)


CACHE_MAGIC = b"MPRAG1\n"  # the kept vectors of one file: this line, a line of JSON (digest, model, count, dim), then float32 little-endian


TMP_PREFIX = "markporto-rag."  # the temporary files of kept vectors: only these are cleaned (cacheDir may be a folder of other files too)


def rows_from_bytes(body: bytes, count: int, dim: int):
    """The rows of a kept file, or None when they are not vectors of length 1 or 0 (broken, or written by something else)."""
    if np is not None:
        m = np.frombuffer(body, dtype="<f4").reshape(count, dim).astype(np.float32)
        if not np.isfinite(m).all():
            return None
        norms = np.linalg.norm(m, axis=1)
        if not np.all((np.abs(norms - 1.0) <= 1e-2) | ~m.any(axis=1)):  # length 1, or all 0 (not a tiny broken row)
            return None
        return m
    flat = array("f")
    flat.frombytes(body)
    if sys.byteorder == "big":
        flat.byteswap()
    rows = [flat[k * dim:(k + 1) * dim] for k in range(count)]
    for r in rows:
        if not all(math.isfinite(x) for x in r):
            return None
        n = math.sqrt(sum(x * x for x in r))
        if abs(n - 1.0) > 1e-2 and any(r):  # length 1, or all 0 (not a tiny broken row)
            return None
    return rows


def rows_to_bytes(rows) -> bytes:
    if np is not None:
        return np.asarray(rows, dtype="<f4").tobytes()
    flat = array("f")
    for r in rows:
        flat.extend(r)
    if sys.byteorder == "big":
        flat.byteswap()
    return flat.tobytes()


def cache_file(key: str, suffix: str) -> Path:
    """The kept file of a key: the Entry.cache_key (0.4.8 and later), or the path of the chunks file (0.4.7 and before)."""
    return CACHE / (hashlib.sha1(key.encode()).hexdigest() + suffix)


def embedding_signature() -> bytes:
    """What the vectors of a file depend on besides its text: the API (its URL as written, without a "/" at the end), the model, and how
    the chunks are cut and prefixed. The same as 0.4.7 and before, so the vectors kept then are taken over."""
    return json.dumps([EMB["url"].rstrip("/"), EMB["model"], EMB["passagePrefix"], EMB["passageChars"], passage_overlap(),
                       EMB["passageParams"], "parts 2"], sort_keys=True).encode()


def cache_slot(path: str) -> str:
    """A chunks file as the kept vectors name it: its whole path as Windows compares it (case does not count, a mapped drive is its
    network path). PCs that share a cache find the same vectors when they reach the output folder by the same path and write the same
    URL; otherwise each keeps its own (made once), without writing over another's."""
    try:
        path = os.path.realpath(path)
    except (OSError, ValueError):
        path = os.path.abspath(path)
    return os.path.normcase(path)


def write_cache(key: str, digest: str, model: str | None, rows) -> None:
    """Writes the kept vectors of a file: through a temporary file of its own (two servers may keep the same file at once), then the
    JSON of 0.4.1-0.4.3 goes."""
    head = json.dumps({"digest": digest, "model": model, "count": len(rows), "dim": rows_dim(rows)}).encode()
    target = cache_file(key, ".bin")
    CACHE.mkdir(parents=True, exist_ok=True)
    fd, tmp = tempfile.mkstemp(prefix=TMP_PREFIX + target.stem + ".", suffix=".tmp", dir=CACHE)
    try:
        with os.fdopen(fd, "wb") as f:
            f.write(CACHE_MAGIC + head + b"\n" + rows_to_bytes(rows))
        for attempt in range(40):  # on Windows a file being replaced (or read) by another is locked a moment
            try:
                os.replace(tmp, target)
                break
            except PermissionError:
                if attempt == 39:
                    raise
                time.sleep(0.025)
    except BaseException:
        with contextlib.suppress(OSError):
            os.unlink(tmp)
        raise
    with contextlib.suppress(OSError):
        cache_file(key, ".json").unlink(missing_ok=True)  # the form of 0.4.1-0.4.3, now kept as binary


def read_binary_cache(path: str, digest: str, count: int):
    try:
        raw = cache_file(path, ".bin").read_bytes()
        if not raw.startswith(CACHE_MAGIC):
            return None
        end = raw.index(b"\n", len(CACHE_MAGIC))
        head = json.loads(raw[len(CACHE_MAGIC):end])
        body = raw[end + 1:]
        dim = head.get("dim")
        if (head.get("digest") != digest or head.get("count") != count or "model" not in head
                or not isinstance(dim, int) or isinstance(dim, bool) or dim <= 0 or len(body) != count * dim * 4):
            return None
        rows = rows_from_bytes(body, count, dim)
        return (rows, answered_name(head.get("model"))) if rows is not None else None
    except Exception:  # missing, broken, or not ours: made again (or taken from the JSON below)
        return None


def read_cache(path: str, digest: str, count: int, keep_as: tuple[str, str] | None = None):
    """(rows, model) kept for a file read from these bytes, or None. A file kept as JSON by 0.4.1-0.4.3 is turned into the binary form
    once, without asking the API again; if the binary file cannot be written, its vectors are used all the same. keep_as (key, digest):
    vectors found under the name and digest of an earlier version are kept under the name and the digest of now (the old file stays,
    for a server of the earlier version)."""
    kept = read_binary_cache(path, digest, count)
    if kept is not None:
        if keep_as:
            try:
                write_cache(keep_as[0], keep_as[1], kept[1], kept[0])
            except OSError as ex:
                KEEP_ERRORS.append(f"{keep_as[0].splitlines()[0]}: {ex}")
                log(f"markporto-rag: the embeddings could not be kept ({ex})")
        return kept
    try:
        saved = json.loads(cache_file(path, ".json").read_text(encoding="utf-8"))
        vectors = saved.get("vectors")
        # Kept before the model that answered was kept ("model"), or not numbers: made again by the API.
        if saved.get("digest") != digest or "model" not in saved or not valid_vectors(vectors, count):
            return None
        norm = [normalized(v) for v in vectors]
        if any(v is None for v in norm):
            return None
        rows, model = as_rows(norm), answered_name(saved.get("model"))
    except Exception:
        return None
    try:
        write_cache(*(keep_as or (path, digest)), model, rows)
        if keep_as:
            cache_file(path, ".json").unlink(missing_ok=True)
    except OSError as ex:
        KEEP_ERRORS.append(f"{(keep_as[0] if keep_as else path).splitlines()[0]}: {ex}")
        log(f"markporto-rag: the embeddings could not be kept as binary ({ex}); the JSON stays")
    return rows, model


def remove_old_temporary_files(age: float = 3600.0) -> None:
    """Temporary files of kept vectors left by a server that ended while writing (not those of a server writing now)."""
    with contextlib.suppress(OSError):
        for f in CACHE.glob(TMP_PREFIX + "*.tmp"):
            with contextlib.suppress(OSError):
                if time.time() - f.stat().st_mtime > age:
                    f.unlink()


def find_kept(entry) -> tuple | None:
    """(rows, model) kept for the chunks of an Entry, or None. Vectors kept by an earlier version (the API is not asked again) are
    kept under the name and the digest of now:
    - 0.4.7 and before: the file named by the path of the chunks file alone, with the digest of its bytes;
    - 0.4.5 and before: also before a chunk was embedded in parts (the first passageChars characters of each, 1500 by default): the same
      texts when every chunk is one part, as long as it was not cut then."""
    kept = read_cache(entry.cache_key, entry.digest, entry.count)
    if kept is not None:
        return kept
    if entry.has_search_text:
        return None  # the vectors of an earlier version were made from other texts
    now = (entry.cache_key, entry.digest)
    kept = read_cache(entry.path, hashlib.sha1(entry.read_hash.encode() + embedding_signature()).hexdigest(), entry.count, keep_as=now)
    if kept is not None or entry.count != len(entry.chunks) or EMB["passageParams"]:
        return kept
    longest = max(len(c["text"]) for c in entry.chunks)
    for chars in dict.fromkeys([EMB["passageChars"], 1500]):
        if longest <= chars:
            before = json.dumps([EMB["url"].rstrip("/"), EMB["model"], EMB["passagePrefix"], chars]).encode()
            kept = read_cache(entry.path, hashlib.sha1(entry.read_hash.encode() + before).hexdigest(), entry.count, keep_as=now)
            if kept is not None:
                return kept
    return None
