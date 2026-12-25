#!/usr/bin/env python3
"""Generate resources/loaders/mtk/loader_manifest.json for the cloud loader.

Walks resources/loaders/mtk and emits one entry per file with sha256, size and
a repo-relative path (mtk/...). The manifest is published at
resources/loaders/mtk/loader_manifest.json and consumed by CloudLoaderSyncService.

Usage:
    python scripts/generate_mtk_manifest.py            # regenerate
    python scripts/generate_mtk_manifest.py --check     # verify up-to-date (exit 1 if stale)
"""
import argparse
import hashlib
import json
import os
import sys

REPO_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MTK_ROOT = os.path.join(REPO_ROOT, "resources", "loaders", "mtk")
BASE_URL = "https://raw.githubusercontent.com/Andr0FixX/BSLab_Tool/main/resources/loaders"
OUT_FILE = os.path.join(MTK_ROOT, "loader_manifest.json")


def sha256_file(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(65536), b""):
            h.update(chunk)
    return h.hexdigest().lower()


def build():
    entries = []
    for dirpath, _, files in os.walk(MTK_ROOT):
        for fn in sorted(files):
            full = os.path.join(dirpath, fn)
            if fn == "loader_manifest.json":
                continue
            rel_to_mtk = os.path.relpath(full, MTK_ROOT).replace(os.sep, "/")
            rel = "mtk/" + rel_to_mtk
            entries.append({
                "chipset": "mtk",
                "file": fn,
                "path": rel,
                "size_bytes": os.path.getsize(full),
                "sha256": sha256_file(full),
            })
    # stable order: by path
    entries.sort(key=lambda e: e["path"])
    return {"base": BASE_URL, "loaders": entries}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--check", action="store_true", help="verify manifest is up to date")
    args = ap.parse_args()

    manifest = build()
    text = json.dumps(manifest, indent=2, ensure_ascii=False) + "\n"

    if args.check:
        if not os.path.exists(OUT_FILE):
            print("MISSING: " + OUT_FILE, file=sys.stderr)
            sys.exit(1)
        with open(OUT_FILE, encoding="utf-8") as f:
            existing = f.read()
        if existing != text:
            print("STALE: " + OUT_FILE, file=sys.stderr)
            sys.exit(1)
        print("OK: manifest up to date (" + str(len(manifest["loaders"])) + " entries)")
        return

    os.makedirs(os.path.dirname(OUT_FILE), exist_ok=True)
    with open(OUT_FILE, "w", encoding="utf-8") as f:
        f.write(text)
    print("Wrote " + OUT_FILE + " (" + str(len(manifest["loaders"])) + " entries)")


if __name__ == "__main__":
    main()