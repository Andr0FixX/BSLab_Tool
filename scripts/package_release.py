#!/usr/bin/env python3
"""Refresh the database OTA manifest from resources/database/brands_models.json.

The app version comes only from BSLabTool.UI.csproj. The OTA manifest is
database-only: core application updates use Velopack (releases.win.json).
"""

import hashlib
import json
import os
import sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
DB_PATH = os.path.join(ROOT, "resources", "database", "brands_models.json")
OTA_DB_PATH = os.path.join(ROOT, "resources", "ota", "brands_models.json")
MANIFEST_PATH = os.path.join(ROOT, "resources", "ota", "update_manifest.json")


def main():
    if not os.path.exists(DB_PATH):
        raise SystemExit(f"ERROR: database not found: {DB_PATH}")

    db_bytes = open(DB_PATH, "rb").read()
    db_data = json.loads(db_bytes.decode("utf-8"))
    total_models = sum(len(models) for models in db_data.values())
    db_sha = hashlib.sha256(db_bytes).hexdigest().lower()

    if os.path.exists(OTA_DB_PATH) and open(OTA_DB_PATH, "rb").read() != db_bytes:
        raise SystemExit("ERROR: resources/ota/brands_models.json does not match resources/database/brands_models.json")

    if os.path.exists(MANIFEST_PATH):
        with open(MANIFEST_PATH, encoding="utf-8") as f:
            manifest = json.load(f)
    else:
        manifest = {}

    manifest["file_name"] = "brands_models.json"
    manifest["file_size"] = len(db_bytes)
    manifest["sha256"] = db_sha
    manifest["total_models"] = total_models
    for stale_key in ("version", "app_version", "binary_update_url", "binary_sha256", "mandatory"):
        manifest.pop(stale_key, None)

    os.makedirs(os.path.dirname(MANIFEST_PATH), exist_ok=True)
    with open(MANIFEST_PATH, "w", encoding="utf-8") as f:
        json.dump(manifest, f, indent=2, ensure_ascii=False)
        f.write("\n")

    print(f"Updated {MANIFEST_PATH} for {total_models} models, SHA256 {db_sha}.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
