using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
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
            string cand3 = AppPaths.Resolve(@"C:\BSLab_Tool\dist_release_v2.5\drivers");
            string cand4 = AppPaths.Resolve(@"C:\BSLab_Tool\resources\drivers");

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

        private void OnLatchLibUsbFilterClicked(object sender, RoutedEventArgs e)
        {
            AppendLog("══════════════════════════════════════════════════════════");
            AppendLog("🔒 [LIBUSB FILTER LATCH] NOT IMPLEMENTED");
            AppendLog("══════════════════════════════════════════════════════════");
            AppendLog("[-] No registry value was written and no filter was bound.");
            AppendLog("[*] Planned (roadmap 6.6): HKLM USB class UpperFilters write with");
            AppendLog("    backup, rollback and pnputil verification. Needs an elevated process.");
        }

        private void OnRemoveLibUsbFilterClicked(object sender, RoutedEventArgs e)
        {
            AppendLog("🔓 [LIBUSB FILTER REMOVE] NOT IMPLEMENTED — nothing was changed.");
            AppendLog("[*] Rollback depends on the backup that the latch step has not created yet.");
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

        private void OnCleanGhostPortsClicked(object sender, RoutedEventArgs e)
        {
            AppendLog("══════════════════════════════════════════════════════════");
            AppendLog("🧹 [CLEAN GHOST COM PORTS] NOT IMPLEMENTED");
            AppendLog("══════════════════════════════════════════════════════════");
            AppendLog("[-] No device was removed and no registry key was touched.");
            AppendLog("[*] Planned (roadmap 6.6): SetupAPI/devcon enumeration of non-present");
            AppendLog("    port devices, then a per-device remove with its own exit code.");
        }

        private void OnRestartUsbControllersClicked(object sender, RoutedEventArgs e)
        {
            AppendLog("🔄 [RESTART USB CONTROLLERS] NOT IMPLEMENTED — no device was restarted.");
            AppendLog("[*] Planned (roadmap 6.6): pnputil /restart-device per host controller with exit codes.");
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
