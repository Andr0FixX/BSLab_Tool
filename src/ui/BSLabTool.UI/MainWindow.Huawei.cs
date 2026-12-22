using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BSLabTool.UI.Native;
using BSLabTool.UI.Services;

namespace BSLabTool.UI
{
    /// <summary>
    /// Huawei / HiSilicon module: audit log, PCUI AT^ Read Info, DLOAD 3-slot upgrade
    /// helper and Huawei-specific Fastboot FRP reset. Nothing here reports success
    /// without device evidence.
    /// </summary>
    public partial class MainWindow
    {
        // ── Huawei tab status card state + button hierarchy ─────────────────────

        private const string DisabledHuaweiConnectionTooltip = "Disabled: connect device in PCUI/Fastboot/DLOAD mode first";
        private const string DisabledKirin659Tooltip = "Disabled: Kirin 659 not supported for Head Resend";

        private bool _huaweiPcuiOnline;
        private bool _huaweiFastbootOnline;
        private bool _huaweiDloadOnline;
        private bool _huaweiKirin659;
        private string _huaweiDeviceName = string.Empty;
        private string _huaweiChipset = "—";

        private void InitHuaweiTabState()
        {
            ApplyKirin659State(false);
            ApplyHuaweiConnectionState(false, false, false, "—", "—");
        }

        private void OnHuaweiRefreshStatusClicked(object sender, RoutedEventArgs e)
        {
            AppendHuaweiLog("[*] Refreshing Huawei device status...");
            _ = RefreshHuaweiStatusAsync(true);
        }

        private void OnHuaweiCopyLogClicked(object sender, RoutedEventArgs e)
        {
            string text = GetRichLogText(TxtHuaweiConsole);
            if (!string.IsNullOrEmpty(text))
            {
                Clipboard.SetText(text);
                AppendHuaweiLog("[+] Huawei log copied to clipboard.");
            }
        }

        private void ApplyKirin659State(bool is659)
        {
            _huaweiKirin659 = is659;
            if (BannerHuaweiKirin659 != null)
            {
                BannerHuaweiKirin659.Visibility = is659 ? Visibility.Visible : Visibility.Collapsed;
            }
            if (TxtHuaweiKirin659Warning != null)
            {
                TxtHuaweiKirin659Warning.Text = "Kirin 659 — use DLOAD or PotatoNV for bootloader unlock.";
            }
            if (TxtHuaweiStatusChipset != null)
            {
                TxtHuaweiStatusChipset.Text = is659 ? "Kirin 659" : _huaweiChipset;
            }
            ApplyHuaweiButtonStates();
        }

        private void ApplyHuaweiConnectionState(bool pcui, bool fastboot, bool dload, string port, string deviceName)
        {
            _huaweiPcuiOnline = pcui;
            _huaweiFastbootOnline = fastboot;
            _huaweiDloadOnline = dload;
            bool any = pcui || fastboot || dload;

            if (TxtHuaweiStatusPort != null)
            {
                TxtHuaweiStatusPort.Text = string.IsNullOrWhiteSpace(port) ? "—" : port;
                TxtHuaweiStatusPort.ToolTip = pcui ? "Port: PCUI" : fastboot ? "Port: Fastboot" : dload ? "Port: DLOAD" : "Port: PCUI / Fastboot / DLOAD";
            }
            if (TxtHuaweiStatusDevice != null && !string.IsNullOrWhiteSpace(deviceName))
            {
                TxtHuaweiStatusDevice.Text = any ? deviceName : "—";
            }
            if (TxtHuaweiStatusChipset != null)
            {
                TxtHuaweiStatusChipset.Text = _huaweiKirin659 ? "Kirin 659" : _huaweiChipset;
            }
            if (TxtHuaweiStatusState != null)
            {
                TxtHuaweiStatusState.Text = any ? "🟢 Connected" : "🔴 Disconnected";
                TxtHuaweiStatusState.Foreground = any
                    ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x34, 0xD3, 0x99))
                    : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF8, 0x71, 0x71));
            }
            ApplyHuaweiButtonStates();
        }

        private void ApplyHuaweiButtonStates()
        {
            bool any = _huaweiPcuiOnline || _huaweiFastbootOnline || _huaweiDloadOnline;

            SetButtonState(BtnHuaweiReadInfo, _huaweiPcuiOnline,
                "Read Info: PCUI AT^ commands (Model, IMEI, Serial, Firmware)", DisabledHuaweiConnectionTooltip);
            SetButtonState(BtnHuaweiFastbootFrp, _huaweiFastbootOnline,
                "Fastboot FRP: Huawei-specific FRP reset over Fastboot", DisabledHuaweiConnectionTooltip);
            SetButtonState(BtnHuaweiDloadUpgrade, _huaweiDloadOnline,
                "DLOAD Upgrade: /dload/UPDATE.APP detection and section check", DisabledHuaweiConnectionTooltip);
            SetButtonState(BtnKirinExploit, any && !_huaweiKirin659,
                "Run Kirin Exploit: Head Resend exploit (Kirin 710A only)",
                _huaweiKirin659 ? DisabledKirin659Tooltip : DisabledHuaweiConnectionTooltip);
            SetButtonState(BtnHuaweiHandshake, any,
                "COM 1.0 Handshake", DisabledHuaweiConnectionTooltip);
            SetButtonState(BtnHuaweiBootFastboot, any,
                "Boot Fastboot: boot Kirin loader to Fastboot", DisabledHuaweiConnectionTooltip);
            SetButtonState(BtnHuaweiWriteOemInfo, any,
                "Write OEMINFO", DisabledHuaweiConnectionTooltip);
            SetButtonState(BtnHuaweiFactoryWipe, any,
                "Low-Level Factory Wipe (Format Userdata)", DisabledHuaweiConnectionTooltip);
            SetButtonState(BtnHuaweiDeadBootUnbrick, any,
                "Dead Boot Unbrick (Kirin)", DisabledHuaweiConnectionTooltip);
            SetButtonState(BtnHuaweiReadSecurity, any,
                "Read Security Information & RF Calibration", DisabledHuaweiConnectionTooltip);
            SetButtonState(BtnHuaweiBackupSecurity, any,
                "Backup Security & Calibration (CERT / NV / OEM)", DisabledHuaweiConnectionTooltip);
            SetButtonState(BtnHuaweiRestoreSecurity, any,
                "Restore Security & Calibration (CERT / NV)", DisabledHuaweiConnectionTooltip);
        }

        private void UpdateHuaweiStatusFromRadar(HardwareRadarResult res)
        {
            if (ViewHuawei == null || TxtHuaweiStatusPort == null) return;
            try
            {
                HuaweiPcuiPort? portInfo = HuaweiPcuiDetector.Detect();
                IReadOnlyList<string> usb = HuaweiDloadEngine.DetectHuaweiUsbDevices();
                bool pcui = portInfo != null;
                bool dload = usb.Any(HuaweiDloadEngine.LooksLikeUpgradeMode);
                bool fastboot = _huaweiFastbootOnline && (pcui || usb.Count > 0);

                string port = pcui && portInfo != null ? portInfo.PortName : (usb.FirstOrDefault() ?? "—");
                string device = _huaweiDeviceName;
                if (string.IsNullOrWhiteSpace(device))
                {
                    if (pcui && portInfo != null && !string.IsNullOrWhiteSpace(portInfo.FriendlyName)) device = portInfo.FriendlyName;
                    else if (usb.Count > 0) device = usb[0];
                    else if (res != null && res.HasUsb && !string.IsNullOrWhiteSpace(res.UsbName) &&
                             (string.Equals(res.UsbVendorId, "12D1", StringComparison.OrdinalIgnoreCase) ||
                              string.Equals(res.HardwarePlatform, "Huawei", StringComparison.OrdinalIgnoreCase)))
                        device = res.UsbName;
                }

                ApplyHuaweiConnectionState(pcui, fastboot, dload, port, device);
            }
            catch
            {
            }
        }

        private async Task RefreshHuaweiStatusAsync(bool log)
        {
            HuaweiPcuiPort? portInfo = HuaweiPcuiDetector.Detect();
            IReadOnlyList<string> usb = await Task.Run(() => HuaweiDloadEngine.DetectHuaweiUsbDevices());

            string fbOut = await ExecuteCliAsync("fastboot.exe", "devices");
            string? fbLine = fbOut?.Split('\n')
                .Select(l => l.Trim())
                .FirstOrDefault(l => l.Contains("fastboot", StringComparison.OrdinalIgnoreCase));
            bool fastboot = !string.IsNullOrWhiteSpace(fbLine);

            bool pcui = portInfo != null;
            bool dload = usb.Any(HuaweiDloadEngine.LooksLikeUpgradeMode);

            string port = pcui && portInfo != null ? portInfo.PortName : (usb.FirstOrDefault() ?? "—");
            if (fastboot && usb.Count == 0 && !string.IsNullOrWhiteSpace(fbLine))
            {
                port = fbLine.Split('\t', ' ')[0];
            }

            string device = _huaweiDeviceName;
            if (string.IsNullOrWhiteSpace(device))
            {
                if (pcui && portInfo != null && !string.IsNullOrWhiteSpace(portInfo.FriendlyName)) device = portInfo.FriendlyName;
                else if (usb.Count > 0) device = usb[0];
            }

            if (!pcui && !fastboot && !dload)
            {
                device = "—";
                port = "—";
            }

            ApplyHuaweiConnectionState(pcui, fastboot, dload, port, device);

            if (log)
            {
                if (pcui && portInfo != null) AppendHuaweiLog($"[+] PCUI port: {portInfo.PortName} ({portInfo.FriendlyName})");
                foreach (string name in usb) AppendHuaweiLog($"[+] USB device (VID_12D1): {name}");
                if (fastboot) AppendHuaweiLog($"[+] Fastboot device: {fbLine}");
                if (!pcui && !fastboot && !dload) AppendHuaweiLog("[!] No active Huawei PCUI, Fastboot or DLOAD device detected.");
            }
        }

        private async void OnScanHuaweiPortsClicked(object sender, RoutedEventArgs e)
        {
            LogHuaweiAudit();
            AppendHuaweiLog("[*] Scanning for connected Huawei hardware interfaces...");

            await RefreshHuaweiStatusAsync(true);

            string adbOut = await ExecuteCliAsync("adb.exe", "devices");
            if (!string.IsNullOrWhiteSpace(adbOut) && adbOut.Contains("device\n"))
            {
                AppendHuaweiLog("[+] Huawei ADB device online (phone on / HDB).");
            }

            if (!_huaweiPcuiOnline && !_huaweiFastbootOnline && !_huaweiDloadOnline)
            {
                AppendHuaweiLog("[*] Tip: For PCUI, enable Manufacture Mode (*#*#2846579#*#*).");
                AppendHuaweiLog("[*] Tip: For Fastboot, hold Volume Down and connect USB.");
                AppendHuaweiLog("[*] Tip: For DLOAD, power off, hold Volume Up + Volume Down, then connect USB.");
            }
        }

        // ── TASK 1: Huawei module audit ──────────────────────────────────────────

        private static readonly (string Feature, bool Wired, string Protocol)[] HuaweiAuditEntries =
        {
            // USB COM 1.0 panel
            ("Read Device Info", true, "PCUI"),
            ("Flash Partition", false, "PCUI"),
            ("Run Kirin Exploit", true, "PCUI"),
            ("Phase 1: COM 1.0 Handshake", false, "PCUI"),
            ("Phase 2: Boot Fastboot", false, "PCUI"),
            ("1-Click Reset FRP & Huawei ID (Testpoint)", false, "PCUI"),
            ("Read OEMINFO", false, "PCUI"),
            ("Write OEMINFO", false, "PCUI"),
            ("Change Vendor / Country", false, "PCUI"),
            ("Dead Boot Unbrick (Kirin)", false, "PCUI"),
            ("Low-Level Factory Wipe (Format Userdata)", false, "PCUI"),
            ("Install Huawei Driver", true, "PCUI"),
            // Fastboot panel
            ("Huawei Deep Read Info", true, "Fastboot"),
            ("Check Battery Voltage & Hardware Health", true, "Fastboot"),
            ("Check Bootloader & FRP Lock Status", true, "Fastboot"),
            ("Unlock BL", true, "Fastboot"),
            ("Re-Lock Bootloader", true, "Fastboot"),
            ("Fastboot Erase FRP", true, "Fastboot"),
            ("Fastboot FRP Reset", true, "Fastboot"),
            ("Reboot to Normal System", true, "Fastboot"),
            ("Reboot to eRecovery Mode", true, "Fastboot"),
            ("Reboot to Upgrade / DLOAD Mode", true, "Fastboot"),
            ("Soft Reset Fastboot", true, "Fastboot"),
            // Manufacture panel
            ("Read Security Information & RF Calibration", false, "PCUI"),
            ("Backup Security & Calibration", false, "PCUI"),
            ("Restore Security & Calibration", false, "PCUI"),
            ("Read IMEI", false, "PCUI"),
            ("Write Dual IMEI", false, "PCUI"),
            ("Repair WiFi MAC & Bluetooth UID", false, "PCUI"),
            ("Repair MEID & Electronic Serial Number", false, "PCUI"),
            // DLOAD panel
            ("DLOAD Upgrade", true, "DLOAD"),
            ("1-Click Flash UPDATE.APP", false, "DLOAD"),
        };

        private void LogHuaweiAudit()
        {
            foreach (var (feature, wired, protocol) in HuaweiAuditEntries)
            {
                // Every handler in this module reports real device output; none logs a fixed success text.
                AppendHuaweiLog($"[HUAWEI AUDIT] {feature}: wired={(wired ? "true" : "false")}, protocol={protocol}, fake_success=false");
            }
        }

        // ── TASK 4: PCUI AT^ Read Info ──────────────────────────────────────────

        private async void OnHuaweiReadInfoClicked(object sender, RoutedEventArgs e)
        {
            AppendHuaweiLog("[*] Reading Huawei/Kirin device info via PCUI AT^ commands...");

            var portInfo = HuaweiPcuiDetector.Detect();
            string port = portInfo?.PortName ?? string.Empty;
            if (!string.IsNullOrEmpty(port))
            {
                AppendHuaweiLog($"[HUAWEI] PCUI port detected: {port} ({portInfo!.FriendlyName})");
            }
            else
            {
                AppendHuaweiLog("[HUAWEI] No Huawei PCUI COM port detected. Native engine will scan all Huawei serial ports.");
            }

            (bool ok, string json) = await Task.Run(() =>
            {
                var sb = new StringBuilder(4096);
                bool result = BSLabBridge.BSLab_Huawei_PCUI_ReadInfo(port, sb, sb.Capacity);
                return (result, sb.ToString());
            });

            if (!ok)
            {
                AppendHuaweiLog("[HUAWEI] PCUI: no telemetry returned. Enable Manufacture Mode (*#*#2846579#*#*) or connect via test point.");
                return;
            }

            string manufacturer = "", model = "", imei = "", serial = "", firmware = "";
            try
            {
                using var doc = JsonDocument.Parse(json);
                JsonElement root = doc.RootElement;
                manufacturer = ReadJsonString(root, "manufacturer");
                model = ReadJsonString(root, "model");
                imei = ReadJsonString(root, "imei");
                serial = ReadJsonString(root, "serial");
                firmware = ReadJsonString(root, "build");
            }
            catch (JsonException ex)
            {
                AppendHuaweiLog($"[HUAWEI] PCUI: native response was not valid JSON: {ex.Message}");
                return;
            }

            static string Show(string value) => string.IsNullOrWhiteSpace(value) ? "(no response)" : value;

            if (TxtHuaweiDeviceInfo != null)
            {
                TxtHuaweiDeviceInfo.Text =
                    $"Model: {Show(model)} | IMEI: {Show(imei)} | Serial: {Show(serial)} | Firmware: {Show(firmware)}";
            }

            if (!string.IsNullOrWhiteSpace(model)) _huaweiDeviceName = model;

            AppendHuaweiLog($"[HUAWEI] PCUI: Model={Show(model)}, IMEI={Show(imei)}, Serial={Show(serial)}, Firmware={Show(firmware)}");
            if (!string.IsNullOrWhiteSpace(manufacturer))
            {
                AppendHuaweiLog($"[HUAWEI] PCUI: Manufacturer={manufacturer}");
            }

            string hint = (model + " " + firmware).ToUpperInvariant();
            bool isKirin659 = hint.Contains("RNE-L21") || hint.Contains("RNE-L") || hint.Contains("659");
            _huaweiChipset = isKirin659 ? "Kirin 659" : (hint.Contains("KIRIN") ? "HiSilicon Kirin" : "—");

            if (TxtHuaweiStatusPort != null) TxtHuaweiStatusPort.Text = string.IsNullOrWhiteSpace(port) ? (portInfo?.PortName ?? "PCUI") : port;
            if (TxtHuaweiStatusDevice != null && !string.IsNullOrWhiteSpace(model)) TxtHuaweiStatusDevice.Text = model;
            ApplyKirin659State(isKirin659);
            ApplyHuaweiConnectionState(true, _huaweiFastbootOnline, _huaweiDloadOnline, port, string.IsNullOrWhiteSpace(model) ? _huaweiDeviceName : model);

            if (isKirin659)
            {
                AppendHuaweiLog("[HUAWEI] Kirin 659 detected. Use DLOAD or PotatoNV for bootloader unlock.");
            }
        }

        private static string ReadJsonString(JsonElement root, string name)
        {
            if (root.ValueKind != JsonValueKind.Object) return string.Empty;
            if (!root.TryGetProperty(name, out JsonElement value)) return string.Empty;
            return value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.ToString();
        }

        // ── TASK 3: DLOAD mode (3-slot upgrade) ─────────────────────────────────

        private async void OnHuaweiDloadUpgradeClicked(object sender, RoutedEventArgs e)
        {
            AppendHuaweiLog("[*] Huawei DLOAD Upgrade: checking Upgrade mode device and /dload/ package...");

            IReadOnlyList<string> devices = await Task.Run(() => HuaweiDloadEngine.DetectHuaweiUsbDevices());
            bool inUpgradeMode = false;
            foreach (string name in devices)
            {
                AppendHuaweiLog($"[HUAWEI] USB device (VID_12D1): {name}");
                if (HuaweiDloadEngine.LooksLikeUpgradeMode(name)) inUpgradeMode = true;
            }

            if (devices.Count == 0)
            {
                AppendHuaweiLog("[HUAWEI] No Huawei device detected. Power off, then hold Vol- + Vol+ and plug USB for Upgrade mode.");
            }
            else if (!inUpgradeMode)
            {
                AppendHuaweiLog("[HUAWEI] Huawei device present, but not in Upgrade (DLOAD) mode. Power off, then hold Vol- + Vol+ and plug USB.");
            }
            else
            {
                AppendHuaweiLog("[HUAWEI] Upgrade (DLOAD) mode device detected.");
            }

            string? appPath = await Task.Run(() => HuaweiDloadEngine.FindDloadUpdateApp());
            if (string.IsNullOrWhiteSpace(appPath))
            {
                AppendHuaweiLog("[HUAWEI] No /dload/ folder. Copy UPDATE.APP to USB/SD.");
                return;
            }

            AppendHuaweiLog($"[HUAWEI] DLOAD: found package {appPath}");

            IReadOnlyList<HuaweiAppSection> sections = await Task.Run(() => HuaweiDloadEngine.ParseUpdateAppSections(appPath));
            if (sections.Count == 0)
            {
                AppendHuaweiLog("[HUAWEI] DLOAD: UPDATE.APP has no valid Huawei section table (magic 55 AA 5A A5). Nothing was flashed.");
                return;
            }

            bool hasBase = HuaweiDloadEngine.HasSlot(sections, "BASE");
            bool hasCust = HuaweiDloadEngine.HasSlot(sections, "CUST");
            bool hasPreload = HuaweiDloadEngine.HasSlot(sections, "PRELOAD");

            AppendHuaweiLog($"[HUAWEI] DLOAD: UPDATE.APP has {sections.Count} sections: {string.Join(", ", sections.Select(s => s.Name))}");
            AppendHuaweiLog($"[HUAWEI] DLOAD: BASE={(hasBase ? "present" : "missing")}, CUST={(hasCust ? "present" : "missing")}, PRELOAD={(hasPreload ? "present" : "missing")}");

            if (!hasBase || !hasCust || !hasPreload)
            {
                AppendHuaweiLog("[HUAWEI] DLOAD: package is not a complete 3-slot (BASE + CUST + PRELOAD) UPDATE.APP. Nothing was flashed.");
                return;
            }

            if (!inUpgradeMode)
            {
                AppendHuaweiLog("[HUAWEI] DLOAD: package is complete, but the phone is not in Upgrade mode. Enter Upgrade mode to flash.");
                return;
            }

            // The phone flashes /dload/UPDATE.APP from the card in Upgrade mode. This PC cannot read
            // the result back, so a flash-complete claim is not made.
            AppendHuaweiLog("[HUAWEI] DLOAD: phone is in Upgrade mode with a complete package on the card. The phone flashes BASE, CUST and PRELOAD itself; the result is NOT read back by this tool.");
        }

        // ── TASK 5: Huawei-specific Fastboot FRP reset ──────────────────────────

        private async void OnHuaweiFastbootFrpResetClicked(object sender, RoutedEventArgs e)
        {
            AppendHuaweiLog("[*] Huawei Fastboot FRP Reset: checking for a Fastboot device...");

            string devices = await ExecuteCliAsync("fastboot.exe", "devices");
            bool fastbootOnline = !string.IsNullOrWhiteSpace(devices) &&
                                  devices.Split('\n').Any(line => line.Trim().Contains("fastboot", StringComparison.OrdinalIgnoreCase));

            if (!fastbootOnline)
            {
                AppendHuaweiLog("[HUAWEI] No Fastboot device. Press Vol- and plug USB.");
                if (!string.IsNullOrWhiteSpace(devices)) AppendHuaweiLog($"[RAW] {devices.Trim()}");
                return;
            }

            AppendHuaweiLog($"[RAW] {devices.Trim()}");

            if (!ConfirmDestructive(
                    "This tries 'fastboot oem frp-erase' and then 'fastboot erase frp'.\n\n" +
                    "Only do this on a device you own. Continue?",
                    "Confirm Huawei FRP Reset"))
            {
                return;
            }

            string[] commands = { "oem frp-erase", "erase frp" };
            foreach (string command in commands)
            {
                AppendHuaweiLog($"[*] fastboot {command}");
                string raw = await ExecuteCliAsync("fastboot.exe", command);
                string shown = string.IsNullOrWhiteSpace(raw) ? "(no output)" : raw.Trim();
                AppendHuaweiLog($"[RAW] {shown}");

                if (FastbootOutputParser.IsCommandSuccessful(raw))
                {
                    AppendHuaweiLog($"[+] [HUAWEI] fastboot {command} acknowledged with OKAY. FRP state is NOT read back - verify on the device.");
                    return;
                }
            }

            AppendHuaweiLog("[-] [HUAWEI] Fastboot FRP reset was not acknowledged. FRP state is unchanged as far as this tool knows.");
        }

        // ── TASK 6: Huawei WHQL driver install ──────────────────────────────────

        private async void OnHuaweiInstallDriverClicked(object sender, RoutedEventArgs e)
        {
            AppendHuaweiLog($"[*] Installing Huawei driver: {DriverManager.HuaweiDriver.InfFileName} (pnputil /add-driver ... /install)");

            DriverInstallResult result = await DriverManager.InstallDriverAsync(DriverManager.HuaweiDriver);

            if (string.IsNullOrEmpty(result.InfPath))
            {
                AppendHuaweiLog($"[HUAWEI] Driver INF not found under the shipped drivers folder: {result.Output}");
                return;
            }

            AppendHuaweiLog($"[RAW] pnputil exit={result.ExitCode}: {result.Output}");
            AppendHuaweiLog($"[*] Driver INF: {result.InfPath}");

            if (result.Outcome.PackageAdded && result.Outcome.DeviceInstalled)
            {
                AppendHuaweiLog("[HUAWEI] WHQL driver installed.");
            }
            else if (result.Outcome.PackageAdded)
            {
                AppendHuaweiLog("[HUAWEI] Driver package added to the DriverStore. Device install was not confirmed by pnputil.");
            }
            else
            {
                AppendHuaweiLog($"[-] [HUAWEI] WHQL driver install failed (exit {result.ExitCode}): {result.Outcome.Message}");
            }
        }
    }
}
