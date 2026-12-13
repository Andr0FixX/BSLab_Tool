#!/usr/bin/env python3
"""Build loaders/spd/loader_manifest.json from the real files in the repo.

The script reads the GitHub tree of the repository, downloads every loader
file under loaders/spd/<chipset>/<device>/, computes its SHA256 from the real
bytes and writes the manifest. Nothing is guessed: a file that cannot be
downloaded stops the run with an error.

Usage:
    python scripts/generate_loader_manifest.py [--repo OWNER/NAME] [--branch main]
"""

from __future__ import annotations

import argparse
import hashlib
import json
import pathlib
import tempfile
import sys
import urllib.parse
import urllib.request
from concurrent.futures import ThreadPoolExecutor
from datetime import date

API = "https://api.github.com/repos/{repo}/git/trees/{branch}?recursive=1"
RAW = "https://raw.githubusercontent.com/{repo}/{branch}/{path}"
PREFIX = "loaders/spd/"
MANIFEST_PATH = "loaders/spd/loader_manifest.json"
LOCAL_COPY = "resources/loaders/spd/loader_manifest.json"


def fetch(url: str, timeout: int = 180) -> bytes:
    request = urllib.request.Request(url, headers={"User-Agent": "BSLabTool-manifest"})
    with urllib.request.urlopen(request, timeout=timeout) as response:
        return response.read()


def download(url: str) -> bytes:
    """Fetch with 3 tries, so one slow socket cannot fail the whole run."""
    last: Exception | None = None
    for attempt in range(3):
        try:
            return fetch(url)
        except Exception as error:  # noqa: BLE001 - the real error is re-raised below
            last = error
            print(f"retry {attempt + 1}/3 {url}: {error}", file=sys.stderr)
    raise SystemExit(f"download failed: {url}: {last}")


def list_files(repo: str, branch: str) -> list[str]:
    tree = json.loads(fetch(API.format(repo=repo, branch=branch)))
    if tree.get("truncated"):
        raise SystemExit("GitHub tree is truncated, cannot list every file.")
    return sorted(
        item["path"]
        for item in tree["tree"]
        if item["type"] == "blob"
        and item["path"].startswith(PREFIX)
        and item["path"].endswith(".bin")
    )


CACHE_ROOT = pathlib.Path(tempfile.gettempdir()) / "bslab_loader_cache"


def cached_download(path: str, url: str) -> bytes:
    """A second run reads the saved bytes instead of the network."""
    CACHE_ROOT.mkdir(parents=True, exist_ok=True)
    cache_file = CACHE_ROOT / path.replace("/", "__")
    if cache_file.exists() and cache_file.stat().st_size > 0:
        return cache_file.read_bytes()
    data = download(url)
    cache_file.write_bytes(data)
    return data


def hash_one(repo: str, branch: str, path: str) -> tuple[str, str, int]:
    url = RAW.format(repo=repo, branch=branch, path=urllib.parse.quote(path))
    data = cached_download(path, url)
    if not data:
        raise SystemExit(f"{path}: download returned 0 bytes")
    return path, hashlib.sha256(data).hexdigest().upper(), len(data)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--repo", default="Andr0FixX/BSLab_Tool")
    parser.add_argument("--branch", default="main")
    args = parser.parse_args()

    paths = list_files(args.repo, args.branch)
    if not paths:
        raise SystemExit("No loader file found under " + PREFIX)

    with ThreadPoolExecutor(max_workers=8) as pool:
        results = list(pool.map(lambda p: hash_one(args.repo, args.branch, p), paths))

    devices: dict[tuple[str, str], list[dict]] = {}
    for path, sha256, size in results:
        parts = path[len(PREFIX):].split("/")
        if len(parts) != 3:
            print(f"skip {path}: expected <chipset>/<device>/<file>", file=sys.stderr)
            continue
        chipset, device, name = parts
        devices.setdefault((chipset, device), []).append(
            {"name": name, "size": size, "sha256": sha256}
        )

    manifest = {
        "version": 2,
        "updated": date.today().isoformat(),
        "base": f"https://raw.githubusercontent.com/{args.repo}/{args.branch}/{PREFIX}",
        "devices": [
            {
                "chipset": chipset,
                "device": device,
                "files": sorted(files, key=lambda f: f["name"]),
            }
            for (chipset, device), files in sorted(devices.items())
        ],
    }

    text = json.dumps(manifest, indent=2) + "\n"
    for target in (MANIFEST_PATH, LOCAL_COPY):
        with open(target, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(text)
        print(f"wrote {target}")

    total = sum(len(files) for files in devices.values())
    print(f"{len(devices)} devices, {total} files")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
