#!/usr/bin/env python3
"""Validate the BSLab brand/model catalog and its OTA mirror/manifest."""

import hashlib
import json
import os
import sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
MAIN_DB = os.path.join(ROOT, "resources", "database", "brands_models.json")
OTA_DB = os.path.join(ROOT, "resources", "ota", "brands_models.json")
MANIFEST = os.path.join(ROOT, "resources", "ota", "update_manifest.json")

ALLOWED_PLATFORMS = {"qualcomm", "mtk", "samsung", "kirin", "unisoc", "google", "generic"}


def fail(errors):
    for error in errors:
        print(f"ERROR: {error}", file=sys.stderr)
    return 1


def main():
    errors = []

    try:
        with open(MAIN_DB, encoding="utf-8") as f:
            main_data = json.load(f)
        with open(OTA_DB, encoding="utf-8") as f:
            ota_data = json.load(f)
        with open(MANIFEST, encoding="utf-8") as f:
            manifest = json.load(f)
    except Exception as exc:
        return fail([f"Unable to read catalog files: {exc}"])

    if main_data != ota_data:
        errors.append("OTA mirror does not match resources/database/brands_models.json")

    actual_total = sum(len(models) for models in main_data.values())
    if manifest.get("total_models") != actual_total:
        errors.append(
            f"Manifest total_models {manifest.get('total_models')} != actual {actual_total}"
        )

    actual_size = os.path.getsize(OTA_DB)
    if manifest.get("file_size") != actual_size:
        errors.append(
            f"Manifest file_size {manifest.get('file_size')} != actual {actual_size}"
        )

    actual_sha = hashlib.sha256(open(OTA_DB, "rb").read()).hexdigest()
    if manifest.get("sha256") != actual_sha:
        errors.append("Manifest sha256 does not match OTA file")

    for brand, models in main_data.items():
        if not isinstance(models, dict) or not models:
            errors.append(f"Brand has no models: {brand!r}")
            continue
        for model, details in models.items():
            if not isinstance(details, dict):
                errors.append(f"Invalid details for {brand} / {model}")
                continue
            platform = details.get("platform")
            chipset = details.get("chipset")
            if platform not in ALLOWED_PLATFORMS:
                errors.append(f"Invalid platform for {brand} / {model}: {platform!r}")
            if not chipset or not isinstance(chipset, str):
                errors.append(f"Missing chipset for {brand} / {model}")


    if errors:
        return fail(errors)

    print(
        f"Catalog validation passed: {len(main_data)} brands, "
        f"{actual_total} models, OTA/manifest in sync."
    )
    return 0


if __name__ == "__main__":
    sys.exit(main())
