#!/usr/bin/env python3
"""Single-source version check.

BSLabTool.UI.csproj is the only place where the app version is defined.
version.json, releases.win.json and the OTA manifest must not drift from it.
"""

import json
import os
import re
import sys
import xml.etree.ElementTree as ET

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
CSPROJ = os.path.join(ROOT, "src", "ui", "BSLabTool.UI", "BSLabTool.UI.csproj")
VERSION_JSON = os.path.join(ROOT, "version.json")
VELO_JSON = os.path.join(ROOT, "releases.win.json")
OTA_MANIFEST = os.path.join(ROOT, "resources", "ota", "update_manifest.json")


def project_version():
    tree = ET.parse(CSPROJ)
    for prop in tree.getroot().iter("Version"):
        if prop.text and prop.text.strip():
            return prop.text.strip()
    return None


def main():
    errors = []
    version = project_version()
    if not version or not re.fullmatch(r"\d+\.\d+\.\d+", version):
        print(f"ERROR: BSLabTool.UI.csproj has no valid <Version> (got {version!r})", file=sys.stderr)
        return 1

    try:
        with open(VERSION_JSON, encoding="utf-8-sig") as f:
            vjson = json.load(f)
    except Exception as exc:
        print(f"ERROR: cannot read version.json: {exc}", file=sys.stderr)
        return 1

    if vjson.get("version") != version:
        errors.append(f"version.json version is {vjson.get('version')!r}, expected {version!r}")
    expected_asset = f"/releases/download/v{version}/BSLabTool-win-Setup.exe"
    download_url = str(vjson.get("download_url", ""))
    if not download_url.endswith(expected_asset):
        errors.append(
            f"version.json download_url does not point to v{version} BSLabTool-win-Setup.exe: {download_url!r}"
        )

    try:
        with open(VELO_JSON, encoding="utf-8-sig") as f:
            vj = json.load(f)
    except Exception as exc:
        print(f"ERROR: cannot read releases.win.json: {exc}", file=sys.stderr)
        return 1

    assets = vj.get("Assets") or []
    if not assets:
        errors.append("releases.win.json has no Assets")
    versions = [str(asset.get("Version") or "") for asset in assets]

    def version_key(v):
        parts = v.split(".")
        if len(parts) != 3 or not all(p.isdigit() for p in parts):
            return None
        return tuple(int(p) for p in parts)

    parsed = [(version_key(v), v) for v in versions]
    if any(k is None for k, _ in parsed):
        errors.append(f"releases.win.json has an invalid asset version: {versions!r}")
        feed_latest = "invalid"
    else:
        highest = max(parsed, key=lambda item: item[0])
        feed_latest = highest[1]
        # The checked-in feed can be from the previous release. The new release
        # build (vpk) creates the new feed after all gates have passed.
        if highest[0] > version_key(version):
            errors.append(
                f"releases.win.json latest asset is {feed_latest!r}, newer than csproj {version!r}"
            )

    try:
        with open(OTA_MANIFEST, encoding="utf-8") as f:
            manifest = json.load(f)
    except Exception as exc:
        print(f"ERROR: cannot read update_manifest.json: {exc}", file=sys.stderr)
        return 1

    stale_keys = [
        k for k in ("version", "app_version", "binary_update_url", "binary_sha256", "mandatory")
        if k in manifest
    ]
    if stale_keys:
        errors.append(
            "update_manifest.json still has legacy app/binary keys: " + ", ".join(stale_keys)
        )

    if errors:
        for e in errors:
            print(f"ERROR: {e}", file=sys.stderr)
        return 1

    print(
        f"Version consistency passed: csproj and version.json = {version}; "
        f"checked-in Velopack feed latest = {feed_latest} (new build creates the next feed); "
        "OTA manifest is DB-only."
    )
    return 0


if __name__ == "__main__":
    sys.exit(main())
