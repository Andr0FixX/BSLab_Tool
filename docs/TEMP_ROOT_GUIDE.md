# Temp Root (AI) — Operator Guide

The **🔥 TEMP ROOT (AI)** workspace grants a *temporary* root shell on a booted
Android device using a user-space exploit, delivered over ADB. Nothing it does
survives a reboot.

> **This is not a flashing feature.** It never touches BootROM, EDL, Sahara,
> Firehose, BROM, or Odin Loke. It does not read, write or start any loader from
> `resources/loaders/`. If you need persistent root or a partition-level repair,
> this is the wrong tab.

---

## 1. What "temporary root" means here

A temporary root is a root shell that exists **only for the current boot**. The
exploit gains kernel-level privilege in memory; on reboot the device returns to
its normal, unrooted state with no system partition modification.

Practical consequences you must tell your customer:

| Property | Temporary root (this tab) | Permanent root (Magisk / KernelSU) |
|---|---|---|
| Survives reboot | **No** | Yes |
| Modifies `boot` / `system` | No | Yes |
| Trips Knox / warranty flags | Usually not | Usually yes |
| Needs bootloader unlock | **No** | Usually yes |
| Wipes user data | No | Often yes |
| Good for | Diagnostics, ADB debloat, pulling protected data, verifying a repair | Daily root apps |

Temporary root is the right tool when you need root *once*, right now, and want
the device handed back in its original state.

---

## 2. Requirements

1. **Phone booted into Android**, not recovery, not fastboot, not EDL.
2. **USB debugging enabled** — Settings → About phone → tap *Build number* 7×,
   then Developer options → *USB debugging*.
3. **The RSA prompt accepted.** The first `adb devices` triggers a dialog on the
   phone. Until you tap **Allow**, the device shows as `unauthorized` and every
   action in this tab refuses to proceed.
4. **ADB present.** The tool uses its bundled `adb.exe`; no separate install is
   required.
5. **The exact build matters.** Temporary-root exploits are tied to a specific
   kernel release and page size. See §5.

---

## 3. The five steps

The tab is laid out as a left-hand control column and a right-hand real-time log.
Every button runs a real command and prints the real output. Nothing is simulated.

### Step 1 — CHECK DEVICE

Runs, in order:

```text
adb devices -l
getprop ro.product.model
getprop ro.build.display.id
getprop ro.build.version.release
getprop ro.build.version.security_patch
getprop ro.product.device
uname -r
getconf PAGE_SIZE
id
```

The parsed identity is rendered in the **Device Info** panel:

| Field | Source | Why it matters |
|---|---|---|
| Model | `ro.product.model` | Primary key for loader matching |
| Build | `ro.build.display.id` | Exact-build confirmation |
| Android | `ro.build.version.release` | Vendor exploit applicability |
| Security patch | `ro.build.version.security_patch` | Whether the CVE is already patched |
| Device codename | `ro.product.device` | Disambiguates models sharing a name |
| Kernel | `uname -r` | The single most important field |
| Page size | `getconf PAGE_SIZE` | 4 KB vs 16 KB determines the payload variant |

If no device is in `device` state the log says exactly why:

```text
[-] No ADB device in 'device' state. Unlock the phone, accept the USB debugging
    prompt, then run Check Device again.
```

An `unauthorized` device is **not** treated as connected.

### Step 2 — DETECT LOADER

Matches the identity from Step 1 against `resources/temp_root/loaders.json`.
See §5 for the rules. The result is one of four states, written into the
**Loader Result** panel.

### Step 3 — DOWNLOAD & INSTALL LOADER

1. Downloads the pinned APK for the matched loader.
2. Computes SHA256 and compares it against the manifest.
   **A mismatch aborts the install and deletes the partial file.**
3. `adb push` to `/data/local/tmp/`.
4. `adb install -r`.
5. `adb shell am start` (or `monkey`) to open the loader UI.

The installer is only reported as installed when the device answers `Success`.
Any other response is logged verbatim:

```text
[-] Install failed: the device did not answer 'Success'.
```

### Step 4 — RUN EXPLOIT

Launches the loader package on the device and streams the real output. Most
loaders need a tap in their own UI to start; the tool tells you when that is the
case rather than pretending it ran.

### Step 5 — VERIFY ROOT

```text
adb shell su -c id
```

**Success is claimed only when the output contains `uid=0`.** Anything else is
reported as failure:

```text
[-] 'su -c id' did not return uid=0. Temp root was NOT granted.
```

This is the only honest test. A loader UI saying "Rooted!" is not evidence; a
`uid=0` shell is.

---

## 4. AI ANALYSE DEVICE

Sends the real device properties — model, build, Android version, security
patch, kernel, page size — to the configured LLM and asks which loader from the
upstream `awesome-temporary-root` project is compatible.

- The AI **recommends**; it never executes anything.
- The locally matched candidates are included in the prompt as context, so the
  model is answering about *your* device, not a generic one.
- Without an API key the button reports plainly and stops:

```text
[-] AI Analysis requires an API key. Configure it in Settings.
```

Treat the AI answer as a second opinion. The manifest match in Step 2 is
deterministic; the AI is useful for explaining *why* a device is unsupported and
for suggesting alternatives.

---

## 5. Matching rules — why a listed device can still say NOT SUPPORTED

This is the most important section. Matching is deliberately conservative,
because a wrong loader is worse than no loader.

A row matches when:

| State | Condition | Reported as |
|---|---|---|
| `ExactBuild` | Model **and** kernel **and** build all match | ✅ **SUPPORTED** |
| `KernelMatch` | Model **and** kernel match; build differs | ✅ **SUPPORTED** (build noted as differing) |
| `ModelOnly` | Model is listed, but the documented kernel differs | ❌ **NOT SUPPORTED** |
| `NotSupported` | No row lists this model | ❌ **NOT SUPPORTED** |
| `Unknown` | Device could not be read | ❓ **UNKNOWN** |

The reasoning:

- **A model-only hit is not support.** The same model ships several kernel
  builds across regions and OTA levels, and the exploit is kernel-specific.
  Claiming support there would produce a failed exploit the user blames on us.
- **A kernel-only hit is not reported at all.** A kernel release like
  `5.10.198` ships on dozens of unrelated devices, so matching on kernel alone
  would generate confident nonsense.

`ModelOnly` explains itself with the kernel it expected:

```text
Root My Galaxy: model listed, but the documented kernel is 5.10.198 and yours differs.
```

`Unknown` is distinct from `NotSupported` on purpose: "I could not read the
device" and "this device is not supported" are different problems.

---

## 6. The loader catalog

`resources/temp_root/loaders.json` is generated from the upstream
[`fynks/awesome-temporary-root`](https://github.com/fynks/awesome-temporary-root)
support tables. It is **not** hand-written, and it is not a list of guesses.

Current contents: **16 loaders**, **104 documented device rows**, **15 with a
pinned APK and SHA256** computed from the real release asset.

| Loader | Method | Version | Device rows |
|---|---|---|---|
| Shark-en | CVE-2026-98260 (POSIX CPU timers) | v2.6.1 | 40 |
| Root My Galaxy | GhostLock | v0.2.65 | 35 |
| GhostLock | GhostLock | pre-release | 7 |
| DFRoot | DirtyFrag | v4.7 | 5 |
| DirtyFrag | DirtyFrag | v1.19 | 3 |
| Root My Galaxy Extended | GhostLock | build from source | 3 |
| LSPrivilege / GhostLock App | GhostLock | pre-release | 3 |
| Root My Device (Witaqua) | GhostLock | v0.0.8 | 3 |
| RootMyVivo | GhostLock | 1.5.6 | 2 |
| TimerRoot | CVE-2026-98260 (POSIX CPU timers) | bingchiling | 1 |
| UniRoot | DirtyFrag + GhostLock | v5.0.0 | 1 |
| GhostSam | GhostLock | v0.2.4 | 1 |
| DirtyFalg-vr | DirtyFrag | v1.16-vr.2 | — |
| Root My Pixel | GhostLock | v1.5 | — |
| Root My Device (tqmane) | GhostLock | rmd-20260922 | — |
| ANB Root | GhostLock | v2.4.1 | — |

**Root My Galaxy Extended** is the only loader with no pinned APK — upstream
publishes no release asset, so it must be built from source. The tab reports
this instead of offering a download that would fail.

### Manifest schema

```jsonc
{
  "schema": 1,
  "updated": "2026-12-13",
  "source": "https://github.com/fynks/awesome-temporary-root",
  "warning": "Temporary root disappears on reboot. ...",
  "loaders": [
    {
      "id": "dirtyfrag",
      "name": "DirtyFrag",
      "method": "DirtyFrag",
      "cve": "CVE-2026-43284",
      "repo": "https://github.com/mitschud/DirtyFrag",
      "version": "v1.19",
      "url": "https://github.com/.../DirtyFrag-v1.19.apk",
      "sha": "c764fc7e653b0a3f...",
      "size": 316597,
      "support": "https://github.com/mitschud/DirtyFrag",
      "notes": "Samsung-focused. ...",
      "supported_devices": [
        {
          "model": "SM-S911B",
          "models": ["SM-S911B"],
          "device": "Galaxy S23",
          "build": "…",
          "kernel": "5.15.94",
          "kernels": ["5.15.94"],
          "status": "Confirmed",
          "brand": "samsung"
        }
      ]
    }
  ]
}
```

### Adding a loader

1. Add the entry to `loaders` with a real `url` and a `sha` you computed from
   the actual downloaded asset. **Never copy a hash you did not verify.**
2. Add rows to `supported_devices` with the real `kernel` from `uname -r`.
3. Rebuild — the manifest is copied to the output as a `Content` item.

---

## 7. Honest failure modes

Every one of these is a real message the tool prints.

| Situation | Message |
|---|---|
| No device in `device` state | `[-] No ADB device in 'device' state. Unlock the phone, accept the USB debugging prompt, then run Check Device again.` |
| Device model not in catalog | `[-] UNKNOWN — no loader in the manifest lists this model.` |
| Model listed, kernel differs | `[-] NOT SUPPORTED for this build.` + the expected kernel |
| Download fails or hash mismatch | download aborted, `.part` file deleted, no install attempted |
| Install rejected | `[-] Install failed: the device did not answer 'Success'.` |
| `su` returns nothing / non-root | `[-] 'su -c id' did not return uid=0. Temp root was NOT granted.` |
| AI without a key | `[-] AI Analysis requires an API key. Configure it in Settings.` |

There is no code path that reports root without a `uid=0` shell, and none that
reports a loader as installed without a `Success` from the package manager.

---

## 8. Troubleshooting

| Symptom | Cause | Fix |
|---|---|---|
| Device shows `unauthorized` | RSA prompt not accepted | Unlock the phone, tap **Allow** (tick "always allow"), re-run Check Device |
| Device not listed at all | USB debugging off, or cable is charge-only | Enable debugging; try another cable/port |
| `adb` says `offline` | Stale ADB server | Restart the ADB server, or replug |
| NOT SUPPORTED on a listed model | Kernel differs from the documented row | Compare `uname -r` against the expected kernel shown in the log |
| UNKNOWN on a common device | Device props could not be read | Re-run Check Device; confirm the device is in `device` state |
| Install fails with `INSTALL_FAILED_*` | Version downgrade, signature clash, or no space | Uninstall the previous loader, free storage, retry |
| `su -c id` returns `uid=2000` | Exploit did not land | Check the loader UI on the device; verify the build matches |
| Root works, then vanishes | Reboot | Expected — temporary root does not survive reboot |

---

## 9. Safety notes

- **Temporary root is still root.** A mistake can delete system data. Back up
  user data first if the job is a repair.
- **Loaders are third-party APKs.** They are pinned and SHA256-verified against
  the manifest, but they are not audited by us. The manifest pins a specific
  release so an upstream force-push cannot silently change what you install.
- **Do not use this on a device you do not own or are not authorised to service.**
- **Reboot when finished.** Leaving a temporary root in place is unnecessary
  exposure on a customer device.
