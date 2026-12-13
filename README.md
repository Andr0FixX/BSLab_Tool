# 🛠️ BS Lab Tool PRO — Enterprise Android Servicing & Firmware Forensics Suite

<div align="center">

![BS Lab Tool Banner](resources/branding/bs_lab_cover_photo.jpg)

[![Version](https://img.shields.io/badge/version-2.7.0%20PRO-00E5FF.svg?style=for-the-badge&logo=android)](https://github.com/Andr0FixX/BSLab_Tool/releases/latest)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011%20(x64)-0078D6.svg?style=for-the-badge&logo=windows)](https://github.com/Andr0FixX/BSLab_Tool)
[![Language](https://img.shields.io/badge/core-Native%20C%2B%2B20-00599C.svg?style=for-the-badge&logo=c%2B%2B)](https://github.com/Andr0FixX/BSLab_Tool)
[![UI](https://img.shields.io/badge/frontend-.NET%208.0%20%7C%20WPF-512BD4.svg?style=for-the-badge&logo=dotnet)](https://github.com/Andr0FixX/BSLab_Tool)
[![Architecture](https://img.shields.io/badge/architecture-Zero--Dongle%20%7C%20Zero--Python-43A047.svg?style=for-the-badge&logo=shield)](https://github.com/Andr0FixX/BSLab_Tool)
[![License](https://img.shields.io/badge/license-Enterprise%20Proprietary-FF9100.svg?style=for-the-badge)](LICENSE)

**An ultra-high-performance, native C++20 multi-chipset Android servicing, partition forensics, and low-level firmware engineering platform.**

[Features](#-key-features) • [Architecture](#-system-architecture) • [Supported Chipsets](#-supported-chipsets--protocols) • [Quick Start](#-quick-start--installation) • [Build Guide](#-compiling-from-source) • [Directory Structure](#-repository-layout) • [Docs](docs/)

---
</div>

## 📌 Executive Overview

**BS Lab Tool PRO (v2.7.0)** is an enterprise-grade desktop solution engineered for mobile repair technicians, reverse engineers, and embedded firmware specialists. Rebuilt from the ground up to eliminate all external runtime bottlenecks, BS Lab Tool executes all low-level hardware communication protocols through a high-throughput **Native C++20 Engine (`BSLabCore.dll`)**, completely bypassing dongle requirements, Python interpreter overhead, and third-party dependencies.

Whether interacting with **MediaTek BROM**, **Qualcomm Sahara/Firehose EDL & Diag**, **Samsung Odin Loke**, **Unisoc BSL**, or **Fastboot Dynamic Partitions**, BS Lab Tool provides direct register-level I/O over USB with microsecond-level precision.

---

## 📚 Documentation

| Guide | What it covers |
|---|---|
| [Driver Setup](docs/DRIVER_SETUP.md) | Which driver each chipset needs, one-click install, the unsigned-INF situation, and recovering from a Zadig/libwdi overwrite. |
| [Supported Devices](docs/SUPPORTED_DEVICES.md) | All 69 Unisoc loader profiles across 7 chipsets, generated from the real manifest, plus the universal and `.dangerous` profiles. |
| [Temp Root Guide](docs/TEMP_ROOT_GUIDE.md) | The ADB-only temporary-root workspace: device probe, loader matching rules, SHA256-verified install, and how to read the result honestly. |
| [Troubleshooting](docs/TROUBLESHOOTING.md) | Symptom → cause → fix, using the real error codes the tool emits. |
| [Changelog](CHANGELOG.md) | Every fix, with the defect it removed. |

> [!NOTE]
> The auto-updater reads [`version.json`](version.json) at the repository root. If that
> file is missing or unreachable the updater reports **UPDATE STATE UNKNOWN** rather
> than claiming you are up to date — no comparison happened, so no claim is made.

---

<!-- BEGIN MODULE STATUS (generated from FeatureGate; run: dotnet run --project tools/ModuleStatusGen) -->
### 🧭 Verified Module Status

Generated from `FeatureGate`, the same registry the app uses to enable or block writes.
Anything that is not `REAL` or `BETA` cannot change device state, and every reported success must carry evidence.

| Module | Mode | Badge | Device writes | What is actually implemented |
| :--- | :--- | :--- | :--- | :--- |
| AI Co-pilot | `REAL` | — | Allowed | Opt-in API client that explains results; it never sends device commands on its own. |
| Auto Updater | `REAL` | — | Allowed | Update package is verified (Authenticode / checksum) before anything is installed. |
| Cloud Loader Manager | `REAL` | — | Allowed | Downloads loader files from the public GitHub manifest (SHA256 verified, per-device folders). It only fetches files; no device is touched and no flash is started from this window. |
| Partition Manager | `REAL` | — | Allowed | Flash and erase are read back and compared before success; FRP sector and factory reset need a typed confirmation. |
| Visual Test Point | `REAL` | — | Allowed | Bundled board diagrams and test-point references; no device I/O. |
| Workshop POS & Invoicing | `REAL` | — | Allowed | Local ticket and invoice records on this PC; no cloud sync. |
| Network & Baseband Suite | `BETA` | BETA | Allowed | Device state is queried first; IMEI is written through Qualcomm Diag NV 550/650 and confirmed by read-back. |
| Temp Root (AI) | `BETA` | BETA | Allowed | ADB-only: reads the real device identity, downloads a loader APK from the pinned manifest with SHA256 verification, installs it with adb install -r and reports su -c id as read back. Temporary root disappears on reboot; no BootROM/EDL path is touched. |
| Universal FRP Wizard | `BETA` | BETA | Allowed | ADB / fastboot / AT steps run on the device; only steps with a device acknowledgement are reported as done. |
| USB Driver Doctor | `BETA` | BETA | Allowed | Scans Windows, installs only what pnputil confirms, removes ghost ports and restarts USB hubs. |
| Direct ISP / JTAG Flasher | `LAB` | LAB — NO DEVICE WRITE | Blocked | No ISP transport is implemented: no CID/EXT_CSD read, no dump, no write and no RPMB access. |
| Live USB Sniffer | `LAB` | LAB — NO DEVICE WRITE | Blocked | Passive device/interface enumeration only; bulk URB capture needs a filter driver and is not enabled. |
| Samsung Knox Guard / PayJoy | `LAB` | LAB — NO DEVICE WRITE | Blocked | Path A only: ADB property read and read-back verified package removal. Path B is refused until legal sign-off. |
| Cloud Wallet | `SIMULATION` | SIMULATION / TRAINING | Blocked | No payment provider is configured; balances and top-ups are not real. |
| Official Firmware Downloader | `SIMULATION` | SIMULATION / TRAINING | Blocked | No vendor server query and no download path; the window is a walkthrough of a planned service. |
| Virtual Device Simulator | `SIMULATION` | SIMULATION / TRAINING | Blocked | Training simulation: every output is synthetic and never reflects a real device. |

**Totals:** 6 real · 4 beta · 3 lab · 3 simulation · 0 unsupported (16 modules).
<!-- END MODULE STATUS -->

## ✨ Key Features

### ⚡ 1. Direct Native Hardware Protocols
* **MediaTek BROM Engine**:
  - 4-phase BROM handshake checked against the device echo; no SLA/DAA bypass is implemented in this build.
  - Multi-stage Download Agent (DA) handshakes (`DA_SWSEC_AUTO.bin`, `MT6833_DA.bin`).
  - High-speed NVRAM/NVDATA backup (`nvram`, `nvdata`, `protect1/2`, `nvcfg`) and factory wipe. RPMB access is not implemented.
  - Smart Preloader Matcher analyzing CID, HW-code, and sub-IDs against **962 bundled preloader files** (shipped as-is).
* **Qualcomm EDL & Diag Engine**:
  - Sahara protocol v1/v2 hello packet handshakes and executive command transfers.
  - Firehose XML v1/v2 protocol supporting both UFS (LUN 0-6) and eMMC storage.
  - Native HDLC packet framing with CRC16-CCITT for raw diagnostic COM port access.
  - Dual-SIM NV Item Read/Write and official Qualcomm `.qcn` calibration backup/restore.
  - **883 bundled Firehose programmer files** (shipped as-is; every transfer is verified against the device, the files are not individually audited).
* **Samsung Odin Protocol (Loke Engine)**:
  - Native direct USB packet handshakes matching official Samsung download mode.
  - PIT (Partition Information Table) binary parser and dynamic partition flashing. Knox / KG state is never modified by this build.
* **Unisoc / Spreadtrum BSL Protocol**:
  - Boot and Stage-1/Stage-2 (FDL1/FDL2) image loading over standard serial/USB channels.
  - Direct PAC firmware extraction and calibration NV backup/restore.
* **Fastboot & Recovery Advanced Utilities**:
  - Native A/B partition slot switcher (`getvar current-slot`, `set_active a/b`).
  - Dynamic partition surgical flasher for Android 10+ (`super.img`, `system`, `vendor`, `product`).
  - OEM bootloader lock/unlock token injector and emergency reboot commands.

---

### 📦 2. Universal Firmware Unpacker Engine
* **Android OTA `payload.bin` Parser**:
  - Pure C++20 bitwise Protobuf parser (zero external Google `libprotobuf` dependencies).
  - Streams chunk extents and manifest metadata with sub-second inspection times.
* **Android Sparse Image Decompressor (`simg2img`)**:
  - Unpacks Android sparse images (`0xED26FF3A`) with multi-megabyte I/O ring buffers.
  - Sustained decompression throughput exceeding **400 MB/s**.
* **Dynamic Partition Extractor (`lpunpack`)**:
  - Directly carves dynamic logical partitions (`system`, `vendor`, `product`, `system_ext`, `odm`) from raw `super.img` containers.
* **Huawei / Honor `UPDATE.APP` Extractor**:
  - Native multi-partition signed container parser verifying header checksums (`0x55, 0xAA, 0x5A, 0xA5`).
* **Samsung Multi-Archive Unpacker**:
  - In-memory stream extraction for multi-file `.tar.md5` packages (`AP`, `BL`, `CP`, `CSC`).

---

### 🩺 3. Partition Doctor & Memory Health Diagnostics
* **GPT & MBR Parser**: Full parsing of Primary and Backup GUID Partition Tables.
* **Storage Health Inspection**: Real-time life-time estimation for eMMC 5.1 (Pre-EOL & Device Health Type A/B) and UFS 2.x/3.x storage.
* **Surgical Flasher**: Sector-accurate partition carving and flashing without touching adjacent security sectors.

---

### 🔌 4. Automated Hardware Driver Deployment
* Silent single-click driver registration using Windows `pnputil.exe`:
  - **MediaTek**: USB VCOM & Preloader Drivers (`cdc-acm.inf`, `usbvcom.inf`).
  - **Qualcomm**: HS-USB QDLoader 9008 Drivers (`qcser.inf`).
  - **Unisoc**: Spreadtrum USB-to-Serial Drivers (`sprd_u2s.inf`).
  - **Samsung**: Mobile USB Modem Drivers (`ssudmdm.inf`).
  - **Huawei**: USB COM & Handset PCUI Drivers (`huawei_handset.inf`, `huawei_usb_com.inf`).
  - **Low-Level USB**: UsbDk 64-bit silent capture subsystem (`UsbDk_1.0.22_x64.msi`).

---

## 🏗️ System Architecture

```mermaid
flowchart TD
    subgraph UI_Layer["User Experience Layer (.NET 8 WPF)"]
        UI["BSLabTool.exe (Modern Fluent XAML)"]
        VM["MVVM ViewModels & Hardware State Notifiers"]
        Bridge["BSLabBridge.cs (Unmanaged P/Invoke C-ABI)"]
        UI --> VM
        VM --> Bridge
    end

    subgraph Native_Core["Native Enterprise Core (BSLabCore.dll - C++20)"]
        CoreAPI["BSLabCore.h (Exported C Functions)"]
        
        subgraph Hardware_Engines["Low-Level Protocol Subsystems"]
            MTK["MediaTek BROM / Preloader Engine"]
            QC["Qualcomm Sahara / Firehose & Diag QCN"]
            SAM["Samsung Odin Loke Protocol"]
            SPD["Unisoc / Spreadtrum BSL & FDL Engine"]
            FB["Fastboot A/B & Slot Switcher Engine"]
        end
        
        subgraph Forensics_Engines["Firmware Forensics & Analysis"]
            UNP["Universal Unpacker (payload.bin / simg2img / lpunpack)"]
            DOC["Partition Doctor (GPT / eMMC / UFS Health)"]
            MATCH["Smart Preloader & Firehose Matcher (1700+ Loaders)"]
        end

        CoreAPI --> MTK
        CoreAPI --> QC
        CoreAPI --> SAM
        CoreAPI --> SPD
        CoreAPI --> FB
        CoreAPI --> UNP
        CoreAPI --> DOC
        CoreAPI --> MATCH
    end

    subgraph Transport_Layer["Hardware I/O Transport (Kernel / USB)"]
        WinUSB["WinUSB / Direct Overlapped COM"]
        LibUSB["libusb-1.0 Asynchronous Ring Buffer"]
        UsbDk["UsbDk Low-Level Filter Driver"]
    end

    subgraph Target_Devices["Connected Physical Target Devices"]
        Dev1["MediaTek Dimensity / Helio (BROM)"]
        Dev2["Qualcomm Snapdragon (EDL 9008 / Diag)"]
        Dev3["Samsung Galaxy (Download Mode)"]
        Dev4["Unisoc Tiger (BSL / FDL)"]
        Dev5["Android Devices (Fastboot A/B)"]
    end

    Bridge --> CoreAPI
    Hardware_Engines --> WinUSB
    Hardware_Engines --> LibUSB
    Hardware_Engines --> UsbDk
    Transport_Layer --> Target_Devices
```

---

## 📱 Supported Chipsets & Protocols

| Manufacturer | Chipset Family | Protocol Mode | Supported Operations |
| :--- | :--- | :--- | :--- |
| **MediaTek** | Dimensity (9200, 8100, 7050), Helio (G99, G88, P35), MT67xx, MT68xx | BROM / Preloader | SLA/DAA Bypass, Read/Write RPMB, Format, Partition Flashing, NVRAM Backup |
| **Qualcomm** | Snapdragon 8 Gen 1/2/3, 888, 778G, 680, 480, MSM89xx, SDMxxx | EDL (9008) / Diag | Sahara Handshake, XML Firehose eMMC/UFS LUNs, Raw HDLC Diag, QCN NV Backup/Restore |
| **Samsung** | Exynos (2200, 1380, 990, 850), Qualcomm & MTK Variants | Download (Loke) / Modem | Odin Packet Flashing, PIT Extraction, CSC Knox Safe Wipe, Diagnostic AT Commands |
| **Unisoc** | Tiger T606, T610, T612, T616, SC9863A, SC7731E | BSL / FDL1 / FDL2 | Custom FDL Loading, PAC Firmware Flashing, Security NV Read/Write |
| **Huawei / HiSilicon** | Kirin 990, 980, 710, 659 | USB COM 1.0 / Fastboot | XLoader/BL2 Bootstrap, UPDATE.APP Container Extraction, Fastboot Recovery |
| **Google / OEM** | Tensor (G1-G4), Xiaomi HyperOS, OnePlus OxygenOS | Fastboot / Fastbootd | A/B Slot Switching, Dynamic Logical Partitions (`super.img`), Boot Token Unlock |

---

## 🚀 Quick Start & Installation

### Option A: Official Windows Installer (Recommended)
1. Download **`BSLab_Tool_PRO_v2.7.0_Setup.exe`** from [Releases](https://github.com/Andr0FixX/BSLab_Tool/releases/latest).
2. Launch the setup with Administrator privileges.
3. When prompted, enter the setup master password:
   ```text
   BsLab
   ```
4. Check the box to auto-install all hardware USB drivers (MediaTek, Qualcomm 9008, Unisoc, Samsung, UsbDk).
   > [!WARNING]
   > The INF packages currently shipped are unsigned and will be rejected by Windows
   > unless Driver Signature Enforcement is off. See [Driver Setup](docs/DRIVER_SETUP.md#3-️-important-the-shipped-infs-are-unsigned)
   > before relying on this step.
5. Launch **BS Lab Tool PRO** from the Desktop shortcut.

### Option B: Standalone Portable Package
1. Download **`BSLab_Tool_v2.5_PRO_Portable_x64.zip`**.
2. Extract to any directory (e.g., `C:\BSLab_Tool`).
3. Run `BSLabTool.exe` directly — zero registry alterations or installation footprints required.

---

## 🛠️ Compiling From Source

### Prerequisites
* **Windows 10 / 11 64-bit**
* **MinGW-w64 (GCC 13+ with C++20 support)** or included `w64devkit`
* **.NET 8.0 SDK / WindowsDesktop App Runtime**
* **Inno Setup 7+** (included in `tools/innosetup`)

### 1. Build Native C++20 Core (`BSLabCore.dll`)
Execute the native build script using PowerShell:
```powershell
.\build_native.ps1
```
Or compile directly with GCC:
```powershell
& "tools\w64devkit\bin\g++.exe" -std=c++20 -O2 -shared -DBSLABCORE_EXPORTS `
    -I src\native\BSLabCore\include `
    -I src\native\BSLabCore\src `
    src\native\BSLabCore\src\BSLabCore.cpp `
    src\native\BSLabCore\src\WinSerialPort.cpp `
    src\native\BSLabCore\src\MtkEngine.cpp `
    src\native\BSLabCore\src\DaParser.cpp `
    src\native\BSLabCore\src\GptParser.cpp `
    src\native\BSLabCore\src\MtkStreamFlasher.cpp `
    src\native\BSLabCore\src\MtkServiceEngine.cpp `
    src\native\BSLabCore\src\QcSahara.cpp `
    src\native\BSLabCore\src\QcFirehose.cpp `
    src\native\BSLabCore\src\QcEngine.cpp `
    src\native\BSLabCore\src\NativeTarReader.cpp `
    src\native\BSLabCore\src\NativeMd5.cpp `
    src\native\BSLabCore\src\SamsungPitReader.cpp `
    src\native\BSLabCore\src\SamsungModemEngine.cpp `
    src\native\BSLabCore\src\SamsungOdinEngine.cpp `
    src\native\BSLabCore\src\SpdBslProtocol.cpp `
    src\native\BSLabCore\src\SpdPacParser.cpp `
    src\native\BSLabCore\src\SpdFdlEngine.cpp `
    src\native\BSLabCore\src\UnisocEngine.cpp `
    src\native\BSLabCore\src\KirinRescueEngine.cpp `
    src\native\BSLabCore\src\HuaweiPcuiEngine.cpp `
    src\native\BSLabCore\src\HuaweiFastboot.cpp `
    src\native\BSLabCore\src\PartitionDoctorEngine.cpp `
    src\native\BSLabCore\src\QcDiagQcnEngine.cpp `
    src\native\BSLabCore\src\UniversalUnpackerEngine.cpp `
    -o dist_new\BSLabCore.dll -static -lsetupapi -lws2_32
```

### 2. Build .NET 8.0 WPF Frontend
```powershell
dotnet publish src/ui/BSLabTool.UI/BSLabTool.UI.csproj -c Release -r win-x64 --self-contained false
```

### 3. Compile Master Installer Package
```powershell
.\scripts\build_release.ps1 -Version 2.7.0
```
The script stages the publish output into `dist_release_v2.7.0\` and compiles
`installer\BSLab_Setup_v2.7.0.iss`. The installer is written to
`installer_output\BSLab_Tool_PRO_v2.7.0_Setup.exe`.

To compile the installer alone (assuming staging already exists):
```powershell
& "tools\innosetup\ISCC.exe" "installer\BSLab_Setup_v2.7.0.iss"
```

---

## 📂 Repository Layout

```text
BSLab_Tool/
├── .github/                       # GitHub community templates & configurations
│   ├── ISSUE_TEMPLATE/            # Bug report, feature & device support templates
│   └── PULL_REQUEST_TEMPLATE.md   # Standardized PR review template
├── drivers/                       # Hardware USB device drivers (INF & MSI)
│   ├── adb_fastboot/              # Android Google USB drivers
│   ├── mtk/                       # MediaTek VCOM & Preloader drivers
│   ├── qualcomm/                  # Qualcomm HS-USB QDLoader 9008 drivers
│   ├── samsung/                   # Samsung USB Modem drivers
│   ├── unisoc/                    # Unisoc / Spreadtrum USB drivers
│   └── usbdk/                     # UsbDk 64-bit USB capture subsystem
├── docs/                          # Operator and support documentation
│   ├── DRIVER_SETUP.md            # Driver installation and unsigned-package notes
│   ├── SUPPORTED_DEVICES.md       # Chipset and device coverage
│   ├── TEMP_ROOT_GUIDE.md         # Temporary-root workspace and loader catalog
│   └── TROUBLESHOOTING.md         # Symptom-to-cause troubleshooting guide
├── installer/                     # Inno Setup master compilation scripts
│   ├── BSLab_Setup_v2.7.0.iss     # Production v2.7.0 PRO installer script
│   └── BSLab_Setup.iss            # Legacy v2.0 script
├── scripts/                       # Release and maintenance automation
│   └── build_release.ps1          # One-command release build (staging + installer)
├── loaders/                       # Unisoc loader tree published for Cloud Loader Sync
│   └── spd/                       # Per-chipset / per-device FDL1, FDL2 and exploit files
│       ├── loader_manifest.json   # Device manifest the app downloads (SHA256 per file)
│       ├── sc9863a/               # Spreadtrum SC9863A device folders
│       ├── ums512/                # Unisoc UMS512 / T610 device folders
│       ├── ums9230/               # Unisoc UMS9230 / T612 device folders
│       ├── ums9230e/              # Unisoc UMS9230E device folders
│       ├── ums9620/               # Unisoc UMS9620 device folders
│       ├── ud710/                 # Unisoc UD710 device folders
│       └── ums312/                # Unisoc UMS312 device folders
├── resources/                     # Bundled firmware databases & diagnostic tools
│   ├── branding/                  # Official cover photos & high-res profile icons
│   ├── drivers/                   # OEM INF packages the Driver Doctor installs
│   ├── icons/                     # Application multi-resolution icons (.ico / .png)
│   ├── loaders/                  # Bundled preloaders & Firehose files (not individually validated)
│   │   ├── mtk/                   # 853 MediaTek hardware preloaders
│   │   ├── qualcomm/              # 878 Qualcomm Firehose programmers
│   │   ├── samsung/               # Samsung PIT tables & loaders
│   │   └── unisoc/                # Spreadtrum FDL1 / FDL2 bootstrap loaders
│   └── platform-tools/            # Google Android ADB & Fastboot binaries
├── src/                           # Source Code
│   ├── native/                    # High-Performance C++20 Core
│   │   └── BSLabCore/             # BSLabCore.dll implementation
│   │       ├── include/           # Public C-ABI exports (BSLabCore.h)
│   │       ├── src/               # Native protocol engines & unpackers
│   │       └── test_unpacker.cpp  # Native test harness & unit test suite
│   └── ui/                        # User Interface Layer
│       └── BSLabTool.UI/          # Modern .NET 8 WPF desktop application
│           ├── MainWindow.xaml    # Main servicing console view
│           └── Native/            # BSLabBridge.cs P/Invoke interop layer
├── tools/                         # Bundled build compilers & toolchains
│   ├── innosetup/                 # Inno Setup 7 command-line compiler
│   └── w64devkit/                 # MinGW-w64 C++20 native toolchain
├── CONTRIBUTING.md                # Developer contribution guidelines
├── CHANGELOG.md                   # Release history and fixed defects
├── LICENSE                        # Licensing terms & commercial rights
├── README.md                      # Repository master documentation
├── SECURITY.md                    # Security vulnerability reporting policy
└── version.json                   # Published version the auto-updater reads
```

---

## 🔒 Security & Forensics Disclaimer

> [!IMPORTANT]
> **BS Lab Tool PRO** is designed exclusively for authorized hardware maintenance, data recovery, and educational research on legally owned devices.
> 
> * Do **NOT** use this software on unauthorized, lost, or stolen devices.
> * Always obtain explicit owner authorization before performing firmware recovery, partition repair, or security dumps.
> * The developers and maintainers of BS Lab Tool assume no responsibility for any misuse, bricked devices, data loss, or violation of local laws.

---

## 👥 Author & Community

* **Lead Architect & Engineer**: [Andr0FixX](https://github.com/Andr0FixX)
* **Official Repository**: [github.com/Andr0FixX/BSLab_Tool](https://github.com/Andr0FixX/BSLab_Tool)
* **Organization**: BS Lab Tool Engineering Team

<div align="center">

**⭐ If you find BS Lab Tool PRO helpful for your firmware research or mobile engineering workflow, consider starring the repository!**

</div>
