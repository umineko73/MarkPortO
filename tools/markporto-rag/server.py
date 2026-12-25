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

"""An MCP server that searches the chunks for RAG that MarkPortO writes (<name>_chunks.jsonl, FR-152).

The chunks of every *_chunks.jsonl under the folders of the configuration are kept in memory (no database). A search mixes a keyword
search (BM25 over pairs of characters and over words) with a search by meaning, when an embedding API (OpenAI compatible, such as LM
Studio or Ollama) can be reached. The source of each chunk (file, pages, headings, page images) is given by the server, not by the model.

Configuration (JSON): the file named by MARKPORTO_RAG_CONFIG, else %APPDATA%\\MarkPortO\\markporto-rag.json, else markporto-rag.json next
to this file. MARKPORTO_RAG_ROOT (folders separated by ';') replaces "roots". See markporto-rag.sample.json and README.md.

Start: uv run --no-project --with mcp --with numpy python server.py (numpy is optional: without it, the search by meaning is slower)
With --build-cache, it embeds the chunks that have no kept vectors yet, keeps them, and ends (no MCP): see build_cache().
"""
from __future__ import annotations

import atexit
import importlib
import importlib.util
import sys
import uuid
from pathlib import Path


def load_package() -> list:
    """The modules of the package next to this file (markporto_rag): build, cache, config, index, tools, vectors. Each load of this file
    has a configuration and an index of its own, as when the server was one file, also when two are loaded at once: the package is
    loaded under a name of its own, which is taken off sys.modules once loaded (the modules live as long as this file's module). The
    search path of the caller and a package of its own named markporto_rag are not touched."""
    folder = Path(__file__).resolve().parent / "markporto_rag"
    name = "markporto_rag_" + uuid.uuid4().hex
    spec = importlib.util.spec_from_file_location(name, folder / "__init__.py", submodule_search_locations=[str(folder)])
    package = importlib.util.module_from_spec(spec)
    sys.modules[name] = package
    try:
        spec.loader.exec_module(package)
        return [importlib.import_module(f"{name}.{m}") for m in ("build", "cache", "config", "index", "tools", "vectors")]
    finally:
        for m in [m for m in sys.modules if m == name or m.startswith(name + ".")]:
            del sys.modules[m]


build_module, cache_module, config_module, index_module, tools_module, vectors_module = load_package()
USAGE, build_cache = build_module.USAGE, build_module.build_cache
CACHE_MAGIC, cache_file, read_cache, write_cache = cache_module.CACHE_MAGIC, cache_module.cache_file, cache_module.read_cache, cache_module.write_cache
remove_old_temporary_files, rows_from_bytes = cache_module.remove_old_temporary_files, cache_module.rows_from_bytes
CACHE = config_module.CACHE
finish_writing = index_module.finish_writing
list_documents, mcp, read_chunk, search_docs = tools_module.list_documents, tools_module.mcp, tools_module.read_chunk, tools_module.search_docs
as_rows, pieces_of = vectors_module.as_rows, vectors_module.pieces_of


if __name__ == "__main__":
    arguments = sys.argv[1:]
    if arguments == ["--build-cache"]:
        atexit.register(finish_writing)
        remove_old_temporary_files()
        sys.exit(build_cache())
    if arguments:
        print(USAGE, file=sys.stderr)
        sys.exit(2)
    atexit.register(finish_writing)
    remove_old_temporary_files()
    index_module.start_looking()  # the first look at the folders begins before the first search
    mcp.run()
