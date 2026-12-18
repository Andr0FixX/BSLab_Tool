# Changelog

## v2.7.3 — 2026-12-18

**Hardware-readiness release.** MediaTek Smart UI, complete loader manifests, native fixes and Velopack delta update.

### Added

- MediaTek Advanced Mode: 3 sections (Connection, Loader, Flash Mode) with a scroll-free layout and no text cut-off.
- Loader manifests for MediaTek, Qualcomm, SPD, Huawei, Kirin and Samsung PIT. Every listed path resolves to a real file; all Qualcomm SHA256 hashes match.
- Tooltips on every button in the 5 module pages (MediaTek, Fastboot, Samsung, Unisoc, Huawei).
- Velopack delta update support in the auto-updater.
- Device probing and version native ABI extracted from the UI into `DeviceService`.

### Fixed

- MediaTek flash completion message no longer says partitions were verified or that the phone is rebooting. It now says the DA ACKed the writes and the content was not read back.
- MediaTek handshake log no longer claims storage is online or ready for flashing before GPT is read.
- MediaTek DA resolution now honours the selected DA file and warns before flashing when the DA file is missing.
- Huawei loader manifest now uses `kirin970` instead of `unknown`, so auto loader selection works.
- MediaTek generic DA fallback now picks `MTK_AllInOne_DA.bin` instead of a `.crp` preloader file.
- Huawei image flash message now says the feature is not implemented and no data was written.
- Native fixes for Qualcomm Sahara, Unisoc engine, Huawei PCUI and Samsung Odin flasher.

---

## v2.7.0 — 2026-12-13

**Major release.** Adds the Temp Root (AI) workspace and completes the repository
reorganization started in v2.6.4.

### New: Temp Root (AI) workspace

A dedicated ADB-only temporary-root tab, deliberately separate from the
BootROM/EDL loaders — nothing in this tab reads, writes or starts an SPD/MTK/
Qualcomm loader.

- **16 loaders** and **104 documented device rows**, generated from the upstream
  `fynks/awesome-temporary-root` support tables rather than hand-written.
- 15 of the 16 loaders ship a pinned APK with a SHA256 computed from the real
  release asset. LSPrivilege is additionally cross-checked against the upstream
  `sha256sum.txt`.
- **CHECK DEVICE** runs `adb devices -l`, `getprop`, `uname -r`, `getconf PAGE_SIZE`
  and `id`, then renders the parsed identity in a readable panel.
- **DETECT LOADER** matches that identity and reports Supported / Not Supported /
  Unknown together with the exact reason.
- **DOWNLOAD & INSTALL LOADER** downloads the pinned APK, verifies SHA256 against
  the manifest, pushes it, and runs `pm install -r` — refusing to continue unless
  the device answers `Success`.
- **VERIFY ROOT** only reports success when `su -c id` returns `uid=0`.
- **AI ANALYSE DEVICE** uses the existing opt-in `AiAssistantClient` to recommend a
  loader. Without an API key it says so plainly rather than guessing.

Matching is intentionally conservative: a model-only hit is reported as
**NOT SUPPORTED**, and a kernel-only hit is not reported at all, because the same
kernel release ships on dozens of unrelated models.

### Changed

- Repository reorganized: loaders under `resources/`, documentation under `docs/`.
- `version.json` is the single source of truth for the latest published release and
  now carries an `unpublished` flag so a version can be announced before its
  installer asset exists.

### Fixed

- The Temp Root loader manifest is now deployed next to the executable. Without
  this, a shipped build reported "manifest missing" on every Detect Loader click.
- `AutoUpdaterDialogWindow` reads the running version from the assembly instead of
  a hardcoded constant, so the auto-updater no longer always reports UP TO DATE.

### Build gates

- `dotnet build` — 0 warnings, 0 errors
- `dotnet test` — 326 passed, 0 failed
- `ModuleStatusGen --check` — clean

---

## 2026-12-13 — Real auto-updater, cloud loader fix, and repository documentation

### 1. The auto-updater no longer always says "up to date"

**Before:** `AutoUpdaterDialogWindow` held `private const string CurrentVersion = "v2.6.4"`
and `private string _latestTag = "v2.6.4"`. Both sides of the comparison were
hardcoded to the same value, so the dialog reported `UP TO DATE` no matter what had
actually been published.

**After:**

- The running version is read from the assembly (`UpdateService.ReadRunningVersion()`),
  and `BSLabTool.UI.csproj` now stamps `<Version>2.6.4</Version>` so that value is real.
- `Services/UpdateService.cs` performs real semantic comparison: missing components
  count as zero (`2.6` == `2.6.0`), pre-release suffixes are ignored, and four states
  are distinguished — `UpToDate`, `UpdateAvailable`, `AheadOfPublished`, `Unknown`.
- `AheadOfPublished` is new: a development build newer than the latest release is no
  longer offered a "downgrade update".
- `Unknown` is reported explicitly when either version cannot be read. An unreachable
  API is **not** treated as "current" — that was the original honesty failure.

### 2. `version.json` is now the authority for the latest release

- New file at the repository root. The updater reads it first (small, cache-free,
  names the installer explicitly) and falls back to the GitHub releases API.
- The published `download_url` points at the **real** asset,
  `BSLab_Tool_PRO_v2.6.4_Setup.exe`. The previously assumed name `BSLabTool_Setup.exe`
  returns HTTP 404 — verified, not assumed.
- An `unpublished` flag lets a version be announced before its installer exists, so
  the updater reports "no installer asset" instead of offering a download that fails.

### 3. Cloud Loader 404 explained and handled

The 404 was **not** a wrong URL. `CloudLoaderSyncService.DefaultManifestUrl` already
pointed at `loaders/spd/loader_manifest.json`; the problem was that the manifest had
never been published there. Verified states:

| Path | Result |
|---|---|
| `loaders/spd/loader_manifest.json` | 404 — manifest not published |
| `loaders/spd/<chipset>/<device>/fdl*.bin` | 200 — the 157 binaries are present |
| `resources/loaders/spd/loader_manifest.json` | 200 — but a stale v1 listing only 3 files |

Changes:

- **404 is no longer retried.** It is not a transient fault; retrying cannot make a
  missing file appear. The failure is reported at once.
- **New `DescribeManifestFailure`** turns a 404 into an actionable sentence naming the
  URL and the cause, instead of passing on
  `Response status code does not indicate success: 404 (Not Found)`.
- Verified that `BuildUrl` correctly percent-encodes device folders containing `@`
  and `+` (5 real profiles do). Spot-checked 4 random loader URLs on GitHub: all 200.

### 4. Repository history merged

- Local `main` and GitHub `main` had diverged by 17 and 5 commits respectively from a
  common ancestor. Merged. The only conflict was
  `resources/loaders/spd/loader_manifest.json`, resolved in favour of the real
  69-device manifest over the stale 3-file v1 listing.

### 5. Documentation

- `docs/DRIVER_SETUP.md` — driver matrix, one-click install, the unsigned-INF
  situation, Zadig/libwdi recovery, ghost-port cleanup.
- `docs/SUPPORTED_DEVICES.md` — **generated from the real manifest**: 69 device
  profiles across 7 chipsets, 157 loader files. Includes a warning for
  `ums9230_universal_unlock_UFS.dangerous`.
- `docs/TROUBLESHOOTING.md` — symptom → cause → fix, using the real error codes the
  code emits (`CHIPSET_LOADERS_MISSING`, `LOADER_NOT_FOUND`, Win32 1223, `0xE000024B`).
- `README.md` repository layout updated with `loaders/`, `docs/`, `resources/drivers/`
  and `version.json`.

### 6. Tests

- `UpdateServiceTests` — 30 tests covering version ordering, pre-release handling,
  the four update states, `version.json` parsing, the `unpublished` flag, and the
  requirement that the running build carries a comparable version.
- Suite total: **267 → 297 passing, 0 failing.**

---

## 2026-12-13 — Pillars 1–4: driver manager, cloud sync, universal abort, bridge safety

### Pillar 1 — Driver Manager (no Zadig)

- New services: `DriverPackageInspector` (real INF parsing, `pnputil /enum-drivers`
  parsing, honest install-outcome classification, libwdi/SPRD conflict detection),
  `ElevationHelper` (UAC `runas`; Win32 1223 = prompt cancelled),
  `DriverPackageLocator` (resolves `<baseDir>\resources\drivers` first),
  `ProcessRunner` (cancellable process run).
- `UsbDriverDoctorWindow` rewritten: real scan on load, 1-click install all via
  elevated `pnputil /add-driver … /install`, working cancel button, per-INF exit-code
  reporting, and `UNKNOWN` rather than "absent" when the driver store cannot be read.
- Native `UnisocEngine::Connect` now tries the official SPRD COM port (`usb2ser.sys`)
  **first**, falling back to WinUSB bulk only when that fails.
- New `IBslTransport` abstraction plus `WinUsbBulkTransport`, so the BSL and FDL
  engines can speak over either transport.

### Pillar 2 — Cloud Loader (multi-device)

- Device dropdown populated from the real manifest (69 devices). Rows are keyed
  `DeviceKey|FileName`, because file names repeat across devices.
- **Bug fixed:** an existing file was skipped without being hashed. A SHA256 mismatch
  now forces a re-download instead of being trusted.
- **Bug fixed:** `ResolveLocalPath` accepted absolute paths and traversal segments.
  Rooted paths and invalid file-name characters are now rejected.

### Pillar 3 — UI honesty and safety

- Emergency abort now signals all seven native engines (Unisoc, QC, QC_Diag, MTK,
  Samsung, Huawei, Unpacker), each guarded independently.
- Unisoc handshake is abortable mid-sync via a `Task.WhenAny` loop.
- **Native bug fixed:** `QcFirehose::FlashPartition` and `ErasePartition` never
  cleared the QC abort flag, so a single abort made every later flash and erase fail
  instantly. `QcClearAbort()` added at both entry points.
- Empty click handlers now call `ReportUnsupportedAsync` instead of silently doing
  nothing.

### Pillar 4 — Bridge safety

- `GC.KeepAlive` on both locally created progress delegates, so the GC cannot collect
  the function pointer while native code still holds it.
- Wired the `payload.bin` exports so A/B OTA unpacking is real.
- 31 orphaned P/Invokes formally retired with `RetiredExportAttribute` and a comment
  naming the reason. No C++ function was deleted, preserving ABI stability.

### Finding — the shipped driver INFs are unsigned

All 9 INFs under `resources/drivers` declare a `CatalogFile` but ship no `.cat`, and
no vendor `.sys` files either (they bind to in-box `usbser.sys` / `winusb.sys`).
`pnputil` therefore rejects them unless Driver Signature Enforcement is off. The UI
detects this before running `pnputil` and logs it per INF. **Driver signing itself is
still open** — see `docs/DRIVER_SETUP.md`.

- **Bug fixed:** `TryReadPackage` treated any `.cat` in the folder as this INF's
  catalogue. It now resolves the exact file named in `CatalogFile=`.

### Housekeeping

- `github_upload/` is its own 650 MB git repository and is now ignored here; it is
  pushed separately. `.workbuddy-ai/` local state is ignored.
- `loaders/spd/loader_manifest.json` is the published manifest;
  `resources/loaders/spd/loader_manifest.json` is the in-app mirror, kept identical.
- `Extract_Loaders.ps1` and `scripts/generate_loader_manifest.py` added.

---

## 2026-12-12 — Loader deployment and generic loader resolution

### 1. Loaders are deployed to the runtime folder
- Before: `bin\Debug\net8.0-windows\resources\` had no `loaders` folder, so a
  runtime flash could not find any loader.
- After: `BSLabTool.UI.csproj` copies `..\..\..\resources\loaders\**\*.*` to
  `resources\loaders\` next to the exe. Verified count: 2403 files.

### 2. New `Services/LoaderResolver.cs`
- Resolves a loader from `AppDomain.CurrentDomain.BaseDirectory` +
  `resources\loaders\<chipset>`.
- A loader is only returned when a real file name contains the SoC or model
  keyword. Nothing is guessed.
- A missing keyword or a missing chipset folder returns false with the reason
  `CHIPSET_LOADERS_MISSING` or `LOADER_NOT_FOUND`.
- `Describe(path)` prints the real size and SHA256 for the log.

### 3. Qualcomm loader selection is generic (`MainWindow.UatExtensions.cs`)
- Before: a long `if` chain returned hardcoded file names such as
  `jasmine_prog_emmc_firehose_Sdm660_ddr.elf`, and ended with an absolute
  `C:\BSLab_Tool\...` fallback.
- After: the model text gives SoC/codename keywords (for example `sdm660`,
  `msm8953`, `sm6250`, `jasmine`, `daisy`). `LoaderResolver` searches the real
  files, brand folder first. The log shows `[LOADER] Requested`, `[LOADER] Resolved`
  (with size and SHA256), or `[LOADER] NOT FOUND ... Flash aborted`.
- All four flash call sites stop with an honest message when no loader is found.

### 4. Unisoc FDL selection is generic
- Before: `fdl1_tiger.bin` / `fdl1_sc9863a.bin` were hardcoded.
- After: the platform keyword (`sc9863a` or `tiger`) is searched in
  `resources\loaders\spd`, then `resources\loaders\unisoc\universal\FDL1|FDL2`.
  No hit means an empty result and an honest log line.

### 5. No absolute paths in the UI code
- Every `AppPaths.Resolve(@"C:\BSLab_Tool\...")` became
  `Path.Combine(AppPaths.BaseDirectory, ...)` (11 files) and the XAML sample
  paths became relative text.
- The only remaining `C:\BSLab_Tool` string is `AppPaths.LegacyRoot`. It maps old
  stored absolute paths to the real install folder and is not a dependency on
  that folder.

### 6. Duplicate `resources\resources` folders removed
- Removed in `dist_new`, `dist_clean`, `dist_release` and
  `BSLab_Tool_v2.5_PRO_dist_new_2026-11-20` (about 1.5 GB). Each outer
  `resources` folder was checked first and has more files.

### Checks
- `dotnet build`: 0 warnings, 0 errors.
- Runtime loader count: 2403 files under
  `bin\Debug\net8.0-windows\resources\loaders`.

## 2026-12-12 — Honest behavior enforcement

No new fake success text was added. Unsupported paths now say UNSUPPORTED or show the real check.

### 1. Unisoc diag read (`MainWindow.xaml.cs`, `OnUnisocDiagReadInfoClicked`)
- Before: printed "Port Status: Synchronized & Ready", "Security Engine: Active",
  and "Diag Diagnostics completed with 0 errors!" after only listing a COM port.
- After: prints the real port and the selected model, then says the diag sync was
  not attempted and the security engine was not read. Calls
  `ReportUnsupportedAsync("Unisoc.DiagRead", ...)`.

### 2. AI workflow completion (`MainWindow.xaml.cs`, `OnAiExecuteWorkflowClicked`)
- Before: always printed "Phones successfully serviced with 0 errors" and
  "Workflow Completed Successfully".
- After: counts real steps, real errors and unsupported steps. Prints
  "All executed steps succeeded (N step(s)). Unsupported steps: M." only when a
  real step ran with zero errors; otherwise "[WORKFLOW INCOMPLETE] ...".
- The two fake step lines ("Temporary corrupt sectors cleared", "Verified binary
  committed to flash storage") now say the step was skipped / not executed.

### 3. Backup and restore (`MainWindow.xaml.cs`)
- WhatsApp session injection: removed the fake "Session Injected Successfully!"
  and the "ZERO OTP REQUIRED" claim. It now says no session was injected.
- Partition dump: removed the 16 MB / 32 MB zero-filled files and the
  "Partitions Dumped Successfully!" message. It now reports UNSUPPORTED and
  writes no file.
- Contacts / SMS / call logs: success now requires the file to exist with a
  size above zero, and the message shows the real byte count.
- UserData restore: success now requires a real device ack (`adb shell ls /sdcard/`).
  Otherwise it shows "UserData restore FAILED: no device ack".

### 4. Boot image extraction (`MainWindow.xaml.cs`)
- Before: "Boot image successfully extracted in 3 seconds!" with a hardcoded time.
- After: real elapsed time from the extractor process (`ExitTime - StartTime`)
  and the real file size. If no file was written, it says so and offers no flash.

### 5. MediaTek factory modem status (`MainWindow.xaml.cs`)
- Before: "Factory Modem Status: SYNCHRONIZED & READY (AT OK)".
- After: "AT handshake OK on COMx (real AT "OK" reply)". The line only prints
  inside the branch that already required a real `AT` -> `OK` reply.

### 6. Network baseband port list (`Views/NetworkBasebandSuiteWindow.xaml.cs`)
- Before: fallback added "COM3: Qualcomm Diag (Simulated)" and
  "COM4: MediaTek Meta VCOM (Simulated)".
- After: no hardcoded ports. It uses the registry list, then plain
  `SerialPort.GetPortNames()`, and logs "No serial ports detected" when empty.
  The refresh message shows the real port count.

### 7. Thermal printer (`Views/WorkshopPosBillingWindow.xaml.cs`)
- Before: "Thermal Ticket Sent to Printer Successfully!".
- After: the message names the real printer, the time and the job name, and says
  this confirms submission only, not paper output. Errors still show the real
  exception text.

### 8. Virtual device simulator
- `MainWindow.UatExtensions.cs`: a Yes/No warning dialog comes before the launch.
- `Views/VirtualDeviceSimulatorWindow.xaml.cs`: window title is
  "VIRTUAL DEVICE SIMULATOR — NOT REAL HARDWARE", and every bus line carries a
  `[SIM]` prefix added once in `LogBus`.

### Checks
- `dotnet build`: 0 warnings, 0 errors.
- `dotnet test`: 199 passed, 0 failed, 0 skipped.
