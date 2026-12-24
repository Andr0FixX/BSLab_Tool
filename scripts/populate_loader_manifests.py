#!/usr/bin/env python3
import hashlib, json, os, re
from pathlib import Path

ROOT = Path("resources/loaders")
BASE = ROOT  # relative base for paths

def sha256_file(p):
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for chunk in iter(lambda: f.read(65536), b""):
            h.update(chunk)
    return h.hexdigest(), os.path.getsize(p)

def write_json(path, obj):
    path.write_text(json.dumps(obj, indent=2) + "\n", encoding="utf-8")
    print(f"wrote {path}")

# Qualcomm
qc_entries = []
unmatched_qc = 0
qc_root = ROOT / "qualcomm"
for p in sorted(qc_root.rglob("*")):
    if not p.is_file():
        continue
    if p.suffix.lower() not in (".elf", ".mbn", ".bin"):
        continue
    name = p.name
    # find 8-hex chunks
    chunks = re.findall(r"[0-9a-fA-F]{8}", name)
    if len(chunks) >= 2:
        hwid = chunks[0].upper()
        pk_hash = chunks[1].upper()[:8].lower()
    else:
        hwid = "UNKNOWN"
        pk_hash = "UNKNOWN"
        unmatched_qc += 1
    # chipset/msm from parent dir if looks like msm/apq/sdm
    parent = p.parent.name.lower()
    if re.match(r"(msm|apq|sdm|sm|qcm|mdm|sc)\d", parent):
        chipset = parent
        m = re.search(r"\d+", parent)
        msm_id = m.group(0) if m else "unknown"
    else:
        chipset = "unknown"
        msm_id = "unknown"
    digest, size = sha256_file(p)
    rel = p.relative_to(ROOT).as_posix()
    qc_entries.append({
        "name": name,
        "hwid": hwid,
        "pk_hash": pk_hash,
        "msm_id": msm_id,
        "chipset": chipset,
        "size_bytes": size,
        "sha256": digest,
        "path": rel,
    })
write_json(qc_root / "loader_manifest.json", {
    "base": "https://raw.githubusercontent.com/Andr0FixX/BSLab_Tool/main/resources/loaders",
    "loaders": qc_entries,
})
print(f"QC entries: {len(qc_entries)}, unmatched: {unmatched_qc}")

# MediaTek
mtk_entries = []
mtk_root = ROOT / "mtk" / "brand_da"
for p in sorted(mtk_root.iterdir()):
    if not p.is_file():
        continue
    if p.suffix.lower() not in (".da", ".crp", ".bin"):
        continue
    name = p.name
    stem = p.stem
    # brand
    if p.suffix.lower() == ".da":
        brand = stem.upper()
    else:
        brand = "GENERIC"
    # chipset_id from MT number
    m = re.search(r"MT(\d{4})", name, re.IGNORECASE)
    if m:
        num = m.group(1)
        chipset_id = "0x" + num.lower()
    else:
        chipset_id = "GENERIC"
    # is_signed: true for known brand das? default false
    is_signed = False
    digest, size = sha256_file(p)
    rel = p.relative_to(ROOT).as_posix()
    mtk_entries.append({
        "name": name,
        "chipset_id": chipset_id,
        "brand": brand,
        "is_signed": is_signed,
        "path": rel,
    })
write_json(ROOT / "mtk" / "loader_manifest.json", {"loaders": mtk_entries})
print(f"MTK entries: {len(mtk_entries)}")

# Samsung PIT
pit_entries = []
pit_root = ROOT / "samsung" / "pit"
unmatched_pit = 0
for p in sorted(pit_root.iterdir()):
    if not p.is_file() or p.suffix.lower() != ".pit":
        continue
    name = p.name
    if "XX" in name:
        model = name.split("XX")[0]
    else:
        model = name.split("_")[0].split(".")[0]
    if not model:
        model = "UNKNOWN"
        unmatched_pit += 1
    rel = p.relative_to(ROOT).as_posix()
    pit_entries.append({
        "model": model,
        "pit_file": name,
        "partitions": [],
        "path": rel,
    })
write_json(ROOT / "samsung" / "pit_manifest.json", {"pits": pit_entries})
print(f"PIT entries: {len(pit_entries)}, unmatched: {unmatched_pit}")

# Huawei
hw_entries = []
hw_root = ROOT / "huawei"
for p in sorted(hw_root.rglob("*")):
    if not p.is_file():
        continue
    if p.suffix.lower() not in (".bin", ".img"):
        continue
    name = p.name
    m = re.search(r"kirin(\d+)", name, re.IGNORECASE)
    chipset = ("kirin" + m.group(1)) if m else "unknown"
    digest, size = sha256_file(p)
    rel = p.relative_to(ROOT).as_posix()
    hw_entries.append({
        "name": name,
        "chipset": chipset,
        "size_bytes": size,
        "sha256": digest,
        "path": rel,
    })
if not hw_entries:
    print("[HUAWEI] No loaders found in resources\\loaders\\huawei\\.")
write_json(hw_root / "loader_manifest.json", {"loaders": hw_entries})
print(f"Huawei entries: {len(hw_entries)}")