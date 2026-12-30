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

"""The MCP tools: search_docs, read_chunk, list_documents, read_document."""
from __future__ import annotations

import math
import re
import functools
import heapq
import operator
import time
from array import array
from pathlib import Path

try:  # mcp 2.x renamed FastMCP to MCPServer; the use is the same
    from mcp.server.mcpserver import MCPServer as FastMCP
except ImportError:
    from mcp.server.fastmcp import FastMCP

from .config import (CONFIG, CONFIG_ERROR, EMB, RERANK, ROOTS, background_retry_seconds, check_embedding_config, check_rerank_config, log,
                     retry_seconds, whole_setting, whole_setting_of)
from .vectors import OtherModel, embed, normalized, np, rerank, same_model
from .chunks import tokens, where
from .index import COND, INDEX, TOOLS


mcp = FastMCP("markporto-rag")


# The tools run in threads, and a search can wait for the embedding API. One tool at a time (COND, below), so that a search reads one
# index from start to end, and two rebuilds of the index cannot cross (the server has one user; a call waits for the one before). The
# embedding thread takes COND only to pick a file and to keep its vectors.


def one_at_a_time(fn):
    @functools.wraps(fn)
    def run(*args, **kwargs):
        with TOOLS, COND:
            return fn(*args, **kwargs)
    return run


def view(c: dict, score: float | None = None, full: bool = False) -> dict:
    """A chunk with its source. The paths are absolute, so that the page image and the Markdown can be opened."""
    limit = CONFIG["textChars"]
    text = c["text"] if full or len(c["text"]) <= limit else c["text"][:limit] + "…"
    base = c["base"]
    out = {
        "key": c["key"],
        "source": c["source"],
        "path": where(c),
        "sourceModified": c.get("sourceModified"),
        "markdown": str(Path(c["folder"]) / c["markdown"]) if c.get("_markdown_ok", True) else None,
        "pages": c.get("pages"),
        "headings": c["headings"],
        "kind": c["kind"],
        "text": text,
        "pageImages": [str(Path(c["folder"]) / p) for p in c.get("pageImages", [])],
        "prev": f"{base}#{c['prev']}" if c.get("prev") else None,
        "next": f"{base}#{c['next']}" if c.get("next") else None,
    }
    if c.get("sheet"):
        out["sheet"] = c["sheet"]
    if score is not None:
        out["score"] = round(score, 4)
    return out


def no_roots() -> dict | None:
    if CONFIG_ERROR:
        return {"error": CONFIG_ERROR}
    if (wrong := check_embedding_config() or check_rerank_config()) is not None:
        return {"error": f"The configuration is not right: {wrong}."}
    if ROOTS:
        return None
    return {"error": "No folder to search. Write \"roots\" in the configuration (markporto-rag.json) or set MARKPORTO_RAG_ROOT."}


# ---- tools ------------------------------------------------------------------

def semantic_ranks(qn: list[float], idx: list[int]) -> dict[int, int]:
    """The rank of the chunks of idx nearest to the question by meaning (the best cosine of their parts with the question's), the first
    meaningCandidates of them: a chunk far from the question is not given a place by meaning."""
    keep = whole_setting("meaningCandidates", 50, 1, 100000)
    if np is not None:
        rows = np.round((INDEX.matrix @ np.asarray(qn, dtype=np.float32)).astype(np.float64), 6)  # ties alike with and without numpy
        best = np.full(len(INDEX.chunks), -np.inf)
        np.maximum.at(best, INDEX.owner, rows)
        chosen = np.asarray(idx, dtype=np.int64)
        if len(chosen) > keep:
            scores = best[chosen]
            cutoff = np.partition(scores, len(scores) - keep)[len(scores) - keep]
            higher = chosen[scores > cutoff]
            tied = chosen[scores == cutoff]
            needed = keep - len(higher)
            # Choose the largest chunk ids at the boundary, including when every score is equal.
            if len(tied) > needed:
                tied = np.partition(tied, len(tied) - needed)[-needed:]
            chosen = np.concatenate((higher, tied))
        order = chosen[np.lexsort((-chosen, -best[chosen]))][:keep]  # by score, then the later chunk first (as without numpy)
        return {int(i): r for r, i in enumerate(order)}
    q = array("f", qn)
    best: dict[int, float] = {}
    for row, i in zip(INDEX.matrix, INDEX.owner):
        s = round(sum(map(operator.mul, row, q)), 6)
        if s > best.get(i, -math.inf):
            best[i] = s
    sem = sorted(((best.get(i, -math.inf), i) for i in idx), reverse=True)[:keep]
    return {i: r for r, (_, i) in enumerate(sem)}


def narrowed(source: str | None, path: str | None) -> tuple[list[int], str | None]:
    """The chunks searched (their places in INDEX.chunks), as source and path of search_docs limit them, and a note when the path
    was found as a part of a name only."""
    folder_only = bool(path) and path.strip().replace("\\", "/").endswith("/")  # "v1.2/": that folder, never a part of a name
    needle = path.replace("\\", "/").strip().strip("/").lower() if path and path.strip() else None
    partial = None
    wanted = source.lower() if source else None
    idx = [i for i, c in enumerate(INDEX.chunks) if not wanted or wanted in c["_source"]]
    if needle:
        # Whole folders and names first, so that "v1.2" is not also "v1.20"; a part of a name ("設計") when nothing is whole.
        # A folder is followed by "/"; without "/" at the end, a whole name of a file is matched too.
        whole = re.compile(r"(?:^|/)" + re.escape(needle) + (r"/" if folder_only else r"(?:/|$)"))
        exact = [i for i in idx if whole.search(INDEX.chunks[i]["_where"])]
        if exact or folder_only:
            idx = exact
        else:
            idx = [i for i in idx if needle in INDEX.chunks[i]["_where"]]
            if idx:
                names = sorted({where(INDEX.chunks[i]) for i in idx})
                partial = (f"No folder or name is \"{path.strip()}\" as a whole; these were found by a part of their names: "
                           + ", ".join(names[:5]) + (" ..." if len(names) > 5 else "") + f". Write \"{needle}/\" for that folder only.")
    return idx, partial


def keyword_ranks(query: str, idx: list[int]) -> dict[int, int]:
    """The chunks of idx that have words of the question, by BM25 (over pairs of characters and words): chunk -> rank."""
    words = query.lower().split()
    q = {t for w in words for t in tokens(w)}  # no pairs across the space between two words
    singles = [w for w in words if not tokens(w)]  # "図" of "図 表": too short for a pair
    n = len(INDEX.chunks)
    allowed = set(idx) if len(idx) < n else None
    scores: dict[int, float] = {}
    for t in q:  # only the chunks that have a word of the question (the inverted index of each file)
        df = INDEX.df.get(t, 0)
        if not df:
            continue
        idf = math.log(1 + (n - df + 0.5) / (df + 0.5))
        for e in INDEX.ordered:
            for j, tf in e.postings.get(t, ()):
                i = e.offset + j
                if allowed is None or i in allowed:
                    scores[i] = scores.get(i, 0.0) + idf * tf * 2.2 / (tf + 1.2 * (0.25 + 0.75 * e.lengths[j] / INDEX.avg))
    if singles:  # looked for as they are, each on its own
        for i in idx:
            text = (" ".join(INDEX.chunks[i]["headings"]) + "\n" + INDEX.chunks[i]["text"]).lower()
            hits = sum(1 for w in singles if w in text)
            if hits:
                scores[i] = scores.get(i, 0.0) + float(hits)
    # a chunk with none of the words of the question is not found by the keyword search
    bm25 = sorted(((v, i) for i, v in scores.items() if v > 0), reverse=True)
    return {i: r for r, (_, i) in enumerate(bm25)}


def meaning_ranks(query: str, idx: list[int]) -> tuple[dict[int, int] | None, str | None]:
    """The chunks of idx by meaning (chunk -> rank), or None when the search by meaning cannot be used now; and a note why."""
    ranks = None
    note = None
    if INDEX.pending and EMB.get("enabled", True):
        done = INDEX.parts_total - INDEX.pending
        note = (f"The documents are being embedded ({done} of {INDEX.parts_total} parts of chunks); keywords only until it is done."
                if time.monotonic() >= INDEX.api_down_until
                else "The embedding API could not be reached a moment ago; keywords only until it is tried again.")
    elif INDEX.embedding_ok and time.monotonic() < INDEX.api_down_until:
        note = "The embedding API could not be reached a moment ago; keywords only until it is tried again."
    elif INDEX.embedding_ok:
        try:
            vectors, by = embed([EMB["queryPrefix"] + query], EMB["queryParams"])
            qv = vectors[0]
            qn = normalized(qv)
            answered, dimension = INDEX.answered, INDEX.dimension
            if (answered and not same_model(answered, by)) or len(qv) != dimension:
                # The API answers now as the model of the configuration (else OtherModel), the kept vectors are of another one (the model
                # was changed under the same name): they are made again, by the embedding thread - once; if the question still differs from
                # the documents made again, not before retrySeconds (else every search would send all of them again).
                now = time.monotonic()
                again = INDEX.question_remade_at is None or now >= INDEX.question_remade_at + background_retry_seconds()
                if again:
                    INDEX.question_remade_at = now
                    INDEX.remake_all()
                    INDEX.evaluate()
                note = (f"The question was embedded by {by or EMB['model']} ({len(qv)} dimensions), the documents by "
                        f"{answered or 'another model'} ({dimension}): keywords only; "
                        + ("the documents are embedded again." if again
                           else "the documents were embedded again a moment ago and still differ."))
                log("markporto-rag: " + note)
            elif qn is not None and any(qn):  # a question of length 0 tells nothing by meaning
                ranks = semantic_ranks(qn, idx)
                INDEX.question_remade_at = None
        except OtherModel as ex:
            note = f"{ex}. Keywords only."
            log("markporto-rag: " + note)
        # not waited for again at each question: the documents' vectors are kept, the API is tried after retrySeconds
        except Exception as ex:
            INDEX.api_down_until = time.monotonic() + retry_seconds()
            note = "The embedding API could not be reached; keywords only."
            log(f"markporto-rag: query embedding failed ({ex})")
    return ranks, note


def reranked_order(query: str, fused: list[tuple[float, int]],
                   note: str | None) -> tuple[list[tuple[float, int]], dict[int, float], str | None]:
    """The results put in order by the rerank API, when it is on (else as they are), the score it gave each, and the note."""
    reranked: dict[int, float] = {}  # the score the rerank API gave each chunk it put in order
    if RERANK.get("enabled", False) and len(fused) > 1:
        head = fused[:whole_setting_of(RERANK, "candidates", 30, 2, 200)]
        try:
            given = rerank(query, [" > ".join(INDEX.chunks[i]["headings"]) + "\n" + INDEX.chunks[i]["text"] for _, i in head])
            reranked = {i: s for s, (_, i) in zip(given, head)}
            fused = sorted(head, key=lambda x: -reranked[x[1]]) + fused[len(head):]
        except Exception as ex:  # the order of the search is kept
            note = ((note + " ") if note else "") + "The rerank API could not be used; the results are in the order of the search."
            log(f"markporto-rag: rerank failed ({ex})")
    return fused, reranked, note


@mcp.tool()
@one_at_a_time
def search_docs(query: str, k: int = 5, source: str | None = None, path: str | None = None) -> dict:
    """Search the documents converted by MarkPortO (design documents, manuals ...) for the chunks that answer a question.

    The keyword search and, when it can be used, the search by meaning are mixed; the best k are returned. Each result has its
    source: "source" (the original file), "path" (where it is in the folder that was converted, e.g. "v1.2/設計書.docx"), "pages",
    "headings" (where it is in the document) and "pageImages" (the printed pages). Give these sources in the answer; do not make up
    page numbers. Read the chunks before and after with read_chunk (prev / next) when the context is needed.
    "source" limits the search to the documents whose file name contains it; "path" to those whose path has it as whole folders (a part of a name when none has), e.g. a
    folder of a version ("v1.2") when the documents are kept in a folder for each version - search one version, not all of them
    mixed, and say which version an answer comes from.
    """
    if (error := no_roots()) is not None:
        return error
    if not query or not query.strip():
        return {"error": "The question (query) is empty."}
    INDEX.ready()
    INDEX.wait_for_embeddings()
    idx, partial = narrowed(source, path)
    if not idx:
        return {"mode": "none", "results": [], "note": "No chunks (check the folders, or the values of source and path)."}

    ranks = [keyword_ranks(query, idx)]
    meaning, note = meaning_ranks(query, idx)
    mode = "keyword"
    if meaning is not None:
        ranks.append(meaning)
        mode = "hybrid"

    top = max(1, min(k, CONFIG["maxResults"]))
    found = set().union(*ranks)  # the ranks have only chunks of idx
    if not found:
        none = "No chunk has the words of the question. Try other words; if it is still not found, it is not in the documents."
        return {"mode": mode, "results": [], "note": f"{note} {none}" if note else none}
    # Only the best are put in order (a common word can be in most of the chunks): those shown, and those the rerank API is given.
    wanted = max(top, whole_setting_of(RERANK, "candidates", 30, 2, 200) if RERANK.get("enabled", False) else 0)
    fused = heapq.nlargest(wanted, ((sum(1 / (60 + rk[i]) for rk in ranks if i in rk), i) for i in found))
    fused, reranked, note = reranked_order(query, fused, note)
    fused = fused[:top]

    def matched(i: int) -> list[str]:
        return (["keywords"] if i in ranks[0] else []) + (["meaning"] if len(ranks) > 1 and i in ranks[1] else [])

    results = []
    for s, i in fused:
        v = view(INDEX.chunks[i], s)
        v["matchedBy"] = matched(i)
        if i in reranked:
            v["rerankScore"] = round(reranked[i], 4)
        results.append(v)
    result = {"mode": mode, "results": results}
    if reranked:
        result["reranked"] = True
    if mode == "hybrid" and not ranks[0]:  # no chunk searched has a word of the question (not only those shown)
        note = ((note + " ") if note else "") + ("No chunk has the words of the question: these were found by meaning only, and may not "
                                                 "answer it. Say so if they do not; do not answer from them as if they did.")
    notes = [n for n in (partial, note) if n]
    if notes:
        result["note"] = " ".join(notes)
    return result


@mcp.tool()
@one_at_a_time
def read_chunk(key: str, neighbors: int = 1) -> dict:
    """Read a chunk by the key that search_docs gave (or its prev / next), with up to 3 chunks before and after it. The text of the chunk
    is whole; the chunks around it, nearest first, up to readChars of text in all (one cut short says "truncated")."""
    if (error := no_roots()) is not None:
        return error
    INDEX.ready()
    c = INDEX.by_key.get(key)
    if c is None:
        return {"error": f"No chunk with the key {key}"}
    steps = max(0, min(neighbors, 3))

    def walk(link: str) -> list[dict]:
        out, cur = [], c
        for _ in range(steps):
            cur = INDEX.by_key.get(f"{cur['base']}#{cur[link]}") if cur.get(link) else None
            if not cur:
                break
            out.append(cur)
        return out

    left = whole_setting("readChars", 20000, 1000, 1000000)  # for the chunks around it (the chunk itself is whole)
    sides = ((walk("prev"), []), (walk("next"), []))
    for near in range(steps):  # one before and one after, nearest first, while there is room
        for side, out in sides:
            if near >= len(side) or (out and out[-1].get("truncated")) or left <= 0:
                continue
            v = view(side[near], full=True)
            if len(v["text"]) > left:
                v["text"] = v["text"][:left - 1] + "…"
                v["truncated"] = True
            left -= len(v["text"])
            out.append(v)
    return {"chunk": view(c, full=True), "before": list(reversed(sides[0][1])), "after": sides[1][1]}


@mcp.tool()
@one_at_a_time
def list_documents(path: str | None = None, offset: int = 0, limit: int = 200) -> dict:
    """The documents that are searched (the original file, its path in the folder that was converted, the number of chunks, when the file
    was changed, its Markdown), and the embedding
    in use: the model of the configuration and the dimension of the vectors kept, which tells which model really made them.
    "path" lists only the documents whose path contains it; "offset" and "limit" list a part of them ("total" is all, "next" the offset
    of the next part)."""
    if (error := no_roots()) is not None:
        return error
    INDEX.ready()
    docs: dict[str, dict] = {}
    for c in INDEX.chunks:
        d = docs.setdefault(c["file"], {"id": c["base"], "source": c["source"], "path": where(c),
                                        "markdown": str(Path(c["folder"]) / c["markdown"]) if c.get("_markdown_ok", True) else None,
                                        "sourceModified": c.get("sourceModified"), "chunks": 0})
        d["chunks"] += 1
    listed = list(docs.values())
    if path and path.strip():
        needle = path.replace("\\", "/").strip().lower()
        listed = [d for d in listed if needle in d["path"].lower()]
    total = len(listed)
    start = max(0, offset if isinstance(offset, int) else 0)
    size = max(1, min(limit if isinstance(limit, int) else 200, 1000))
    page = listed[start:start + size]
    embedding = {
        "available": INDEX.embedding_ok and time.monotonic() >= INDEX.api_down_until,  # the search by meaning is used now
        "pendingChunks": INDEX.pending if EMB.get("enabled", True) else 0,  # chunks still being embedded (in the background)
        "model": EMB["model"] if EMB.get("enabled", True) else None,
        "url": EMB["url"] if EMB.get("enabled", True) else None,
        "dimension": INDEX.dimension,  # of the kept vectors: it tells which model made them (e5-small 384, e5-base 768 ...)
    }
    result = {"roots": [str(r) for r in ROOTS], "embedding": embedding, "warnings": INDEX.warnings, "total": total, "documents": page}
    if start + size < total:
        result["next"] = start + size
    return result


@mcp.tool()
@one_at_a_time
def read_document(document_id: str, offset: int = 0, max_chars: int = 20000) -> dict:
    """The Markdown of a document that list_documents gives (its "id"): the whole text, or the part from "offset" (in characters) of up
    to "max_chars" (at most 200000). "next" is the offset of the next part. Only the Markdown of a searched document is read, and only
    when it is in the folder of that document (a file out of it, or through a link out of it, is not read)."""
    if (error := no_roots()) is not None:
        return error
    INDEX.ready()
    doc = next((c for c in INDEX.chunks if c["base"] == document_id), None) if isinstance(document_id, str) else None
    if doc is None:
        return {"error": f"No document with the id {document_id!r} (list_documents gives the ids)."}
    folder = Path(doc["folder"])
    target = folder / doc["markdown"]
    refused = {"error": "The Markdown of this document is not in its folder, so it is not read."}
    if not doc.get("_markdown_ok", True):
        return refused
    try:
        real = target.resolve(strict=True)
        if not real.is_relative_to(folder.resolve()) or not real.is_file():
            return refused
        text = real.read_text(encoding="utf-8-sig", errors="replace")
    except OSError as ex:
        return {"error": f"The Markdown could not be read ({ex})."}
    start = offset if isinstance(offset, int) and not isinstance(offset, bool) else 0
    start = max(0, start)
    size = max_chars if isinstance(max_chars, int) and not isinstance(max_chars, bool) else 20000
    size = max(1, min(size, 200000))
    result = {"id": document_id, "source": doc["source"], "path": where(doc), "markdown": str(target),
              "sourceModified": doc.get("sourceModified"), "total": len(text), "offset": start, "text": text[start:start + size]}
    if start + size < len(text):
        result["next"] = start + size
    return result
