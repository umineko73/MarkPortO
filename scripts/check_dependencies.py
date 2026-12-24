# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 umineko73
"""Check the vendored Mermaid bundle and the isolated RAG environment before packaging."""

import hashlib
import json
from concurrent.futures import ThreadPoolExecutor
from importlib import metadata
from pathlib import Path
from urllib.request import Request, urlopen

ROOT = Path(__file__).resolve().parents[1]
VERSION = "11.17.2"
# package/dist/mermaid.min.js from the integrity-checked npm tarball.
SHA256 = "581ed7d74bd9048d0e3a91363927d72ef22942d7722546b27f7cc29e35390eb8"


def check_mermaid():
    bundle = ROOT / "src/MarkPortO.App/Assets/mermaid/mermaid.min.js"
    if hashlib.sha256(bundle.read_bytes()).hexdigest() != SHA256:
        raise SystemExit("Mermaid bundle differs from the pinned npm file.")
    notices = (ROOT / "THIRD-PARTY-NOTICES.md").read_text(encoding="utf-8")
    if not any(line.startswith("| Mermaid ") and f"| {VERSION} |" in line for line in notices.splitlines()):
        raise SystemExit("Update the Mermaid version in THIRD-PARTY-NOTICES.md.")
    request = Request("https://registry.npmjs.org/-/npm/v1/security/advisories/bulk",
                      json.dumps({"mermaid": [VERSION]}).encode(), {"Content-Type": "application/json"})
    with urlopen(request, timeout=30) as response:
        advisories = json.load(response)
    if advisories != {}:
        raise SystemExit(f"Review npm advisories for Mermaid {VERSION}: {advisories}")
    print(f"Mermaid {VERSION}: bundle verified, no npm advisories reported.")


def check_python(package):
    name, version = package
    with urlopen(f"https://pypi.org/pypi/{name}/{version}/json", timeout=30) as response:
        issues = json.load(response)["vulnerabilities"]
    return [f"{name} {version}: {issue['id']}" for issue in issues if not issue.get("withdrawn")]


if __name__ == "__main__":
    check_mermaid()
    packages = {(dist.name, dist.version) for dist in metadata.distributions()}
    for required in ("mcp", "numpy"):
        metadata.version(required)
    with ThreadPoolExecutor(max_workers=5) as pool:
        findings = [item for result in pool.map(check_python, sorted(packages)) for item in result]
    if findings:
        raise SystemExit("\n".join(findings))
    print(f"Python: no active PyPI advisories reported for {len(packages)} resolved packages.")
