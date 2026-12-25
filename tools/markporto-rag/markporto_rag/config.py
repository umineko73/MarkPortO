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

"""The configuration: read once when the server starts, and the settings derived from it."""
from __future__ import annotations

import json
import math
import os
import sys
from pathlib import Path


SCHEMA_VERSION = 1  # the version of the lines of _chunks.jsonl that this server reads


HERE = Path(__file__).resolve().parent.parent  # the folder of server.py


DEFAULTS = {
    "roots": [],
    "embedding": {
        "enabled": True,
        "url": "http://localhost:1234/v1",
        "model": "text-embedding-multilingual-e5-small",
        "apiKeyEnv": "",
        "queryPrefix": "query: ",
        "passagePrefix": "passage: ",
        "queryParams": {},  # more of the request, for a question: {"input_type": "query"} for Voyage AI
        "passageParams": {},  # ... for the text of a chunk: {"input_type": "document"}
        "passageChars": 400,  # a chunk longer than this is embedded in parts of it (e5-small reads 512 tokens; a cloud model reads more)
        # "passageOverlap": the characters of the end of a part that the next one begins with; not written: 50, less for a short
        # passageChars
        "timeoutSeconds": 120,
        "retrySeconds": 30,
        "batchSize": 64,
        "waitSeconds": 10,
    },
    "rerank": {  # a model that puts the best results in order again (a cloud API: Voyage AI, Cohere, Jina ...); off by default
        "enabled": False,
        "url": "",
        "model": "",
        "apiKeyEnv": "",
        "candidates": 30,
        "timeoutSeconds": 30,
    },
    "cacheDir": "",
    "textChars": 1500,
    "readChars": 20000,  # read_chunk: the most text of the chunks around the one asked for
    "maxResults": 20,
    # the chunks nearest by meaning that a search takes (not every chunk: those far from the question are not results)
    "meaningCandidates": 50,
    "recheckSeconds": 300,  # the files are compared by their bytes this often too (a copy that keeps the size and the time); 0: never
    # a tool uses the index as it is and has the folders looked at again (in the background) when the last look ended this long ago;
    # 0: the folders are looked at by each tool, before it answers
    "scanSeconds": 10,
}


LOGGED: set[str] | None = None  # --build-cache: the lines already written (the index writes its warnings again at each change)


def log(*args):
    if LOGGED is not None:
        line = " ".join(str(a) for a in args)
        if line in LOGGED:
            return
        LOGGED.add(line)
    print(*args, file=sys.stderr, flush=True)


def config_path() -> Path | None:
    candidates = []
    if os.environ.get("MARKPORTO_RAG_CONFIG"):
        candidates.append(Path(os.environ["MARKPORTO_RAG_CONFIG"]))
    if os.environ.get("APPDATA"):
        candidates.append(Path(os.environ["APPDATA"]) / "MarkPortO" / "markporto-rag.json")
    candidates.append(HERE / "markporto-rag.json")
    return next((p for p in candidates if p.is_file()), None)


CONFIG_ERROR: str | None = None  # a configuration that could not be read: every tool says so


def load_config() -> dict:
    global CONFIG_ERROR
    config = json.loads(json.dumps(DEFAULTS))
    path = config_path()
    if path:
        try:
            given = json.loads(path.read_text(encoding="utf-8-sig"))
            if not isinstance(given, dict):
                raise ValueError("the top level is not an object { ... }")
            for key, value in given.items():
                if isinstance(value, dict) and isinstance(config.get(key), dict):
                    config[key].update(value)
                else:
                    config[key] = value
            if isinstance(config["roots"], str):  # one folder written without [ ]
                config["roots"] = [config["roots"]]
            if not isinstance(config.get("embedding"), dict):
                raise ValueError("\"embedding\" must be an object { ... }")
            if not isinstance(config.get("rerank"), dict):
                raise ValueError("\"rerank\" must be an object { ... }")
            log(f"markporto-rag: configuration {path}")
        except (OSError, ValueError) as ex:
            CONFIG_ERROR = f"The configuration {path} could not be read: {ex}"
            log("markporto-rag: " + CONFIG_ERROR)
            config = json.loads(json.dumps(DEFAULTS))
    if os.environ.get("MARKPORTO_RAG_ROOT"):
        config["roots"] = [p for p in os.environ["MARKPORTO_RAG_ROOT"].split(";") if p.strip()]
    return config


CONFIG = load_config()


ROOTS = [Path(os.path.expandvars(p)) for p in CONFIG["roots"]]


EMB = CONFIG["embedding"]


RERANK = CONFIG["rerank"]


CACHE = (Path(os.path.expandvars(CONFIG["cacheDir"])) if CONFIG["cacheDir"]
         else Path(os.environ.get("LOCALAPPDATA", str(Path.home()))) / "markporto-rag" / "cache")


def root_labels(roots: list[Path]) -> list[str]:
    """What goes before the key of a chunk for each folder searched, so that the same place in two folders gives two keys: nothing with
    one folder (the keys stay as they were), else the name of the folder ("out-2" and so on when two folders have the same name)."""
    if len(roots) < 2:
        return [""] * len(roots)
    labels: list[str] = []
    taken: set[str] = set()
    for r in roots:
        name = r.name or str(r).rstrip("\\/:") or "root"
        label, n = name, 1
        while label.lower() in taken:  # "out", "out", "out-2": the second is "out-3", not a second "out-2"
            n += 1
            label = f"{name}-{n}"
        taken.add(label.lower())
        labels.append(label)
    return labels


LABELS = root_labels(ROOTS)


def check_rerank_config() -> str | None:
    """What is wrong with the rerank part of the configuration (checked only when it is on), or None."""
    if not RERANK.get("enabled", False):
        return None
    for key in ("url", "model"):
        if not isinstance(RERANK.get(key), str) or not RERANK[key].strip():
            return f"rerank.{key} must be a text that is not empty"
    return None


def passage_overlap() -> int:
    """embedding.passageOverlap, or when it is not written 50 (a quarter of a shorter passageChars)."""
    return EMB["passageOverlap"] if "passageOverlap" in EMB else min(50, EMB["passageChars"] // 4)


def check_embedding_config() -> str | None:
    """What is wrong with the embedding part of the configuration (checked only when the embeddings are on), or None."""
    if not EMB.get("enabled", True):
        return None
    for key in ("url", "model", "queryPrefix", "passagePrefix"):
        if not isinstance(EMB.get(key), str):
            return f"embedding.{key} must be a text (\"...\")"
    if not EMB["url"].strip() or not EMB["model"].strip():
        return "embedding.url and embedding.model must not be empty"
    chars = EMB.get("passageChars")
    if not isinstance(chars, int) or isinstance(chars, bool) or chars < 1:
        return "embedding.passageChars must be a whole number of 1 or more"
    overlap = EMB.get("passageOverlap")
    if "passageOverlap" in EMB and (not isinstance(overlap, int) or isinstance(overlap, bool) or not (0 <= overlap < chars)):
        return "embedding.passageOverlap must be a whole number from 0 to less than passageChars"
    for key in ("queryParams", "passageParams"):
        if not isinstance(EMB.get(key), dict):
            return f"embedding.{key} must be an object {{ ... }}"
    timeout = EMB.get("timeoutSeconds")
    if isinstance(timeout, bool) or not isinstance(timeout, (int, float)) or not (0 < timeout < 1e6):
        return "embedding.timeoutSeconds must be a number of seconds above 0"
    return None


def batch_size() -> int:
    try:
        return min(max(int(EMB.get("batchSize", 64)), 1), 256)
    except (TypeError, ValueError, OverflowError):
        return 64


def wait_seconds() -> float:
    try:
        value = float(EMB.get("waitSeconds", 10))
    except (TypeError, ValueError, OverflowError):
        return 10.0
    return min(max(value, 0.0), 600.0) if math.isfinite(value) else 10.0


def background_retry_seconds() -> float:
    """The embedding thread tries the API again after retrySeconds, but never sooner than a second (retrySeconds 0 would ask it without
    end while it is down)."""
    return max(retry_seconds(), 1.0)


def retry_seconds() -> float:
    try:
        value = float(EMB.get("retrySeconds", 30))
    except (TypeError, ValueError, OverflowError):
        return 30.0
    return min(max(value, 0.0), 86400.0) if math.isfinite(value) else 30.0  # at most a day


def whole_setting(name: str, default: int, low: int, high: int) -> int:
    """A whole number of the configuration, kept between low and high; the default when it is not one."""
    value = CONFIG.get(name, default)
    if isinstance(value, bool) or not isinstance(value, (int, float)) or not math.isfinite(value):
        return default
    return int(min(max(value, low), high))


def whole_setting_of(section: dict, name: str, default: int, low: int, high: int) -> int:
    value = section.get(name, default)
    if isinstance(value, bool) or not isinstance(value, (int, float)) or not math.isfinite(value):
        return default
    return int(min(max(value, low), high))


def recheck_seconds() -> float:
    return float(whole_setting("recheckSeconds", 300, 0, 86400))


def scan_seconds() -> float:
    return float(whole_setting("scanSeconds", 10, 0, 86400))
