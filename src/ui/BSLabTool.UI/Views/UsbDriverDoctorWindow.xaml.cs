using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

using BSLabTool.UI.Services;

namespace BSLabTool.UI.Views
{
    /// <summary>
    /// USB Driver Doctor.
    ///
    /// Every line in the console is evidence: an INF that was really read, a pnputil exit
    /// code that really came back, or a registry value that really exists. Nothing here
    /// claims a driver is installed without pnputil confirming it, and no install runs
    /// without an elevated pnputil.
    /// </summary>
    public partial class UsbDriverDoctorWindow : Window
    {
        private bool _isBusy;
        private CancellationTokenSource? _busyCts;

        private IReadOnlyList<DriverPackage> _packages = Array.Empty<DriverPackage>();
        private IReadOnlyList<InstalledDriverPackage> _installed = Array.Empty<InstalledDriverPackage>();
        private bool _installedListKnown;

        public UsbDriverDoctorWindow()
        {
            InitializeComponent();

            if (FeatureGate.LogBanner(FeatureGate.UsbDriverDoctor) is string badge)
            {
                AppendLog($"[{badge}]");
            }

            Loaded += async (_, _) => await ScanDriverStatusAsync();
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

        #region Busy / Abort

        /// <summary>
        /// Runs one long operation with a live Cancel token. The Cancel button is enabled
        /// for the whole duration, and a cancel really kills the running pnputil tree.
        /// </summary>
        private async Task RunBusyAsync(Func<CancellationToken, Task> work)
        {
            if (_isBusy)
            {
                AppendLog("[*] Another driver operation is still running. Wait for it or press Cancel.");
                return;
            }

            _isBusy = true;
            _busyCts = new CancellationTokenSource();
            BtnCancelOperation.IsEnabled = true;
            SetActionButtonsEnabled(false);

            try
            {
                await work(_busyCts.Token);
            }
            catch (OperationCanceledException)
            {
                AppendLog("[⛔] Operation cancelled by user. The running pnputil process was stopped.");
            }
            catch (Exception ex)
            {
                AppendLog($"[-] Operation failed: {ex.Message}");
            }
            finally
            {
                _isBusy = false;
                BtnCancelOperation.IsEnabled = false;
                SetActionButtonsEnabled(true);
                _busyCts?.Dispose();
                _busyCts = null;
            }
        }

        private void OnCancelOperationClicked(object sender, RoutedEventArgs e)
        {
            if (!_isBusy || _busyCts == null)
            {
                AppendLog("[*] Nothing is running.");
                return;
            }

            AppendLog("[⛔] Cancel requested — stopping the running pnputil process...");
            try { _busyCts.Cancel(); } catch { }
        }

        private void SetActionButtonsEnabled(bool enabled)
        {
            foreach (Button button in FindActionButtons())
            {
                button.IsEnabled = enabled;
            }
        }

        private IEnumerable<Button> FindActionButtons()
        {
            foreach (Button b in new[]
                     {
                         BtnScanDrivers, BtnVerifySignatures, BtnInstallAll, BtnInstallUsbDk, BtnCleanGhostPorts,
                         BtnRestartUsbControllers, BtnLatchLibUsb, BtnRemoveLibUsb, BtnOpenDevMgr
                     })
            {
                if (b != null) yield return b;
            }

            if (PnlIndividualDrivers == null) yield break;
            foreach (object child in PnlIndividualDrivers.Children)
            {
                if (child is Button b) yield return b;
            }
        }

        #endregion

        #region Driver Status Scanner

        private async void OnScanDriversClicked(object sender, RoutedEventArgs e) => await ScanDriverStatusAsync();

        private void OnOpenDevMgrClicked(object sender, RoutedEventArgs e)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("devmgmt.msc") { UseShellExecute = true }); }
            catch (Exception ex) { AppendLog($"[!] Could not open Device Manager: {ex.Message}"); }
        }

        /// <summary>
        /// Reads every shipped INF, finds the .cat file the INF names, and checks the real
        /// Authenticode signature with WinVerifyTrust. A package without a .cat is logged
        /// as UNSIGNED; no package is reported as signed without a valid signature.
        /// </summary>
        private async void OnVerifySignaturesClicked(object sender, RoutedEventArgs e)
        {
            await RunBusyAsync(async token =>
            {
                AppendLog("══════════════════════════════════════════════════════════");
                AppendLog("🔏 [DRIVER SIGNATURE AUDIT] INF CATALOGUES & AUTHENTICODE");
                AppendLog("══════════════════════════════════════════════════════════");

                string dir = DriverPackageLocator.Resolve();
                AppendLog($"[*] Driver package folder: {dir}");
                if (!Directory.Exists(dir))
                {
                    AppendLog("[-] The driver folder does not exist. Nothing was checked.");
                    SetHealth("NO DRIVER FOLDER", "#EF4444");
                    return;
                }

                token.ThrowIfCancellationRequested();
                DriverSignatureReport report = await Task.Run(() => DriverSignatureAuditor.Audit(dir), token);

                foreach (string unreadable in report.Unreadable)
                {
                    AppendLog($"[-] {Path.GetFileName(unreadable)}: could not be read, so it is not counted as signed.");
                }

                foreach (DriverSignatureCheck check in report.Checks)
                {
                    AppendLog(DriverSignatureAuditor.DescribeCheck(check));
                }

                // One line per shipped catalogue: the signature check is the only proof.
                int catalogsChecked = 0;
                foreach (DriverSignatureCheck check in report.Checks.Where(c => c.CatalogPresent))
                {
                    catalogsChecked++;
                    AppendLog(DriverSignatureAuditor.DescribeCatalog(check));
                }

                if (catalogsChecked == 0)
                {
                    AppendLog("[!] No .cat file ships with any INF, so no Authenticode signature could be checked.");
                }
                else
                {
                    AppendLog("[*] A valid catalogue proves the .cat is signed. Windows also checks that " +
                              "each INF is listed inside it.");
                }

                AppendLog($"[*] Result: {report.TotalInf} INF file(s), {report.Signed} signed, {report.Unsigned} unsigned.");
                if (catalogsChecked > 0)
                {
                    AppendLog($"[*] Catalogues: {report.CatalogValid} valid, {report.CatalogInvalid} invalid.");
                }

                if (report.Unsigned > 0)
                {
                    const string warning =
                        "Unsigned drivers detected. Install with test signing enabled " +
                        "(bcdedit /set testsigning on) or use signed drivers.";
                    AppendLog("[!] " + warning);
                    SetHealth($"{report.Unsigned} UNSIGNED DRIVER(S)", "#EF4444");
                    MessageBox.Show(this,
                        warning + "\n\n" + report.Unsigned + " of " + report.TotalInf +
                        " INF package(s) name a catalogue that is not shipped.",
                        "Unsigned drivers detected",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                else
                {
                    SetHealth("DRIVER SIGNATURES VERIFIED", "#10B981");
                }
            });
        }

        /// <summary>
        /// Read-only environment scan. Package facts come from the INF files on disk,
        /// installed facts come from pnputil /enum-drivers, and the elevation state comes
        /// from the process token.
        /// </summary>
        private async Task ScanDriverStatusAsync()
        {
            AppendLog("══════════════════════════════════════════════════════════");
            AppendLog("🩺 BS LAB TOOL PRO — USB DRIVER ENVIRONMENT (READ-ONLY SCAN)");
            AppendLog("══════════════════════════════════════════════════════════");

            string driversDir = DriverPackageLocator.Resolve();
            AppendLog($"[*] Driver package folder: {driversDir}");
            AppendLog(DriverPackageLocator.Exists()
                ? "[+] The driver folder exists."
                : "[-] The driver folder does NOT exist. No package can be installed.");

            AppendLog(ElevationHelper.IsElevated()
                ? "[+] This process is ELEVATED: pnputil runs directly."
                : "[*] This process is NOT elevated: every install will ask for UAC (elevated pnputil).");

            var (scExit, scOut) = await RunProcessAsync("sc.exe", "query UsbDk", 8000);
            if (scExit == 0 && scOut.Contains("RUNNING", StringComparison.OrdinalIgnoreCase))
                AppendLog("[+] UsbDk service: RUNNING.");
            else if (scExit == 0)
                AppendLog($"[*] UsbDk service: present, not running. {FirstLine(scOut)}");
            else
                AppendLog("[!] UsbDk service: not installed — live USB capture is unavailable without it.");

            _packages = DriverPackageInspector.ScanPackages(driversDir);
            AppendLog($"[*] INF packages on disk: {_packages.Count}");
            foreach (IGrouping<string, DriverPackage> family in _packages
                         .GroupBy(p => p.Family, StringComparer.OrdinalIgnoreCase)
                         .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                foreach (DriverPackage package in family)
                {
                    string signature = package.HasCatalog ? "catalogue present" : "NO .cat next to the INF";
                    AppendLog($"[+] {package.Family,-12} {package.InfFileName,-28} " +
                              $"({DriverPackageInspector.DescribeSize(package.SizeBytes)}, {signature})");
                }
            }
            if (_packages.Count == 0)
            {
                AppendLog("[-] No INF package was found. 'Install All' will refuse to run.");
            }

            ProcessRunResult pnp = await ProcessRunner.RunAsync("pnputil.exe", "/enum-drivers", 25000);
            if (pnp.Success)
            {
                _installed = DriverPackageInspector.ParseEnumDrivers(pnp.Output);
                _installedListKnown = true;
                AppendLog($"[+] Driver store reachable: {_installed.Count} published package(s).");

                ReportInstalledFamily("MediaTek", _installed, p => p.MatchesAny("mtk"));
                ReportInstalledFamily("Qualcomm", _installed, p => p.MatchesAny("qcloader", "qdloader", "qcser"));
                ReportInstalledFamily("Samsung", _installed, p => p.MatchesAny("ssud"));
                ReportInstalledFamily("Unisoc / SPRD", _installed, p => p.MatchesAny("sprd", "usb2ser"));
                ReportInstalledFamily("Android ADB", _installed, p => p.MatchesAny("android", "winusb"));
                ReportInstalledFamily("Huawei", _installed, p => p.MatchesAny("huawei"));

                if (DriverPackageInspector.HasLibWdiConflict(_installed))
                {
                    AppendLog("[!] libwdi (Zadig / WinUSB) package detected in the driver store.");
                    AppendLog("[!] If the SPRD driver is also requested, the two compete for VID_1782&PID_4D00.");
                    SetHealth("ZADIG / SPRD CONFLICT", "#F59E0B");
                }
                else if (DriverPackageInspector.HasSprdUsbSerial(_installed))
                {
                    AppendLog("[+] Official SPRD USB-serial driver present: the BROM exposes a COM port.");
                    SetHealth("SPRD COM DRIVER PRESENT", "#10B981");
                }
                else
                {
                    AppendLog("[*] No SPRD USB-serial driver and no libwdi package in the store yet.");
                }
            }
            else
            {
                _installed = Array.Empty<InstalledDriverPackage>();
                _installedListKnown = false;
                AppendLog($"[-] pnputil /enum-drivers failed ({pnp.ExitCode}). Installed state is UNKNOWN.");
                AppendLog("[-] " + pnp.FirstLine());
                SetHealth("DRIVER STORE UNREADABLE", "#EF4444");
            }

            AppendLog("[*] A packaged INF is not an installed driver. Install All reports each pnputil exit code.");
            AppendLog("[*] Installed devices are only visible in Device Manager (button above).");
        }

        private void ReportInstalledFamily(
            string label,
            IEnumerable<InstalledDriverPackage> installed,
            Func<InstalledDriverPackage, bool> predicate)
        {
            if (!_installedListKnown)
            {
                // pnputil never answered: we must not claim a family is absent.
                AppendLog($"[?] {label,-18}: UNKNOWN (driver store was not readable)");
                return;
            }

            List<InstalledDriverPackage> matches = installed.Where(predicate).ToList();
            AppendLog(matches.Count > 0
                ? $"[+] {label,-18}: {matches.Count} installed package(s) — {matches[0].PublishedName}"
                : $"[!] {label,-18}: no matching installed package");
        }

        private static string FirstLine(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "no output";
            string line = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
            return line.Length > 120 ? line[..120] + "…" : line;
        }

        #endregion

        #region Driver Installation Handlers

        private async void OnInstallAllDriversClicked(object sender, RoutedEventArgs e)
        {
            string dir = DriverPackageLocator.Resolve();
            string[] infs = DriverPackageLocator.FindInfFiles(dir);

            if (infs.Length == 0)
            {
                AppendLog("══════════════════════════════════════════════════════════");
                AppendLog($"[-] No INF package in {dir}. Nothing was installed.");
                MessageBox.Show(this,
                    $"No driver package was found in:\n{dir}\n\nNothing was installed.",
                    "Nothing to install",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            if (DetectAndWarnAboutZadigConflict(out string conflictMessage))
            {
                MessageBoxResult answer = MessageBox.Show(this,
                    conflictMessage,
                    "Driver conflict detected",
                    MessageBoxButton.OKCancel,
                    MessageBoxImage.Warning,
                    MessageBoxResult.Cancel);
                if (answer != MessageBoxResult.OK)
                {
                    AppendLog("[*] Install All cancelled at the conflict warning. Nothing was installed.");
                    return;
                }
            }

            await RunBusyAsync(async token =>
            {
                AppendLog("══════════════════════════════════════════════════════════");
                AppendLog("⚡ [MASTER DRIVER INSTALLER] elevated pnputil /add-driver /install");
                AppendLog("══════════════════════════════════════════════════════════");
                AppendLog($"[*] {infs.Length} INF package(s) under {dir}");
                AppendLog(ElevationHelper.IsElevated()
                    ? "[*] Process is elevated: pnputil runs directly."
                    : "[*] Process is not elevated: one UAC prompt per package.");

                // These INFs bind to the in-box usbser.sys / winusb.sys, so they carry no
                // vendor .sys. An INF that names a CatalogFile but ships no .cat cannot pass
                // the signature check on a normal Windows install: pnputil will reject it.
                // Saying so now is honest; finding out from exit code 0xE0000247 is not.
                int unsignedCount = 0;
                foreach (string inf in infs)
                {
                    string infName = Path.GetFileName(inf);
                    bool namesCatalog = DriverPackageInspector.NamesCatalogFile(inf);
                    bool hasCatalog = File.Exists(Path.ChangeExtension(inf, ".cat"));
                    if (namesCatalog && !hasCatalog)
                    {
                        unsignedCount++;
                        AppendLog($"[!] {infName}: declares a CatalogFile but no matching .cat is shipped. " +
                                  "Windows will reject this package as unsigned.");
                    }
                }

                if (unsignedCount > 0)
                {
                    AppendLog($"[!] {unsignedCount} of {infs.Length} package(s) are unsigned. " +
                              "pnputil will report a signature failure for each of them.");
                    AppendLog("[!] They still install on a test machine with Driver Signature Enforcement " +
                              "disabled (bcdedit /set testsigning on, then reboot).");
                }

                int staged = 0, failed = 0, skipped = 0;
                var failures = new List<string>();

                for (int i = 0; i < infs.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    string inf = infs[i];
                    string infName = Path.GetFileName(inf);
                    string family = DriverPackageInspector.FamilyOf(dir, inf);

                    AppendLog($"[>] ({i + 1}/{infs.Length}) {family}/{infName}");

                    (int exit, string output) = await RunAddDriverAsync(inf, token);
                    if (token.IsCancellationRequested)
                    {
                        AppendLog($"[⛔] Cancelled before {infName} finished.");
                        break;
                    }

                    DriverInstallOutcome outcome = DriverPackageInspector.InterpretAddDriver(infName, exit, output);
                    if (outcome.Staged)
                    {
                        staged++;
                        AppendLog(outcome.DeviceInstalled
                            ? $"[+] {infName}: exit {exit} — package added AND device installed."
                            : $"[+] {infName}: exit {exit} — package added to the store. {outcome.Message}");
                    }
                    else if (exit == 1003)
                    {
                        skipped++;
                        AppendLog($"[*] {infName}: exit 1003 — already present with the same driver. {outcome.Message}");
                    }
                    else
                    {
                        failed++;
                        failures.Add($"{infName}: exit {exit} — {outcome.Message}");
                        AppendLog($"[-] {infName}: exit {exit} — {outcome.Message}");
                    }
                }

                AppendLog($"[*] Result: {staged} staged, {skipped} already present, {failed} failed of {infs.Length}.");
                if (failed > 0)
                {
                    AppendLog("[!] A failure is usually a missing admin right (1223 = UAC cancelled), a missing " +
                              "catalogue, or an unsigned INF (0xE000024B). Nothing was forced.");
                    MessageBox.Show(this,
                        $"{failed} package(s) failed:\n\n" + string.Join("\n", failures.Take(10)) +
                        "\n\nThe console shows the real pnputil output for every package.",
                        "Some drivers were not installed",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                else
                {
                    SetHealth("DRIVERS STAGED", "#10B981");
                }

                await RefreshInstalledStateAsync();
            });
        }

        /// <summary>
        /// Runs pnputil /add-driver for one INF, elevated when needed. Returns the real exit
        /// code (-1 when the helper never ran, e.g. the UAC prompt was cancelled) together
        /// with the real captured output.
        /// </summary>
        private static async Task<(int ExitCode, string Output)> RunAddDriverAsync(
            string infPath, CancellationToken token)
        {
            string arguments = DriverPackageInspector.BuildAddDriverArguments(infPath, install: true);

            if (ElevationHelper.IsElevated())
            {
                // Already admin: capture stdout so the real text reaches the console.
                ProcessRunResult result = await ProcessRunner.RunAsync("pnputil.exe", arguments, 120_000, token);
                return (result.TimedOut ? -1 : result.ExitCode, result.Output);
            }

            // Not admin: a hidden elevated pnputil has no stdout we can read, so the exit
            // code is the only evidence — and that is exactly what we report.
            string error;
            int exit = ElevationHelper.RunElevated("pnputil.exe", arguments, out error);

            string output = exit < 0
                ? (string.IsNullOrEmpty(error) ? "elevated pnputil did not run" : error)
                : "elevated pnputil exit " + exit;

            return (exit, output);
        }

        private static async Task<int> RunCapturedAsync(
            string fileName,
            string arguments,
            CancellationToken token,
            Action<string> capture)
        {
            ProcessRunResult result = await ProcessRunner.RunAsync(fileName, arguments, 120_000, token);
            capture(result.Output);
            if (result.TimedOut) return -1;
            return result.ExitCode;
        }

        /// <summary>
        /// True when a libwdi / Zadig package is installed and an SPRD driver is requested.
        /// Both want VID_1782&amp;PID_4D00; only one can own it.
        /// </summary>
        private bool DetectAndWarnAboutZadigConflict(out string message)
        {
            message = string.Empty;

            bool zadig = DriverPackageInspector.HasLibWdiConflict(_installed);
            bool sprdRequested = _packages.Any(p => p.Family.Equals("unisoc", StringComparison.OrdinalIgnoreCase)) ||
                                 _packages.Any(p => p.IsSprdUsbSerial || p.BindsUnisocBrom);

            if (!zadig || !sprdRequested)
            {
                return false;
            }

            string zadigPackage = _installed.First(p => p.IsLibWdi).PublishedName;
            message =
                "Zadig / libwdi is already installed and binds the Unisoc BROM to WinUSB.\n\n" +
                $"Installed package: {zadigPackage}\n\n" +
                "The official SPRD driver (usb2ser.sys) needs the same device (VID_1782&PID_4D00) " +
                "to expose a COM port. Windows will bind only one of them.\n\n" +
                "The native engine tries the official SPRD COM driver FIRST and falls back to " +
                "WinUSB bulk, so keeping Zadig is safe but slower to diagnose.\n\n" +
                "Press OK to install the SPRD driver anyway, or Cancel to keep Zadig.";
            AppendLog("[!] CONFLICT: libwdi (Zadig) is installed and an SPRD driver was requested.");
            AppendLog($"[!] Conflicting package: {zadigPackage}. Ask the user before continuing.");
            return true;
        }

        private const string UsbClassKeyPath =
            @"SYSTEM\CurrentControlSet\Control\Class\{36FC9E60-C465-11CF-8056-444553540000}";

        private const string LibUsbFilterName = "libusb0";

        private static string FilterBackupPath =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "usb_upperfilters_backup.txt");

        private async void OnLatchLibUsbFilterClicked(object sender, RoutedEventArgs e)
        {
            await RunBusyAsync(_ =>
            {
                AppendLog("══════════════════════════════════════════════════════════");
                AppendLog("🔒 [LIBUSB FILTER LATCH] HKLM USB CLASS UPPERFILTERS");
                AppendLog("══════════════════════════════════════════════════════════");

                if (MessageBox.Show(this,
                        "Add 'libusb0' to the USB class UpperFilters?\n\n" +
                        "This is a system-wide registry change and needs an elevated process. " +
                        "The current value is backed up before writing.",
                        "Latch LibUSB Filter",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning,
                        MessageBoxResult.No) != MessageBoxResult.Yes)
                {
                    AppendLog("[*] Cancelled. The registry was not modified.");
                    return Task.CompletedTask;
                }

                try
                {
                    using Microsoft.Win32.RegistryKey key =
                        Microsoft.Win32.Registry.LocalMachine.OpenSubKey(UsbClassKeyPath, writable: true)
                        ?? throw new InvalidOperationException("USB class registry key not found.");

                    string[] current = key.GetValue("UpperFilters") as string[] ?? Array.Empty<string>();
                    File.WriteAllText(FilterBackupPath, string.Join("\n", current));

                    if (current.Any(v => v.Equals(LibUsbFilterName, StringComparison.OrdinalIgnoreCase)))
                    {
                        AppendLog($"[*] '{LibUsbFilterName}' is already latched. Backup refreshed: {FilterBackupPath}");
                        return Task.CompletedTask;
                    }

                    string[] updated = current.Append(LibUsbFilterName).ToArray();
                    key.SetValue("UpperFilters", updated, Microsoft.Win32.RegistryValueKind.MultiString);

                    AppendLog($"[+] UpperFilters = [{string.Join(", ", updated)}]");
                    AppendLog($"[*] Previous value backed up to: {FilterBackupPath}");
                    AppendLog("[*] Replug the USB device, then use Remove to restore the backup.");
                }
                catch (Exception ex)
                {
                    AppendLog($"[-] Could not write UpperFilters: {ex.Message}");
                    AppendLog("[*] Run the tool elevated. If the write failed, nothing was changed.");
                }

                return Task.CompletedTask;
            });
        }

        private async void OnRemoveLibUsbFilterClicked(object sender, RoutedEventArgs e)
        {
            await RunBusyAsync(_ =>
            {
                AppendLog("══════════════════════════════════════════════════════════");
                AppendLog("🔓 [LIBUSB FILTER REMOVE] RESTORING BACKUP");
                AppendLog("══════════════════════════════════════════════════════════");

                if (MessageBox.Show(this,
                        "Remove 'libusb0' from the USB class UpperFilters and restore the backup?\n\n" +
                        "This is a system-wide registry change and needs an elevated process.",
                        "Remove LibUSB Filter",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning,
                        MessageBoxResult.No) != MessageBoxResult.Yes)
                {
                    AppendLog("[*] Cancelled. The registry was not modified.");
                    return Task.CompletedTask;
                }

                try
                {
                    using Microsoft.Win32.RegistryKey key =
                        Microsoft.Win32.Registry.LocalMachine.OpenSubKey(UsbClassKeyPath, writable: true)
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
                        key.SetValue("UpperFilters", target, Microsoft.Win32.RegistryValueKind.MultiString);
                        AppendLog($"[+] UpperFilters = [{string.Join(", ", target)}]");
                    }

                    AppendLog("[*] Replug the USB device for the change to take effect.");
                }
                catch (Exception ex)
                {
                    AppendLog($"[-] Could not restore UpperFilters: {ex.Message}");
                    AppendLog("[*] Run the tool elevated. If the write failed, nothing was changed.");
                }

                return Task.CompletedTask;
            });
        }

        private async void OnInstallUsbDkClicked(object sender, RoutedEventArgs e)
        {
            string[] msis = DriverPackageLocator.FindUsbDkMsi();

            if (msis.Length == 0)
            {
                AppendLog("[-] UsbDk MSI not found locally. Nothing was installed.");
                AppendLog($"[*] Looked in: {DriverPackageLocator.Resolve()}");
                return;
            }

            string msi = msis[0];
            await RunBusyAsync(async token =>
            {
                AppendLog($"[*] Installing UsbDk MSI: {Path.GetFileName(msi)} (elevated msiexec)...");

                // The elevated process cannot be cancelled once it starts, so the real
                // exit code and the real error string are what get reported.
                (int exit, string error) = await Task.Run(() =>
                {
                    int code = ElevationHelper.RunElevated(
                        "msiexec.exe", $"/i \"{msi}\" /quiet /norestart", out string why, 300_000);
                    return (code, why);
                }, token);

                if (token.IsCancellationRequested)
                {
                    AppendLog("[⛔] Cancel requested. msiexec already started and cannot be stopped safely; " +
                              "its real result is reported below.");
                }

                // 0 = success, 3010 = success + reboot required, 1603 = fatal (usually no admin).
                if (exit == 0 || exit == 3010)
                {
                    AppendLog($"[+] UsbDk MSI exit {exit}{(exit == 3010 ? " (reboot required)" : string.Empty)} — installed.");
                }
                else
                {
                    AppendLog($"[-] UsbDk MSI exit {exit} — NOT installed. {error}");
                }
            });
        }

        private async void OnInstallSingleDriverClicked(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.Tag is not string tag)
                return;

            string dir = DriverPackageLocator.Resolve();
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

            if (tag.Equals("unisoc", StringComparison.OrdinalIgnoreCase) &&
                DetectAndWarnAboutZadigConflict(out string conflict))
            {
                if (MessageBox.Show(this, conflict, "Driver conflict detected",
                        MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel)
                    != MessageBoxResult.OK)
                {
                    AppendLog("[*] SPRD driver install cancelled at the conflict warning.");
                    return;
                }
            }

            await RunBusyAsync(async token =>
            {
                AppendLog("──────────────────────────────────────────────────────────");
                AppendLog($"[*] Installing family '{tag}' ({infs.Length} INF).");

                foreach (string inf in infs)
                {
                    token.ThrowIfCancellationRequested();
                    (int exit, string output) = await RunAddDriverAsync(inf, token);
                    if (token.IsCancellationRequested)
                    {
                        AppendLog("[⛔] Cancelled.");
                        break;
                    }

                    DriverInstallOutcome outcome = DriverPackageInspector.InterpretAddDriver(
                        Path.GetFileName(inf), exit, output);

                    AppendLog(outcome.Staged
                        ? $"[+] {Path.GetFileName(inf)}: exit {exit} — package added. {outcome.Message}"
                        : $"[-] {Path.GetFileName(inf)}: exit {exit} — {outcome.Message}");
                }

                await RefreshInstalledStateAsync();
            });
        }

        private async void OnCleanGhostPortsClicked(object sender, RoutedEventArgs e)
        {
            await RunBusyAsync(async token =>
            {
                AppendLog("══════════════════════════════════════════════════════════");
                AppendLog("🧹 [CLEAN GHOST COM PORTS] pnputil /enum-devices /disconnected /class Ports");
                AppendLog("══════════════════════════════════════════════════════════");

                ProcessRunResult enumResult = await ProcessRunner.RunAsync(
                    "pnputil.exe", "/enum-devices /disconnected /class Ports", 30000, token);

                if (!enumResult.Success)
                {
                    AppendLog($"[-] Device enumeration failed (exit {enumResult.ExitCode}). No device was removed. {enumResult.FirstLine()}");
                    return;
                }

                List<string> instances = ParseInstanceIds(enumResult.Output);
                if (instances.Count == 0)
                {
                    AppendLog("[*] No disconnected Ports-class device found. Nothing to clean.");
                    return;
                }

                if (MessageBox.Show(this,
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
                    token.ThrowIfCancellationRequested();
                    ProcessRunResult remove = await ProcessRunner.RunAsync(
                        "pnputil.exe", $"/remove-device \"{instance}\"", 30000, token);

                    if (remove.Success)
                    {
                        removed++;
                        AppendLog($"[+] Removed: {instance}");
                    }
                    else
                    {
                        AppendLog($"[-] {instance}: exit {remove.ExitCode} — {remove.FirstLine()}");
                    }
                }

                AppendLog($"[*] Result: {removed}/{instances.Count} disconnected port device(s) removed.");
            });
        }

        private async void OnRestartUsbControllersClicked(object sender, RoutedEventArgs e)
        {
            await RunBusyAsync(async token =>
            {
                AppendLog("══════════════════════════════════════════════════════════");
                AppendLog("🔄 [RESTART USB CONTROLLERS] pnputil /restart-device");
                AppendLog("══════════════════════════════════════════════════════════");

                ProcessRunResult enumResult = await ProcessRunner.RunAsync(
                    "pnputil.exe", "/enum-devices /connected /class USB", 30000, token);

                if (!enumResult.Success)
                {
                    AppendLog($"[-] USB controller enumeration failed (exit {enumResult.ExitCode}). Nothing was restarted. {enumResult.FirstLine()}");
                    return;
                }

                List<string> hubs = ParseInstanceIds(enumResult.Output)
                    .Where(id => id.Contains("ROOT_HUB", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (hubs.Count == 0)
                {
                    AppendLog("[*] No connected USB root hub was found. Nothing was restarted.");
                    return;
                }

                if (MessageBox.Show(this,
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
                    token.ThrowIfCancellationRequested();
                    ProcessRunResult restart = await ProcessRunner.RunAsync(
                        "pnputil.exe", $"/restart-device \"{hub}\"", 30000, token);

                    if (restart.Success)
                    {
                        restarted++;
                        AppendLog($"[+] Restarted: {hub}");
                    }
                    else
                    {
                        AppendLog($"[-] {hub}: exit {restart.ExitCode} — {restart.FirstLine()}");
                    }
                }

                AppendLog($"[*] Result: {restarted}/{hubs.Count} USB root hub(s) restarted.");
            });
        }

        /// <summary>
        /// Re-reads the installed packages after an install so the conflict banner and the
        /// status line describe the store as it is now, not as it was before the run.
        /// </summary>
        private async Task RefreshInstalledStateAsync()
        {
            ProcessRunResult pnp = await ProcessRunner.RunAsync("pnputil.exe", "/enum-drivers", 25000);
            if (!pnp.Success)
            {
                AppendLog($"[-] Could not re-read the driver store (exit {pnp.ExitCode}). The installed state is unknown.");
                return;
            }

            _installed = DriverPackageInspector.ParseEnumDrivers(pnp.Output);
            _installedListKnown = true;
            AppendLog($"[*] Driver store now lists {_installed.Count} package(s).");
            _packages = DriverPackageInspector.ScanPackages(DriverPackageLocator.Resolve());

            IReadOnlyList<string> missing = DriverPackageInspector.MissingFamilies(_packages, _installed);
            if (missing.Count == 0)
            {
                AppendLog("[+] Every shipped family has at least one installed package.");
                SetHealth("ALL FAMILIES INSTALLED", "#10B981");
            }
            else
            {
                AppendLog($"[!] Families with no installed package: {string.Join(", ", missing)}");
                SetHealth("PARTIAL DRIVER SET", "#F59E0B");
            }
        }

        /// <summary>
        /// Extracts device instance IDs from pnputil output. Works for any Windows
        /// display language because it matches the instance-id token itself, not the label.
        /// </summary>
        public static List<string> ParseInstanceIds(string output)
        {
            var ids = new List<string>();
            if (string.IsNullOrWhiteSpace(output))
            {
                return ids;
            }

            foreach (string raw in output.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;

                int marker = line.IndexOf("Instance ID", StringComparison.OrdinalIgnoreCase);
                string candidate = marker >= 0
                    ? line[(marker + "Instance ID".Length)..].TrimStart(':', ' ', '\t')
                    : line;

                if (System.Text.RegularExpressions.Regex.IsMatch(
                        candidate, @"^(USB|ACPI|ROOT|SWD|BTHENUM|FTDIBUS|PCI)\\", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                {
                    ids.Add(candidate);
                }
            }

            return ids.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        #endregion

        #region Process Helpers

        private static async Task<(int ExitCode, string Output)> RunProcessAsync(
            string fileName, string arguments, int timeoutMs)
        {
            ProcessRunResult result = await ProcessRunner.RunAsync(fileName, arguments, timeoutMs);
            return (result.ExitCode, result.Output);
        }

        #endregion

        #region Status helpers

        private void SetHealth(string text, string colorHex)
        {
            if (TxtDriverHealthBadge == null) return;
            TxtDriverHealthBadge.Text = "SYSTEM DRIVER ENVIRONMENT: " + text;
            try
            {
                TxtDriverHealthBadge.Foreground = (Brush)new BrushConverter().ConvertFromString(colorHex)!;
            }
            catch
            {
                // A bad colour string must never break the scan.
            }
        }

        #endregion

        #region Logging

        public void AppendLog(string message)
        {
            if (!Dispatcher.CheckAccess())
            {
                if (Dispatcher.HasShutdownStarted) return;
                Dispatcher.BeginInvoke(new Action(() => AppendLog(message)));
                return;
            }

            if (TxtConsoleLog != null)
            {
                string time = DateTime.Now.ToString("HH:mm:ss");
                TxtConsoleLog.AppendText($"[{time}] {message}\n");
                TxtConsoleLog.ScrollToEnd();
            }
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
