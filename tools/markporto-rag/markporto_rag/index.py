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

"""The index of the chunks in memory (keywords and vectors) and the thread that embeds them."""
from __future__ import annotations

import contextlib
import hashlib
import json
import os
import threading
import time
from collections import Counter
from pathlib import Path

from . import config as config_module
from .config import (EMB, LABELS, ROOTS, background_retry_seconds, batch_size, log, passage_overlap, recheck_seconds, scan_seconds,
                     wait_seconds)
from .vectors import OtherModel, as_rows, embed, fullest, normalized, np, pieces_of, rows_dim, same_model, valid_vectors
from .cache import KEEP_ERRORS, cache_slot, embedding_signature, find_kept, write_cache
from .chunks import parse, tokens



def of_two_models(names: set[str]) -> bool:
    """Whether the vectors are of two models, by the names the API answered with ("a/e5" and "e5" are the same model)."""
    return any(not same_model(x, y) for x in names for y in names)


# ---- reading ----------------------------------------------------------------


class Entry:
    """One *_chunks.jsonl as it was read: its chunks, their keywords (an inverted index of the file) and their vectors when there are."""

    def __init__(self, path: str, stamp: tuple, read_hash: str, chunks: list[dict], warnings: list[str]):
        self.path = path
        self.stamp = stamp
        self.chunks = chunks
        self.warnings = warnings
        if EMB.get("enabled", True):
            signature = embedding_signature()
            # The kept file of this file for these settings: two configurations that share cacheDir (another URL, model or prefix) keep
            # their own files instead of writing over each other's (until 0.4.7 it was named by the path alone: PCs that wrote LM Studio
            # as "localhost" and as its address took turns, and each start embedded everything again).
            self.cache_key = cache_slot(path) + "\n" + signature.decode()
        else:  # keywords only: the embedding part of the configuration is not looked at
            self.digest = self.cache_key = ""
        terms = [Counter(tokens(" ".join(c["headings"]) + "\n" + c["text"])) for c in chunks]
        self.lengths = [sum(t.values()) for t in terms]
        self.postings: dict[str, list[tuple[int, int]]] = {}
        for j, t in enumerate(terms):
            for term, tf in t.items():
                self.postings.setdefault(term, []).append((j, tf))
        self.df = Counter({term: len(p) for term, p in self.postings.items()})
        self.offset = 0
        self.rows = None  # the normalized vectors of the chunks, when they are all there
        self.model: str | None = None  # the model that made them, as the API said it
        self.done = 0  # chunks of a large file embedded so far (its batches), for the progress
        self.read_hash = read_hash  # the hash of the bytes it was read from
        self.retry_at = 0.0  # answered by another model: asked for again (this file alone) after this
        self.embed_warning: str | None = None  # why its embeddings could not be made (goes with the file)
        # The parts of the chunks that are embedded (a long chunk in several, each with its headings): which chunk each is of.
        self.parts: list[str] = []
        self.owner: list[int] = []
        if EMB.get("enabled", True):
            for j, c in enumerate(chunks):
                if isinstance(c.get("searchText"), str) and c["searchText"].strip():
                    # MarkPortO wrote the text to embed (the headings and the text, cut to its budget): it is sent as it is, in one part.
                    self.parts.append(EMB["passagePrefix"] + c["searchText"])
                    self.owner.append(j)
                    continue
                for part in pieces_of(c["text"], EMB["passageChars"], passage_overlap()):
                    self.parts.append(EMB["passagePrefix"] + " > ".join(c["headings"]) + "\n" + part)
                    self.owner.append(j)
            # The digest of the vectors: of the texts sent to the API (and the settings), not of the bytes of the file. A file converted
            # again with the same text (only the time of the document or another field changed) keeps its vectors.
            self.digest = hashlib.sha1(b"texts\n" + json.dumps(self.parts, ensure_ascii=False).encode() + signature).hexdigest()
        self.count = len(self.parts)  # the vectors of the file
        # A file with the text to embed (searchText) was not embedded like this by an earlier version: its kept vectors are not used.
        self.has_search_text = any(isinstance(c.get("searchText"), str) for c in chunks)

    def texts(self) -> list[str]:
        return self.parts


class Index:
    """The index of the documents. COND guards it: the tools hold it while they run (and give it up only while a search waits for the
    embeddings), and the embedding thread takes it to pick files and to keep their vectors, not while it waits for the API. TOOLS keeps
    the tools one at a time, so a search that waits for the embeddings still answers from the index it began with."""

    def __init__(self):
        self.scanned: dict[str, tuple] | None = None  # path -> (mtime, size) of the last scan; None: not scanned yet
        self.entries: dict[str, Entry] = {}
        self.ordered: list[Entry] = []
        self.unread: dict[str, str] = {}  # path -> warning: could not be read (locked a moment); read again at each refresh
        self.scan_warnings: list[str] = []
        self.warnings: list[str] = []
        self.chunks: list[dict] = []
        self.by_key: dict[str, dict] = {}
        self.df: Counter = Counter()
        self.total_len = 0
        self.avg = 1.0
        self.matrix = None
        self.matrix_dirty = True
        self.embedding_ok = False
        self.pending = 0  # chunks without vectors yet
        self.dimension: int | None = None
        self.answered: str | None = None  # the model that made the vectors kept, as the API said it (None: it did not say)
        self.mixed = False  # vectors of two models (names or dimensions): made again without the cache, now and after retrySeconds
        self.retry_at = 0.0  # when vectors of two models are made again (0: not waiting)
        self.remade = False  # the vectors of two models were made again once already; still mixed: wait retry_at
        self.question_remade_at: float | None = None  # the documents were made again for a question of another model, then
        self.writing = 0  # kept files being written (waited for at the end)
        # the API could not be reached: no call to it (documents or questions) before this; files changing keep it
        self.api_down_until = 0.0
        self.worker: threading.Thread | None = None
        self.owner = None  # the chunk (in self.chunks) of each row of self.matrix
        self.parts_total = 0  # the vectors of all the files
        self.once = False  # --build-cache: a file that could not be embedded is not tried again (the others get their turn)
        self.recheck_at = 0.0  # the files are compared by their bytes then (recheckSeconds), though their size and time are the same
        self.looker: threading.Thread | None = None  # the thread of the last look at the folders (scanSeconds above 0)
        self.looking = False  # a look is under way
        self.looked_at = 0.0  # when the last look ended
        self.looks = 0  # the looks ended (the tools wait for the first)

    def files(self) -> tuple[list[Path], list[str]]:
        found: dict[str, Path] = {}
        warnings = []
        for root in ROOTS:
            if not root.is_dir():
                warnings.append(f"{root}: not a folder that is there; not searched")
                continue
            for p in root.rglob("*_chunks.jsonl"):
                if ".markporto" not in p.parts:
                    found.setdefault(os.path.normcase(str(p.resolve())), p)  # roots inside one another: each file once
        return sorted(found.values()), warnings

    def refresh(self):
        """Looks at the folders and reads the files that changed, now, holding COND (the tools when scanSeconds is 0, --build-cache)."""
        self.apply(self.look(self.known()))
        self.evaluate()

    def known(self) -> tuple:
        """What a look at the folders starts from, taken holding COND: the stamp and the hash of each file read, the files that could
        not be read, the last scan, and whether the bytes are compared this time (recheckSeconds)."""
        now = time.monotonic()
        recheck = recheck_seconds()
        bytes_too = recheck > 0 and now >= self.recheck_at
        if bytes_too:
            self.recheck_at = now + recheck
        return {p: (e.stamp, e.read_hash) for p, e in self.entries.items()}, set(self.unread), self.scanned, bytes_too

    def look(self, known: tuple) -> tuple:
        """Finds the files of the folders and reads those that changed since known, without changing the index (the work that takes
        time on a network folder: it can be done without COND). (the scan, its warnings, path -> the Entry read or why it could not be)."""
        read, unread, before, bytes_too = known
        files, warnings = self.files()
        scanned: dict[str, tuple] = {}
        for p in files:
            try:
                st = p.stat()
                scanned[str(p)] = (st.st_mtime_ns, st.st_size, st.st_dev, st.st_ino)  # a file replaced keeping size and time has another id
            except OSError:  # gone since it was found
                pass
        files_changed = scanned != before
        got: dict[str, Entry | str] = {}
        if files_changed or unread or bytes_too:
            for path, stamp in scanned.items():
                old = read.get(path)
                if old is not None and old[0] == stamp and path not in unread:
                    if not files_changed and not bytes_too:
                        continue  # only unread files are being retried; the others have not changed
                    # Written over with its size and time kept (a copy that keeps the time): the bytes tell.
                    try:
                        if hashlib.sha1(Path(path).read_bytes()).hexdigest() == old[1]:
                            continue
                    except OSError:
                        continue
                try:
                    got[path] = self.read(Path(path), stamp)
                except Exception as ex:  # whatever is wrong with one file, the others are read and the index stays whole
                    got[path] = f"{path}: could not be read ({ex!r}); skipped"
        return scanned, warnings, got

    def apply(self, looked: tuple) -> None:
        """Puts what look() found into the index (holding COND)."""
        scanned, self.scan_warnings, got = looked
        changed = False
        try:
            for path in [p for p in self.entries if p not in scanned]:
                self.remove(path)
                changed = True
            for path in [p for p in self.unread if p not in scanned]:
                del self.unread[path]
            for path, entry in got.items():
                if isinstance(entry, str):
                    self.unread[path] = entry
                    entry = None
                else:
                    self.unread.pop(path, None)
                if path in self.entries:
                    self.remove(path)
                    changed = True
                if entry is not None:
                    self.add(entry)
                    changed = True
            self.scanned = scanned
        finally:
            if changed:  # the files changed so far are in the index, though a later one failed
                self.rebuild()

    def ready(self) -> None:
        """Called by the tools (holding COND) before they read the index. scanSeconds 0: the folders are looked at now, as each tool
        did before 0.4.19. Else the index is used as it is, and the folders are looked at again in the background when the last
        look ended scanSeconds ago or more; a tool does not wait for it (thousands of files on a network folder take seconds), only for the
        first look after the start."""
        every = scan_seconds()
        if every <= 0:
            self.refresh()
            return
        if not self.looking and (self.looker is None or self.scanned is None or time.monotonic() >= self.looked_at + every):
            self.start_looking()  # the first look, a look again after a look that failed, or after scanSeconds
        while self.looks == 0:
            COND.wait()
        self.evaluate()

    def start_looking(self) -> None:
        """Starts a look at the folders in a thread of its own (holding COND), which ends with the look: no thread is kept between the
        looks, so a server loaded in a process and let go is freed."""
        self.looking = True
        self.looker = threading.Thread(target=self.look_in_thread, name="markporto-rag-look", daemon=True)
        self.looker.start()

    def look_in_thread(self) -> None:
        with COND:
            self.look_once()

    def look_once(self) -> None:
        """One look (holding COND): finds and reads the files that changed without COND, and takes it again only
        to put them into the index."""
        looked = None
        try:
            known = self.known()
            with released():
                looked = self.look(known)
        except Exception as ex:  # a network folder gone a moment: the index stays as it was, and is looked at again later
            log(f"markporto-rag: the folders could not be looked at ({ex!r})")
            if self.scanned is None:
                self.scan_warnings = [f"The folders could not be looked at ({ex!r}); they are looked at again at the next tool call"]
        try:
            if looked is not None:
                self.apply(looked)
        finally:
            self.looking = False
            self.looked_at = time.monotonic()
            self.looks += 1
            self.evaluate()  # also wakes the tools waiting for the first look

    def read(self, path: Path, stamp: tuple) -> Entry | str:
        """The Entry of a file, or why it could not be read. Changes nothing in the index (it can be called without COND)."""
        root_index = max((i for i, r in enumerate(ROOTS) if path.is_relative_to(r)), key=lambda i: len(ROOTS[i].parts), default=None)
        rel = path.relative_to(ROOTS[root_index]).as_posix() if root_index is not None else path.name
        label = LABELS[root_index] if root_index is not None else ""
        # the document part of the keys: one for each file, though two folders have the same place
        base = f"{label}/{rel}" if label else rel
        try:
            raw = path.read_bytes()
            lines = raw.decode("utf-8-sig").splitlines()
        except (OSError, UnicodeDecodeError) as ex:
            return f"{path}: could not be read ({ex}); skipped"
        chunks, warnings = parse(path, lines, base, rel)
        entry = Entry(str(path), stamp, hashlib.sha1(raw).hexdigest(), chunks, warnings)
        if chunks and EMB.get("enabled", True):
            kept = find_kept(entry)
            if kept is not None:
                entry.rows, entry.model = kept
        return entry


    def add(self, e: Entry):
        self.entries[e.path] = e
        self.df.update(e.df)
        self.total_len += sum(e.lengths)

    def remove(self, path: str):
        e = self.entries.pop(path)
        self.df.subtract(e.df)
        self.total_len -= sum(e.lengths)

    def rebuild(self):
        self.ordered = [self.entries[p] for p in sorted(self.entries, key=Path)]  # as files() orders them (on Windows, without case)
        chunks: list[dict] = []
        for e in self.ordered:
            e.offset = len(chunks)
            chunks += e.chunks
        self.chunks = chunks
        self.by_key = {c["key"]: c for c in chunks}
        self.df = Counter({t: n for t, n in self.df.items() if n > 0})  # the terms that are no longer anywhere go
        self.avg = self.total_len / len(chunks) if chunks else 1.0
        self.matrix = None  # made again from the rows of the files that are there now
        self.matrix_dirty = True

    def remake_all(self):
        """The vectors are made again by the model that answers now, not taken from what was kept."""
        for e in self.ordered:
            e.rows = None
            e.model = None
            e.done = 0
        self.matrix = None
        self.matrix_dirty = True

    def evaluate(self):
        """Whether the search by meaning can be used now; starts the embedding thread when some chunks have no vectors."""
        enabled = EMB.get("enabled", True)
        with_rows = [e for e in self.ordered if e.chunks and e.rows is not None]
        names = {e.model for e in with_rows if e.model}
        dims = {rows_dim(e.rows) for e in with_rows}
        mixed = enabled and (of_two_models(names) or len(dims) > 1)
        if enabled and not self.without_vectors() and self.remake_if_mixed(mixed):
            names, dims, mixed = set(), set(), False
        self.mixed = mixed
        pending = self.without_vectors() if enabled else []
        self.count_pending()
        self.parts_total = sum(e.count for e in self.ordered) if enabled else 0
        self.embedding_ok = enabled and bool(self.chunks) and not pending and not mixed
        self.dimension = next(iter(dims)) if len(dims) == 1 else None
        self.answered = fullest(names) if self.embedding_ok else None
        self.make_matrix()
        self.gather_warnings(pending, names, dims, mixed)
        if pending and (self.worker is None or not self.worker.is_alive()):
            self.worker = threading.Thread(target=self.work, name="markporto-rag-embed", daemon=True)
            self.worker.start()
        COND.notify_all()

    def remake_if_mixed(self, mixed: bool) -> bool:
        """Called when every file has its vectors. Vectors of two models (the API answered as another one for a while): all are made
        again by the model that answers now; if they are still of two models, again after retrySeconds counted from now (never sooner
        than a second), by the thread itself. True: they are made again now."""
        if not mixed:
            self.remade = False
            self.retry_at = 0.0
            return False
        now = time.monotonic()
        if not self.remade or (self.retry_at and now >= self.retry_at):
            self.remade = True
            self.retry_at = 0.0
            self.remake_all()
            return True
        if not self.retry_at:
            self.retry_at = now + background_retry_seconds()
        return False

    def make_matrix(self) -> None:
        """The vectors of all the chunks in one matrix, made again when a file changed; none while the search by meaning is off."""
        if not self.embedding_ok:
            self.matrix = None
            self.owner = None
        elif self.matrix_dirty or self.matrix is None:
            parts = [e.rows for e in self.ordered if e.chunks]
            self.matrix = np.vstack(parts) if np is not None else [r for p in parts for r in p]
            owner = [e.offset + j for e in self.ordered if e.chunks for j in e.owner]
            self.owner = np.asarray(owner, dtype=np.int64) if np is not None else owner
            self.matrix_dirty = False

    def gather_warnings(self, pending: list[Entry], names: set[str], dims: set[int], mixed: bool) -> None:
        """The warnings of the files and of the embeddings; logged when they change."""
        warnings = (list(self.scan_warnings) + [w for e in self.ordered for w in e.warnings] + list(self.unread.values())
                    + [e.embed_warning for e in pending if e.embed_warning])
        if len(dims) > 1:
            warnings.append(f"the embeddings have different dimensions {sorted(dims)}; the search by meaning is off")
        elif mixed:  # two models of the same dimension ("a/e5", "b/e5") do not go together either
            warnings.append(f"the embeddings were made by different models {sorted(names)}; the search by meaning is off")
        if warnings != self.warnings:
            for w in warnings:
                log("markporto-rag: " + w)
        self.warnings = warnings

    def work(self):
        """The embedding thread: a pack of small files, or one large file batch by batch, without holding COND while the API works."""
        with COND:
            while True:
                now = time.monotonic()
                pack = self.next_pack() if EMB.get("enabled", True) else []
                if not pack and self.mixed and self.retry_at:  # vectors of two models: made again at retry_at, without a tool call
                    if now < self.retry_at:
                        COND.wait(timeout=self.retry_at - now)
                        continue
                    self.evaluate()  # made again now, if every file has its vectors
                    if self.next_pack():
                        continue
                    # Not yet: some files wait for their own retry (another model answered them).
                    self.wait_for_a_retry(now)
                    continue
                if not pack:
                    self.wait_for_a_retry(now)
                    continue
                if now < self.api_down_until:
                    COND.wait(timeout=self.api_down_until - now)
                    continue
                try:
                    self.embed_pack(pack)
                except Exception as ex:  # a fault of this thread: not to stop the embeddings for good, nor a search waiting for them
                    log(f"markporto-rag: the embedding thread failed ({ex!r})")
                    self.api_down_until = time.monotonic() + background_retry_seconds()
                self.evaluate()

    def embed_pack(self, pack: list[Entry]) -> None:
        """Embeds the files of a pack (called with COND held; gives it up while the API works). A file read again or gone meanwhile is
        dropped between batches, so the old text of a large file is not sent on."""
        answered = self.ask_api(pack)
        if answered is None:
            return
        got, models = answered
        del answered
        sizes = [e.count for e in pack]
        with released():  # a large file takes a moment: a search waiting for it answers meanwhile
            prepared = self.prepare(sizes, got, models)
            del got  # the vectors as the API gave them (a large file has many) go before COND is taken again
        if prepared is None:
            self.wait_again(pack, f"the embedding API answered with the models {sorted(models)} or vectors of different dimensions; "
                                  "the search by meaning is off")
            return
        self.keep(pack, prepared, fullest(models))

    def wait_again(self, pack: list[Entry], warning: str) -> None:
        """These files are not embedded now: why (goes with the file), and asked for again after the retry time (the API answers: the
        others and the questions go on). What was made of them is dropped: all of it is asked for again."""
        for e in pack:
            e.embed_warning = warning
            e.done = 0
            e.retry_at = time.monotonic() + background_retry_seconds()

    def ask_api(self, pack: list[Entry]) -> tuple[list[list[float]], set[str]] | None:
        """The vectors of the texts of a pack, batch by batch, and the models that answered; None when they are not all there (the API
        could not be reached or answered as another model, or a file was read again or is gone)."""
        size = batch_size()
        texts = [t for e in pack for t in e.texts()]
        got: list[list[float]] = []
        models: set[str] = set()
        for start in range(0, len(texts), size):
            if any(self.entries.get(e.path) is not e for e in pack):
                return None  # read again or gone: the next pack takes what is there now
            try:
                with released():
                    part, by = embed(texts[start:start + size], EMB["passageParams"])
            except OtherModel as ex:  # vectors of another model would be kept as if they were of this one
                self.wait_again(pack, str(ex) + "; the search by meaning is off")
                return None
            except Exception as ex:  # no embeddings: the keyword search alone, and the API is tried again later
                log(f"markporto-rag: no embeddings ({ex})")
                for e in pack:
                    e.done = 0
                self.api_down_until = time.monotonic() + background_retry_seconds()
                return None
            got += part
            if by:
                models.add(by)
            if len(pack) == 1 and self.entries.get(pack[0].path) is pack[0]:
                pack[0].done = len(got)  # the progress of a large file, seen by a search waiting for it
                self.count_pending()
                COND.notify_all()
        return got, models

    @staticmethod
    def prepare(sizes: list[int], got: list[list[float]], models: set[str]) -> list | None:
        """The rows of each file of a pack, of these sizes (None for a file with a vector that is not of numbers), or None when the
        vectors are of two models or of different dimensions. Called without COND."""
        if of_two_models(models) or not valid_vectors(got, sum(sizes)):
            return None
        prepared = []
        start = 0
        for n in sizes:
            norm = [normalized(v) for v in got[start:start + n]]
            start += n
            prepared.append(as_rows(norm) if all(v is not None for v in norm) else None)
        return prepared

    def keep(self, pack: list[Entry], prepared: list, model: str | None) -> None:
        """Gives the files of the pack their rows, and writes them to the cache (without COND: a search waiting for the embeddings
        answers meanwhile)."""
        to_keep = []
        for e, rows in zip(pack, prepared):
            e.done = 0
            if self.entries.get(e.path) is not e:  # read again (changed) while the API worked: embedded again
                continue
            if rows is None:
                e.embed_warning = "the embedding API gave a vector that is not of numbers; the search by meaning is off"
                e.retry_at = time.monotonic() + background_retry_seconds()
                continue
            e.rows = rows
            e.model = model
            e.embed_warning = None
            self.matrix_dirty = True
            to_keep.append((e.cache_key, e.digest, model, e.rows))
        if not to_keep:
            return
        self.evaluate()
        self.writing += 1
        try:
            with released():
                for key, digest, m, rows in to_keep:
                    try:
                        write_cache(key, digest, m, rows)
                    except OSError as ex:
                        KEEP_ERRORS.append(f"{key.splitlines()[0]}: {ex}")
                        log(f"markporto-rag: the embeddings could not be kept ({ex})")
        finally:
            self.writing -= 1
            COND.notify_all()

    def without_vectors(self) -> list[Entry]:
        """The files with chunks that have no vectors yet."""
        return [e for e in self.ordered if e.chunks and e.rows is None]

    def unreadable(self) -> list[str]:
        """Why folders or files could not be read: a folder that is not there, a file that could not be read or that has no chunk."""
        return list(self.scan_warnings) + list(self.unread.values()) + [w for e in self.ordered if not e.chunks for w in e.warnings]

    def wait_for_a_retry(self, now: float) -> None:
        """Waits (giving up COND) for the first file whose retry time comes (another model answered it), or for a tool."""
        waiting = [e.retry_at for e in self.without_vectors() if e.retry_at > now]
        COND.wait(timeout=(min(waiting) - now) if waiting else None)

    def count_pending(self) -> None:
        enabled = EMB.get("enabled", True)
        self.pending = sum(e.count - e.done for e in self.without_vectors()) if enabled else 0

    def next_pack(self) -> list[Entry]:
        """The next files to embed: small files are packed into one request of up to batchSize chunks (the API takes about as long for
        one chunk as for many: LM Studio about 2 s a request); a large file goes alone, in batches."""
        size = batch_size()
        pack: list[Entry] = []
        total = 0
        now = time.monotonic()
        for e in self.ordered:
            if not e.chunks or e.rows is not None or now < e.retry_at or (self.once and e.embed_warning):
                continue
            if pack and total + e.count > size:
                break
            pack.append(e)
            total += e.count
            if total >= size:
                break
        return pack

    def wait_for_embeddings(self) -> None:
        """A search waits a little (waitSeconds) for the chunks being embedded, so that a few new ones are searched by meaning too; with
        many, it answers by keywords and says how far the embedding is. The other tools wait for the search (TOOLS)."""
        deadline = time.monotonic() + wait_seconds()
        while True:
            now = time.monotonic()
            if not (self.pending and now >= self.api_down_until and EMB.get("enabled", True)) or now >= deadline:
                return
            COND.wait(timeout=deadline - now)


COND = threading.Condition()  # the index: the tools and the embedding thread


TOOLS = threading.Lock()  # the tools, one at a time (a search that waits for the embeddings gives up COND, not TOOLS)


def start_looking() -> None:
    """The server starts: the first look at the folders begins now (scanSeconds above 0), so that it is done or under way when the first
    tool is called."""
    with COND:
        # A configuration that is wrong is not used by a tool (no_roots says so): nothing is read for it, nor embedded.
        if config_module.CONFIG_ERROR or config_module.check_embedding_config() or config_module.check_rerank_config():
            return
        if scan_seconds() > 0 and INDEX.looker is None:
            INDEX.start_looking()


@contextlib.contextmanager
def released():
    """COND given up for a while (the API works, vectors are prepared or written), and taken again after it, also on an error."""
    COND.release()
    try:
        yield
    finally:
        COND.acquire()


INDEX = Index()


def finish_writing(limit: float = 10.0) -> bool:
    """At the end of the server, the kept files being written are finished (else a vector made by the API would be made again).
    False: some were still being written when the time was up."""
    deadline = time.monotonic() + limit
    with COND:
        while INDEX.writing and time.monotonic() < deadline:
            COND.wait(timeout=deadline - time.monotonic())
        return not INDEX.writing
