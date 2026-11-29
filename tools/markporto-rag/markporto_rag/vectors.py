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

"""The embedding and rerank APIs, and the vectors (normalized, as rows) and the parts of a chunk that are embedded."""
from __future__ import annotations

import errno
import json
import math
import os
import urllib.error
import urllib.parse
import urllib.request
from array import array

from .config import EMB, RERANK


_IPV4_OPENER = urllib.request.build_opener(urllib.request.ProxyHandler({}))


class OtherModel(Exception):
    """The embedding API answered with a model other than the one asked for (LM Studio answers with the embedding model that is loaded)."""


def same_model(asked: str, answered) -> bool:
    """The names name the same model: "name:latest" and "name" are the same, and so are "publisher/name" and "name" (one of them does not
    say the publisher); "a/name" and "b/name" are not. An API that does not say which model answered is believed."""
    if not isinstance(answered, str) or not answered.strip():
        return True

    def parts(s: str) -> tuple[str | None, str]:
        s = s.strip().lower()
        if s.endswith(":latest"):
            s = s[:-len(":latest")]
        publisher, _, name = s.rpartition("/")
        return (publisher or None), name

    (p1, n1), (p2, n2) = parts(asked), parts(answered)
    return n1 == n2 and (p1 is None or p2 is None or p1 == p2)


def answered_name(model) -> str | None:
    """The name of the model that answered, to be compared with another answer as it is (the publisher too): None when the API does not
    say."""
    if not isinstance(model, str) or not model.strip():
        return None
    s = model.strip().lower()
    return s[:-len(":latest")] if s.endswith(":latest") else s


def fullest(names) -> str | None:
    """Of names of one model ("e5", "org-a/e5"), the one that says the most: with its publisher, so that "org-b/e5" is not taken for it."""
    names = [n for n in names if n]
    return max(names, key=lambda n: ("/" in n, len(n), n)) if names else None


def valid_vectors(vectors, count: int) -> bool:
    """count vectors of one length, each of finite numbers (not true/false): what the API gave and what was kept are checked alike."""
    if not isinstance(vectors, list) or len(vectors) != count:
        return False
    length = None
    for v in vectors:
        if not isinstance(v, list) or not v or (length is not None and len(v) != length):
            return False
        length = len(v)
        for x in v:
            if isinstance(x, bool) or not isinstance(x, (int, float)):
                return False
            try:
                f = float(x)
            except OverflowError:  # an integer too large for a float (10**400)
                return False
            if not math.isfinite(f) or abs(f) > 1e100:  # no embedding has such values, and their squares would not fit a float
                return False
    return True


def _open_api(req: urllib.request.Request, timeout: float):
    """Try localhost on IPv4 without a proxy. Windows can wait about 2 seconds on ::1 before trying IPv4.
    The URL as written stays in the configuration and identifies the kept vectors.
    """
    url = urllib.parse.urlsplit(req.full_url)
    if url.hostname == "localhost":
        userinfo, at, host = url.netloc.rpartition("@")
        ipv4 = url._replace(netloc=userinfo + at + "127.0.0.1" + host[len("localhost"):]).geturl()
        ipv4_req = urllib.request.Request(ipv4, data=req.data, headers=dict(req.header_items()), method=req.get_method())
        try:
            return _IPV4_OPENER.open(ipv4_req, timeout=timeout)
        except urllib.error.HTTPError:
            raise
        except urllib.error.URLError as ex:
            reason = ex.reason
            if not isinstance(reason, ConnectionError) and getattr(reason, "errno", None) not in (
                    errno.EADDRNOTAVAIL, errno.ENETUNREACH, errno.EHOSTUNREACH):
                raise
            # A server listening only on IPv6 needs the original URL.
    return urllib.request.urlopen(req, timeout=timeout)


def embed(texts: list[str], params: dict | None = None) -> tuple[list[list[float]], str | None]:
    """The vectors of the texts, and the model that answered (as the API says it). params: more of the request (queryParams,
    passageParams)."""
    headers = {"Content-Type": "application/json"}
    if EMB.get("apiKeyEnv") and os.environ.get(EMB["apiKeyEnv"]):
        headers["Authorization"] = "Bearer " + os.environ[EMB["apiKeyEnv"]]
    req = urllib.request.Request(
        EMB["url"].rstrip("/") + "/embeddings",
        data=json.dumps({**(params or {}), "model": EMB["model"], "input": texts}).encode("utf-8"),
        headers=headers)
    with _open_api(req, EMB["timeoutSeconds"]) as r:
        answer = json.load(r)
    if not same_model(EMB["model"], answer.get("model")):
        raise OtherModel(f"the embedding API answered with the model {answer.get('model')}, not {EMB['model']} (is {EMB['model']} there?)")
    data = answer["data"]
    if not isinstance(data, list) or len(data) != len(texts):
        raise ValueError(f"the embedding API gave {len(data) if isinstance(data, list) else 'no'} vectors for {len(texts)} texts")
    indexes = [d.get("index") if isinstance(d, dict) else None for d in data]
    # each text once: else a vector would go to another text
    if sorted(i for i in indexes if isinstance(i, int) and not isinstance(i, bool)) != list(range(len(texts))):
        raise ValueError(f"the embedding API gave the indexes {indexes} for {len(texts)} texts")
    vectors = [d["embedding"] for d in sorted(data, key=lambda d: d["index"])]
    if not valid_vectors(vectors, len(texts)):
        raise ValueError("the embedding API gave vectors that are not lists of numbers of one length")
    return vectors, answered_name(answer.get("model"))


try:  # numpy makes the search by meaning fast (a few ms for 20,000 chunks); without it, plain Python does the same, more slowly
    import numpy as np
except ImportError:  # pragma: no cover - the server is started with or without "--with numpy"
    np = None


def cos(a, b) -> float:
    na = math.sqrt(sum(x * x for x in a))
    nb = math.sqrt(sum(y * y for y in b))
    return sum(x * y for x, y in zip(a, b)) / (na * nb) if na and nb else 0.0


def normalized(v) -> list[float] | None:
    """The vector of length 1 (the search by meaning is then a dot product). A vector of length 0 stays 0 (its chunk is as far from every
    question as can be, as before); None only when its length is not a number."""
    n = math.sqrt(sum(x * x for x in v))
    if not math.isfinite(n):
        return None
    return [x / n for x in v] if n > 0 else [0.0 for _ in v]


def as_rows(vectors: list[list[float]]):
    """Normalized vectors as kept in memory: one numpy array (count x dim), or a list of arrays of floats."""
    if np is not None:
        return np.asarray(vectors, dtype=np.float32)
    return [array("f", v) for v in vectors]


def rows_dim(rows) -> int:
    return int(rows.shape[1]) if np is not None else len(rows[0])


def pieces_of(text: str, size: int, overlap: int) -> list[str]:
    """The parts of a text that are embedded, each of size characters at most. A part ends at the end of a line or a sentence in its second
    half (else where it reaches the size); the next part begins overlap characters before that end, so that what is said across the cut
    is whole in one of them. A text of size characters or fewer is one part."""
    if len(text) <= size:
        return [text]
    overlap = max(0, min(overlap, size - 1))
    parts: list[str] = []
    start = 0
    while start < len(text):
        end = min(start + size, len(text))
        if end < len(text):
            window = text[start:end]
            cut = max([window.rfind("\n")] + [window.rfind(mark) for mark in "。．！？.!?"])
            if cut + 1 > max(overlap, size // 2):
                end = start + cut + 1
        parts.append(text[start:end])
        if end >= len(text):
            break
        start = max(end - overlap, start + 1)
    return [p for p in parts if p.strip()] or [text[:size]]


def rerank(query: str, texts: list[str]) -> list[float]:
    """The scores that the rerank API gives the texts for the question (the higher, the better), in the order of the texts. The answers of
    Voyage AI ("data") and of Cohere and Jina ("results") are read; each has the index of a text and its relevance_score."""
    headers = {"Content-Type": "application/json"}
    if RERANK.get("apiKeyEnv") and os.environ.get(RERANK["apiKeyEnv"]):
        headers["Authorization"] = "Bearer " + os.environ[RERANK["apiKeyEnv"]]
    req = urllib.request.Request(
        RERANK["url"].rstrip("/") + "/rerank",
        data=json.dumps({"model": RERANK["model"], "query": query, "documents": texts}).encode("utf-8"),
        headers=headers)
    timeout = RERANK.get("timeoutSeconds", 30)
    if isinstance(timeout, bool) or not isinstance(timeout, (int, float)) or not (0 < timeout < 1e6):
        timeout = 30
    with _open_api(req, timeout) as r:
        answer = json.load(r)
    items = answer.get("data") if isinstance(answer.get("data"), list) else answer.get("results")
    if not isinstance(items, list):
        raise ValueError("the rerank API gave no list of results")
    scores: list[float | None] = [None] * len(texts)
    for item in items:
        i = item.get("index") if isinstance(item, dict) else None
        s = item.get("relevance_score") if isinstance(item, dict) else None
        if (isinstance(i, int) and not isinstance(i, bool) and 0 <= i < len(texts) and scores[i] is None
                and isinstance(s, (int, float)) and not isinstance(s, bool) and math.isfinite(s)):
            scores[i] = float(s)
    if any(s is None for s in scores):
        raise ValueError("the rerank API did not give a score to every text")
    return [float(s) for s in scores]
