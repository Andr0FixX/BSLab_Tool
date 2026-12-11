# Changelog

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
