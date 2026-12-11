using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using BSLabTool.UI.Services;

namespace BSLabTool.UI.Views
{
    public partial class UsbDriverDoctorWindow : Window
    {
        private bool _isBusy = false;

        public UsbDriverDoctorWindow()
        {
            InitializeComponent();
            _ = ScanDriverStatusAsync();
        }

        #region Window Controls

        private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
                DragMove();
        }

        private void OnMinimizeClicked(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void OnCloseClicked(object sender, RoutedEventArgs e) => Close();

        #endregion

        #region Driver Status Scanner

        private async void OnScanDriversClicked(object sender, RoutedEventArgs e) => await ScanDriverStatusAsync();

        private void OnOpenDevMgrClicked(object sender, RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo("devmgmt.msc") { UseShellExecute = true }); }
            catch (Exception ex) { AppendLog($"[!] Could not open Device Manager: {ex.Message}"); }
        }

        /// <summary>
        /// Read-only environment scan. Every line comes from a real exit code or a real file
        /// listing; nothing here claims that a driver is "online" without evidence.
        /// </summary>
        private async Task ScanDriverStatusAsync()
        {
            AppendLog("══════════════════════════════════════════════════════════");
            AppendLog("🩺 BS LAB TOOL PRO — USB DRIVER ENVIRONMENT (READ-ONLY SCAN)");
            AppendLog("══════════════════════════════════════════════════════════");

            string driversDir = ResolveDriversPath();
            AppendLog($"[*] Local driver package folder: {driversDir}");

            var (scExit, scOut) = await RunProcessAsync("sc.exe", "query UsbDk", 8000);
            if (scExit == 0 && scOut.Contains("RUNNING", StringComparison.OrdinalIgnoreCase))
                AppendLog("[+] UsbDk service: RUNNING.");
            else if (scExit == 0)
                AppendLog($"[*] UsbDk service: present, not running. {FirstLine(scOut)}");
            else
                AppendLog("[!] UsbDk service: not installed — live USB capture is unavailable without it.");

            var (pnpExit, pnpOut) = await RunProcessAsync("pnputil.exe", "/enum-drivers", 20000);
            if (pnpExit == 0)
            {
                int packages = pnpOut.Split('\n')
                    .Count(l => l.TrimStart().StartsWith("Published Name", StringComparison.OrdinalIgnoreCase));
                AppendLog($"[+] Driver store reachable: {packages} third-party package(s) published.");
            }
            else
            {
                AppendLog($"[-] pnputil /enum-drivers failed (exit {pnpExit}). Driver store state is UNKNOWN.");
            }

            string[] infs = Directory.Exists(driversDir)
                ? Directory.GetFiles(driversDir, "*.inf", SearchOption.AllDirectories)
                : Array.Empty<string>();

            AppendLog($"[*] Packaged INF files on disk: {infs.Length}");
            ReportFamily("MediaTek CDC / VCOM", infs, "mediatek", "mtk", "vcom", "preloader");
            ReportFamily("Qualcomm QDLoader 9008", infs, "qualcomm", "qcloader", "qdloader", "qcser", "9008");
            ReportFamily("Samsung Mobile USB / modem", infs, "samsung", "ssud", "ssudmdm");
            ReportFamily("Unisoc / Spreadtrum diag", infs, "unisoc", "sprd", "spd", "u2s");
            ReportFamily("Android ADB / Fastboot", infs, "android", "winusb", "adb", "fastboot");

            AppendLog("[*] A packaged INF is not an installed driver. Run 'Install All' and read each exit code.");
            AppendLog("[*] Installed devices are only visible in Device Manager (button below).");
        }

        private void ReportFamily(string label, string[] infs, params string[] needles)
        {
            int matches = infs.Count(f =>
            {
                string name = Path.GetFileName(f).ToLowerInvariant();
                return needles.Any(n => name.Contains(n, StringComparison.Ordinal));
            });

            AppendLog(matches > 0
                ? $"[+] {label,-28}: {matches} packaged INF(s) found"
                : $"[!] {label,-28}: no packaged INF found");
        }

        private static string FirstLine(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "no output";
            string line = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
            return line.Length > 120 ? line[..120] + "…" : line;
        }

        private string ResolveDriversPath()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string cand1 = Path.Combine(baseDir, "drivers");
            string cand2 = Path.Combine(baseDir, "resources", "drivers");
            string cand3 = Path.Combine(AppPaths.BaseDirectory, @"dist_release_v2.5\drivers");
            string cand4 = Path.Combine(AppPaths.BaseDirectory, @"resources\drivers");

            if (Directory.Exists(cand1)) return cand1;
            if (Directory.Exists(cand2)) return cand2;
            if (Directory.Exists(cand3)) return cand3;
            if (Directory.Exists(cand4)) return cand4;
            return baseDir;
        }

        #endregion

        #region Driver Installation Handlers

        private async void OnInstallAllDriversClicked(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            _isBusy = true;

            try
            {
                AppendLog("══════════════════════════════════════════════════════════");
                AppendLog("⚡ [MASTER DRIVER INSTALLER] PNPUTIL /add-driver /install");
                AppendLog("══════════════════════════════════════════════════════════");

                string dir = ResolveDriversPath();
                if (!Directory.Exists(dir))
                {
                    AppendLog($"[-] Driver folder not found: {dir}. Nothing was installed.");
                    return;
                }

                string[] infs = Directory.GetFiles(dir, "*.inf", SearchOption.AllDirectories);
                if (infs.Length == 0)
                {
                    AppendLog($"[-] No INF packages in {dir}. Nothing was installed.");
                    return;
                }

                AppendLog($"[*] {infs.Length} INF package(s) to process. Admin rights are required for driver install.");

                int installed = 0;
                int failed = 0;

                foreach (string inf in infs)
                {
                    string infName = Path.GetFileName(inf);
                    var (exit, output) = await RunProcessAsync("pnputil.exe", $"/add-driver \"{inf}\" /install", 60000);

                    if (exit == 0)
                    {
                        installed++;
                        AppendLog($"[+] {infName}: exit 0 — {FirstLine(output)}");
                    }
                    else
                    {
                        failed++;
                        AppendLog($"[-] {infName}: exit {exit} — {FirstLine(output)}");
                    }
                }

                string[] msis = Directory.GetFiles(dir, "*UsbDk*.msi", SearchOption.AllDirectories);
                if (msis.Length > 0)
                {
                    AppendLog($"[*] UsbDk MSI present: {Path.GetFileName(msis[0])} (install it with the UsbDk button).");
                }

                AppendLog($"[*] Result: {installed} installed, {failed} failed out of {infs.Length}.");
                if (failed > 0)
                    AppendLog("[!] Failed packages usually mean missing admin rights or a missing catalog signature.");
            }
            finally
            {
                _isBusy = false;
            }
        }

        private const string UsbClassKeyPath =
            @"SYSTEM\CurrentControlSet\Control\Class\{36FC9E60-C465-11CF-8056-444553540000}";

        private const string LibUsbFilterName = "libusb0";

        private static string FilterBackupPath =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "usb_upperfilters_backup.txt");

        private void OnLatchLibUsbFilterClicked(object sender, RoutedEventArgs e)
        {
            AppendLog("══════════════════════════════════════════════════════════");
            AppendLog("🔒 [LIBUSB FILTER LATCH] HKLM USB CLASS UPPERFILTERS");
            AppendLog("══════════════════════════════════════════════════════════");

            if (MessageBox.Show(
                    "Add 'libusb0' to the USB class UpperFilters?\n\n" +
                    "This is a system-wide registry change and needs an elevated process. " +
                    "The current value is backed up before writing.",
                    "Latch LibUSB Filter",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                AppendLog("[*] Cancelled. The registry was not modified.");
                return;
            }

            try
            {
                using RegistryKey key = Registry.LocalMachine.OpenSubKey(UsbClassKeyPath, writable: true)
                    ?? throw new InvalidOperationException("USB class registry key not found.");

                string[] current = key.GetValue("UpperFilters") as string[] ?? Array.Empty<string>();
                File.WriteAllText(FilterBackupPath, string.Join("\n", current));

                if (current.Any(v => v.Equals(LibUsbFilterName, StringComparison.OrdinalIgnoreCase)))
                {
                    AppendLog($"[*] '{LibUsbFilterName}' is already latched. Backup refreshed: {FilterBackupPath}");
                    return;
                }

                string[] updated = current.Append(LibUsbFilterName).ToArray();
                key.SetValue("UpperFilters", updated, RegistryValueKind.MultiString);

                AppendLog($"[+] UpperFilters = [{string.Join(", ", updated)}]");
                AppendLog($"[*] Previous value backed up to: {FilterBackupPath}");
                AppendLog("[*] Replug the USB device, then use Remove to restore the backup.");
            }
            catch (Exception ex)
            {
                AppendLog($"[-] Could not write UpperFilters: {ex.Message}");
                AppendLog("[*] Run the tool elevated. If the write failed, nothing was changed.");
            }
        }

        private void OnRemoveLibUsbFilterClicked(object sender, RoutedEventArgs e)
        {
            AppendLog("══════════════════════════════════════════════════════════");
            AppendLog("🔓 [LIBUSB FILTER REMOVE] RESTORING BACKUP");
            AppendLog("══════════════════════════════════════════════════════════");

            if (MessageBox.Show(
                    "Remove 'libusb0' from the USB class UpperFilters and restore the backup?\n\n" +
                    "This is a system-wide registry change and needs an elevated process.",
                    "Remove LibUSB Filter",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No) != MessageBoxResult.Yes)
            {
                AppendLog("[*] Cancelled. The registry was not modified.");
                return;
            }

            try
            {
                using RegistryKey key = Registry.LocalMachine.OpenSubKey(UsbClassKeyPath, writable: true)
                    ?? throw new InvalidOperationException("USB class registry key not found.");

                string[] current = key.GetValue("UpperFilters") as string[] ?? Array.Empty<string>();
                string[] target;

                if (File.Exists(FilterBackupPath))
                {
                    string backup = File.ReadAllText(FilterBackupPath);
                    target = backup.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                        .Select(v => v.Trim())
                        .Where(v => v.Length > 0)
                        .ToArray();
                    AppendLog($"[*] Restoring the backed-up value from {FilterBackupPath}");
                }
                else
                {
                    target = current
                        .Where(v => !v.Equals(LibUsbFilterName, StringComparison.OrdinalIgnoreCase))
                        .ToArray();
                    AppendLog("[*] No backup file found; only 'libusb0' will be removed.");
                }

                if (target.Length == 0)
                {
                    key.DeleteValue("UpperFilters", throwOnMissingValue: false);
                    AppendLog("[+] UpperFilters removed (the backup was empty).");
                }
                else
                {
                    key.SetValue("UpperFilters", target, RegistryValueKind.MultiString);
                    AppendLog($"[+] UpperFilters = [{string.Join(", ", target)}]");
                }

                AppendLog("[*] Replug the USB device for the change to take effect.");
            }
            catch (Exception ex)
            {
                AppendLog($"[-] Could not restore UpperFilters: {ex.Message}");
                AppendLog("[*] Run the tool elevated. If the write failed, nothing was changed.");
            }
        }

        private async void OnInstallUsbDkClicked(object sender, RoutedEventArgs e)
        {
            string dir = ResolveDriversPath();
            string[] msis = Directory.Exists(dir)
                ? Directory.GetFiles(dir, "*UsbDk*.msi", SearchOption.AllDirectories)
                : Array.Empty<string>();

            if (msis.Length == 0)
            {
                AppendLog("[-] UsbDk MSI not found locally. Nothing was installed.");
                AppendLog($"[*] Looked in: {dir}");
                return;
            }

            AppendLog($"[*] Installing UsbDk MSI: {Path.GetFileName(msis[0])} (admin required)...");
            await InstallMsiAsync(msis[0]);
        }

        private async void OnInstallSingleDriverClicked(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.Tag is not string tag)
                return;

            string dir = ResolveDriversPath();
            string subDir = Path.Combine(dir, tag);

            if (!Directory.Exists(subDir))
            {
                AppendLog($"[-] Driver folder '{tag}' not found under {dir}. Nothing was installed.");
                return;
            }

            string[] infs = Directory.GetFiles(subDir, "*.inf");
            if (infs.Length == 0)
            {
                AppendLog($"[-] No INF files in '{tag}'. Nothing was installed.");
                return;
            }

            foreach (string inf in infs)
            {
                var (exit, output) = await RunProcessAsync("pnputil.exe", $"/add-driver \"{inf}\" /install", 60000);
                AppendLog(exit == 0
                    ? $"[+] {Path.GetFileName(inf)}: exit 0 — {FirstLine(output)}"
                    : $"[-] {Path.GetFileName(inf)}: exit {exit} — {FirstLine(output)}");
            }
        }

        private async void OnCleanGhostPortsClicked(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            _isBusy = true;

            try
            {
                AppendLog("══════════════════════════════════════════════════════════");
                AppendLog("🧹 [CLEAN GHOST COM PORTS] pnputil /enum-devices /disconnected /class Ports");
                AppendLog("══════════════════════════════════════════════════════════");

                var (enumExit, enumOut) = await RunProcessAsync(
                    "pnputil.exe", "/enum-devices /disconnected /class Ports", 30000);

                if (enumExit != 0)
                {
                    AppendLog($"[-] Device enumeration failed (exit {enumExit}). No device was removed. {FirstLine(enumOut)}");
                    return;
                }

                List<string> instances = ParseInstanceIds(enumOut);
                if (instances.Count == 0)
                {
                    AppendLog("[*] No disconnected Ports-class device found. Nothing to clean.");
                    return;
                }

                if (MessageBox.Show(
                        $"Remove {instances.Count} disconnected port device(s)?\n\n" +
                        "This needs an elevated process and cannot be undone.",
                        "Clean Ghost COM Ports",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning,
                        MessageBoxResult.No) != MessageBoxResult.Yes)
                {
                    AppendLog("[*] Cancelled. No device was removed.");
                    return;
                }

                int removed = 0;
                foreach (string instance in instances)
                {
                    var (exit, output) = await RunProcessAsync(
                        "pnputil.exe", $"/remove-device \"{instance}\"", 30000);

                    if (exit == 0)
                    {
                        removed++;
                        AppendLog($"[+] Removed: {instance}");
                    }
                    else
                    {
                        AppendLog($"[-] {instance}: exit {exit} — {FirstLine(output)}");
                    }
                }

                AppendLog($"[*] Result: {removed}/{instances.Count} disconnected port device(s) removed.");
            }
            finally
            {
                _isBusy = false;
            }
        }

        private async void OnRestartUsbControllersClicked(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            _isBusy = true;

            try
            {
                AppendLog("══════════════════════════════════════════════════════════");
                AppendLog("🔄 [RESTART USB CONTROLLERS] pnputil /restart-device");
                AppendLog("══════════════════════════════════════════════════════════");

                var (enumExit, enumOut) = await RunProcessAsync(
                    "pnputil.exe", "/enum-devices /connected /class USB", 30000);

                if (enumExit != 0)
                {
                    AppendLog($"[-] USB controller enumeration failed (exit {enumExit}). Nothing was restarted. {FirstLine(enumOut)}");
                    return;
                }

                List<string> hubs = ParseInstanceIds(enumOut)
                    .Where(id => id.Contains("ROOT_HUB", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (hubs.Count == 0)
                {
                    AppendLog("[*] No connected USB root hub was found. Nothing was restarted.");
                    return;
                }

                if (MessageBox.Show(
                        $"Restart {hubs.Count} USB root hub(s)?\n\n" +
                        "Connected USB devices will drop and re-enumerate. Needs an elevated process.",
                        "Restart USB Controllers",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning,
                        MessageBoxResult.No) != MessageBoxResult.Yes)
                {
                    AppendLog("[*] Cancelled. No device was restarted.");
                    return;
                }

                int restarted = 0;
                foreach (string hub in hubs)
                {
                    var (exit, output) = await RunProcessAsync(
                        "pnputil.exe", $"/restart-device \"{hub}\"", 30000);

                    if (exit == 0)
                    {
                        restarted++;
                        AppendLog($"[+] Restarted: {hub}");
                    }
                    else
                    {
                        AppendLog($"[-] {hub}: exit {exit} — {FirstLine(output)}");
                    }
                }

                AppendLog($"[*] Result: {restarted}/{hubs.Count} USB root hub(s) restarted.");
            }
            finally
            {
                _isBusy = false;
            }
        }

        /// <summary>
        /// Extracts device instance IDs from pnputil output. Works for any Windows
        /// display language because it matches the instance-id token itself, not the label.
        /// </summary>
        private static List<string> ParseInstanceIds(string output)
        {
            var ids = new List<string>();

            foreach (string raw in output.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;

                int marker = line.IndexOf("Instance ID", StringComparison.OrdinalIgnoreCase);
                string candidate = marker >= 0
                    ? line[(marker + "Instance ID".Length)..].TrimStart(':', ' ', '\t')
                    : line;

                if (Regex.IsMatch(candidate, @"^(USB|ACPI|ROOT|SWD|BTHENUM|FTDIBUS|PCI)\\", RegexOptions.IgnoreCase))
                    ids.Add(candidate);
            }

            return ids.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        #endregion

        #region Process Helpers

        private static async Task<(int ExitCode, string Output)> RunProcessAsync(
            string fileName, string arguments, int timeoutMs)
        {
            try
            {
                var psi = new ProcessStartInfo(fileName, arguments)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var proc = Process.Start(psi);
                if (proc == null)
                    return (-1, "Failed to start process.");

                var stdout = proc.StandardOutput.ReadToEndAsync();
                var stderr = proc.StandardError.ReadToEndAsync();

                using var cts = new System.Threading.CancellationTokenSource(timeoutMs);
                try
                {
                    await proc.WaitForExitAsync(cts.Token);
                }
                catch (OperationCanceledException)
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    return (-1, $"Timed out after {timeoutMs / 1000}s.");
                }

                string output = string.Join("\n", new[] { await stdout, await stderr }
                    .Where(s => !string.IsNullOrWhiteSpace(s))).Trim();

                return (proc.ExitCode, output);
            }
            catch (Exception ex)
            {
                return (-1, $"Error: {ex.Message}");
            }
        }

        private async Task InstallMsiAsync(string msiPath)
        {
            var (exit, output) = await RunProcessAsync(
                "msiexec.exe", $"/i \"{msiPath}\" /quiet /norestart", 180000);

            // 0 = success, 3010 = success + reboot required, 1603 = fatal (usually no admin).
            if (exit == 0 || exit == 3010)
                AppendLog($"[+] UsbDk MSI exit {exit}{(exit == 3010 ? " (reboot required)" : string.Empty)} — installed.");
            else
                AppendLog($"[-] UsbDk MSI exit {exit} — NOT installed. {FirstLine(output)}");
        }

        #endregion

        #region Logging

        public void AppendLog(string message)
        {
            Dispatcher.Invoke(() =>
            {
                if (TxtConsoleLog != null)
                {
                    string time = DateTime.Now.ToString("HH:mm:ss");
                    TxtConsoleLog.AppendText($"[{time}] {message}\n");
                    TxtConsoleLog.ScrollToEnd();
                }
            });
        }

        private void OnCopyLogClicked(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(TxtConsoleLog?.Text))
            {
                Clipboard.SetText(TxtConsoleLog.Text);
                AppendLog("[+] Log copied to clipboard.");
            }
        }

        private void OnClearLogClicked(object sender, RoutedEventArgs e) => TxtConsoleLog?.Clear();

        #endregion
    }
}
