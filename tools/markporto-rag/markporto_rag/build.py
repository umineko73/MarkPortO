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

"""--build-cache: embeds the chunks that have no kept vectors yet, and ends."""
from __future__ import annotations

import sys
import time

from . import config
from .config import CACHE, CONFIG_ERROR, EMB, ROOTS
from .cache import KEEP_ERRORS
from .index import COND, INDEX, finish_writing


def build_cache(out=sys.stdout) -> int:
    """--build-cache: embeds every file that has no kept vectors yet and keeps them, as the server would, then ends (no MCP). The
    server started after it searches by meaning at once. The work is done by the embedding thread of the index, so the vectors and the
    kept files are the same as the server's; this only waits for it and tells how far it is. 0: every file has its vectors; 1: the
    embedding is off, the API could not be reached, or it answered as another model."""
    def say(text: str) -> None:
        print(text, file=out, flush=True)

    config.LOGGED = set()
    if CONFIG_ERROR:  # the defaults would be used instead: not what was meant to be built
        say("markporto-rag: " + CONFIG_ERROR)
        return 1
    if not EMB.get("enabled", True):
        say("markporto-rag: the embedding is off in the configuration (embedding.enabled is false); nothing to build.")
        return 1
    began = time.monotonic()
    code = 0
    with COND:
        INDEX.once = True
        INDEX.refresh()  # reads the files and the kept vectors; starts the embedding thread for the others
        files = [e for e in INDEX.ordered if e.chunks]
        to_make = {e.path for e in files if e.rows is None}
        say(f"markporto-rag: {len(files)} file(s) of chunks in {len(ROOTS)} folder(s): {len(to_make)} file(s) to embed, "
            f"{len(files) - len(to_make)} from the cache. API: {EMB['url']} ({EMB['model']}); kept in {CACHE}")
        for w in INDEX.warnings:
            say("  warning: " + w)
        # Folders that are not there and files that could not be read: the others are embedded, but it is not a success.
        missing = (list(INDEX.scan_warnings) + list(INDEX.unread.values())
                   + [w for e in INDEX.ordered if not e.chunks for w in e.warnings])  # no chunk read from it (review R2-04)
        shown = None
        while True:
            now = time.monotonic()
            waiting = [e for e in INDEX.ordered if e.chunks and e.rows is None]
            made = len(to_make) - len([e for e in waiting if e.path in to_make])
            if (made, INDEX.pending) != shown:
                shown = (made, INDEX.pending)
                if to_make:
                    say(f"  {made} of {len(to_make)} file(s) embedded ({INDEX.pending} part(s) of chunks left)")
            if not waiting and not INDEX.mixed:
                break
            if now < INDEX.api_down_until:
                say(f"markporto-rag: the embedding API could not be reached ({EMB['url']}, model {EMB['model']}); "
                    "is it started, and is the model loaded? The files embedded so far are kept.")
                code = 1
                break
            # A file that failed in this run (another model, vectors that are not numbers) counts as failed, though the embedding
            # thread would try it again: waiting for its retry time could go on for ever with a slow API (review R1-02).
            stopped = [e for e in waiting if e.embed_warning]
            if waiting and len(stopped) == len(waiting):
                by_reason: dict[str, list[str]] = {}
                for e in stopped:
                    by_reason.setdefault(e.embed_warning or "not embedded", []).append(e.path)
                for reason, paths in by_reason.items():
                    say(f"  {len(paths)} file(s): {reason}")
                say("markporto-rag: some files could not be embedded (see above); the files embedded so far are kept.")
                code = 1
                break
            if INDEX.mixed and INDEX.retry_at:
                say("markporto-rag: the embedding API answered with vectors of two models; see the warning above. Nothing more is built.")
                code = 1
                break
            COND.wait(timeout=1.0)
    if not finish_writing(limit=600.0):
        say("markporto-rag: the kept files were still being written after 10 minutes (a slow shared folder?); not all are kept.")
        code = 1
    if KEEP_ERRORS:
        for e in KEEP_ERRORS[:10]:
            say("  " + e)
        say(f"markporto-rag: the embeddings of {len(KEEP_ERRORS)} file(s) could not be kept in {CACHE}; they are embedded again next time.")
        code = 1
    if missing:
        for w in missing:
            say("  " + w)
        say("markporto-rag: some folders or files could not be read (see above); the others are embedded.")
        code = 1
    say(f"markporto-rag: {'done' if code == 0 else 'stopped'} in {time.monotonic() - began:.1f} s.")
    return code


USAGE = """usage: server.py [--build-cache]
  (no argument)   run the MCP server on stdin and stdout (as Claude Code and other tools start it)
  --build-cache   embed the chunks that have no kept vectors yet, keep them, and end (exit 0: done, 1: not all embedded)"""
