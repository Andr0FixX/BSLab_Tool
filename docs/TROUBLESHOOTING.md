# Troubleshooting

Every entry below describes a real symptom, the cause the code actually reports, and
the fix. If a message here does not match what you see, the tool's log is the
authority — it prints the real error rather than a summary.

---

## First steps, whatever the problem

1. **Run as Administrator.** Most failures are permission failures.
2. **Open the log panel.** Every operation writes its real error there.
3. **Check the version.** *Auto-Updater* shows the running version and the published
   one. If it says `UPDATE STATE UNKNOWN`, it could not reach GitHub — that is not
   the same as being current.

---

## Cloud Loader

### "Manifest not found (HTTP 404)"

The app could not download `loader_manifest.json`.

| Cause | Check | Fix |
|---|---|---|
| Manifest not published | Open the URL in a browser | Publish `loaders/spd/loader_manifest.json` to the `main` branch |
| Wrong branch | The URL ends in `/main/` | Publish to `main`, or change `DefaultManifestUrl` |
| Network / proxy blocking `raw.githubusercontent.com` | `curl` the URL | Allow the host, or set a proxy |
| Repository renamed or made private | Visit the repo | Make it public or update the URL |

A 404 means the **file is not there**. Retrying will not help until it is published.

### "The manifest has no entry for the selected device"

The manifest loaded, but the device you picked is not in it. Check the exact folder
name against [SUPPORTED_DEVICES.md](SUPPORTED_DEVICES.md). Names are matched
case-insensitively but must otherwise be identical, including `@` and spaces.

### "SHA256 does NOT match — downloading again"

A file on disk does not match its published hash. This is expected behaviour after a
truncated or interrupted download: the app refuses to use a corrupted loader and
fetches it again.

If it repeats for the same file:

1. Delete the file under `resources\loaders\spd\<chipset>\<device>\`.
2. Sync again.
3. If it still fails, the published hash and the published file disagree — regenerate
   the manifest with `python scripts/generate_loader_manifest.py`.

### Downloads are extremely slow

Each file is fetched with three attempts and a backoff. Large FDL2 files (1–2 MB) are
normal. If speed is the issue, pre-populate `resources\loaders\spd\` manually; files
that already match their hash are skipped.

---

## Drivers

### "The third-party INF does not contain digital signature information"

**Expected for the currently shipped INFs.** They declare a catalogue that is not
shipped. See [DRIVER_SETUP.md §3](DRIVER_SETUP.md#3-️-important-the-shipped-infs-are-unsigned)
for the full explanation and your options.

The tool detects this before running `pnputil` and logs it per INF, so this message is
informational, not a surprise failure.

### "UAC prompt was cancelled" (Win32 error 1223)

You dismissed the elevation prompt. Nothing was installed. Click the button again and
accept the prompt.

### `pnputil` exits with `0xE000024B`

Signature enforcement rejected the package. Same cause as the unsigned-INF entry
above.

### The phone shows no COM port

1. Device Manager → is it under **Ports (COM & LPT)** or **Universal Serial Bus devices**?
2. Under *Universal Serial Bus devices* means Zadig/libwdi has replaced the driver.
   See [DRIVER_SETUP.md §4](DRIVER_SETUP.md#4-zadig--libwdi-conflicts).
3. Try another cable and a rear-panel USB port directly on the motherboard.

---

## Unisoc / BSL

### "0x7E sync timeout"

The phone did not answer the BSL sync frame. Causes, in order of likelihood:

| Cause | Fix |
|---|---|
| Phone not in BSL / Diag mode | Re-enter BSL mode; check the button sequence for your model |
| Driver is WinUSB, not the SPRD COM driver | Install the official SPRD driver — COM is the preferred transport |
| Wrong baud rate | The engine retries at 921600 after 115200; both must be supported by the port |
| Cable or port | Replace the cable, use a rear port |
| Battery too low | Charge the phone before retrying |

The log prints the real bytes received, so a partial response is visible rather than
being reported as a timeout with no detail.

### "COM port could not be opened; trying the WinUSB bulk transport"

The engine prefers the official SPRD serial driver and falls back to WinUSB only when
the COM port cannot be opened. If you see this, the SPRD driver is not bound. It may
still work over WinUSB, but it is slower.

### The handshake hangs

Press **Abort**. The handshake loop checks the abort flag every 150 ms and forwards it
to the native engine, so it stops without closing the port from the UI thread.

---

## Qualcomm

### EDL device not detected

1. Confirm the phone is in **EDL (9008)** mode. Device Manager should show
   *Qualcomm HS-USB QDLoader 9008*.
2. If it shows *QDLoader 9008 (COMx)* with a warning triangle, the driver is not
   installed — see [DRIVER_SETUP.md](DRIVER_SETUP.md).
3. Some phones need a test point or a deep-flash cable to reach EDL.

### "Flash aborted" on the first attempt after a previous abort

This was a real bug and is fixed: the Firehose abort flag was never cleared between
operations, so one abort made every later flash fail instantly. Current builds call
`QcClearAbort()` at the start of `FlashPartition` and `ErasePartition`.

If you are on an older build, restart the tool.

---

## MediaTek

### "BROM handshake failed"

| Cause | Fix |
|---|---|
| Driver is not the MediaTek VCOM driver | Install the MTK VCOM driver |
| Phone booted normally instead of BROM | Power off fully, then connect while holding the BROM key combination |
| Wrong DA for the chipset | Select the correct brand DA, or use the all-in-one DA |
| Anti-rollback / secure boot | Some devices require an authenticated DA |

### "DA upload stalled"

Large DA files over a slow port can exceed the timeout. Retry on a different USB port.
The log shows the byte count actually transferred.

---

## Samsung

### PIT not found

The PIT is read from the device in Download mode. If it cannot be read, the tool
refuses to guess partition sizes rather than risk writing to the wrong offset.

1. Confirm Download mode (not Recovery).
2. Install the Samsung USB Modem driver.
3. If the device is FRP-locked, the PIT read may be blocked — this is expected.

### Flash fails at the first partition

Check that the firmware region matches the device. Cross-region firmware with a
different binary bit is rejected by the bootloader, not by the tool.

---

## Auto-Updater

### "UPDATE STATE UNKNOWN"

The app could not read `version.json` **and** could not reach the GitHub releases API.
This is explicitly **not** "you are up to date" — no comparison happened.

| Cause | Fix |
|---|---|
| No internet | Connect and retry |
| GitHub API rate limit (60 req/h unauthenticated) | Wait, or retry later |
| Corporate proxy blocking `api.github.com` | Allow the host |
| `version.json` missing from the branch | Publish it at the repository root |

### "No installer asset"

The published release has no `.exe` attached. Either attach one, or point
`download_url` in `version.json` at the correct asset.

Note that the asset name must match exactly. Each release publishes
`BSLab_Tool_PRO_v<version>_Setup.exe` (for example `BSLab_Tool_PRO_v2.7.0_Setup.exe`);
a URL ending in `BSLabTool_Setup.exe` returns 404.

### "Installer signature check failed"

The downloaded installer is not validly Authenticode-signed. The update is **not**
applied and the file is kept for inspection. This is deliberate: an unsigned
installer over HTTPS can still be a tampered build.

### The app reports it is AHEAD OF RELEASE

You are running a development build newer than the latest published release. There is
nothing to update to; this is not an error.

---

## Build and development

### `MSB3027: file is locked by BSLabTool`

The application is running and holds `BSLabCore.dll` / `BSLabTool.exe`. Close it
before building. To verify a build without closing the app, use a separate output
path:

```bat
dotnet build BSLabTool.sln -p:OutputPath=obj/probe_build/
```

### `dotnet test` fails on `ModuleStatusConformanceTests`

The README module table has drifted from `ModuleStatusCatalog`. Regenerate it:

```bat
dotnet run --project tools/ModuleStatusGen
```

### Native build fails with a missing `winusb` library

`WinUsbBulkTransport.cpp` links against `winusb`. Both build paths already pass it:

- `build_native.ps1` adds `-lwinusb` (GCC) or `winusb.lib` (MSVC)
- `CMakeLists.txt` lists `winusb` in `target_link_libraries`

If you build by hand, add it yourself.

---

## Reporting a problem

Include:

1. The exact log lines (they contain the real error, not a summary).
2. The running version from *Auto-Updater*.
3. The chipset and device model.
4. What you expected and what happened.

Without the log text a report cannot be diagnosed, because the tool deliberately does
not paraphrase native errors.
