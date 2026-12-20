#!/usr/bin/env python3
"""
Rebuilds resources/temp_root/loaders.json metadata (kernel_range, verification_status,
source_repo, download_url) and regenerates resources/temp_root/compatibility.json.

Idempotent: loader rows already present in loaders.json are kept and only get the new
metadata fields. New loaders listed in EXTRA_LOADERS (taken from the upstream
awesome-temporary-root index) are appended once.

Run from the repository root:
    python scripts/build_temp_root_catalog.py
"""

import json
import os
import re

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MANIFEST = os.path.join(ROOT, "resources", "temp_root", "loaders.json")
COMPAT = os.path.join(ROOT, "resources", "temp_root", "compatibility.json")
UPSTREAM = "https://github.com/fynks/awesome-temporary-root"


def row(model, device, build, status, brand, kernel="", kernels=None, models=None):
    return {
        "model": model,
        "device": device,
        "build": build,
        "status": status,
        "brand": brand,
        "kernel": kernel,
        "kernels": kernels if kernels is not None else ([kernel] if kernel else []),
        "models": models if models is not None else ([model] if model else []),
    }


# Loaders documented in the upstream awesome-temporary-root index that were not yet in
# the local manifest. Every URL and claim below is copied from that index; nothing is
# invented. No pinned APK/hash is published here unless it was already verified, so
# these entries stay non-installable until an upstream release asset can be pinned.
EXTRA_LOADERS = [
    {
        "id": "ksuroot",
        "name": "KSuRoot",
        "method": "GhostLock",
        "cve": "CVE-2026-43499",
        "repo": "https://github.com/hmascs/KSuRoot",
        "version": "4.1.2",
        "notes": "GhostLock fork of Root My Galaxy (v0.2.6 line) with 6.1 / 6.6 / 6.12 baselines, built-in vendor payloads and on-device payload building from boot.img. No ADB/Shizuku needed. Repository archived 2026-10-03; upstream issue #53 reports a failure on iQOO Neo9S Pro (PD2339, 6.1.57).",
        "kernel_range": "6.1\u20136.12",
        "verification_status": "experimental",
        "supported_devices": [],
    },
    {
        "id": "ghostlockapp",
        "name": "GhostLock App",
        "method": "GhostLock",
        "cve": "CVE-2026-43499",
        "repo": "https://github.com/LSPosed/LSPrivilege",
        "notes": "Multi-brand uname -r profiles, on-device or Shizuku. Upstream profile list is docs/kernel_profiles/SUPPORTED_DEVICES.md.",
        "kernel_range": "not specified",
        "verification_status": "user-reported",
        "supported_devices": [
            row("24117RN76L", "Redmi Note 14 4G", "GhostLock App v1.2", "User Reported", "xiaomi")
        ],
    },
    {
        "id": "lspromise",
        "name": "LSPromise",
        "method": "CVE-2026-49881 (TLPE) + DirtyFrag",
        "cve": "CVE-2026-49881; CVE-2026-43284",
        "repo": "https://github.com/LSPosed/LSPromise",
        "notes": "Android 17 untrusted_app to KernelSU chain without Shizuku. Pixel 10 initial Android 17 release tested (pre-2026-09-01 SPL). Fails on Pixel 6a / 6.1.xxx-android14.",
        "kernel_range": "6.6",
        "verification_status": "verified",
        "supported_devices": [
            row("Pixel 10", "Pixel 10 (Android 17 initial release)", "Android 17 initial release, SPL before 2026-09-01", "Tested", "google")
        ],
    },
    {
        "id": "dfreroot",
        "name": "DFReroot",
        "method": "DirtyFrag (second stage)",
        "cve": "CVE-2026-43284",
        "repo": "https://github.com/polygraphene/DFReroot",
        "notes": "Persists a system-UID app in packages.xml after an initial temporary root so later boots run DirtyFrag directly. Tested on Galaxy S26 One UI 8.5; the author recommends DFRoot for simpler use.",
        "kernel_range": "6.12",
        "verification_status": "verified",
        "supported_devices": [
            row("Galaxy S26", "Galaxy S26 (One UI 8.5)", "One UI 8.5", "Tested", "samsung")
        ],
    },
    {
        "id": "galaxycrash",
        "name": "GalaxyCrash",
        "method": "DirtyFrag",
        "cve": "CVE-2026-43284",
        "repo": "https://github.com/RemiPelloux/GalaxyCrash",
        "notes": "Stability fork of DirtyFrag for Galaxy devices. One SM-S948B build verified; reboot clears root.",
        "kernel_range": "6.12",
        "verification_status": "verified",
        "supported_devices": [
            row("SM-S948B", "Galaxy S26 Ultra", "One verified build (build id not published in the index)", "Tested", "samsung")
        ],
    },
    {
        "id": "samsungrootkit",
        "name": "Samsung Root Kit",
        "method": "DirtyFrag + GhostLock",
        "cve": "CVE-2026-43284; CVE-2026-43499",
        "repo": "https://github.com/shangu2003/SamsungRootKit",
        "notes": "Offline Samsung toolbox: DirtyFrag first, GhostLock fallback, then DFReroot persistence. Per-model firmware counts; upstream claims no hardware run.",
        "kernel_range": "5.10\u20136.12",
        "verification_status": "unverified",
        "supported_devices": [],
    },
    {
        "id": "samsungrootmanagers",
        "name": "Samsung Root Managers",
        "method": "KernelSU-Next + BakaSU late-load",
        "cve": "",
        "repo": "https://github.com/thecaticorn01/Samsung-Root-Managers",
        "notes": "Continuously rebuilt Samsung managers with ksud and .ko for LKM late-load on SM-S948U1. A manager alone does not provide root.",
        "kernel_range": "6.12",
        "verification_status": "experimental",
        "supported_devices": [
            row("SM-S948U1", "Galaxy S26 Ultra (manager pairing)", "KMI 6.12", "Upstream profile", "samsung")
        ],
    },
    {
        "id": "rootmys23",
        "name": "root-my-s23",
        "method": "GhostLock",
        "cve": "CVE-2026-43499",
        "repo": "https://github.com/zxsos/root-my-s23",
        "notes": "Galaxy S23 (SM-S9110) boot-time re-arm: re-runs CVE-2026-43499 and the KernelSU late-load without a PC.",
        "kernel_range": "not specified",
        "verification_status": "unverified",
        "supported_devices": [
            row("SM-S9110", "Galaxy S23", "", "Documented", "samsung")
        ],
    },
    {
        "id": "timemygalaxy",
        "name": "Time-My-Galaxy",
        "method": "CVE-2026-98260 (POSIX CPU timers)",
        "cve": "CVE-2026-98260",
        "repo": "https://github.com/MocLG/Time-My-Galaxy",
        "notes": "Samsung CVE-2026-98260 Shizuku launcher that downloads a signed per-build bundle keyed on ro.build.version.incremental.",
        "kernel_range": "not specified",
        "verification_status": "experimental",
        "supported_devices": [],
    },
    {
        "id": "galaxyxrroot",
        "name": "galaxyxr-root",
        "method": "DirtyFrag",
        "cve": "CVE-2026-43284",
        "repo": "https://github.com/booinspace/galaxyxr-root",
        "notes": "Galaxy XR (SM-I610) AZJ2 build with a locally built DirtyFrag helper and KernelSU GXR manager.",
        "kernel_range": "not specified",
        "verification_status": "unverified",
        "supported_devices": [
            row("SM-I610", "Galaxy XR", "AZJ2 build", "Documented", "samsung")
        ],
    },
    {
        "id": "ksulateload",
        "name": "KsuLateLoad",
        "method": "CVE-2026-98260 (POSIX CPU timers)",
        "cve": "CVE-2026-98260",
        "repo": "https://github.com/NanoTurtle1145/KsuLateLoad",
        "notes": "One-tap KernelSU late-load helper over Shizuku.",
        "kernel_range": "not specified",
        "verification_status": "experimental",
        "supported_devices": [],
    },
    {
        "id": "oppojailbreak",
        "name": "oppo-jailbreak",
        "method": "GhostLock",
        "cve": "CVE-2026-43499",
        "repo": "https://github.com/tw0m8/oppo-jailbreak",
        "notes": "App RootNow; field-tested on a retail OPPO Find X8s (PKT110, ColorOS 17).",
        "kernel_range": "not specified",
        "verification_status": "verified",
        "supported_devices": [
            row("PKT110", "OPPO Find X8s", "ColorOS 17", "Tested", "oppo")
        ],
    },
    {
        "id": "findn2ksuchain",
        "name": "findn2-ksu-chain",
        "method": "GhostLock",
        "cve": "CVE-2026-43499",
        "repo": "https://github.com/pubglite55/findn2-ksu-chain",
        "notes": "OPPO Find N2 (PGU110): futex-PI write, cred overwrite, self-built KernelSU LKM, SELinux stays Enforcing. Lists 5.10.236 and 5.10.246.",
        "kernel_range": "5.10",
        "verification_status": "unverified",
        "supported_devices": [
            row("PGU110", "OPPO Find N2", "", "Documented", "oppo", kernel="5.10.236", kernels=["5.10.236", "5.10.246"])
        ],
    },
    {
        "id": "infinitylock",
        "name": "infinitylock-app",
        "method": "CVE-2026-98260 (POSIX CPU timers)",
        "cve": "CVE-2026-98260",
        "repo": "https://github.com/kailashrs/infinitylock-app",
        "notes": "vivo X200 Ultra (V2454A / PD2454) Shizuku launcher with firmware + kernel pairing and an optional one-attempt-per-boot mode.",
        "kernel_range": "not specified",
        "verification_status": "unverified",
        "supported_devices": [
            row("V2454A / PD2454", "vivo X200 Ultra", "", "Documented", "vivo", models=["V2454A", "PD2454"])
        ],
    },
    {
        "id": "asteroids",
        "name": "CVE-2026-98260-Asteroids",
        "method": "CVE-2026-98260 (POSIX CPU timers)",
        "cve": "CVE-2026-98260",
        "repo": "https://github.com/arkylin/CVE-2026-98260-Asteroids",
        "notes": "Nothing Phone (3a) / (3a) Pro on 6.1.172; patches KernelSU .ko symbols before finit_module.",
        "kernel_range": "6.1",
        "verification_status": "unverified",
        "supported_devices": [
            row("Nothing Phone (3a) / (3a) Pro", "Nothing Phone (3a) / (3a) Pro", "6.1.172", "Documented", "nothing", kernel="6.1.172")
        ],
    },
    {
        "id": "sharkmoto",
        "name": "Shark-Moto",
        "method": "CVE-2026-98260 (POSIX CPU timers)",
        "cve": "CVE-2026-98260",
        "repo": "https://github.com/CYB3R0ID694/Shark-Moto",
        "notes": "Multi-brand Shark fork with the kernel-chain table extended to Motorola.",
        "kernel_range": "6.1\u20136.18",
        "verification_status": "experimental",
        "supported_devices": [],
    },
    {
        "id": "rootmygalaxynext",
        "name": "Root My Galaxy Next",
        "method": "GhostLock + DirtyFrag",
        "cve": "CVE-2026-43499; CVE-2026-43284",
        "repo": "https://github.com/rushiranpise/Root-My-Galaxy-Next",
        "notes": "Independent fork of Root My Galaxy with KernelSU, KernelSU-Next and BakaSU payload flavours; on-device, wireless ADB or Shizuku.",
        "kernel_range": "5.15\u20136.12",
        "verification_status": "experimental",
        "supported_devices": [],
    },
    {
        "id": "rootmygalaxyultra",
        "name": "Root My Galaxy Ultra",
        "method": "GhostLock + DirtyFrag",
        "cve": "CVE-2026-43499; CVE-2026-43284",
        "repo": "https://github.com/xorpix/Root-My-Galaxy-Ultra",
        "notes": "Fork of Root My Galaxy Next for Galaxy S26 Ultra (m3q); KernelSU, KernelSU-Next, BakaSU and KowSU managers.",
        "kernel_range": "6.12",
        "verification_status": "experimental",
        "supported_devices": [
            row("SM-S948B (m3q)", "Galaxy S26 Ultra", "", "Documented", "samsung")
        ],
    },
    {
        "id": "rootmys24",
        "name": "RootMyS24",
        "method": "GhostLock + CVE-2026-98260",
        "cve": "CVE-2026-43499; CVE-2026-98260",
        "repo": "https://github.com/NanoTurtle1145/root-my-s24",
        "notes": "Selected Galaxy S24 / S24 Ultra, Z Flip6 and China Z Fold6 builds over Shizuku or ADB. Verified and pending firmware lists are upstream.",
        "kernel_range": "6.1",
        "verification_status": "experimental",
        "supported_devices": [
            row("SM-S928B", "Galaxy S24 Ultra", "", "Documented", "samsung"),
            row("SM-F741N", "Galaxy Z Flip6 (Korea)", "`F741NKSS4DZE1`, `6.1.145`", "Tested", "samsung", kernel="6.1.145", kernels=["6.1.145"])
        ],
    },
    {
        "id": "samtimer",
        "name": "SamTimer",
        "method": "CVE-2026-98260 (POSIX CPU timers)",
        "cve": "CVE-2026-98260",
        "repo": "https://github.com/Leo141212/SamTimer",
        "notes": "Samsung Galaxy CVE-2026-98260 Shizuku app to KernelSU-Next 3.4.2 (ksud-next-generic-kdp), auto-root and safe-boot module disabler. Tested on SM-S921N (6.1.162, One UI 9).",
        "kernel_range": "6.1",
        "verification_status": "verified",
        "supported_devices": [
            row("SM-S921N", "Galaxy S24 (Korea)", "One UI 9", "Tested", "samsung", kernel="6.1.162")
        ],
    },
    {
        "id": "ghostkey",
        "name": "GhostKey",
        "method": "CVE-2026-98260 (POSIX CPU timers)",
        "cve": "CVE-2026-98260",
        "repo": "https://github.com/Feiman55/CVE-2026-98260-GhostKey",
        "notes": "CVE-2026-98260 Shizuku + NDK app with exact uname -r profiles, boot.img profile parsing and KernelSU staging. No GitHub Releases and no documented Samsung run.",
        "kernel_range": "not specified",
        "verification_status": "unverified",
        "supported_devices": [],
    },
    {
        "id": "ghostlockgalaxy",
        "name": "GhostLock-Galaxy",
        "method": "GhostLock",
        "cve": "CVE-2026-43499",
        "repo": "https://github.com/wxxsfxyzm/GhostLock-Galaxy",
        "notes": "Galaxy Z Fold6 SM-F9560 over ADB or Shizuku. Registered kernel profile list lives upstream.",
        "kernel_range": "6.1",
        "verification_status": "unverified",
        "supported_devices": [
            row("SM-F9560", "Galaxy Z Fold6", "", "Documented", "samsung", kernel="6.1.145")
        ],
    },
    {
        "id": "ghostlockoneplus",
        "name": "ghostlock-oneplus",
        "method": "GhostLock",
        "cve": "CVE-2026-43499",
        "repo": "https://github.com/JoinChang/ghostlock-oneplus",
        "notes": "OnePlus, OPPO and Xiaomi targets over ADB. Verified list and infeasible stack-layout list live upstream.",
        "kernel_range": "5.15\u20136.12",
        "verification_status": "experimental",
        "supported_devices": [
            row("PLR110", "OnePlus PLR110", "`6.12.38-android16-5-g8c67d4274c0a-ab14275539-4k` (ColorOS 16.0.2.403), `6.12.38-android16-5-g844001fb8721-ab14552068-4k` (16.0.8.301)", "Tested", "oneplus", kernel="6.12.38-android16-5-g8c67d4274c0a-ab14275539-4k", kernels=["6.12.38-android16-5-g8c67d4274c0a-ab14275539-4k"]),
            row("IN2060", "OnePlus 8 (IN2060)", "`6.6.89-android15-8-gf4dc45704e54-abogki446052083-4k` (16.0.2.403)", "Tested", "oneplus", kernel="6.6.89-android15-8-gf4dc45704e54-abogki446052083-4k", kernels=["6.6.89-android15-8-gf4dc45704e54-abogki446052083-4k"]),
        ],
    },
    {
        "id": "ghostlocka17",
        "name": "ghostlock-a17",
        "method": "GhostLock",
        "cve": "CVE-2026-43499",
        "repo": "https://github.com/mobilehackinglab/ghostlock-a17",
        "notes": "Galaxy A17 SM-A175F over ADB; shell only (no manager).",
        "kernel_range": "not specified",
        "verification_status": "unverified",
        "supported_devices": [
            row("SM-A175F", "Galaxy A17", "", "Documented", "samsung")
        ],
    },
    {
        "id": "ghostlockr0rt1z2",
        "name": "R0rt1z2/GhostLock",
        "method": "GhostLock",
        "cve": "CVE-2026-43499",
        "repo": "https://github.com/R0rt1z2/GhostLock",
        "notes": "Amazon Fire devices and TCL T653T02 over ADB. Branches: 4.14 default, 5.4, 4.4, 5.10 and 5.15; choose the exact kernel branch.",
        "kernel_range": "4.4\u20135.15",
        "verification_status": "experimental",
        "supported_devices": [],
    },
    {
        "id": "rmx6699_64560",
        "name": "cve-2026-64560-rmx6699",
        "method": "CVE-2026-64560 UAF",
        "cve": "CVE-2026-64560",
        "repo": "https://github.com/totsiaw/cve-2026-64560-rmx6699",
        "notes": "realme RMX6699 on 6.6.118 (Android 17); POSIX CPU timer use-after-free.",
        "kernel_range": "6.6",
        "verification_status": "unverified",
        "supported_devices": [
            row("RMX6699", "realme RMX6699", "Android 17", "Documented", "realme", kernel="6.6.118")
        ],
    },
    {
        "id": "opd2415_64560",
        "name": "OnePlus Pad 3 CVE-2026-64560 port",
        "method": "CVE-2026-64560 UAF",
        "cve": "CVE-2026-64560",
        "repo": "https://github.com/youssefnoser/opd2415-6.6.118-cve-2026-64560-ksu",
        "notes": "Experimental exact-build OPD2415 port; KernelSU late-load. The race may freeze or panic the device.",
        "kernel_range": "6.6",
        "verification_status": "experimental",
        "supported_devices": [
            row("OPD2415", "OnePlus Pad 3", "6.6.118", "Experimental", "oneplus", kernel="6.6.118")
        ],
    },
    {
        "id": "dirtyinit",
        "name": "DirtyInit",
        "method": "DirtyFrag",
        "cve": "CVE-2026-43284",
        "repo": "https://github.com/combeng6th/DirtyInit",
        "notes": "Samsung devices with the page-cache write bug over ADB; hooks init (u:r:init:s0) for a dirtyinit socket shell. Not KernelSU and not su.",
        "kernel_range": "5.10\u20136.18",
        "verification_status": "experimental",
        "supported_devices": [],
    },
    {
        "id": "yuehong",
        "name": "yuehong-privilege-assistant",
        "method": "Multi-method (DirtyFrag, GhostLock, GhostKey, 98260)",
        "cve": "CVE-2026-43284; CVE-2026-43499; CVE-2026-98260",
        "repo": "https://github.com/qq2070006042-create/yuehong-privilege-assistant",
        "notes": "Multi-method launcher (roro.stellar.yuehong, Android 10+, arm64) integrating Stellar wireless debugging, DirtyFalg-vr, GhostLock, GhostKey and vivo/iQOO wired OTG mode.",
        "kernel_range": "not specified",
        "verification_status": "experimental",
        "supported_devices": [],
    },
    {
        "id": "ghostlockx200",
        "name": "GhostLock-X200",
        "method": "GhostLock",
        "cve": "CVE-2026-43499",
        "repo": "https://github.com/xiaohj233/ghostlock-x200-root",
        "notes": "vivo X200 PD2415 b57, PC or companion app.",
        "kernel_range": "6.6",
        "verification_status": "verified",
        "supported_devices": [
            row("PD2415, V2415A", "vivo X200", "Port 16.1.12.2.W10", "Tested", "vivo", kernel="6.6.89-android15-8-gb57af212129c", models=["PD2415", "V2415A"])
        ],
    },
    {
        "id": "ghostlockp50pro",
        "name": "GhostLock-P50Pro-JAD-AL00",
        "method": "GhostLock",
        "cve": "CVE-2026-43499",
        "repo": "https://github.com/anVzdGFtb25/GhostLock-P50Pro-JAD-AL00",
        "notes": "Huawei P50 Pro (JAD-AL00) device port listed in the awesome-temporary-root index.",
        "kernel_range": "not specified",
        "verification_status": "unverified",
        "supported_devices": [
            row("JAD-AL00", "Huawei P50 Pro", "", "Documented", "huawei")
        ],
    },
    {
        "id": "ghostlockmatepad11",
        "name": "GhostLock-MatePad11",
        "method": "GhostLock",
        "cve": "CVE-2026-43499",
        "repo": "https://github.com/natsuu233/GhostLock-MatePad11",
        "notes": "Huawei MatePad 11 device port listed in the awesome-temporary-root index.",
        "kernel_range": "not specified",
        "verification_status": "unverified",
        "supported_devices": [
            row("MatePad 11", "Huawei MatePad 11", "", "Documented", "huawei")
        ],
    },
]


# Real kernel/firmware values read from the upstream device tables on 2026-12-20:
#   docs/devices/samsung.md, vivo.md, xiaomi.md, pixel.md, oppo.md, other-brands.md
#   of https://github.com/fynks/awesome-temporary-root
# Each entry updates one documented device row in loaders.json before the compatibility
# table is generated, so a rebuild keeps the filled values. Nothing here is invented:
# only values printed in the upstream table for that exact model are copied.
DOCUMENTED_DEVICE_UPDATES = [
    # vivo.md: vivo Pad (2022) User Reported/Experimental, 4.19.152-perf+ (non-GKI)
    {"loader": "dfroot", "model": "PA2170 / DPD2106", "match": "",
     "kernel": "4.19.152-perf+"},
    # samsung.md: Galaxy S26 Ultra (BZJA), Android 16, 6.12 family (full release not supplied)
    {"loader": "rootmygalaxy", "model": "SM-S948B (m3q)", "match": "BZJA",
     "kernel": "6.12"},
    # samsung.md: Galaxy S26/S26+/S26 Ultra, 6.12 (Snapdragon and Exynos builds listed)
    {"loader": "ghostsam", "model": "SM-S942x, SM-S947x, SM-S948x", "match": "",
     "kernel": "6.12"},
    # xiaomi.md: Redmi Note 14 4G User Reported, BP2A.250605.031.A3, 6.12.30...
    {"loader": "ghostlockapp", "model": "24117RN76L", "match": "",
     "build": "`BP2A.250605.031.A3`, `6.12.30-android16-5-g6e872b4863d6-ab13847919-4k`",
     "kernel": "6.12.30-android16-5-g6e872b4863d6-ab13847919-4k",
     "kernels": ["6.12.30-android16-5-g6e872b4863d6-ab13847919-4k"]},
    # samsung.md compatibility notes: DFReroot tested on Galaxy S26 One UI 8.5 S942QOPU1AZDE
    {"loader": "dfreroot", "model": "Galaxy S26", "match": "One UI 8.5",
     "build": "One UI 8.5 (`S942QOPU1AZDE`)"},
    # samsung.md: GalaxyCrash SM-S948B (m3q), Android 17 SPL 2026-09 build and kernel
    {"loader": "galaxycrash", "model": "SM-S948B", "match": "",
     "build": "`6.12.69-android16-6-pee899be-abogkiS948BXXU4BZI6-4k` (Android 17, SPL `2026-09`)",
     "kernel": "6.12.69-android16-6-pee899be-abogkiS948BXXU4BZI6-4k",
     "kernels": ["6.12.69-android16-6-pee899be-abogkiS948BXXU4BZI6-4k"]},
    # samsung.md: Samsung Root Managers SM-S948U1, One UI 9.5 / Android 17, Knox 3.15
    {"loader": "samsungrootmanagers", "model": "SM-S948U1", "match": "",
     "build": "One UI 9.5 / Android 17, Knox 3.15",
     "kernel": "6.12.69-android16-6", "kernels": ["6.12.69-android16-6"]},
    # samsung.md: Galaxy S23 SM-S9110 (dm1q, TGY), S9110ZHS8FZI1, 5.15.189...
    {"loader": "rootmys23", "model": "SM-S9110", "match": "",
     "build": "`S9110ZHS8FZI1`, `5.15.189-android13-8-33413713-abS9110ZHS8FZI1`",
     "kernel": "5.15.189-android13-8-33413713-abS9110ZHS8FZI1",
     "kernels": ["5.15.189-android13-8-33413713-abS9110ZHS8FZI1"]},
    # samsung.md: Galaxy XR SM-I610 (AZJ2), 5.10.240-android12-9-perf-33775878-abI610UES3AZJ2
    {"loader": "galaxyxrroot", "model": "SM-I610", "match": "",
     "build": "AZJ2 build (`I610UES3AZJ2`)",
     "kernel": "5.10.240-android12-9-perf-33775878-abI610UES3AZJ2",
     "kernels": ["5.10.240-android12-9-perf-33775878-abI610UES3AZJ2"]},
    # oppo.md: OPPO Find X8s PKT110, ColorOS 17 / Android 17, 6.6.118...
    {"loader": "oppojailbreak", "model": "PKT110", "match": "",
     "build": "ColorOS 17 / Android 17",
     "kernel": "6.6.118-android15-8-g9bc34d5b0c79-abogki537459655-4k",
     "kernels": ["6.6.118-android15-8-g9bc34d5b0c79-abogki537459655-4k"]},
    # vivo.md: vivo X200 Ultra V2454A / PD2454, firmware + 6.6.127 kernel pair
    {"loader": "infinitylock", "model": "V2454A / PD2454", "match": "",
     "build": "`PD2454_A_17.2.13.3.W10` / `17.2.12.0` / `17.2.11.5`",
     "kernel": "6.6.127-android15-8-gd489d4ad2a70-abogki567717946-4k",
     "kernels": ["6.6.127-android15-8-gd489d4ad2a70-abogki567717946-4k"]},
    # samsung.md: Root My Galaxy Ultra, Galaxy S26 Ultra (BZIG) hardware-confirmed build
    {"loader": "rootmygalaxyultra", "model": "SM-S948B (m3q)", "match": "",
     "build": "`S948BXXS4BZIG`, `6.12.69-android16-6-pb4d3caf-abogkiS948BXXS4BZIG-4k` (4 KB pages)",
     "kernel": "6.12.69-android16-6-pb4d3caf-abogkiS948BXXS4BZIG-4k",
     "kernels": ["6.12.69-android16-6-pb4d3caf-abogkiS948BXXS4BZIG-4k"]},
    # samsung.md: RootMyS24, Galaxy S24 Ultra SM-S928B One UI 9 builds, 6.1.162
    {"loader": "rootmys24", "model": "SM-S928B", "match": "",
     "build": "`S928BXXU6EZIF`, `S928BXXS6EZJ1`, `S928BXXU6EZJB`, `S928BXXU6EZJD` (One UI 9)",
     "kernel": "6.1.162", "kernels": ["6.1.162"]},
    # samsung.md: GhostLock-Galaxy, Galaxy Z Fold6 SM-F9560 builds (kernel 6.1.145)
    {"loader": "ghostlockgalaxy", "model": "SM-F9560", "match": "",
     "build": "`F9560ZCS4DZI1`, `F9560ZCS4DZH5`, `F9560ZCS4DZG3`"},
    # samsung.md: ghostlock-a17, Galaxy A17 SM-A175F, two documented builds/kernels
    {"loader": "ghostlocka17", "model": "SM-A175F", "match": "",
     "build": "`A175FXXS3BZA5` (`6.12.23`), `A175FXXS6CZG1` (`6.12.38`)",
     "kernel": "6.12.23", "kernels": ["6.12.23", "6.12.38"]},
    # other-brands.md: Huawei P50 Pro JAD-AL00, HarmonyOS 3.0.0.205/4.0.0.132/4.2.0.211, 5.4.86-qgki
    {"loader": "ghostlockp50pro", "model": "JAD-AL00", "match": "",
     "build": "HarmonyOS `3.0.0.205` / `4.0.0.132` / `4.2.0.211`",
     "kernel": "5.4.86-qgki", "kernels": ["5.4.86-qgki"]},
    # other-brands.md: Huawei MatePad 11 (2021) DBY-W09, HarmonyOS 4.2.0.213, 4.19.157
    {"loader": "ghostlockmatepad11", "model": "MatePad 11", "match": "",
     "build": "HarmonyOS `4.2.0.213`",
     "kernel": "4.19.157", "kernels": ["4.19.157"]},
]


def norm_status(status):
    s = (status or "").strip().lower()
    if s in ("tested", "maintainer verified", "field-tested"):
        return "verified"
    if s == "user reported":
        return "user-reported"
    if s in ("experimental", "upstream profile", "unverified candidate"):
        return "experimental"
    if s == "not supported":
        return "not-supported"
    return "unverified"


RANK = {"verified": 3, "user-reported": 2, "experimental": 1, "unverified": 0, "not-supported": -1}


def base_release(k):
    if not k:
        return ""
    m = re.match(r"(\d+)\.(\d+)(?:\.(\d+))?", k.strip())
    if not m:
        return ""
    return m.group(0)


def version_key(v):
    parts = [int(p) for p in v.split(".")]
    while len(parts) < 3:
        parts.append(0)
    return tuple(parts)


def derive_kernel_range(loader):
    bases = set()
    for d in loader.get("supported_devices", []):
        for k in ([d.get("kernel", "")] + list(d.get("kernels", []))):
            b = base_release(k)
            if b and "." in b:
                bits = b.split(".")
                bases.add(f"{bits[0]}.{bits[1]}")
    if not bases:
        return ""
    ordered = sorted(bases, key=version_key)
    return ordered[0] if len(ordered) == 1 else f"{ordered[0]}\u2013{ordered[-1]}"


def loader_verification(loader):
    values = [norm_status(d.get("status")) for d in loader.get("supported_devices", [])]
    values = [v for v in values if v != "not-supported"]
    if not values:
        return "unverified"
    return max(values, key=lambda v: RANK[v])


def releases_url(repo):
    repo = repo.rstrip("/")
    return repo + "/releases" if repo.startswith("https://github.com/") else repo


def main():
    with open(MANIFEST, "r", encoding="utf-8") as f:
        manifest = json.load(f)

    existing = {l["id"] for l in manifest["loaders"]}
    for extra in EXTRA_LOADERS:
        if extra["id"] in existing:
            continue
        full = {
            "id": extra["id"],
            "name": extra["name"],
            "method": extra["method"],
            "cve": extra.get("cve", ""),
            "repo": extra["repo"],
            "version": extra.get("version", ""),
            "url": "",
            "sha": "",
            "size": 0,
            "support": extra.get("support", extra["repo"]),
            "notes": extra["notes"],
            "supported_devices": extra["supported_devices"],
        }
        if "kernel_range" in extra:
            full["kernel_range"] = extra["kernel_range"]
        if "verification_status" in extra:
            full["verification_status"] = extra["verification_status"]
        manifest["loaders"].append(full)

    # Apply the documented upstream fills to the matching device rows.
    for fix in DOCUMENTED_DEVICE_UPDATES:
        loader = next((l for l in manifest["loaders"] if l["id"] == fix["loader"]), None)
        if loader is None:
            print(f"[TEMP ROOT] Update skipped: loader '{fix['loader']}' not in manifest.")
            continue
        matched = False
        for d in loader.get("supported_devices", []):
            if d.get("model") != fix["model"]:
                continue
            if fix.get("match") and fix["match"] not in (d.get("build") or ""):
                continue
            if "build" in fix:
                d["build"] = fix["build"]
            if "kernel" in fix:
                d["kernel"] = fix["kernel"]
            if "kernels" in fix:
                d["kernels"] = list(fix["kernels"])
            elif "kernel" in fix:
                d["kernels"] = [fix["kernel"]]
            matched = True
        if not matched:
            print(f"[TEMP ROOT] Update skipped: {fix['loader']} / {fix['model']} row not found.")

    # Kernel ranges stated in the loader notes (kept in sync with the manifest text).
    kernel_overrides = {
        "dirtyfalgvr": "5.10\u20136.18",
    }

    for loader in manifest["loaders"]:
        loader.setdefault("kernel_range", "")
        loader.setdefault("verification_status", "")
        if loader["id"] in kernel_overrides:
            loader["kernel_range"] = kernel_overrides[loader["id"]]
        if not loader["kernel_range"]:
            loader["kernel_range"] = derive_kernel_range(loader) or "not specified"
        if not loader["verification_status"]:
            loader["verification_status"] = loader_verification(loader)
        loader["source_repo"] = loader.get("source_repo") or loader["repo"]
        loader["download_url"] = loader.get("download_url") or loader.get("url") or releases_url(loader["repo"])
        if not loader.get("version"):
            loader["version"] = ""
        loader.setdefault("notes", "")

    manifest["schema"] = 2
    manifest["updated"] = "2026-12-20"

    with open(MANIFEST, "w", encoding="utf-8", newline="\n") as f:
        json.dump(manifest, f, indent=2, ensure_ascii=False)
        f.write("\n")

    entries = []
    for loader in manifest["loaders"]:
        label = (loader["name"] + " " + loader.get("version", "")).strip()
        for d in loader["supported_devices"]:
            verification = norm_status(d.get("status"))
            if verification == "not-supported":
                continue
            kernel = d.get("kernel") or (d.get("kernels") or [""])[0]
            firmware = (d.get("build") or "").replace("`", "").strip()
            entry = {
                "brand": d.get("brand", ""),
                "model": d.get("model", ""),
                "firmware": firmware,
                "kernel": kernel,
                "loader": label,
                "loader_id": loader["id"],
                "method": loader["method"],
                "verification": verification,
                "source": loader.get("source_repo", loader["repo"]),
            }
            # A blank stays blank when upstream gives no value; the note says why.
            missing = []
            if not kernel.strip():
                missing.append("kernel")
            if not firmware.strip():
                missing.append("firmware")
            if missing:
                entry["note"] = " and ".join(missing) + " not documented upstream"
            entries.append(entry)

    compat = {
        "schema": 1,
        "updated": "2026-12-20",
        "source": UPSTREAM,
        "generated_from": "resources/temp_root/loaders.json",
        "warning": "Each row is a documented report from the upstream project. A match on model and kernel is evidence, not a guarantee. A full reboot clears temporary root. Rows marked not supported upstream are left out of this table.",
        "entries": entries,
    }

    with open(COMPAT, "w", encoding="utf-8", newline="\n") as f:
        json.dump(compat, f, indent=2, ensure_ascii=False)
        f.write("\n")

    pinned = sum(1 for l in manifest["loaders"] if l.get("url") and l.get("sha") and l.get("size", 0) > 0)
    blank_kernel = sum(1 for e in entries if not e["kernel"].strip())
    blank_firmware = sum(1 for e in entries if not e["firmware"].strip())
    previous_compat_rows = 124
    added = len(entries) - previous_compat_rows
    print(f"loaders: {len(manifest['loaders'])}")
    print(f"compatibility entries: {len(entries)}")
    print(f"[TEMP ROOT] APK pinned: {pinned} of {len(manifest['loaders'])} loaders.")
    print(f"[TEMP ROOT] SHA256 recorded from upstream: {pinned} loaders.")
    print(f"[TEMP ROOT] Blank rows: {blank_kernel} kernel, {blank_firmware} firmware.")
    print(f"[TEMP ROOT] Compatibility: {len(entries)} rows (+{added} added).")
    for loader in manifest["loaders"]:
        if loader.get("url") and loader.get("sha") and loader.get("size", 0) > 0:
            continue
    empty = [l["id"] for l in manifest["loaders"] if not l["name"] or not l["method"] or not l["repo"]]
    print("invalid loaders:", empty)


if __name__ == "__main__":
    main()
