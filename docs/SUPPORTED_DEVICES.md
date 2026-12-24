# Supported Devices

This page lists the loader profiles that BS Lab Tool can actually fetch and use.
**It is generated from the real manifest** (`loaders/spd/loader_manifest.json`), so a
device appears here only if its FDL1, FDL2 and exploit files are published and hashed.

Current coverage:

| Chipset family | Device profiles | Loader files |
|---|---|---|
| SC9863A (Spreadtrum) | 11 | 22 |
| UD710 | 8 | 16 |
| UMS312 | 2 | 4 |
| UMS512 / T610 | 12 | 24 |
| UMS9230 / T612 | 27 | 54 |
| UMS9230E | 1 | 2 |
| UMS9620 | 8 | 16 |
| **Total** | **69** | **157** |

A *device profile* is one folder under `loaders/spd/<chipset>/<device>/`. Most
contain two files: `fdl1-dl.bin` (first-stage loader) and `fdl2-dl.bin`
(second-stage loader). Profiles for the CVE-2022-38694 bypass also carry
`custom_exec_no_verify_65015f08.bin`.

---

## How to use this list

1. Open **Cloud Loader Manager**.
2. Pick your device from the **Device** dropdown. The list is built from the live
   manifest, so it matches this page.
3. Click **Sync**. Each file is downloaded and its **SHA256 is checked** before it is
   accepted. A mismatch is re-downloaded, never trusted.

If your model is not listed, choose the matching **universal** profile for its
chipset (see below) or contribute a profile — see *Contributing a profile*.

---

## Device profiles

### sc9863a — 11 device profiles

| Device folder | Files | Notes |
|---|---|---|
| `sc9863a_Hisense_v40_HLTE229` | 2 |  |
| `sc9863a_Itel_Vision_3` | 2 |  |
| `sc9863a_Nokia_C3_by@HikariCalyxTech` | 2 | Contributed profile |
| `sc9863a_Realme_C11_2021_RMX3231_Narzo_50i_RMX3235` | 2 |  |
| `sc9863a_ZTE_Blade_A31` | 2 |  |
| `sc9863a_ZTE_Blade_A51` | 2 |  |
| `sc9863a_ZTE_Blade_A52` | 2 |  |
| `sc9863a_ZTE_Blade_A5_2019` | 2 |  |
| `sc9863a_ZTE_Blade_A7_2019` | 2 |  |
| `sc9863a_ZTE_Blade_v2020_smart` | 2 |  |
| `sc9863a_ZTE_Voyage_40se_v4` | 2 |  |

### ud710 — 8 device profiles

| Device folder | Files | Notes |
|---|---|---|
| `ud710_K-TouchBeeA7` | 1 |  |
| `ud710_coolpad_x10` | 2 |  |
| `ud710_hisense_HNR551T` | 2 |  |
| `ud710_hisense_a7` | 1 |  |
| `ud710_hisense_a7cc` | 1 |  |
| `ud710_tyyh2020` | 1 |  |
| `ud710_tyyh2021` | 1 |  |
| `ud710_xiaolajiao20` | 1 |  |

### ums312 — 2 device profiles

| Device folder | Files | Notes |
|---|---|---|
| `ums312_MeiBlue_10_10s` | 2 |  |
| `ums312_for_android9_10_MeiBlue_10_10s_repack` | 2 |  |

### ums512 — 12 device profiles

| Device folder | Files | Notes |
|---|---|---|
| `ums512_GIONEE_GT9` | 2 |  |
| `ums512_Motorola_Moto_G20` | 2 |  |
| `ums512_OYSIN_m60p_v5000` | 2 |  |
| `ums512_Realme_C21y_RMX3261_RMX3263` | 2 |  |
| `ums512_Realme_C25y_RMX3269_by_tg@R0rt1z2` | 2 | Contributed profile |
| `ums512_Umidigi_G1_Max` | 2 |  |
| `ums512_ZTE_Axon20_4G_A2121E_P618A01` | 2 |  |
| `ums512_hisense_a5pro` | 1 |  |
| `ums512_hisense_a5procc` | 1 |  |
| `ums512_hisense_hi_reader` | 2 |  |
| `ums512_hisense_q5` | 1 |  |
| `ums512_infinix_hot_12_play_nfc` | 2 |  |

### ums9230 — 27 device profiles

| Device folder | Files | Notes |
|---|---|---|
| `ums9230_Baidu_Qinghe_V20` | 3 |  |
| `ums9230_Blackview_A85` | 3 |  |
| `ums9230_Doogee_T10_EMMC` | 3 |  |
| `ums9230_Doogee_T10s` | 3 |  |
| `ums9230_HMD_Pulse_series_by@HikariCalyxTech` | 3 | Contributed profile |
| `ums9230_IIIF150_B2` | 3 |  |
| `ums9230_Infinix_Hot_30i_base230522` | 3 |  |
| `ums9230_Nokia_G21` | 3 |  |
| `ums9230_RYHT_X90` | 3 |  |
| `ums9230_Realme_C31_RMX3501` | 3 |  |
| `ums9230_Realme_C33_RMX3624` | 3 |  |
| `ums9230_Realme_Note_50_RMX3834 (1)` | 3 |  |
| `ums9230_Realme_narzo_50i_prime_RMX3506` | 3 |  |
| `ums9230_Umidigi_A15` | 3 |  |
| `ums9230_Umidigi_Active_T1` | 3 |  |
| `ums9230_alldocube_iplay_50_mini_EN_20230527_EMMC` | 3 |  |
| `ums9230_i15pro` | 3 |  |
| `ums9230_itel_P40+_base230619_v2` | 3 |  |
| `ums9230_itel_S23_base230605` | 3 |  |
| `ums9230_itel_vision_3_plus` | 3 |  |
| `ums9230_itel_vision_5_plus` | 3 |  |
| `ums9230_moto_e13_v2` | 3 |  |
| `ums9230_moto_g04` | 3 |  |
| `ums9230_moto_g14` | 3 |  |
| `ums9230_tecno_spark_8c` | 3 |  |
| `ums9230_universal_unlock_EMMC` | 3 | Universal profile (not a single model) |
| `ums9230_universal_unlock_UFS.dangerous` | 3 | ⚠️ Universal unlock — see warning below |

### ums9230e — 1 device profiles

| Device folder | Files | Notes |
|---|---|---|
| `ums9230e_Tecno_KL4` | 3 |  |

### ums9620 — 8 device profiles

| Device folder | Files | Notes |
|---|---|---|
| `ums9620_RG_556` | 2 |  |
| `ums9620_RG_CUBE` | 2 |  |
| `ums9620_ZTE_universal` | 2 | Universal profile (not a single model) |
| `ums9620_bihee_a89_v3` | 2 |  |
| `ums9620_hisense_h60` | 2 |  |
| `ums9620_tcl_t508n_v6` | 2 |  |
| `ums9620_universal_unlock_dramtype1` | 2 | Universal profile (not a single model) |
| `ums9620_universal_unlock_dramtype2` | 2 | Universal profile (not a single model) |

---

## Universal profiles

Some folders are not tied to a single retail model. They are named `*universal*`
and cover a whole chipset family. Use them when no model-specific profile exists.

| Profile | Intended use |
|---|---|
| `ums9230_universal_unlock_EMMC` | UMS9230 devices with eMMC storage |
| `ums9620_universal_unlock_dramtype1` | UMS9620 with DRAM type 1 |
| `ums9620_universal_unlock_dramtype2` | UMS9620 with DRAM type 2 |

> [!WARNING]
> **`ums9230_universal_unlock_UFS.dangerous`**
>
> The folder name carries a `.dangerous` suffix on purpose. Universal UFS unlock
> profiles have been observed to brick devices when the eMMC/UFS variant or the
> firmware revision does not match. It is published because it is sometimes the only
> option for a locked device, **not** because it is safe.
>
> Use it only when you accept that the device may not boot afterwards, and only after
> you have a full dump you can restore.

---

## Chipsets with native protocol engines

The table above covers **loader-based Unisoc BSL work**. The tool also speaks to
these families through dedicated native engines:

| Family | Protocol | Entry mode |
|---|---|---|
| Qualcomm | Sahara → Firehose | EDL (9008) |
| MediaTek | BROM → DA | BROM / Preloader |
| Samsung | Odin / LOKE | Download mode |
| Unisoc | BSL (0x7E) | BSL / Diag mode |

For Qualcomm and MediaTek the loader is resolved from `resources/loaders/`.
Qualcomm Firehose programmers are shipped with the build, and the Cloud Loader
window can also sync missing ones from GitHub. The Qualcomm manifest uses the same
honest rules as Unisoc: the remote manifest is fetched and parsed, each file is
verified against its SHA256, and a failed entry is reported, not hidden.

---

## Contributing a profile

A profile is accepted only when it is real:

1. Provide `fdl1-dl.bin` and `fdl2-dl.bin` dumped from the actual device.
2. Place them in `loaders/spd/<chipset>/<device>/`.
3. Run the generator so the manifest gets a real SHA256 per file:

   ```bat
   python scripts/generate_loader_manifest.py
   ```

   The script downloads every file from the repository, hashes the **actual bytes**,
   and writes both `loaders/spd/loader_manifest.json` and the in-app copy at
   `resources/loaders/spd/loader_manifest.json`. A file that cannot be downloaded
   stops the run with an error — nothing is guessed.

4. Commit both the files and the regenerated manifest.

Profiles whose files are missing, unreadable, or whose hash does not match are
**skipped by the app**, not silently used.
