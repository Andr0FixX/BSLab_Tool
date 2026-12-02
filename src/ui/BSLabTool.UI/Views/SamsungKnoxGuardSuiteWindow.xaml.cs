using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using BSLabTool.UI.Services;

namespace BSLabTool.UI.Views
{
    public partial class SamsungKnoxGuardSuiteWindow : Window
    {
        private static readonly bool DemoOnly = !FeatureGate.IsWriteAllowed(FeatureGate.SamsungKnoxGuard);

        private static readonly string[] PayJoyPackages =
        {
            "com.payjoy.access",
            "com.payjoy.status",
            "com.trustonic.tpa"
        };

        private static readonly string[] OtaPackages =
        {
            "com.wssyncmldm",
            "com.sec.android.soagent"
        };

        public SamsungKnoxGuardSuiteWindow()
        {
            InitializeComponent();
            AppendLog("⚡ BS LAB TOOL™ PRO — SAMSUNG KNOX GUARD & PAYJOY SUITE");
            AppendLog("[*] Path A only (ADB): device properties, DPC package state and read-back verified removals.");
            AppendLog("[*] Path B (EDL/BROM KG eradication) is disabled: it needs legal sign-off (roadmap 6.3).");
            if (FeatureGate.LogBanner(FeatureGate.SamsungKnoxGuard) is string badge) AppendLog($"[{badge}]");
        }

        private void ShowDemoNotice()
        {
            AppendLog("[DEMO ONLY] No hardware command was sent and no device state was changed.");
            MessageBox.Show(
                "This Knox Guard / PayJoy module is DEMO ONLY in this build.\n\nNo device was detected and no bypass or wipe was performed.",
                "Demo Module",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                DragMove();
            }
        }

        private void OnCloseClicked(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void AppendLog(string message)
        {
            TxtKgLog.AppendText($"{message}\n");
            TxtKgLog.ScrollToEnd();
        }

        private void SetProgress(double value, string? status = null)
        {
            ProgressKg.Value = Math.Clamp(value, 0, 100);
            if (!string.IsNullOrWhiteSpace(status) && TxtProgressStatus != null)
                TxtProgressStatus.Text = status;
        }

        // ────────────────────────────────────────────────────────────────
        // ADB transport
        // ────────────────────────────────────────────────────────────────

        private static string ResolveAdbExecutable()
        {
            string local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "resources", "platform-tools", "adb.exe");
            if (File.Exists(local)) return local;

            const string workspaceAdb = @"C:\BSLab_Tool\resources\platform-tools\adb.exe";
            if (File.Exists(workspaceAdb)) return workspaceAdb;

            string legacy = AppPaths.Resolve(workspaceAdb);
            if (File.Exists(legacy)) return legacy;

            return "adb.exe";
        }

        private static async Task<(int ExitCode, string Output)> RunAdbAsync(string arguments, int timeoutMs)
        {
            try
            {
                var psi = new ProcessStartInfo(ResolveAdbExecutable(), arguments)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var proc = Process.Start(psi);
                if (proc == null) return (-1, "Failed to start adb.");

                var stdout = proc.StandardOutput.ReadToEndAsync();
                var stderr = proc.StandardError.ReadToEndAsync();

                using var cts = new CancellationTokenSource(timeoutMs);
                try
                {
                    await proc.WaitForExitAsync(cts.Token);
                }
                catch (OperationCanceledException)
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    return (-1, $"adb {arguments} timed out.");
                }

                string output = string.Join("\n", new[] { await stdout, await stderr }
                    .Where(s => !string.IsNullOrWhiteSpace(s))).Trim();
                return (proc.ExitCode, output);
            }
            catch (Exception ex)
            {
                return (-1, ex.Message);
            }
        }

        private async Task<bool> EnsureAdbOnlineAsync()
        {
            var (exit, devices) = await RunAdbAsync("devices", 15000);
            if (exit == 0 && devices.Contains("\tdevice", StringComparison.Ordinal))
                return true;

            AppendLog("[-] No ADB device online. Enable USB debugging and accept the RSA prompt on the phone.");
            AppendLog($"[*] adb devices: {(string.IsNullOrWhiteSpace(devices) ? "no output" : devices.Replace("\n", " | "))}");
            return false;
        }

        private async Task<string> GetPropAsync(string prop)
        {
            var (_, value) = await RunAdbAsync($"shell getprop {prop}", 10000);
            return value.Trim();
        }

        // ────────────────────────────────────────────────────────────────
        // Path A — real device state (Path B is refused)
        // ────────────────────────────────────────────────────────────────

        private async void OnReadKgInfoClicked(object sender, RoutedEventArgs e)
        {
            if (DemoOnly) { ShowDemoNotice(); return; }

            SetProgress(15, "QUERYING DEVICE VIA ADB...");
            AppendLog("\n[*] Reading device properties over ADB (no values are invented)...");

            if (!await EnsureAdbOnlineAsync())
            {
                SetProgress(0, "NO ADB DEVICE");
                TxtKgStatus.Text = "KG STATUS: UNKNOWN (NO DEVICE)";
                return;
            }

            SetProgress(35);
            string model = await GetPropAsync("ro.product.model");
            string pda = await GetPropAsync("ro.build.PDA");
            string csc = await GetPropAsync("ro.csc.sales_code");
            string kg = await GetPropAsync("ro.boot.kg");
            if (string.IsNullOrWhiteSpace(kg)) kg = await GetPropAsync("ro.boot.kg.state");

            SetProgress(65);
            var (_, packageList) = await RunAdbAsync("shell pm list packages", 30000);

            AppendLog($"[+] Model         : {(string.IsNullOrWhiteSpace(model) ? "(not reported)" : model)}");
            AppendLog($"[+] PDA / Build   : {(string.IsNullOrWhiteSpace(pda) ? "(not reported)" : pda)}");
            AppendLog($"[+] CSC           : {(string.IsNullOrWhiteSpace(csc) ? "(not reported)" : csc)}");

            if (string.IsNullOrWhiteSpace(kg))
            {
                AppendLog("[!] KG state property is not exposed on this build.");
                AppendLog("[*] Reading KG from the modem needs the AT/KG engine (not implemented).");
                TxtKgStatus.Text = "KG STATUS: UNAVAILABLE (NO AT ENGINE)";
            }
            else
            {
                AppendLog($"[.] KG property   : {kg}");
                TxtKgStatus.Text = $"KG STATUS: {kg.ToUpperInvariant()} (FROM DEVICE)";
            }

            string foundDpc = string.Empty;
            foreach (string pkg in PayJoyPackages)
            {
                if (packageList.Contains($"package:{pkg}", StringComparison.OrdinalIgnoreCase))
                    foundDpc += (foundDpc.Length == 0 ? string.Empty : ", ") + pkg;
            }

            if (foundDpc.Length == 0)
            {
                TxtMdmProvider.Text = "NONE DETECTED (NO KNOWN DPC PACKAGES)";
                AppendLog("[+] No PayJoy / Trustonic DPC package is installed on the device.");
            }
            else
            {
                TxtMdmProvider.Text = foundDpc.ToUpperInvariant();
                AppendLog($"[!] Known DPC package(s) present: {foundDpc}");
            }

            TxtMdmProvider.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F59E0B"));
            SetProgress(100, "QUERY COMPLETE (VALUES READ FROM THE DEVICE)");
        }

        private void OnMtpKgBypassClicked(object sender, RoutedEventArgs e)
        {
            if (DemoOnly) { ShowDemoNotice(); return; }

            SetProgress(0, "NOT AVAILABLE");
            AppendLog("\n[!] 1-Click MTP *#0*# KG bypass: NOT IMPLEMENTED.");
            AppendLog("[-] No command was sent and no device state was changed.");
            AppendLog("[*] This needs the Samsung factory-test-mode injection engine (roadmap 6.3, Path B).");
            MessageBox.Show(
                "This bypass is not implemented in this build.\n\nNo command was sent to the device.",
                "Not Available",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        private async void OnPayJoyKillerClicked(object sender, RoutedEventArgs e)
        {
            if (DemoOnly) { ShowDemoNotice(); return; }

            if (!QcCriticalPartitionGuard.Guard(
                    "Remove PayJoy / MDM/DPC packages (ADB)",
                    "REMOVE",
                    AppendLog))
            {
                SetProgress(0, "CANCELLED");
                return;
            }

            AppendLog("\n[*] Removing known PayJoy / DPC packages over ADB (owner-authorised repair only)...");

            if (!await EnsureAdbOnlineAsync())
            {
                SetProgress(0, "NO ADB DEVICE");
                return;
            }

            int removed = 0;
            int failed = 0;

            foreach (string pkg in PayJoyPackages)
            {
                var (exit, output) = await RunAdbAsync($"shell pm uninstall --user 0 {pkg}", 30000);
                bool reportedSuccess = output.Contains("Success", StringComparison.OrdinalIgnoreCase);

                // Read back the package list: only an absent package counts as removed.
                var (_, after) = await RunAdbAsync("shell pm list packages", 30000);
                bool stillPresent = after.Contains($"package:{pkg}", StringComparison.OrdinalIgnoreCase);

                if (reportedSuccess && !stillPresent)
                {
                    removed++;
                    AppendLog($"[+] {pkg}: removed (confirmed by package list read-back).");
                }
                else if (!stillPresent && !reportedSuccess)
                {
                    AppendLog($"[*] {pkg}: not installed on this device.");
                }
                else
                {
                    failed++;
                    AppendLog($"[-] {pkg}: still present after uninstall (exit {exit}). {(string.IsNullOrWhiteSpace(output) ? "" : output.Trim())}");
                }
            }

            SetProgress(removed > 0 ? 100 : 50,
                removed > 0 ? "DPC PACKAGES REMOVED (READ-BACK VERIFIED)" : "NO PACKAGE REMOVED");

            TxtMdmProvider.Text = removed > 0
                ? $"{removed} DPC PACKAGE(S) REMOVED — RE-CHECK DEVICE"
                : "UNCHANGED";

            AppendLog($"[*] Result: {removed} removed, {failed} failed.");
            AppendLog("[*] A device-owner DPC can re-install after a factory reset until the MDM enrolment is released.");
        }

        private async void OnDisableOtaClicked(object sender, RoutedEventArgs e)
        {
            if (DemoOnly) { ShowDemoNotice(); return; }

            AppendLog("\n[*] Disabling Samsung OTA update packages over ADB...");

            if (!await EnsureAdbOnlineAsync())
            {
                SetProgress(0, "NO ADB DEVICE");
                return;
            }

            foreach (string pkg in OtaPackages)
            {
                var (exit, output) = await RunAdbAsync($"shell pm disable-user --user 0 {pkg}", 30000);
                AppendLog(exit == 0 && !output.Contains("Exception", StringComparison.OrdinalIgnoreCase)
                    ? $"[*] {pkg}: {output.Trim()}"
                    : $"[-] {pkg}: exit {exit} {(string.IsNullOrWhiteSpace(output) ? "" : output.Trim())}");
            }

            // Only the device's own disabled-package list is evidence.
            var (_, disabled) = await RunAdbAsync("shell pm list packages -d", 30000);
            int verified = 0;
            foreach (string pkg in OtaPackages)
            {
                if (disabled.Contains($"package:{pkg}", StringComparison.OrdinalIgnoreCase))
                {
                    verified++;
                    AppendLog($"[+] {pkg}: verified disabled on the device.");
                }
                else
                {
                    AppendLog($"[-] {pkg}: not listed as disabled (may not exist on this build).");
                }
            }

            SetProgress(verified > 0 ? 100 : 40,
                verified > 0 ? $"OTA PACKAGES DISABLED ({verified}/{OtaPackages.Length} VERIFIED)" : "NOTHING VERIFIED");
            AppendLog("[*] OTA blocking is a package-level setting; a firmware update (Odin) restores it.");
        }

        private void OnHardwareKgEradicationClicked(object sender, RoutedEventArgs e)
        {
            if (DemoOnly) { ShowDemoNotice(); return; }

            SetProgress(0, "NOT AVAILABLE");
            AppendLog("\n[!] Bare-metal (EDL/BROM) KG eradication: NOT IMPLEMENTED.");
            AppendLog("[-] No partition was written. secops/persistent/RPMB were not touched.");
            AppendLog("[*] Roadmap 6.3 Path B: requires legal/compliance sign-off before it ships.");
            MessageBox.Show(
                "Hardware KG eradication is not implemented and is gated behind legal sign-off.\n\nNo partition was written.",
                "Not Available",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        private void OnClearLogClicked(object sender, RoutedEventArgs e)
        {
            TxtKgLog.Clear();
        }
    }
}
