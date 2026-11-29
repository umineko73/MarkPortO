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

"""Regression checks for exact top-k selection and unread-file retries."""
import importlib.util
import json
import os
from pathlib import Path
import tempfile
import time
import statistics
import unittest
from unittest.mock import patch


class SearchPerformanceTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        root = Path(self.temp.name)
        config = root / 'config.json'
        config.write_text(json.dumps({'roots': [str(root)], 'embedding': {'enabled': False}}))
        with patch.dict(os.environ, {'MARKPORTO_RAG_CONFIG': str(config), 'MARKPORTO_RAG_ROOT': str(root)}):
            spec = importlib.util.spec_from_file_location('performance_server', Path(__file__).parents[1] / 'server.py')
            self.server = importlib.util.module_from_spec(spec)
            spec.loader.exec_module(self.server)

    def test_top_k_matches_full_sort_with_ties_and_filters(self):
        tools = self.server.tools_module
        np = tools.np
        if np is None:
            self.skipTest('numpy is required for this optimization')
        rng = np.random.default_rng(42)
        for size in (1, 49, 50, 51, 5000):
            for values in (np.zeros(size), rng.integers(-5, 6, size=size).astype(float)):
                index = tools.INDEX
                index.chunks = [{}] * size
                index.matrix = values.reshape(-1, 1).astype(np.float32)
                index.owner = np.arange(size)
                for chosen in (list(range(size)), list(range(size - 1, -1, -2))):
                    expected = sorted(chosen, key=lambda i: (values[i], i), reverse=True)[:50]
                    self.assertEqual(tools.semantic_ranks([1.0], chosen), {i: r for r, i in enumerate(expected)})

    def test_retry_does_not_read_unchanged_files_but_periodic_check_does(self):
        module = self.server.index_module
        path = Path(self.temp.name) / 'good_chunks.jsonl'
        path.write_text('')
        broken = Path(self.temp.name) / 'broken_chunks.jsonl'
        broken.write_bytes(b'\xff')
        index = module.INDEX
        with module.COND:
            index.refresh()
            original = Path.read_bytes
            def retry_read(p):
                self.assertNotEqual(p, path, 'unchanged file read during retry')
                return original(p)
            with patch.object(Path, 'read_bytes', retry_read):
                index.refresh()
            self.assertIn(str(broken), index.unread)
            index.recheck_at = 0
            original = Path.read_bytes
            reads = []
            def read(p):
                reads.append(p)
                return original(p)
            with patch.object(Path, 'read_bytes', read):
                index.refresh()
            self.assertIn(path, reads)

    def test_large_selection_matches_full_sort(self):
        tools = self.server.tools_module
        np = tools.np
        if np is None:
            self.skipTest('numpy required')
        size = 200000
        values = np.random.default_rng(73).normal(size=size).astype(np.float32)
        index = tools.INDEX
        index.chunks = [{}] * size
        index.matrix = values.reshape(-1, 1)
        index.owner = np.arange(size)
        chosen = list(range(size))
        times = [[], []]
        for _ in range(7):
            start = time.perf_counter()
            scores = np.round(values.astype(np.float64), 6)
            ids = np.asarray(chosen)
            expected = ids[np.lexsort((-ids, -scores))][:50]
            times[0].append(time.perf_counter() - start)
            start = time.perf_counter()
            actual = tools.semantic_ranks([1.0], chosen)
            times[1].append(time.perf_counter() - start)
            self.assertEqual(list(actual), list(expected))
        print('200k rows: full sort %.2f ms; semantic_ranks including scoring %.2f ms' %
              tuple(statistics.median(t) * 1000 for t in times))


if __name__ == '__main__':
    unittest.main()
