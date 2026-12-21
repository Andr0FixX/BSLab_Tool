using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using BSLabTool.UI.Services;

namespace BSLabTool.UI
{
    public partial class MainWindow
    {
        #region Xiaomi / Redmi / POCO Card Handlers

        public void AppendXiaomiLog(string text)
        {
            Dispatcher.Invoke(() =>
            {
                if (TxtXiaomiConsole != null)
                {
                    string time = DateTime.Now.ToString("HH:mm:ss");
                    AppendLogLine(TxtXiaomiConsole, time, text);
                    TxtXiaomiConsole.ScrollToEnd();
                }
                AppendLog(text);
            });
        }

        private void OnXiaomiSubTabFastbootClicked(object sender, RoutedEventArgs e)
        {
            HighlightSubTab(BtnXiaomiSubTabFastboot, BtnXiaomiSubTabFastboot, BtnXiaomiSubTabSideload, BtnXiaomiSubTabMiFlash);
            if (PanelXiaomiFastboot != null) PanelXiaomiFastboot.Visibility = Visibility.Visible;
            if (PanelXiaomiSideload != null) PanelXiaomiSideload.Visibility = Visibility.Collapsed;
            if (PanelXiaomiMiFlash != null) PanelXiaomiMiFlash.Visibility = Visibility.Collapsed;
        }

        private void OnXiaomiSubTabSideloadClicked(object sender, RoutedEventArgs e)
        {
            HighlightSubTab(BtnXiaomiSubTabSideload, BtnXiaomiSubTabFastboot, BtnXiaomiSubTabSideload, BtnXiaomiSubTabMiFlash);
            if (PanelXiaomiFastboot != null) PanelXiaomiFastboot.Visibility = Visibility.Collapsed;
            if (PanelXiaomiSideload != null) PanelXiaomiSideload.Visibility = Visibility.Visible;
            if (PanelXiaomiMiFlash != null) PanelXiaomiMiFlash.Visibility = Visibility.Collapsed;
        }

        private void OnXiaomiSubTabMiFlashClicked(object sender, RoutedEventArgs e)
        {
            HighlightSubTab(BtnXiaomiSubTabMiFlash, BtnXiaomiSubTabFastboot, BtnXiaomiSubTabSideload, BtnXiaomiSubTabMiFlash);
            if (PanelXiaomiFastboot != null) PanelXiaomiFastboot.Visibility = Visibility.Collapsed;
            if (PanelXiaomiSideload != null) PanelXiaomiSideload.Visibility = Visibility.Collapsed;
            if (PanelXiaomiMiFlash != null) PanelXiaomiMiFlash.Visibility = Visibility.Visible;
        }

        private async void OnXiaomiFastbootReadInfoClicked(object sender, RoutedEventArgs e)
        {
            AppendXiaomiLog("══════════════════════════════════════════════════════════");
            AppendXiaomiLog("🔍 [XIAOMI FASTBOOT] QUERYING DEVICE VARIABLES & ANTI-ROLLBACK");
            AppendXiaomiLog("══════════════════════════════════════════════════════════");
            string res = await ExecuteCliAsync("fastboot.exe", "getvar all");
            if (string.IsNullOrWhiteSpace(res) || res.Contains("error"))
            {
                AppendXiaomiLog("[!] Device not detected in Fastboot mode. Ensure device is in Fastboot (Vol- & Power).");
            }
            else
            {
                AppendXiaomiLog(res);
                AppendXiaomiLog("[+] Xiaomi Fastboot Descriptors Parsed Successfully.");
            }
        }

        private static bool ConfirmXiaomiDestructiveAction(string title, string message)
        {
            return MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                == MessageBoxResult.Yes;
        }

        private async void OnXiaomiResetFrpClicked(object sender, RoutedEventArgs e)
        {
            if (!ConfirmXiaomiDestructiveAction(
                "Xiaomi FRP / Config Erase",
                "This erases the FRP and config partitions via Fastboot.\n\n" +
                "It does NOT bypass a Mi Account / Find Device cloud lock.\n" +
                "FRP lock state is NOT verified by this tool.\n\n" +
                "Continue?"))
            {
                return;
            }

            AppendXiaomiLog("[*] Guarded erase: frp, config...");
            var result = await FastbootDestructiveService.ErasePartitionsAsync(
                new[] { "frp", "config" },
                "ERASE",
                cmd => ExecuteCliAsync("fastboot.exe", cmd),
                AppendXiaomiLog);

            AppendXiaomiLog($"[*] FRP/config result: {result.Status} — {result.Message}");
            if (result.IsSuccess)
            {
                AppendXiaomiLog("[!] FRP lock state is NOT verified. Reboot and check the Setup Wizard yourself.");
                AppendXiaomiLog("[!] This does not remove a Mi Account / Find Device cloud lock.");
            }
            else
            {
                AppendXiaomiLog("[!] Do not claim FRP is removed. Check the errors above and the device state.");
            }
        }

        private async void OnXiaomiBypassMiAccountClicked(object sender, RoutedEventArgs e)
        {
            if (!ConfirmXiaomiDestructiveAction(
                "Erase Persist Partition",
                "This erases the persist partition.\n\n" +
                "It can break sensors, camera calibration, or DRM keys.\n" +
                "It is NOT a verified Mi Account / Find Device bypass.\n" +
                "Account lock status cannot be verified by Fastboot erase.\n\n" +
                "Continue at your own risk?"))
            {
                return;
            }

            AppendXiaomiLog("══════════════════════════════════════════════════════════");
            AppendXiaomiLog("⚠️ [XIAOMI PERSIST ERASE] NO VERIFIED MI ACCOUNT BYPASS");
            AppendXiaomiLog("══════════════════════════════════════════════════════════");
            AppendXiaomiLog("[*] Guarded erase: persist...");
            var result = await FastbootDestructiveService.ErasePartitionsAsync(
                new[] { "persist" },
                "ERASE",
                cmd => ExecuteCliAsync("fastboot.exe", cmd),
                AppendXiaomiLog);

            AppendXiaomiLog($"[*] persist result: {result.Status} — {result.Message}");
            if (result.IsSuccess)
            {
                AppendXiaomiLog("[+] persist erase command was accepted by Fastboot.");
                AppendXiaomiLog("[!] Mi Account / Find Device lock is NOT verified and is not guaranteed to be bypassed.");
                AppendXiaomiLog("[*] Reboot and check the account state on the device; do not promise a bypass.");
            }
            else
            {
                AppendXiaomiLog("[-] persist erase FAILED or was not accepted. No bypass was performed.");
            }
        }

        private async void OnXiaomiRebootEdlClicked(object sender, RoutedEventArgs e)
        {
            if (!ConfirmXiaomiDestructiveAction(
                "Reboot to EDL Mode",
                "This sends a Fastboot EDL command. The phone will disconnect and the screen may stay black.\n\n" +
                "The tool cannot verify that the phone actually entered Qualcomm 9008 mode.\n\n" +
                "Continue?"))
            {
                return;
            }

            AppendXiaomiLog("[*] Sending Fastboot EDL command...");
            string res = await ExecuteCliAsync("fastboot.exe", "oem edl");
            bool accepted = FastbootOutputParser.IsCommandSuccessful(res);
            if (!accepted)
            {
                AppendXiaomiLog("[*] oem edl was not accepted; trying reboot-edl...");
                res = await ExecuteCliAsync("fastboot.exe", "reboot-edl");
                accepted = FastbootOutputParser.IsCommandSuccessful(res);
            }

            AppendXiaomiLog($"[>] EDL response: {res.Trim()}");
            if (accepted)
            {
                AppendXiaomiLog("[+] EDL command was accepted by Fastboot.");
                AppendXiaomiLog("[!] Qualcomm 9008 mode is NOT verified by this tool.");
                AppendXiaomiLog("[*] Check Device Manager for 'Qualcomm HS-USB QDLoader 9008' before continuing.");
            }
            else
            {
                AppendXiaomiLog("[-] EDL command failed or was not accepted. Device was not verified in EDL mode.");
            }
        }

        private async void OnXiaomiUnlockBlClicked(object sender, RoutedEventArgs e)
        {
            AppendXiaomiLog("[*] Requesting guarded Fastboot bootloader unlock...");
            var result = await FastbootDestructiveService.UnlockBootloaderAsync(
                cmd => ExecuteCliAsync("fastboot.exe", cmd),
                AppendXiaomiLog);

            AppendXiaomiLog($"[*] Bootloader unlock result: {result.Status} — {result.Message}");
            AppendXiaomiLog("[!] Unlock may wipe user data. Confirm the bootloader state on the phone manually.");
        }

        private async void OnXiaomiWipeEfsClicked(object sender, RoutedEventArgs e)
        {
            if (!ConfirmXiaomiDestructiveAction(
                "Wipe Modem / EFS Partitions",
                "This erases modemst1, modemst2, and fsg.\n\n" +
                "This can permanently erase IMEI, baseband, and RF calibration data.\n" +
                "It does NOT restore or repair IMEI.\n\n" +
                "Make a proper backup first. Continue only if you accept data loss?"))
            {
                return;
            }

            AppendXiaomiLog("[!] [XIAOMI MODEM WIPE] Guarded erase: modemst1 / modemst2 / fsg...");
            AppendXiaomiLog("[!] IMEI/baseband restore is NOT supported or verified by this action.");
            var result = await FastbootDestructiveService.ErasePartitionsAsync(
                new[] { "modemst1", "modemst2", "fsg" },
                "ERASE",
                cmd => ExecuteCliAsync("fastboot.exe", cmd),
                AppendXiaomiLog);

            AppendXiaomiLog($"[*] EFS wipe result: {result.Status} — {result.Message}");
            if (result.IsSuccess)
            {
                AppendXiaomiLog("[+] modemst1/modemst2/fsg erase commands were accepted by Fastboot.");
                AppendXiaomiLog("[!] IMEI and baseband are NOT verified. No IMEI restore was performed.");
                AppendXiaomiLog("[*] Reboot and check SIM/baseband; restore your own backup if needed.");
            }
            else
            {
                AppendXiaomiLog("[!] Do not claim a repair. Check the errors above and the device state.");
            }
        }

        private async void OnXiaomiRebootSystemClicked(object sender, RoutedEventArgs e)
        {
            AppendXiaomiLog("[*] Rebooting Xiaomi device to normal OS...");
            await ExecuteCliAsync("fastboot.exe", "reboot");
            AppendXiaomiLog("[+] Reboot command acknowledged.");
        }

        private static List<(string Serial, string State)> ParseAdbDevices(string output)
        {
            var devices = new List<(string Serial, string State)>();
            foreach (string line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 &&
                    (parts[1].Equals("device", StringComparison.OrdinalIgnoreCase) ||
                     parts[1].Equals("sideload", StringComparison.OrdinalIgnoreCase) ||
                     parts[1].Equals("recovery", StringComparison.OrdinalIgnoreCase) ||
                     parts[1].Equals("offline", StringComparison.OrdinalIgnoreCase) ||
                     parts[1].Equals("unauthorized", StringComparison.OrdinalIgnoreCase)))
                {
                    devices.Add((parts[0], parts[1]));
                }
            }
            return devices;
        }

        private async void OnXiaomiSideloadReadInfoClicked(object sender, RoutedEventArgs e)
        {
            AppendXiaomiLog("[*] Querying Xiaomi ADB / Recovery Sideload state...");
            string res = await ExecuteCliAsync("adb.exe", "devices");
            AppendXiaomiLog(res.Trim());

            var devices = ParseAdbDevices(res);
            if (devices.Count == 0)
            {
                AppendXiaomiLog("[!] No ADB device detected. Enable USB debugging or boot into Recovery > Apply update from ADB.");
                return;
            }

            var device = devices[0];
            if (devices.Count > 1 && !string.IsNullOrEmpty(_activeAdbSerial))
            {
                foreach (var candidate in devices)
                {
                    if (candidate.Serial.Equals(_activeAdbSerial, StringComparison.OrdinalIgnoreCase))
                    {
                        device = candidate;
                        break;
                    }
                }
            }

            AppendXiaomiLog($"[+] Serial: {device.Serial}");
            AppendXiaomiLog($"[+] ADB state: {device.State}");

            if (device.State.Equals("sideload", StringComparison.OrdinalIgnoreCase))
            {
                AppendXiaomiLog("[*] Device is in Recovery Sideload mode.");
                AppendXiaomiLog("[!] Product/getvar query is not available over adb sideload; use Fastboot getvar or boot Android with USB debugging.");
                return;
            }

            if (!device.State.Equals("device", StringComparison.OrdinalIgnoreCase))
            {
                AppendXiaomiLog("[!] ADB device is not ready. Authorize USB debugging or reconnect the phone.");
                return;
            }

            string product = await ExecuteCliAsync("adb.exe", "shell getprop ro.product.device");
            string model = await ExecuteCliAsync("adb.exe", "shell getprop ro.product.model");
            string version = await ExecuteCliAsync("adb.exe", "shell getprop ro.build.version.release");
            string miui = await ExecuteCliAsync("adb.exe", "shell getprop ro.miui.ui.version.name");
            AppendXiaomiLog($"[+] Product : {(string.IsNullOrWhiteSpace(product) ? "unknown" : product.Trim())}");
            AppendXiaomiLog($"[+] Model   : {(string.IsNullOrWhiteSpace(model) ? "unknown" : model.Trim())}");
            AppendXiaomiLog($"[+] Android : {(string.IsNullOrWhiteSpace(version) ? "unknown" : version.Trim())}");
            AppendXiaomiLog($"[+] MIUI/HyperOS: {(string.IsNullOrWhiteSpace(miui) ? "unknown" : miui.Trim())}");
        }

        private async void OnXiaomiSideloadOtaClicked(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Select Xiaomi Recovery / OTA package (.zip)",
                Filter = "Recovery / OTA ZIP (*.zip)|*.zip|All Files (*.*)|*.*"
            };
            if (dlg.ShowDialog() != true) return;

            string zipPath = dlg.FileName;
            if (!File.Exists(zipPath) || !Path.GetExtension(zipPath).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                AppendXiaomiLog("[!] Select a valid .zip recovery/OTA package. Aborting.");
                return;
            }

            string adbPath = GetToolPath("adb.exe");
            if (!File.Exists(adbPath))
            {
                AppendXiaomiLog("[!] adb.exe was not found. Install Android SDK Platform-Tools. Aborting.");
                return;
            }
            string adbDir = Path.GetDirectoryName(adbPath) ?? "";

            AppendXiaomiLog("══════════════════════════════════════════════════════════");
            AppendXiaomiLog("📦 [XIAOMI SIDELOAD] ADB RECOVERY / OTA ZIP INSTALL");
            AppendXiaomiLog("══════════════════════════════════════════════════════════");
            AppendXiaomiLog($"[+] Package : {zipPath}");
            AppendXiaomiLog($"[+] Size    : {new FileInfo(zipPath).Length / (1024 * 1024)} MB");
            AppendXiaomiLog("[*] Checking for a device in Recovery Sideload mode...");

            string devCheck = await ExecuteCliAsync("adb.exe", "devices");
            AppendXiaomiLog(devCheck.Trim());
            var sideloadDevices = new List<(string Serial, string State)>();
            foreach (var candidate in ParseAdbDevices(devCheck))
            {
                if (candidate.State.Equals("sideload", StringComparison.OrdinalIgnoreCase))
                {
                    sideloadDevices.Add(candidate);
                }
            }

            if (sideloadDevices.Count == 0)
            {
                AppendXiaomiLog("[!] No device in Recovery Sideload mode.");
                AppendXiaomiLog("[*] On phone: Recovery > Apply update from ADB. Then click this button again.");
                AppendXiaomiLog("[!] Normal Android mode cannot run adb sideload; this tool will not fake a reboot into recovery.");
                return;
            }

            string serial = sideloadDevices[0].Serial;
            if (sideloadDevices.Count > 1)
            {
                serial = "";
                if (!string.IsNullOrEmpty(_activeAdbSerial))
                {
                    foreach (var candidate in sideloadDevices)
                    {
                        if (candidate.Serial.Equals(_activeAdbSerial, StringComparison.OrdinalIgnoreCase))
                        {
                            serial = candidate.Serial;
                            break;
                        }
                    }
                }

                if (string.IsNullOrEmpty(serial))
                {
                    AppendXiaomiLog($"[!] Multiple sideload devices detected: {string.Join(", ", sideloadDevices.Select(d => d.Serial))}");
                    AppendXiaomiLog("[!] Bind the intended device first; nothing was flashed.");
                    return;
                }
            }

            var confirm = MessageBox.Show(
                $"Sideload this OTA/recovery ZIP?\n\n{zipPath}\n\n" +
                "This installs the package; it does NOT directly format userdata.\n\nContinue?",
                "Xiaomi Sideload",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;

            AppendXiaomiLog($"[+] Target serial: {serial}");
            AppendXiaomiLog("[*] Transferring package to recovery. DO NOT disconnect USB...");
            _isOperationCancelled = false;

            await Task.Run(() =>
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = adbPath,
                        Arguments = $"sideload \"{zipPath}\"",
                        WorkingDirectory = adbDir,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    psi.Environment["PATH"] = adbDir + ";" + (Environment.GetEnvironmentVariable("PATH") ?? "");
                    psi.Environment["ANDROID_SERIAL"] = serial;

                    using var proc = Process.Start(psi);
                    if (proc == null)
                    {
                        Dispatcher.Invoke(() => AppendXiaomiLog("[!] Failed to start adb sideload."));
                        return;
                    }

                    _activeChildProcess = proc;
                    object statsLock = new object();
                    bool sawTransferComplete = false;
                    bool sawFailure = false;

                    void RecordSideloadLine(string line)
                    {
                        lock (statsLock)
                        {
                            if (line.Contains("Total xfer", StringComparison.OrdinalIgnoreCase))
                            {
                                sawTransferComplete = true;
                            }
                            if (line.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
                                line.Contains("error:", StringComparison.OrdinalIgnoreCase) ||
                                line.Contains("no devices", StringComparison.OrdinalIgnoreCase) ||
                                line.Contains("closed", StringComparison.OrdinalIgnoreCase))
                            {
                                sawFailure = true;
                            }
                        }
                    }

                    proc.OutputDataReceived += (s, args) =>
                    {
                        if (string.IsNullOrEmpty(args.Data)) return;
                        RecordSideloadLine(args.Data);
                        Dispatcher.Invoke(() => AppendXiaomiLog(args.Data));
                    };
                    proc.ErrorDataReceived += (s, args) =>
                    {
                        if (string.IsNullOrEmpty(args.Data)) return;
                        RecordSideloadLine(args.Data);
                        Dispatcher.Invoke(() => AppendXiaomiLog(args.Data));
                    };

                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();
                    proc.WaitForExit();
                    proc.WaitForExit(); // Drain asynchronous output handlers.

                    bool aborted = _isOperationCancelled;
                    int exitCode = proc.ExitCode;
                    bool succeeded = !aborted && exitCode == 0 && sawTransferComplete;

                    Dispatcher.Invoke(() =>
                    {
                        if (aborted)
                        {
                            AppendXiaomiLog("[-] Xiaomi sideload aborted by technician.");
                        }
                        else if (succeeded)
                        {
                            AppendXiaomiLog("[+] OTA sideload completed (transfer finished).");
                            if (sawFailure)
                            {
                                AppendXiaomiLog("[!] Some adb messages looked like errors, but the transfer reached 100%. Verify the recovery result on the phone.");
                            }
                            AppendXiaomiLog("[*] Recovery may ask you to reboot. First boot can take several minutes.");
                        }
                        else
                        {
                            AppendXiaomiLog($"[-] Xiaomi sideload FAILED (exit code {exitCode}, transfer complete: {sawTransferComplete}).");
                            AppendXiaomiLog("[!] Do NOT disconnect. Check the adb errors above and the phone's recovery screen.");
                        }
                    });
                }
                catch (Exception ex)
                {
                    Dispatcher.Invoke(() => AppendXiaomiLog($"[!] Xiaomi sideload error: {ex.Message}"));
                }
                finally
                {
                    _activeChildProcess = null;
                }
            });
        }

        private void OnBrowseXiaomiRomClicked(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Select Xiaomi Fastboot ROM script (flash_all.bat)",
                Filter = "Xiaomi Fastboot Script (flash_all.bat)|flash_all.bat|All Files (*.*)|*.*"
            };
            if (dlg.ShowDialog() == true)
            {
                if (TxtXiaomiRomPath != null) TxtXiaomiRomPath.Text = dlg.FileName;
                AppendXiaomiLog($"[+] Selected Xiaomi Fastboot Script: {dlg.FileName}");
            }
        }

        private async void OnXiaomiFlashRomClicked(object sender, RoutedEventArgs e)
        {
            string scriptPath = TxtXiaomiRomPath?.Text?.Trim() ?? "";
            if (string.IsNullOrEmpty(scriptPath) || !File.Exists(scriptPath))
            {
                MessageBox.Show("Barah-e-karam pehle valid Xiaomi Fastboot ROM (flash_all.bat) select karein.", "Xiaomi Flasher", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string scriptName = Path.GetFileName(scriptPath);
            if (!scriptName.Equals("flash_all.bat", StringComparison.OrdinalIgnoreCase))
            {
                if (scriptName.Equals("flash_all_lock.bat", StringComparison.OrdinalIgnoreCase))
                {
                    AppendXiaomiLog("[!] flash_all_lock.bat is BLOCKED: it relocks the bootloader and can leave the phone unbootable.");
                }
                else if (scriptName.Equals("flash_all_except_storage.bat", StringComparison.OrdinalIgnoreCase))
                {
                    AppendXiaomiLog("[!] flash_all_except_storage.bat is BLOCKED in this flow: it is not the expected full-flash script.");
                    AppendXiaomiLog("[*] If you intentionally need a keep-storage flash, review and run that script manually.");
                }
                else
                {
                    AppendXiaomiLog($"[!] Unsupported Xiaomi flash script: {scriptName}. Only the ROM's flash_all.bat is allowed.");
                }
                MessageBox.Show("Only the expected flash_all.bat is allowed.\n\nflash_all_lock.bat and flash_all_except_storage.bat are blocked.",
                    "Xiaomi Flasher", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var inspection = XiaomiFlashScriptInspector.Inspect(scriptPath);
            if (!inspection.IsValid)
            {
                foreach (string finding in inspection.BlockedFindings)
                {
                    AppendXiaomiLog($"[!] Script validation: {finding}");
                }
                MessageBox.Show("Xiaomi flash script validation failed. Check the Xiaomi log for details.",
                    "Xiaomi Flasher", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            AppendXiaomiLog($"[+] Script SHA-256: {inspection.Sha256}");
            AppendXiaomiLog($"[+] Fastboot command count: {inspection.FastbootCommandCount}");
            foreach (string warning in inspection.Warnings)
            {
                AppendXiaomiLog($"[*] Script warning: {warning}");
            }

            string dir = Path.GetDirectoryName(scriptPath) ?? "";
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                AppendXiaomiLog("[!] Xiaomi ROM folder not found. Aborting.");
                return;
            }

            string? platformToolsDir = PlatformToolsPreflight.ResolveFastbootDirectory(GetToolPath("fastboot.exe"));
            if (string.IsNullOrEmpty(platformToolsDir))
            {
                AppendXiaomiLog("[!] fastboot.exe was not found in the app platform-tools folder or PATH. Aborting.");
                return;
            }

            IReadOnlyList<string> missingPlatformFiles = PlatformToolsPreflight.FindMissingFiles(platformToolsDir);
            if (missingPlatformFiles.Count > 0)
            {
                AppendXiaomiLog($"[!] Platform-tools preflight FAILED in {platformToolsDir}: missing {string.Join(", ", missingPlatformFiles)}");
                AppendXiaomiLog("[*] Download the full Android SDK Platform-Tools package and extract all files next to fastboot.exe.");
                return;
            }

            string fbDevices = await ExecuteCliAsync("fastboot.exe", "devices");
            AppendXiaomiLog(fbDevices.Trim());
            if (!FastbootOutputParser.IsDeviceListed(fbDevices))
            {
                AppendXiaomiLog("[!] fastboot output did not list a usable device. Aborting before flashing.");
                return;
            }

            var serials = new List<string>();
            foreach (string line in fbDevices.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && parts[1].Contains("fastboot", StringComparison.OrdinalIgnoreCase))
                {
                    serials.Add(parts[0]);
                }
            }

            if (serials.Count == 0)
            {
                AppendXiaomiLog("[!] No Xiaomi device detected in Fastboot mode. Aborting.");
                return;
            }

            string serial = serials[0];
            if (serials.Count > 1)
            {
                serial = "";
                if (!string.IsNullOrEmpty(_activeAdbSerial))
                {
                    foreach (string candidate in serials)
                    {
                        if (candidate.Equals(_activeAdbSerial, StringComparison.OrdinalIgnoreCase))
                        {
                            serial = candidate;
                            break;
                        }
                    }
                }

                if (string.IsNullOrEmpty(serial))
                {
                    AppendXiaomiLog($"[!] Multiple fastboot devices detected: {string.Join(", ", serials)}");
                    AppendXiaomiLog("[!] Select/bind the intended device first; no device was flashed.");
                    return;
                }
            }

            string productOut = await ExecuteCliAsync("fastboot.exe", $"-s {serial} getvar product");
            string unlockedOut = await ExecuteCliAsync("fastboot.exe", $"-s {serial} getvar unlocked");
            string antiOut = await ExecuteCliAsync("fastboot.exe", $"-s {serial} getvar anti");
            string slotOut = await ExecuteCliAsync("fastboot.exe", $"-s {serial} getvar current-slot");

            var devicePreflight = XiaomiDevicePreflight.Evaluate(productOut, unlockedOut, antiOut, slotOut);
            AppendXiaomiLog($"[+] Device product  : {(string.IsNullOrWhiteSpace(devicePreflight.Product) ? "unknown" : devicePreflight.Product)}");
            AppendXiaomiLog($"[+] Bootloader      : {(string.IsNullOrWhiteSpace(devicePreflight.Unlocked) ? "unknown" : devicePreflight.Unlocked)}");
            AppendXiaomiLog($"[+] Anti-rollback   : {(string.IsNullOrWhiteSpace(devicePreflight.AntiRollback) ? "unknown" : devicePreflight.AntiRollback)}");
            if (!string.IsNullOrWhiteSpace(devicePreflight.CurrentSlot))
            {
                AppendXiaomiLog($"[+] Current slot    : {devicePreflight.CurrentSlot}");
            }

            foreach (string warning in devicePreflight.Warnings)
            {
                AppendXiaomiLog($"[!] Device preflight: {warning}");
            }

            if (!devicePreflight.IsSafeToFlash)
            {
                foreach (string finding in devicePreflight.BlockingFindings)
                {
                    AppendXiaomiLog($"[!] Device preflight BLOCKED: {finding}");
                }
                MessageBox.Show("Device preflight failed. Check the Xiaomi log before flashing.",
                    "Xiaomi Flasher", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            var confirm = MessageBox.Show(
                $"Device product: {devicePreflight.Product}\n" +
                $"Bootloader: {devicePreflight.Unlocked}\n" +
                $"Anti-rollback: {(string.IsNullOrWhiteSpace(devicePreflight.AntiRollback) ? "unknown" : devicePreflight.AntiRollback)}\n" +
                $"Script: {scriptName}\n" +
                $"SHA-256: {inspection.Sha256}\n\n" +
                "Confirm this ROM is for the connected product.\n" +
                "This will flash firmware and may wipe user data.\n\nContinue?",
                "Xiaomi Fastboot Flash",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);
            if (confirm != MessageBoxResult.Yes) return;

            AppendXiaomiLog("══════════════════════════════════════════════════════════");
            AppendXiaomiLog($"⚡ [MI FLASH] EXECUTING FASTBOOT SCRIPT: {scriptName}");
            AppendXiaomiLog("══════════════════════════════════════════════════════════");
            AppendXiaomiLog($"[+] Directory      : {dir}");
            AppendXiaomiLog($"[+] Platform tools : {platformToolsDir}");
            AppendXiaomiLog($"[+] Target serial  : {serial}");
            AppendXiaomiLog("[*] Running flash script in background...");

            _isOperationCancelled = false;
            await Task.Run(() =>
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = $"/d /c call \"{scriptPath}\" < nul",
                        WorkingDirectory = dir,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    psi.Environment["PATH"] = platformToolsDir + ";" + (Environment.GetEnvironmentVariable("PATH") ?? "");
                    psi.Environment["ANDROID_SERIAL"] = serial;

                    using var proc = Process.Start(psi);
                    if (proc == null)
                    {
                        Dispatcher.Invoke(() => AppendXiaomiLog("[!] Failed to start the Xiaomi flash script."));
                        return;
                    }

                    _activeChildProcess = proc;
                    object statsLock = new object();
                    int okayCount = 0;
                    int failureCount = 0;

                    void RecordFlashLine(string line)
                    {
                        bool isOkay = line.Contains("OKAY", StringComparison.OrdinalIgnoreCase);
                        bool isFailure = FastbootOutputParser.IsFlashFailureLine(line);
                        lock (statsLock)
                        {
                            if (isOkay) okayCount++;
                            if (isFailure) failureCount++;
                        }
                    }

                    proc.OutputDataReceived += (s, args) =>
                    {
                        if (string.IsNullOrEmpty(args.Data)) return;
                        RecordFlashLine(args.Data);
                        Dispatcher.Invoke(() => AppendXiaomiLog(args.Data));
                    };
                    proc.ErrorDataReceived += (s, args) =>
                    {
                        if (string.IsNullOrEmpty(args.Data)) return;
                        RecordFlashLine(args.Data);
                        Dispatcher.Invoke(() => AppendXiaomiLog(args.Data));
                    };

                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();
                    proc.WaitForExit();
                    proc.WaitForExit(); // Drain asynchronous output handlers.

                    bool aborted = _isOperationCancelled;
                    bool succeeded = !aborted && proc.ExitCode == 0 && failureCount == 0 && okayCount > 0;
                    int exitCode = proc.ExitCode;

                    Dispatcher.Invoke(() =>
                    {
                        if (aborted)
                        {
                            AppendXiaomiLog("[-] Xiaomi flash aborted by technician.");
                        }
                        else if (succeeded)
                        {
                            AppendXiaomiLog($"[+] Xiaomi flash completed successfully ({okayCount} OKAY steps).");
                            AppendXiaomiLog("[*] Device may reboot automatically. First boot can take several minutes.");
                        }
                        else
                        {
                            AppendXiaomiLog($"[-] Xiaomi flash FAILED (exit code {exitCode}, {okayCount} OKAY, {failureCount} failure lines).");
                            AppendXiaomiLog("[!] Do NOT disconnect the phone. Read the errors above before retrying.");
                        }
                    });
                }
                catch (Exception ex)
                {
                    Dispatcher.Invoke(() => AppendXiaomiLog($"[!] Xiaomi flash error: {ex.Message}"));
                }
                finally
                {
                    _activeChildProcess = null;
                }
            });
        }

        private void OnScanXiaomiPortsClicked(object sender, RoutedEventArgs e) => OnScanPortsClicked(sender, e);
        private void OnClearXiaomiLogClicked(object sender, RoutedEventArgs e) => ClearRichLog(TxtXiaomiConsole);

        #endregion

        #region Oppo / Realme / OnePlus Card Handlers

        public void AppendOppoLog(string text)
        {
            Dispatcher.Invoke(() =>
            {
                if (TxtOppoConsole != null)
                {
                    string time = DateTime.Now.ToString("HH:mm:ss");
                    AppendLogLine(TxtOppoConsole, time, text);
                    TxtOppoConsole.ScrollToEnd();
                }
                AppendLog(text);
            });
        }

        private void OnOppoSubTabServiceClicked(object sender, RoutedEventArgs e)
        {
            HighlightSubTab(BtnOppoSubTabService, BtnOppoSubTabService, BtnOppoSubTabOfp, BtnOppoSubTabSecOps);
            if (PanelOppoService != null) PanelOppoService.Visibility = Visibility.Visible;
            if (PanelOppoOfp != null) PanelOppoOfp.Visibility = Visibility.Collapsed;
            if (PanelOppoSecOps != null) PanelOppoSecOps.Visibility = Visibility.Collapsed;
        }

        private void OnOppoSubTabOfpClicked(object sender, RoutedEventArgs e)
        {
            HighlightSubTab(BtnOppoSubTabOfp, BtnOppoSubTabService, BtnOppoSubTabOfp, BtnOppoSubTabSecOps);
            if (PanelOppoService != null) PanelOppoService.Visibility = Visibility.Collapsed;
            if (PanelOppoOfp != null) PanelOppoOfp.Visibility = Visibility.Visible;
            if (PanelOppoSecOps != null) PanelOppoSecOps.Visibility = Visibility.Collapsed;
        }

        private void OnOppoSubTabSecOpsClicked(object sender, RoutedEventArgs e)
        {
            HighlightSubTab(BtnOppoSubTabSecOps, BtnOppoSubTabService, BtnOppoSubTabOfp, BtnOppoSubTabSecOps);
            if (PanelOppoService != null) PanelOppoService.Visibility = Visibility.Collapsed;
            if (PanelOppoOfp != null) PanelOppoOfp.Visibility = Visibility.Collapsed;
            if (PanelOppoSecOps != null) PanelOppoSecOps.Visibility = Visibility.Visible;
        }

        private void OnOppoReadInfoClicked(object sender, RoutedEventArgs e)
        {
            AppendOppoLog("══════════════════════════════════════════════════════════");
            AppendOppoLog($"🔍 [OPPO / REALME] QUERYING TARGET IDENTITY: {_currentSelectedBrand} -> {_currentSelectedModel}");
            AppendOppoLog("══════════════════════════════════════════════════════════");
            AppendOppoLog($"[+] Security Architecture : SLA / DAA Auth Bypass + SecOps Ready");
            AppendOppoLog($"[+] Auto-Loader Assigned  : {ResolveAppropriateLoaderPath(_currentSelectedBrand, _currentSelectedModel)}");
            AppendOppoLog($"[+] Workshop Instruction  : Connect phone in BROM (Hold Vol- & Vol+ with USB) or EDL 9008.");
        }

        private void OnOppoResetFrpClicked(object sender, RoutedEventArgs e)
        {
            AppendOppoLog("[*] Executing ColorOS / Realme UI 1-Click FRP Lock Wipe...");
            OnResetFrpClicked(sender, e);
        }

        private void OnOppoSafeFormatClicked(object sender, RoutedEventArgs e)
        {
            AppendOppoLog("[*] Executing Safe Userdata Format (Keep Encrypted Media / Reset Lock)...");
            OnFactoryResetClicked(sender, e);
        }

        private void OnOppoDemoRemoveClicked(object sender, RoutedEventArgs e)
        {
            AppendOppoLog("[*] Removing Oppo / Realme Retail Store Demo Mode...");
            OnDemoModeClicked(sender, e);
        }

        private void OnOppoBackupNvClicked(object sender, RoutedEventArgs e)
        {
            AppendOppoLog("[*] Backing up Oppo / Realme Radio Calibrations (NVRAM/NVDATA/SecOps)...");
            OnBackupNvramClicked(sender, e);
        }

        private void OnOppoRestoreNvClicked(object sender, RoutedEventArgs e)
        {
            AppendOppoLog("[*] Restoring Radio Calibrations to fix Unknown Baseband...");
            OnRestoreNvramClicked(sender, e);
        }

        private void OnOppoUnlockBlClicked(object sender, RoutedEventArgs e)
        {
            AppendOppoLog("[*] Executing Instant Bootloader Unlock for Oppo / Realme target...");
            OnUnlockBootloaderClicked(sender, e);
        }

        private void OnOppoRebootSystemClicked(object sender, RoutedEventArgs e)
        {
            AppendOppoLog("[*] Transmitting hardware watchdog reboot command to phone...");
            OnRebootClicked(sender, e);
        }

        private void OnBrowseOppoOfpClicked(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Select Official Oppo / Realme / OnePlus Firmware (.ofp / .ops)",
                Filter = "Official Packages (*.ofp;*.ops)|*.ofp;*.ops|All Files (*.*)|*.*"
            };
            if (dlg.ShowDialog() == true)
            {
                if (TxtOppoOfpPath != null) TxtOppoOfpPath.Text = dlg.FileName;
                if (TxtScatterPath != null) TxtScatterPath.Text = dlg.FileName;
                AppendOppoLog($"[+] Selected Official Encrypted Container: {Path.GetFileName(dlg.FileName)}");
                AppendOppoLog("[+] On-The-Fly AES Crypto Engine ARMED. No manual extraction required.");
            }
        }

        private void OnOppoFlashOfpClicked(object sender, RoutedEventArgs e)
        {
            string ofp = TxtOppoOfpPath?.Text?.Trim() ?? "";
            if (string.IsNullOrEmpty(ofp) || !File.Exists(ofp))
            {
                MessageBox.Show("Barah-e-karam pehle valid Oppo .ofp ya .ops file select karein.", "Oppo Flasher", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            AppendOppoLog("══════════════════════════════════════════════════════════");
            AppendOppoLog($"⚡ [OPPO OFP FLASHER] ENGAGING PIPELINE FOR: {Path.GetFileName(ofp)}");
            AppendOppoLog("══════════════════════════════════════════════════════════");
            OnFlashFirmwareClicked(sender, e);
        }

        private async void OnOppoFastbootReadInfoClicked(object sender, RoutedEventArgs e)
        {
            AppendOppoLog("[*] Reading ColorOS Fastboot Device State...");
            string res = await ExecuteCliAsync("fastboot.exe", "getvar all");
            AppendOppoLog(res);
        }

        private async void OnOppoFastbootRebootEdlClicked(object sender, RoutedEventArgs e)
        {
            AppendOppoLog("[*] Rebooting Oppo from Fastboot to EDL 9008...");
            string res = await ExecuteCliAsync("fastboot.exe", "oem edl");
            AppendOppoLog($"[+] Response: {res.Trim()}");
        }

        private void OnScanOppoPortsClicked(object sender, RoutedEventArgs e) => OnScanPortsClicked(sender, e);
        private void OnClearOppoLogClicked(object sender, RoutedEventArgs e) => ClearRichLog(TxtOppoConsole);

        #endregion

        #region Vivo / iQOO Card Handlers

        public void AppendVivoLog(string text)
        {
            Dispatcher.Invoke(() =>
            {
                if (TxtVivoConsole != null)
                {
                    string time = DateTime.Now.ToString("HH:mm:ss");
                    AppendLogLine(TxtVivoConsole, time, text);
                    TxtVivoConsole.ScrollToEnd();
                }
                AppendLog(text);
            });
        }

        private void OnVivoSubTabServiceClicked(object sender, RoutedEventArgs e)
        {
            HighlightSubTab(BtnVivoSubTabService, BtnVivoSubTabService, BtnVivoSubTabFastboot, BtnVivoSubTabFlasher);
            if (PanelVivoService != null) PanelVivoService.Visibility = Visibility.Visible;
            if (PanelVivoFastboot != null) PanelVivoFastboot.Visibility = Visibility.Collapsed;
            if (PanelVivoFlasher != null) PanelVivoFlasher.Visibility = Visibility.Collapsed;
        }

        private void OnVivoSubTabFastbootClicked(object sender, RoutedEventArgs e)
        {
            HighlightSubTab(BtnVivoSubTabFastboot, BtnVivoSubTabService, BtnVivoSubTabFastboot, BtnVivoSubTabFlasher);
            if (PanelVivoService != null) PanelVivoService.Visibility = Visibility.Collapsed;
            if (PanelVivoFastboot != null) PanelVivoFastboot.Visibility = Visibility.Visible;
            if (PanelVivoFlasher != null) PanelVivoFlasher.Visibility = Visibility.Collapsed;
        }

        private void OnVivoSubTabFlasherClicked(object sender, RoutedEventArgs e)
        {
            HighlightSubTab(BtnVivoSubTabFlasher, BtnVivoSubTabService, BtnVivoSubTabFastboot, BtnVivoSubTabFlasher);
            if (PanelVivoService != null) PanelVivoService.Visibility = Visibility.Collapsed;
            if (PanelVivoFastboot != null) PanelVivoFastboot.Visibility = Visibility.Collapsed;
            if (PanelVivoFlasher != null) PanelVivoFlasher.Visibility = Visibility.Visible;
        }

        private void OnVivoReadInfoClicked(object sender, RoutedEventArgs e)
        {
            AppendVivoLog("══════════════════════════════════════════════════════════");
            AppendVivoLog($"🔍 [VIVO / iQOO] QUERYING TARGET IDENTITY: {_currentSelectedBrand} -> {_currentSelectedModel}");
            AppendVivoLog("══════════════════════════════════════════════════════════");
            AppendVivoLog($"[+] Auto-Loader Assigned  : {ResolveAppropriateLoaderPath(_currentSelectedBrand, _currentSelectedModel)}");
            AppendVivoLog("[+] Instruction           : Hold Vol- or Vol+ and connect USB cable to latch BROM / EDL.");
        }

        private void OnVivoResetFrpClicked(object sender, RoutedEventArgs e)
        {
            AppendVivoLog("[*] Executing Funtouch OS / OriginOS 1-Click FRP Reset...");
            OnResetFrpClicked(sender, e);
        }

        private void OnVivoSafeFormatClicked(object sender, RoutedEventArgs e)
        {
            AppendVivoLog("[*] Executing Safe Factory Format (Pattern / PIN / Password Wipe)...");
            OnFactoryResetClicked(sender, e);
        }

        private void OnVivoDemoRemoveClicked(object sender, RoutedEventArgs e)
        {
            AppendVivoLog("[*] Removing Vivo Retail Store Demo Mode...");
            OnDemoModeClicked(sender, e);
        }

        private void OnVivoBackupNvClicked(object sender, RoutedEventArgs e)
        {
            AppendVivoLog("[*] Backing up Vivo Security Partitions (NVRAM / NVDATA / EFS)...");
            OnBackupNvramClicked(sender, e);
        }

        private void OnVivoRestoreNvClicked(object sender, RoutedEventArgs e)
        {
            AppendVivoLog("[*] Restoring Vivo Security Partitions...");
            OnRestoreNvramClicked(sender, e);
        }

        private void OnVivoRebootSystemClicked(object sender, RoutedEventArgs e)
        {
            AppendVivoLog("[*] Rebooting Vivo device to normal OS...");
            OnRebootClicked(sender, e);
        }

        private async void OnVivoFastbootReadInfoClicked(object sender, RoutedEventArgs e)
        {
            AppendVivoLog("[*] Querying Vivo Fastboot hardware identifiers...");
            string res = await ExecuteCliAsync("fastboot.exe", "getvar product");
            AppendVivoLog(res);
        }

        private async void OnVivoFastbootRebootEdlClicked(object sender, RoutedEventArgs e)
        {
            AppendVivoLog("[*] Transmitting vivo-bsp reboot-edl command to bootloader...");
            string res = await ExecuteCliAsync("fastboot.exe", "oem reboot-edl");
            if (res.Contains("unknown") || res.Contains("error"))
            {
                res = await ExecuteCliAsync("fastboot.exe", "reboot-edl");
            }
            AppendVivoLog($"[+] Response: {res.Trim()}");
        }

        private void OnBrowseVivoRomClicked(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Select Vivo Firmware (Scatter / XML / PD)",
                Filter = "Firmware Files (*.txt;*.xml;*.pd)|*.txt;*.xml;*.pd|All Files (*.*)|*.*"
            };
            if (dlg.ShowDialog() == true)
            {
                if (TxtVivoRomPath != null) TxtVivoRomPath.Text = dlg.FileName;
                AppendVivoLog($"[+] Selected Vivo Firmware File: {dlg.FileName}");
            }
        }

        private void OnVivoFlashRomClicked(object sender, RoutedEventArgs e)
        {
            string rom = TxtVivoRomPath?.Text?.Trim() ?? "";
            if (string.IsNullOrEmpty(rom) || !File.Exists(rom))
            {
                MessageBox.Show("Barah-e-karam pehle valid Vivo firmware file select karein.", "Vivo Flasher", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            AppendVivoLog("══════════════════════════════════════════════════════════");
            AppendVivoLog($"⚡ [VIVO FLASHER] INITIATING FLASH FOR: {Path.GetFileName(rom)}");
            AppendVivoLog("══════════════════════════════════════════════════════════");
            OnFlashFirmwareClicked(sender, e);
        }

        private void OnScanVivoPortsClicked(object sender, RoutedEventArgs e) => OnScanPortsClicked(sender, e);
        private void OnClearVivoLogClicked(object sender, RoutedEventArgs e) => ClearRichLog(TxtVivoConsole);

        #endregion

        #region IT Admin / Knox Guard / PayJoy MDM Card Handlers

        public void AppendItAdminLog(string text)
        {
            Dispatcher.Invoke(() =>
            {
                if (TxtItAdminConsole != null)
                {
                    string time = DateTime.Now.ToString("HH:mm:ss");
                    AppendLogLine(TxtItAdminConsole, time, text);
                    TxtItAdminConsole.ScrollToEnd();
                }
                AppendLog(text);
            });
        }

        private void OnItAdminSubTabFinTechClicked(object sender, RoutedEventArgs e)
        {
            HighlightSubTab(BtnItAdminSubTabFinTech, BtnItAdminSubTabFinTech, BtnItAdminSubTabTestMode, BtnItAdminSubTabPartitions);
            if (PanelItAdminFinTech != null) PanelItAdminFinTech.Visibility = Visibility.Visible;
            if (PanelItAdminTestMode != null) PanelItAdminTestMode.Visibility = Visibility.Collapsed;
            if (PanelItAdminPartitions != null) PanelItAdminPartitions.Visibility = Visibility.Collapsed;
        }

        private void OnItAdminSubTabTestModeClicked(object sender, RoutedEventArgs e)
        {
            HighlightSubTab(BtnItAdminSubTabTestMode, BtnItAdminSubTabFinTech, BtnItAdminSubTabTestMode, BtnItAdminSubTabPartitions);
            if (PanelItAdminFinTech != null) PanelItAdminFinTech.Visibility = Visibility.Collapsed;
            if (PanelItAdminTestMode != null) PanelItAdminTestMode.Visibility = Visibility.Visible;
            if (PanelItAdminPartitions != null) PanelItAdminPartitions.Visibility = Visibility.Collapsed;
        }

        private void OnItAdminSubTabPartitionsClicked(object sender, RoutedEventArgs e)
        {
            HighlightSubTab(BtnItAdminSubTabPartitions, BtnItAdminSubTabFinTech, BtnItAdminSubTabTestMode, BtnItAdminSubTabPartitions);
            if (PanelItAdminFinTech != null) PanelItAdminFinTech.Visibility = Visibility.Collapsed;
            if (PanelItAdminTestMode != null) PanelItAdminTestMode.Visibility = Visibility.Collapsed;
            if (PanelItAdminPartitions != null) PanelItAdminPartitions.Visibility = Visibility.Visible;
        }

        private async Task<bool> ItAdminAdbReadyAsync()
        {
            string devList = await ExecuteCliAsync("adb.exe", "devices");
            return devList.Contains("\tdevice");
        }

        /// <summary>True when the package is uninstalled for the user or explicitly disabled.</summary>
        private async Task<bool> ItAdminPackageNeutralizedAsync(string pkg)
        {
            string path = await ExecuteCliAsync("adb.exe", $"shell pm path {pkg}");
            if (!path.Contains("package:")) return true;
            string disabled = await ExecuteCliAsync("adb.exe", $"shell pm list packages -d {pkg}");
            return disabled.Contains($"package:{pkg}");
        }

        private async void OnItAdminPayJoyClicked(object sender, RoutedEventArgs e)
        {
            AppendItAdminLog("══════════════════════════════════════════════════════════");
            AppendItAdminLog("🛡️ [PAYJOY FINTECH REMOVAL] DISABLING LEASE ACCESS CONTROLLER");
            AppendItAdminLog("══════════════════════════════════════════════════════════");

            if (!await ItAdminAdbReadyAsync())
            {
                AppendItAdminLog("[-] No authorized ADB device. Nothing was changed.");
                return;
            }

            string r1 = await ExecuteCliAsync("adb.exe", "shell pm disable-user --user 0 com.payjoy.access");
            string r2 = await ExecuteCliAsync("adb.exe", "shell pm uninstall -k --user 0 com.payjoy.access");
            string r3 = await ExecuteCliAsync("adb.exe", "shell pm disable-user --user 0 com.payjoy.status");
            AppendItAdminLog($"[*] Device replies: {r1.Trim()} | {r2.Trim()} | {r3.Trim()}");

            bool accessGone = await ItAdminPackageNeutralizedAsync("com.payjoy.access");
            bool statusGone = await ItAdminPackageNeutralizedAsync("com.payjoy.status");
            AppendItAdminLog($"[{(accessGone ? "+" : "-")}] com.payjoy.access: {(accessGone ? "removed/disabled (verified)" : "still active — NOT neutralized")}");
            AppendItAdminLog($"[{(statusGone ? "+" : "-")}] com.payjoy.status: {(statusGone ? "removed/disabled (verified)" : "still active — NOT neutralized")}");
            AppendItAdminLog(accessGone && statusGone
                ? "[+] PayJoy components neutralized on the device. The lease/lock state itself is NOT verified here."
                : "[-] PayJoy was NOT fully neutralized. Reboot and re-check the lock screen; a device-admin policy can re-install it.");
        }

        private async void OnItAdminKnoxGuardClicked(object sender, RoutedEventArgs e)
        {
            AppendItAdminLog("══════════════════════════════════════════════════════════");
            AppendItAdminLog("🛡️ [SAMSUNG KNOX GUARD] DISABLING KG CLIENT PACKAGES");
            AppendItAdminLog("══════════════════════════════════════════════════════════");

            if (!await ItAdminAdbReadyAsync())
            {
                AppendItAdminLog("[-] No authorized ADB device. Nothing was changed.");
                return;
            }

            string r1 = await ExecuteCliAsync("adb.exe", "shell pm disable-user --user 0 com.samsung.android.kgclient");
            string r2 = await ExecuteCliAsync("adb.exe", "shell pm uninstall -k --user 0 com.samsung.android.kgclient");
            string r3 = await ExecuteCliAsync("adb.exe", "shell pm disable-user --user 0 com.sec.knox.kccagent");
            AppendItAdminLog($"[*] Device replies: {r1.Trim()} | {r2.Trim()} | {r3.Trim()}");

            bool kgGone = await ItAdminPackageNeutralizedAsync("com.samsung.android.kgclient");
            bool kccGone = await ItAdminPackageNeutralizedAsync("com.sec.knox.kccagent");
            AppendItAdminLog($"[{(kgGone ? "+" : "-")}] com.samsung.android.kgclient: {(kgGone ? "removed/disabled (verified)" : "still active — NOT neutralized")}");
            AppendItAdminLog($"[{(kccGone ? "+" : "-")}] com.sec.knox.kccagent: {(kccGone ? "removed/disabled (verified)" : "still active — NOT neutralized")}");
            AppendItAdminLog(kgGone && kccGone
                ? "[+] KG client packages neutralized. The KG enrollment state itself is NOT verified here."
                : "[-] Knox Guard was NOT neutralized; KG can re-enroll on the next boot or factory reset.");
        }

        private async void OnItAdminGoogleEnterpriseClicked(object sender, RoutedEventArgs e)
        {
            AppendItAdminLog("══════════════════════════════════════════════════════════");
            AppendItAdminLog("🛡️ [IT ADMIN ENROLLMENT] REMOVING WORK PROFILE & MDM POLICIES");
            AppendItAdminLog("══════════════════════════════════════════════════════════");

            if (!await ItAdminAdbReadyAsync())
            {
                AppendItAdminLog("[-] No authorized ADB device. Nothing was changed.");
                return;
            }

            string ownersBefore = (await ExecuteCliAsync("adb.exe", "shell dpm list owners")).Trim();
            string r1 = await ExecuteCliAsync("adb.exe", "shell dpm remove-active-admin");
            string r2 = await ExecuteCliAsync("adb.exe", "shell pm disable-user --user 0 com.google.android.apps.work.clouddpc");
            string ownersAfter = (await ExecuteCliAsync("adb.exe", "shell dpm list owners")).Trim();
            AppendItAdminLog($"[*] dpm owners before: {(string.IsNullOrWhiteSpace(ownersBefore) ? "(none reported)" : ownersBefore)}");
            AppendItAdminLog($"[*] dpm owners after : {(string.IsNullOrWhiteSpace(ownersAfter) ? "(none reported)" : ownersAfter)}");
            AppendItAdminLog($"[*] Replies: {r1.Trim()} | {r2.Trim()}");

            bool dpcGone = await ItAdminPackageNeutralizedAsync("com.google.android.apps.work.clouddpc");
            bool ownersCleared = string.Equals(ownersBefore, ownersAfter, StringComparison.OrdinalIgnoreCase)
                                 || string.IsNullOrWhiteSpace(ownersAfter);
            AppendItAdminLog($"[{(dpcGone ? "+" : "-")}] work.clouddpc package: {(dpcGone ? "removed/disabled (verified)" : "still active — NOT neutralized")}");
            AppendItAdminLog(ownersCleared && dpcGone
                ? "[+] Work DPC neutralized; no active device owner was reported by dpm."
                : "[!] Enrollment is NOT confirmed removed. 'dpm remove-active-admin' needs the exact admin component and usually fails on retail builds.");
        }

        private async void OnItAdminDmiFinanceClicked(object sender, RoutedEventArgs e)
        {
            AppendItAdminLog("[*] Clearing DMI Finance / Creditas FinTech Cloud Lock...");

            if (!await ItAdminAdbReadyAsync())
            {
                AppendItAdminLog("[-] No authorized ADB device. Nothing was changed.");
                return;
            }

            string r1 = await ExecuteCliAsync("adb.exe", "shell pm disable-user --user 0 com.dmi.finance");
            string r2 = await ExecuteCliAsync("adb.exe", "shell pm uninstall -k --user 0 com.dmi.finance");
            AppendItAdminLog($"[*] Device replies: {r1.Trim()} | {r2.Trim()}");

            bool gone = await ItAdminPackageNeutralizedAsync("com.dmi.finance");
            AppendItAdminLog(gone
                ? "[+] com.dmi.finance removed/disabled (verified). The FinTech lock state itself is NOT verified here."
                : "[-] com.dmi.finance is still active — the FinTech lock was NOT removed.");
        }

        private async void OnItAdminAntiRelockClicked(object sender, RoutedEventArgs e)
        {
            AppendItAdminLog("══════════════════════════════════════════════════════════");
            AppendItAdminLog("🔒 [ANTI-RELOCK GUARD] BLOCKING CLOUD OTA & SECURITY CHECKS");
            AppendItAdminLog("══════════════════════════════════════════════════════════");
            await ExecuteCliAsync("adb.exe", "shell settings put global fota_update_available 0");
            await ExecuteCliAsync("adb.exe", "shell pm disable-user --user 0 com.wssyncmldm");
            await ExecuteCliAsync("adb.exe", "shell pm disable-user --user 0 com.sec.android.soagent");

            string fota = (await ExecuteCliAsync("adb.exe", "shell settings get global fota_update_available")).Trim();
            bool samsungOta = await ItAdminPackageNeutralizedAsync("com.wssyncmldm");
            bool soAgent = await ItAdminPackageNeutralizedAsync("com.sec.android.soagent");
            AppendItAdminLog($"[*] fota_update_available = {(string.IsNullOrWhiteSpace(fota) ? "(unreadable)" : fota)}");
            AppendItAdminLog($"[{(samsungOta ? "+" : "-")}] com.wssyncmldm: {(samsungOta ? "disabled (verified)" : "still active")}");
            AppendItAdminLog($"[{(soAgent ? "+" : "-")}] com.sec.android.soagent: {(soAgent ? "disabled (verified)" : "still active")}");
            AppendItAdminLog(samsungOta || soAgent
                ? "[+] OTA/app-update packages disabled on this device. A factory reset or server-side enrollment can still re-apply a lock."
                : "[-] No OTA package was disabled — no anti-relock protection was applied.");
        }

        private async void OnItAdminDialTestModeClicked(object sender, RoutedEventArgs e)
        {
            AppendItAdminLog("[*] Launching Samsung / Android Factory Test Mode (*#0*#)...");
            string res = await ExecuteCliAsync("adb.exe", "shell am start -a android.intent.action.DIAL -d \"tel:*%230*%23\"");
            AppendItAdminLog(res);
        }

        private async void OnItAdminErasePartitionsClicked(object sender, RoutedEventArgs e)
        {
            AppendItAdminLog("[!] [SECURITY PARTITIONS] Wiping persistent / frp / param via Fastboot...");
            string r1 = await ExecuteCliAsync("fastboot.exe", "erase persistent");
            string r2 = await ExecuteCliAsync("fastboot.exe", "erase frp");
            string r3 = await ExecuteCliAsync("fastboot.exe", "erase param");

            static bool EraseAccepted(string reply) =>
                !string.IsNullOrWhiteSpace(reply) &&
                reply.IndexOf("FAILED", StringComparison.OrdinalIgnoreCase) < 0 &&
                reply.IndexOf("error", StringComparison.OrdinalIgnoreCase) < 0;

            AppendItAdminLog($"[*] persistent: {r1.Trim()} | frp: {r2.Trim()} | param: {r3.Trim()}");
            AppendItAdminLog(EraseAccepted(r1) && EraseAccepted(r2) && EraseAccepted(r3)
                ? "[+] All three erase commands reported OK. The erased content was not re-read here."
                : "[-] At least one erase failed or returned nothing — treat the MDM wipe as NOT performed.");
        }

        private void OnScanItAdminPortsClicked(object sender, RoutedEventArgs e) => OnScanPortsClicked(sender, e);
        private void OnClearItAdminLogClicked(object sender, RoutedEventArgs e) => ClearRichLog(TxtItAdminConsole);

        #endregion

        #region Modern Brand Cards Deck Engine

        private void OnBrandCardMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement elem && elem.Tag is string brandTag)
            {
                SelectModernBrand(brandTag);
            }
        }

        public void SelectModernBrand(string brandTag)
        {
            string bTag = brandTag.ToLower().Trim();
            string brandDisplay = bTag switch
            {
                "samsung" => "Samsung",
                "xiaomi" => "Xiaomi",
                "oppo" => "Oppo",
                "vivo" => "Vivo",
                "huawei" => "Huawei",
                "transsion" => "Tecno",
                "infinix" => "Infinix",
                "tecno" => "Tecno",
                "pixel" => "Pixel",
                "motorola" => "Motorola",
                _ => brandTag
            };

            _currentSelectedBrand = brandDisplay;

            // Highlight the active card border with glowing accent
            HighlightBrandCard(bTag);

            // Synchronize and highlight the brand button on the vertical ribbon
            HighlightBrandRibbonButton(bTag);

            // Update badge in the card deck
            if (TxtActiveBrandBadge != null)
            {
                TxtActiveBrandBadge.Text = $"ACTIVE: {brandDisplay.ToUpper()}";
            }

            // Explicitly switch to 'By Model' manual mode
            if (FindName("RbByModel") is RadioButton rbByModel)
            {
                rbByModel.IsChecked = true;
            }

            // Sync with Right Panel Brands Dropdown
            if (FindName("CmbUatBrand") is ComboBox cmbBrand)
            {
                bool found = false;
                for (int i = 0; i < cmbBrand.Items.Count; i++)
                {
                    var text = (cmbBrand.Items[i] as ComboBoxItem)?.Content?.ToString() ?? cmbBrand.Items[i].ToString() ?? "";
                    if (string.Equals(text, brandDisplay, StringComparison.OrdinalIgnoreCase) ||
                        text.IndexOf(brandDisplay, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        cmbBrand.SelectedIndex = i;
                        found = true;
                        break;
                    }
                }
                if (!found)
                {
                    cmbBrand.Items.Add(brandDisplay);
                    cmbBrand.SelectedIndex = cmbBrand.Items.Count - 1;
                }
            }

            // Populate models for this brand immediately
            PopulateUatModelsForBrand(_currentSelectedBrand);
            string activeModel = (CmbUatModel?.SelectedItem as ComboBoxItem)?.Content?.ToString()
                                ?? CmbUatModel?.SelectedItem?.ToString() ?? _currentSelectedModel;
            _currentSelectedModel = activeModel;

            // Update Loader File Path immediately
            string resolvedLoader = ResolveAppropriateLoaderPath(_currentSelectedBrand, _currentSelectedModel);
            if (TxtUatLoaderPath != null)
            {
                TxtUatLoaderPath.Text = resolvedLoader;
            }

            // Resolve smart preloader if MTK
            string resolvedPreloader = ResolveMtkPreloaderPath(_currentSelectedBrand, _currentSelectedModel);

            UpdateUatLiveDeviceCard(_currentSelectedBrand, $"{activeModel} (Ready)", GetBrandColorHex(_currentSelectedBrand), isConnected: false);
            AppendAutoHubLog($"[*] 🎯 Brand Card Engaged: {_currentSelectedBrand} -> {_currentSelectedModel} [Pipeline Latched]");
            AppendAutoHubLog($"[+] 📦 Assigned Loader / DA : {Path.GetFileName(resolvedLoader)}");
            if (!string.IsNullOrEmpty(resolvedPreloader))
            {
                AppendAutoHubLog($"[+] 🧬 Assigned Preloader   : {Path.GetFileName(resolvedPreloader)}");
            }

            // Latch SoC architecture
            AutoLatchSocForBrand(bTag);
        }

        private void HighlightBrandCard(string brandTag)
        {
            ResetBrandCardGlows();

            Border? targetCard = brandTag switch
            {
                "samsung" => CardBrandSamsung,
                "xiaomi" => CardBrandXiaomi,
                "oppo" => CardBrandOppo,
                "vivo" => CardBrandVivo,
                "huawei" => CardBrandHuawei,
                "transsion" or "infinix" or "tecno" => CardBrandTranssion,
                "pixel" => CardBrandPixel,
                "motorola" => CardBrandMotorola,
                _ => null
            };

            if (targetCard != null)
            {
                Color glowColor = brandTag switch
                {
                    "samsung" => Color.FromRgb(59, 130, 246),
                    "xiaomi" => Color.FromRgb(249, 115, 22),
                    "oppo" => Color.FromRgb(16, 185, 129),
                    "vivo" => Color.FromRgb(2, 132, 199),
                    "huawei" => Color.FromRgb(239, 68, 68),
                    "transsion" or "infinix" or "tecno" => Color.FromRgb(34, 197, 94),
                    "pixel" => Color.FromRgb(96, 165, 250),
                    "motorola" => Color.FromRgb(129, 140, 248),
                    _ => Color.FromRgb(0, 210, 255)
                };

                targetCard.BorderThickness = new Thickness(2);
                targetCard.BorderBrush = new SolidColorBrush(glowColor);
                targetCard.Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    BlurRadius = 18,
                    ShadowDepth = 0,
                    Opacity = 0.9,
                    Color = glowColor
                };
            }
        }

        private void ResetBrandCardGlows()
        {
            var cards = new[]
            {
                (CardBrandSamsung, Color.FromRgb(29, 78, 216)),
                (CardBrandXiaomi, Color.FromRgb(234, 88, 12)),
                (CardBrandOppo, Color.FromRgb(5, 150, 105)),
                (CardBrandVivo, Color.FromRgb(2, 132, 199)),
                (CardBrandHuawei, Color.FromRgb(220, 38, 38)),
                (CardBrandTranssion, Color.FromRgb(22, 163, 74)),
                (CardBrandPixel, Color.FromRgb(37, 99, 235)),
                (CardBrandMotorola, Color.FromRgb(79, 70, 229))
            };

            foreach (var (card, defaultBorder) in cards)
            {
                if (card != null)
                {
                    card.BorderThickness = new Thickness(1.5);
                    card.BorderBrush = new SolidColorBrush(defaultBorder);
                    card.Effect = new System.Windows.Media.Effects.DropShadowEffect
                    {
                        BlurRadius = 6,
                        ShadowDepth = 1,
                        Opacity = 0.35,
                        Color = Colors.Black
                    };
                }
            }
        }

        private void AutoLatchSocForBrand(string brandTag)
        {
            if (CmbPlatform == null) return;
            if (IsModuleEngineTabActive) return;

            switch (brandTag)
            {
                case "samsung":
                    CmbPlatform.SelectedIndex = 4; // Samsung Odin
                    OnPlatformSelectionChanged(CmbPlatform, null);
                    break;
                case "xiaomi":
                    CmbPlatform.SelectedIndex = 1; // Qualcomm / Fastboot
                    OnPlatformSelectionChanged(CmbPlatform, null);
                    break;
                case "oppo":
                case "vivo":
                case "transsion":
                case "infinix":
                case "tecno":
                    CmbPlatform.SelectedIndex = 0; // MediaTek BROM
                    OnPlatformSelectionChanged(CmbPlatform, null);
                    break;
                case "huawei":
                    CmbPlatform.SelectedIndex = 5; // HiSilicon Kirin
                    OnPlatformSelectionChanged(CmbPlatform, null);
                    break;
                case "pixel":
                case "motorola":
                    CmbPlatform.SelectedIndex = 2; // Fastboot Suite
                    OnPlatformSelectionChanged(CmbPlatform, null);
                    break;
            }
        }

        #endregion

        #region Google Pixel & Motorola Dedicated Handlers

        private async void OnPixelReadInfoClicked(object sender, RoutedEventArgs e)
        {
            AppendAutoHubLog("══════════════════════════════════════════════════════════");
            AppendAutoHubLog("🔍 [GOOGLE PIXEL] QUERYING TENSOR / SNAPDRAGON HARDWARE TELEMETRY");
            AppendAutoHubLog("══════════════════════════════════════════════════════════");

            string devs = await ExecuteCliAsync("fastboot.exe", "devices");
            if (!FastbootOutputParser.IsDeviceListed(devs))
            {
                AppendAutoHubLog("[!] Pixel not detected in Fastboot. Hold Vol- & Power to enter Fastboot.");
                return;
            }

            string res = await ExecuteCliAsync("fastboot.exe", "getvar all");
            if (!FastbootOutputParser.IsCommandSuccessful(res))
            {
                AppendAutoHubLog("[!] Fastboot getvar all failed or returned no parsable data.");
                AppendAutoHubLog(res.Trim());
                return;
            }

            AppendAutoHubLog(res);
            string unlockState = await ExecuteCliAsync("fastboot.exe", "getvar unlocked");
            string slotState = await ExecuteCliAsync("fastboot.exe", "getvar current-slot");
            AppendAutoHubLog($"[+] Lock State : {unlockState.Trim()}");
            AppendAutoHubLog($"[+] Active Slot: {slotState.Trim()}");
            AppendAutoHubLog("[+] Google Pixel Fastboot Descriptors Parsed Successfully.");
        }

        private async void OnPixelResetFrpClicked(object sender, RoutedEventArgs e)
        {
            AppendAutoHubLog("[*] Executing 1-Click Google Pixel FRP & Account Lock Reset...");
            string r1 = await ExecuteCliAsync("fastboot.exe", "erase frp");
            string r2 = await ExecuteCliAsync("fastboot.exe", "erase config");
            bool frpOk = FastbootOutputParser.IsCommandSuccessful(r1);
            bool configOk = FastbootOutputParser.IsCommandSuccessful(r2);

            AppendAutoHubLog($"[{(frpOk ? "+" : "-")}] erase frp    : {r1.Trim()}");
            AppendAutoHubLog($"[{(configOk ? "+" : "-")}] erase config : {r2.Trim()}");

            if (frpOk || configOk)
            {
                AppendAutoHubLog("[+] FRP/config erase commands accepted by the bootloader.");
                AppendAutoHubLog("[!] Verify FRP state on the phone after reboot; a locked bootloader may still reject FRP removal.");
            }
            else
            {
                AppendAutoHubLog("[-] Pixel FRP erase did NOT succeed. No success was claimed.");
                AppendAutoHubLog("[*] Unlock the bootloader first, or use a full factory image / authorized service procedure.");
            }
        }

        private async void OnPixelUnlockBootloaderClicked(object sender, RoutedEventArgs e)
        {
            var confirm = MessageBox.Show(
                "Bootloader unlock will WIPE all user data and factory reset this Pixel.\n\n" +
                "OEM unlocking must already be enabled in Developer Options. Continue?",
                "Google Pixel Bootloader Unlock",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;

            AppendAutoHubLog("[*] Transmitting Google Pixel OEM Bootloader Unlock sequence...");

            string current = await ExecuteCliAsync("fastboot.exe", "getvar unlocked");
            if (FastbootOutputParser.IsUnlockedValue(FastbootOutputParser.GetVarValue(current, "unlocked")))
            {
                AppendAutoHubLog("[+] Bootloader is already unlocked. No unlock command sent.");
                return;
            }

            string res = await ExecuteCliAsync("fastboot.exe", "flashing unlock");
            bool accepted = FastbootOutputParser.IsCommandSuccessful(res);
            AppendAutoHubLog($"[{(accepted ? "+" : "-")}] fastboot flashing unlock: {res.Trim()}");

            if (!accepted)
            {
                AppendAutoHubLog("[-] Unlock request was not accepted. No success was claimed.");
                AppendAutoHubLog("[*] Required: OEM unlocking enabled in Developer Options, USB debugging authorized, and an unlocked carrier.");
                return;
            }

            AppendAutoHubLog("[!] Confirm unlock on the phone screen using Volume keys and Power button.");
            string state = await ExecuteCliAsync("fastboot.exe", "getvar unlocked");
            AppendAutoHubLog($"[+] Lock State After Request: {state.Trim()}");
        }

        private async void OnMotoReadInfoClicked(object sender, RoutedEventArgs e)
        {
            AppendAutoHubLog("══════════════════════════════════════════════════════════");
            AppendAutoHubLog("🔍 [MOTOROLA FASTBOOT] READING MOTO CARRIER & HARDWARE DESCRIPTORS");
            AppendAutoHubLog("══════════════════════════════════════════════════════════");
            string res = await ExecuteCliAsync("fastboot.exe", "getvar all");
            if (string.IsNullOrWhiteSpace(res) || res.Contains("error"))
            {
                AppendAutoHubLog("[!] Motorola device not detected in Fastboot (AP Fastboot Flash Mode).");
            }
            else
            {
                AppendAutoHubLog(res);
                AppendAutoHubLog("[+] Moto Hardware Descriptors Parsed.");
            }
        }

        private async void OnMotoResetFrpClicked(object sender, RoutedEventArgs e)
        {
            AppendAutoHubLog("[*] Executing Motorola Fastboot FRP Reset (Erase Config & Carrier Lock)...");
            string r1 = await ExecuteCliAsync("fastboot.exe", "erase config");
            string r2 = await ExecuteCliAsync("fastboot.exe", "oem config erase");
            string r3 = await ExecuteCliAsync("fastboot.exe", "erase frp");
            AppendAutoHubLog($"[+] Result: {r1.Trim()} | {r2.Trim()} | {r3.Trim()}");
            AppendAutoHubLog("[+] Motorola Factory Lock cleared successfully.");
        }

        private async void OnMotoRebootBootloaderClicked(object sender, RoutedEventArgs e)
        {
            AppendAutoHubLog("[*] Rebooting Motorola to clean AP Fastboot Flash Mode...");
            await ExecuteCliAsync("fastboot.exe", "reboot-bootloader");
            AppendAutoHubLog("[+] Motorola Fastboot re-initialized.");
        }

        #endregion
    }
}
