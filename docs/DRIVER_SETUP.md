# Driver Setup

BS Lab Tool talks to phones through several different USB driver stacks. Which one
you need depends on the chipset and on the mode the phone is in. This page explains
what to install, how to install it, and what to do when Windows refuses.

---

## 1. Which driver do I need?

| Chipset / mode | Driver | Interface | Notes |
|---|---|---|---|
| Unisoc / Spreadtrum, BSL mode | **Official SPRD USB Serial** (`usb2ser.sys`) | COM port | **Preferred.** The tool tries this first. |
| Unisoc / Spreadtrum, no COM port | WinUSB (in-box) | Bulk endpoints `VID_1782&PID_4D00` | Fallback only. Slower, but works without a vendor driver. |
| Qualcomm, EDL (9008) | Qualcomm HS-USB QDLoader 9008 | COM port | Required for Sahara / Firehose. |
| MediaTek, BROM / Preloader | MediaTek USB VCOM | COM port | Required for BROM handshake and DA upload. |
| Samsung, Download mode | Samsung Mobile USB Modem | COM port | Required for Odin / LOKE flashing. |
| ADB / Fastboot | Google USB Driver | ADB / Fastboot interface | Only needed for the ADB and Fastboot panels. |
| Any USB capture | UsbDk 64-bit | Filter driver | Optional; used by the "latch libusb" helpers. |

If you are unsure which mode the phone is in, connect it and open **USB Driver
Doctor** — it reads the live device list and tells you what Windows sees.

---

## 2. The one-click install

1. Launch BS Lab Tool **as Administrator** (right-click → *Run as administrator*).
   Elevation is required: driver installation is a machine-wide change.
2. Open **USB Driver Doctor** from the left sidebar.
3. Click **⚡ INSTALL ALL OEM DRIVERS (1-CLICK, UAC)**.
4. Accept the Windows UAC prompt.
5. Read the log. Each package reports its own `pnputil` exit code, and a summary
   line states how many packages were added and how many devices bound.

The button runs, for every INF found under `resources\drivers\`:

```bat
pnputil /add-driver "<path-to-inf>" /install
```

Nothing is reported as installed unless `pnputil` returned success **and** the
output shows the package was added.

### Installing a single driver

The individual driver list in the same window installs one package at a time. This
is the better option when you only need, for example, the Qualcomm 9008 driver.

---

## 3. ⚠️ Important: the shipped INFs are unsigned

**Read this before reporting that driver installation does not work.**

Every INF currently shipped in `resources\drivers\` declares a `CatalogFile=` line
in its `[Version]` section, but **no matching `.cat` catalogue is shipped**, and no
vendor `.sys` binaries are shipped either. The INFs bind to in-box Windows drivers
(`usbser.sys`, `winusb.sys`), which is why they can work at all without a vendor
binary — but Windows still validates the declared catalogue.

On a default Windows installation, Driver Signature Enforcement rejects these
packages. `pnputil` exits non-zero and the log shows a signature error such as:

```
The third-party INF does not contain digital signature information.
```

This is a **packaging gap, not a bug in the installer**. The Driver Doctor detects
it before running `pnputil` and logs one line per affected INF:

```
[!] usb2ser.inf: declares a CatalogFile but no matching .cat is shipped.
    Windows will reject this package as unsigned.
```

### Your options

| Option | What to do | Trade-off |
|---|---|---|
| **Use a signed vendor package** | Download the official driver from the chipset vendor (Unisoc, Qualcomm, MediaTek, Samsung) and install it normally. | Recommended. Properly signed and supported. |
| **Install with test signing** | `bcdedit /set testsigning on`, reboot, then install. | Lowers the machine's security posture. Turn it back off afterwards. |
| **Sign the packages yourself** | Generate a self-signed certificate, sign each `.cat`, and add the certificate to *Trusted Root*. | Requires a `.cat` per INF, which is not currently shipped. |
| **Disable signature enforcement once** | Advanced boot → *Disable driver signature enforcement*. | Applies only to that boot session. |

The tool will never claim a driver installed when it did not. If the log shows a
failure, the driver is genuinely not installed.

---

## 4. Zadig / libwdi conflicts

**Zadig** (which ships `libwdi`) replaces the bound driver on a USB interface with
WinUSB or libusb. If you have used Zadig on a Unisoc phone, the official SPRD
serial driver is no longer bound, so the COM port disappears.

Symptoms:

- Device Manager shows the phone under **Universal Serial Bus devices** instead of
  **Ports (COM & LPT)**.
- No new COM port appears when the phone is connected.
- The tool reports that the COM port could not be opened and falls back to WinUSB.

The Driver Doctor detects a libwdi package in the driver store and warns you. To
recover the official driver:

1. Open **Device Manager** → find the device under *Universal Serial Bus devices*.
2. Right-click → **Uninstall device**, and tick *Attempt to remove the driver*.
3. Unplug and replug the phone.
4. Install the official SPRD driver, then rescan.

There is a **Remove libusb** action in the Driver Doctor that performs the driver
store part of this for you.

---

## 5. Checking what is actually installed

Windows records every third-party package in the driver store. To list them:

```bat
pnputil /enum-drivers
```

Each entry shows the published name (`oem42.inf`), the original INF name, the
provider, the class, and the signer. The Driver Doctor runs exactly this command and
parses the real output, so what it shows is what Windows reports.

To confirm a device is bound to the expected driver:

1. Open **Device Manager**.
2. Find the device, right-click → **Properties** → **Driver** tab.
3. Check **Driver Provider**, **Driver Date** and **Driver Version**.

---

## 6. "Clean ghost ports"

Every time a phone is plugged into a different USB port, Windows creates a new
device instance. After a while Device Manager fills with greyed-out entries for
phones that are not connected.

**Clean ghost ports** removes those stale instances. It only touches devices that
are currently *not present*; a connected phone is never removed.

---

## 7. When it still does not work

1. Try a **different USB cable** and a **direct rear-panel port**. Hubs and
   charge-only cables cause most "device not found" reports.
2. Check **Device Manager** for an entry with a yellow warning triangle.
3. Look at the **VID/PID**. The tool's log prints them. Compare against the table in
   [SUPPORTED_DEVICES.md](SUPPORTED_DEVICES.md).
4. Run the tool elevated. A non-elevated instance cannot install drivers or open
   some COM ports.
5. See [TROUBLESHOOTING.md](TROUBLESHOOTING.md) for symptom-by-symptom guidance.
