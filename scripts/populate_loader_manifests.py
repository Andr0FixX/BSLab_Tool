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
qc_manifest_path = qc_root / "loader_manifest.json"
previous_qc = {}
if qc_manifest_path.exists():
    try:
        old = json.loads(qc_manifest_path.read_text(encoding="utf-8"))
        previous_qc = {e.get("sha256"): e for e in old.get("loaders", []) if e.get("sha256")}
    except Exception:
        previous_qc = {}
qc_enc_re = re.compile(r"^([0-9a-fA-F]{16})_([0-9a-fA-F]{16})(?=[_.])")
qc_hex16_re = re.compile(r"^[0-9a-f]{16}$")

def qc_usable(value):
    return bool(value) and qc_hex16_re.match(value) and any(c != "0" for c in value)

for p in sorted(qc_root.rglob("*")):
    if not p.is_file():
        continue
    if p.suffix.lower() not in (".elf", ".mbn", ".bin"):
        continue
    name = p.name
    # File names look like <16-hex HWID>_<16-hex PK_HASH prefix>_*. The HWID field is
    # MSM_ID (8 hex) + OEM/model bits. Only the first 8 hex is the MSM_ID that Sahara
    # reports as HW_ID; the second field is the PK_HASH prefix (not the HWID tail).
    m = qc_enc_re.match(name)
    if m:
        hwid = m.group(1)[:8].upper()
        if not any(c != "0" for c in hwid):
            hwid = "UNKNOWN"
        pk_hash = m.group(2).lower()
        if not any(c != "0" for c in pk_hash):
            pk_hash = "UNKNOWN"
    else:
        hwid = "UNKNOWN"
        pk_hash = "UNKNOWN"
        unmatched_qc += 1
    pk_hash_sha384 = "UNKNOWN"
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
    # Keep content-verified PK hashes (from temblast table by exact MD5) when the file
    # content is unchanged, so regenerating the manifest never weakens verified IDs.
    prev = previous_qc.get(digest)
    hwid_aliases = []
    if prev:
        prev_hwid = (prev.get("hwid") or "").upper()
        if re.match(r"^[0-9A-F]{8}$", prev_hwid) and any(c != "0" for c in prev_hwid):
            hwid = prev_hwid
        aliases = prev.get("hwid_aliases") or []
        if isinstance(aliases, list):
            hwid_aliases = sorted({a.upper() for a in aliases if isinstance(a, str) and re.match(r"^[0-9A-F]{8}$", a.upper()) and any(c != "0" for c in a.upper())})
        prev_pk = (prev.get("pk_hash") or "").lower()
        prev_pk384 = (prev.get("pk_hash_sha384") or "").lower()
        if qc_usable(prev_pk):
            pk_hash = prev_pk
        if qc_usable(prev_pk384):
            pk_hash_sha384 = prev_pk384
    rel = p.relative_to(ROOT).as_posix()
    entry = {
        "name": name,
        "hwid": hwid,
    }
    if hwid_aliases:
        entry["hwid_aliases"] = hwid_aliases
    entry.update({
        "pk_hash": pk_hash,
        "pk_hash_sha384": pk_hash_sha384,
        "msm_id": msm_id,
        "chipset": chipset,
        "size_bytes": size,
        "sha256": digest,
        "path": rel,
    })
    qc_entries.append(entry)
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