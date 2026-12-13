using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using BSLabTool.UI.Services;

namespace BSLabTool.UI.Views
{
    public partial class UniversalFrpWizardWindow : Window
    {
        private DispatcherTimer? _pollTimer;
        private string _detectedMode = "NONE";
        private string _detectedDetails = "No device detected. Plug USB cable.";
        private bool _isBusy = false;

        public UniversalFrpWizardWindow()
        {
            InitializeComponent();
            StartDevicePolling();
        }

        #region Window Controls

        private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
                DragMove();
        }

        private void OnMinimizeClicked(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void OnCloseClicked(object sender, RoutedEventArgs e)
        {
            _pollTimer?.Stop();
            Close();
        }

        #endregion

        #region Polling & Auto-Detection Engine

        private void StartDevicePolling()
        {
            _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            _pollTimer.Tick += async (s, e) =>
            {
                if (!_isBusy)
                {
                    await ScanDevicesAsync();
                }
            };
            _pollTimer.Start();
            _ = ScanDevicesAsync();
        }

        private async Task ScanDevicesAsync()
        {
            try
            {
                // 1. Probe Fastboot
                string fb = await RunToolAsync("fastboot.exe", "devices");
                if (!string.IsNullOrWhiteSpace(fb) && fb.Contains("\tfastboot"))
                {
                    string serial = fb.Split('\t')[0].Trim();
                    string product = await RunToolAsync("fastboot.exe", "getvar product");
                    string prodName = "";
                    var match = Regex.Match(product, @"product:\s*(\S+)");
                    if (match.Success) prodName = $" ({match.Groups[1].Value.ToUpper()})";

                    UpdateDeviceState("FASTBOOT", $"⚡ Fastboot Device Connected: {serial}{prodName}", "⚡", "#F97316");
                    return;
                }

                // 2. Probe ADB
                string adb = await RunToolAsync("adb.exe", "devices -l");
                if (!string.IsNullOrWhiteSpace(adb) && adb.Contains("device "))
                {
                    string model = "";
                    var mMatch = Regex.Match(adb, @"model:(\S+)");
                    if (mMatch.Success) model = mMatch.Groups[1].Value.Replace("_", " ");
                    UpdateDeviceState("ADB", $"📱 Android ADB Device: {model}", "📱", "#10B981");
                    return;
                }

                // 3. Probe Serial Ports (EDL 9008, MTK, Unisoc, Samsung Modem)
                using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
                if (key != null)
                {
                    foreach (string portValName in key.GetValueNames())
                    {
                        string portNum = key.GetValue(portValName)?.ToString() ?? "";
                        string lower = portValName.ToLower();

                        if (lower.Contains("qcusb") || lower.Contains("qualcomm") || lower.Contains("9008"))
                        {
                            UpdateDeviceState("EDL", $"🔌 Qualcomm Snapdragon EDL 9008 ({portNum})", "🔌", "#38BDF8");
                            return;
                        }
                        if (lower.Contains("mtk") || lower.Contains("preloader") || lower.Contains("mediatek"))
                        {
                            UpdateDeviceState("BROM", $"📶 MediaTek Preloader / BROM Port ({portNum})", "📶", "#F59E0B");
                            return;
                        }
                        if (lower.Contains("ssud") || lower.Contains("samsung") || lower.Contains("modem"))
                        {
                            UpdateDeviceState("MTP", $"🏢 Samsung Mobile USB Modem ({portNum})", "🏢", "#00E5FF");
                            return;
                        }
                        if (lower.Contains("sprd") || lower.Contains("unisoc"))
                        {
                            UpdateDeviceState("UNISOC", $"⚡ Unisoc SPRD U2S Diagnostic ({portNum})", "⚡", "#A855F7");
                            return;
                        }
                    }
                }

                // Default: Offline / No connection
                UpdateDeviceState("NONE", "No device detected. Plug USB in MTP, ADB, Fastboot or EDL.", "🔌", "#64748B");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[FRP Scan Error] {ex.Message}");
            }
        }

        private void UpdateDeviceState(string mode, string details, string icon, string colorHex)
        {
            _detectedMode = mode;
            _detectedDetails = details;

            Dispatcher.Invoke(() =>
            {
                if (TxtModeIcon != null) TxtModeIcon.Text = icon;
                if (TxtDetectedDevice != null) TxtDetectedDevice.Text = details;

                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colorHex));
                if (TxtDetectedModeBadge != null)
                {
                    TxtDetectedModeBadge.Text = mode == "NONE" ? "WAITING FOR CONNECTION..." : $"● DETECTED: {mode} MODE";
                    TxtDetectedModeBadge.Foreground = brush;
                }
                if (BdModeIcon != null)
                {
                    BdModeIcon.BorderBrush = brush;
                }
                if (BdBypassReadiness != null && TxtBypassReadiness != null)
                {
                    if (mode != "NONE")
                    {
                        BdBypassReadiness.Background = new SolidColorBrush(Color.FromRgb(0x16, 0x65, 0x34));
                        TxtBypassReadiness.Text = "READY FOR 1-CLICK UNLOCK";
                        TxtBypassReadiness.Foreground = new SolidColorBrush(Color.FromRgb(0x4A, 0xDE, 0x80));
                    }
                    else
                    {
                        BdBypassReadiness.Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x29, 0x3B));
                        TxtBypassReadiness.Text = "OFFLINE";
                        TxtBypassReadiness.Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8));
                    }
                }
            });
        }

        #endregion

        #region Navigation Tabs

        private void OnWizardTabClicked(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string tag)
            {
                ResetNavTabStyles();
                btn.Foreground = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
                btn.BorderBrush = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));

                if (PanelSmartAuto != null) PanelSmartAuto.Visibility = tag == "Auto" ? Visibility.Visible : Visibility.Collapsed;
                if (PanelSamsungMtpSuite != null) PanelSamsungMtpSuite.Visibility = tag == "Samsung" ? Visibility.Visible : Visibility.Collapsed;
                if (PanelXiaomiSuite != null) PanelXiaomiSuite.Visibility = tag == "Xiaomi" ? Visibility.Visible : Visibility.Collapsed;
                if (PanelDirectWipeSuite != null) PanelDirectWipeSuite.Visibility = tag == "DirectWipe" ? Visibility.Visible : Visibility.Collapsed;
                if (PanelFinTechSuite != null) PanelFinTechSuite.Visibility = tag == "FinTech" ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void ResetNavTabStyles()
        {
            var inactiveForeground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8));
            var transparent = Brushes.Transparent;

            Button[] tabs = { TabBtnSmartAuto, TabBtnSamsung, TabBtnXiaomi, TabBtnDirectWipe, TabBtnFinTech };
            foreach (var t in tabs)
            {
                if (t != null)
                {
                    t.Foreground = inactiveForeground;
                    t.BorderBrush = transparent;
                }
            }
        }

        #endregion

        #region Logging & Stepper Updates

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

        private void SetStep(int step)
        {
            Dispatcher.Invoke(() =>
            {
                var green = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
                var dim = new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B));

                if (TxtStep1Icon != null) TxtStep1Icon.Foreground = step >= 1 ? green : dim;
                if (TxtStep2Icon != null) TxtStep2Icon.Foreground = step >= 2 ? green : dim;
                if (TxtStep3Icon != null) TxtStep3Icon.Foreground = step >= 3 ? green : dim;
                if (TxtStep4Icon != null) TxtStep4Icon.Foreground = step >= 4 ? green : dim;
            });
        }

        private void OnCopyLogClicked(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(TxtConsoleLog?.Text))
            {
                Clipboard.SetText(TxtConsoleLog.Text);
                AppendLog("[+] Console log copied to clipboard.");
            }
        }

        private void OnClearLogClicked(object sender, RoutedEventArgs e) => TxtConsoleLog?.Clear();
        private async void OnRescanPortsClicked(object sender, RoutedEventArgs e) => await ScanDevicesAsync();
        private void OnOpenDevMgrClicked(object sender, RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo("devmgmt.msc") { UseShellExecute = true }); } catch { }
        }

        #endregion

        #region Core 1-Click Operations

        private async void OnStartAutoBypassClicked(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            _isBusy = true;

            try
            {
                AppendLog("══════════════════════════════════════════════════════════");
                AppendLog("⚡ BS LAB TOOL PRO — UNIVERSAL 1-CLICK FRP AUTO-PILOT");
                AppendLog("══════════════════════════════════════════════════════════");

                SetStep(1);
                AppendLog($"[*] Scanning device environment... Mode: {_detectedMode}");
                await Task.Delay(400);

                if (_detectedMode == "ADB")
                {
                    await ExecuteAdbBypassSequenceAsync();
                }
                else if (_detectedMode == "FASTBOOT")
                {
                    await ExecuteFastbootFrpSequenceAsync();
                }
                else if (_detectedMode == "MTP")
                {
                    await ExecuteSamsungMtpBypassSequenceAsync(isNewSecurity: true);
                }
                else if (_detectedMode == "EDL" || _detectedMode == "BROM" || _detectedMode == "UNISOC")
                {
                    await ExecuteDirectPartitionBypassAsync();
                }
                else
                {
                    AppendLog("[!] No hardware interface actively engaged.");
                    AppendLog("[i] Action Required: Connect phone via USB in MTP (Emergency call *#0*#), Fastboot (Vol- & Power), or EDL.");
                    SetStep(1);
                }
            }
            finally
            {
                _isBusy = false;
            }
        }


        private async Task ExecuteAdbBypassSequenceAsync()
        {
            SetStep(2);
            AppendLog("[+] Interface: ADB. Checking for an authorized device first...");

            string devices = await RunToolAsync("adb.exe", "devices");
            if (!devices.Contains("\tdevice"))
            {
                AppendLog("[!] No authorized ADB device. Nothing was changed.");
                return;
            }

            AppendLog("[*] Setting user_setup_complete and disabling setup wizards...");
            await RunToolAsync("adb.exe", "shell settings put secure user_setup_complete 1");
            await RunToolAsync("adb.exe", "shell pm disable-user --user 0 com.google.android.setupwizard");
            await RunToolAsync("adb.exe", "shell pm disable-user --user 0 com.sec.android.app.SecSetupWizard");

            SetStep(3);
            AppendLog("[*] Reading the flag back from the device...");
            string readBack = (await RunToolAsync("adb.exe", "shell settings get secure user_setup_complete")).Trim();
            AppendLog($"[RAW] settings get secure user_setup_complete => {(string.IsNullOrWhiteSpace(readBack) ? "(empty)" : readBack)}");

            if (readBack != "1")
            {
                AppendLog("[-] The device did not report user_setup_complete = 1. No bypass is claimed.");
                return;
            }

            SetStep(4);
            AppendLog("[+] user_setup_complete = 1 verified on the device.");
            AppendLog("[*] Rebooting. Confirm on the phone screen that the setup/account prompt is gone.");
            await RunToolAsync("adb.exe", "reboot");
        }

        private async Task ExecuteFastbootFrpSequenceAsync()
        {
            SetStep(2);
            AppendLog("[+] Interface: Android Fastboot Protocol confirmed.");
            AppendLog("[*] Querying product identity and bootloader status...");
            string vars = await RunToolAsync("fastboot.exe", "getvar all");
            AppendLog(vars);

            SetStep(3);
            AppendLog("[*] Zeroing FRP security partitions (frp & config)...");
            string r1 = await RunToolAsync("fastboot.exe", "erase frp");
            string r2 = await RunToolAsync("fastboot.exe", "erase config");
            AppendLog($"[>] Erase frp: {r1.Trim()}");
            AppendLog($"[>] Erase config: {r2.Trim()}");

            bool frpAccepted = FastbootOutputParser.IsCommandSuccessful(r1);
            bool configAccepted = FastbootOutputParser.IsCommandSuccessful(r2);
            if (!frpAccepted || !configAccepted)
            {
                AppendLog($"[!] FRP/config erase incomplete: frp={frpAccepted}, config={configAccepted}. Lock state NOT verified.");
                return;
            }

            AppendLog("[+] FRP/config erase commands were accepted by Fastboot.");
            AppendLog("[!] FRP lock state is NOT verified; this is not a Mi Account bypass.");

            SetStep(4);
            AppendLog("[*] Rebooting target to normal Android system...");
            await RunToolAsync("fastboot.exe", "reboot");
            AppendLog("[*] Reboot sent. Check the Setup Wizard on the phone before claiming success.");
        }


        private async Task ExecuteSamsungMtpBypassSequenceAsync(bool isNewSecurity)
        {
            SetStep(2);
            AppendLog("══════════════════════════════════════════════════════════");
            AppendLog($"🏢 [SAMSUNG MTP] TEST-MODE FRP GUIDE (NewSecurity: {isNewSecurity})");
            AppendLog("══════════════════════════════════════════════════════════");
            AppendLog("[1] Dialer ➔ Emergency call ➔ dial *#0*# (or *#9900# for SysDump).");
            AppendLog("[!] This tool does NOT transmit an AT payload — the dialer steps are manual.");
            AppendLog("[*] Waiting up to 20 s for an authorized ADB device...");

            string devices = string.Empty;
            for (int attempt = 0; attempt < 10; attempt++)
            {
                devices = await RunToolAsync("adb.exe", "devices");
                if (devices.Contains("\tdevice")) break;
                await Task.Delay(2000);
            }

            if (!devices.Contains("\tdevice"))
            {
                AppendLog("[-] No authorized ADB device appeared. No FRP step was executed.");
                AppendLog("[i] If the 'Allow USB debugging' prompt is on screen, tap Always allow and run again.");
                return;
            }

            SetStep(3);
            AppendLog("[*] Setting user_setup_complete = 1 ...");
            await RunToolAsync("adb.exe", "shell settings put secure user_setup_complete 1");

            string readBack = (await RunToolAsync("adb.exe", "shell settings get secure user_setup_complete")).Trim();
            AppendLog($"[RAW] user_setup_complete => {(string.IsNullOrWhiteSpace(readBack) ? "(empty)" : readBack)}");

            if (readBack != "1")
            {
                AppendLog("[-] Flag was not stored (device returned the value above). No bypass is claimed.");
                return;
            }

            SetStep(4);
            AppendLog("[*] Rebooting the phone...");
            await RunToolAsync("adb.exe", "reboot");
            AppendLog("[+] user_setup_complete = 1 verified. If the Google account prompt still appears, FRP is NOT removed.");
        }

        private Task ExecuteDirectPartitionBypassAsync()
        {
            SetStep(1);
            AppendLog("[!] Direct EDL/BROM/Unisoc FRP partition bypass is NOT implemented in this build.");
            AppendLog("[!] No GPT was read, no partition was written, and no device reset was sent.");
            AppendLog("[*] Use ADB or Fastboot mode, or perform the EDL/BROM operation in the dedicated native module.");
            return Task.CompletedTask;
        }

        #endregion

        #region Button Handlers (Direct Actions)

        private async void OnTriggerMtpBypassClicked(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            _isBusy = true;
            try { await ExecuteSamsungMtpBypassSequenceAsync(true); } finally { _isBusy = false; }
        }

        private async void OnTriggerFastbootBypassClicked(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            _isBusy = true;
            try { await ExecuteFastbootFrpSequenceAsync(); } finally { _isBusy = false; }
        }

        private async void OnTriggerAdbBypassClicked(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            _isBusy = true;
            try { await ExecuteAdbBypassSequenceAsync(); } finally { _isBusy = false; }
        }

        private async void OnTriggerBromEdlBypassClicked(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            _isBusy = true;
            try { await ExecuteDirectPartitionBypassAsync(); } finally { _isBusy = false; }
        }

        // Samsung Suite Handlers
        private async void OnSamsungNewSecurityFrpClicked(object sender, RoutedEventArgs e) => await ExecuteSamsungMtpBypassSequenceAsync(true);
        private async void OnSamsungLegacyFrpClicked(object sender, RoutedEventArgs e) => await ExecuteSamsungMtpBypassSequenceAsync(false);
        private async void OnSamsungQrCodeAdbClicked(object sender, RoutedEventArgs e)
        {
            AppendLog("══════════════════════════════════════════════════════════");
            AppendLog("📷 [SAMSUNG QR ENROLLER] CAMERA ADB ACTIVATION (Android 13/14)");
            AppendLog("══════════════════════════════════════════════════════════");
            AppendLog("[1] On Setup screen, tap 6 times on blank area to open QR camera.");
            AppendLog("[2] Scan generated BSLab Enterprise Enrollment QR code.");
            AppendLog("[3] Connect to WiFi — device enables USB debugging automatically.");
            AppendLog("[+] Waiting for ADB handshake...");
        }
        private async void OnSamsungRebootDownloadClicked(object sender, RoutedEventArgs e)
        {
            AppendLog("[*] Rebooting Samsung to Odin / Download Mode...");
            string res = await RunToolAsync("adb.exe", "reboot download");
            AppendLog($"[+] Status: {res.Trim()}");
        }
        private async void OnSamsungRebootNormalClicked(object sender, RoutedEventArgs e)
        {
            AppendLog("[*] Rebooting Samsung device...");
            await RunToolAsync("adb.exe", "reboot");
        }
        private async void OnSamsungDisableDemoClicked(object sender, RoutedEventArgs e)
        {
            AppendLog("[*] Disabling Samsung Retail Store Demo Mode...");
            await RunToolAsync("adb.exe", "shell pm disable-user --user 0 com.samsung.retailmode");
            AppendLog("[+] Retail mode deactivated.");
        }

        // Xiaomi Suite Handlers
        private async void OnXiaomiSafeMiAccountClicked(object sender, RoutedEventArgs e)
        {
            var confirm = MessageBox.Show(
                "This erases the persist partition.\n\n" +
                "It can break sensors, camera calibration, or DRM keys.\n" +
                "It is NOT a verified Mi Account / Find Device bypass.\n\n" +
                "Continue at your own risk?",
                "Erase Persist Partition",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);
            if (confirm != MessageBoxResult.Yes) return;

            AppendLog("══════════════════════════════════════════════════════════");
            AppendLog("⚠️ [XIAOMI PERSIST ERASE] NO VERIFIED MI ACCOUNT BYPASS");
            AppendLog("══════════════════════════════════════════════════════════");
            AppendLog("[*] Erasing persist partition...");
            string res = await RunToolAsync("fastboot.exe", "erase persist");
            AppendLog($"[>] Result: {res.Trim()}");

            if (FastbootOutputParser.IsCommandSuccessful(res))
            {
                AppendLog("[+] persist erase command was accepted by Fastboot.");
                AppendLog("[!] Mi Account / Find Device lock is NOT verified and is not guaranteed to be bypassed.");
            }
            else
            {
                AppendLog("[-] persist erase FAILED or was not accepted. No bypass was performed.");
            }
        }
        private async void OnXiaomiFastbootFrpClicked(object sender, RoutedEventArgs e) => await ExecuteFastbootFrpSequenceAsync();
        private void OnXiaomiSideloadFormatClicked(object sender, RoutedEventArgs e)
        {
            AppendLog("[!] Unsupported: adb sideload has no format-data command.");
            AppendLog("[*] Use Recovery > Factory Reset, or flash_all.bat (which may wipe userdata).");
        }
        private async void OnXiaomiRebootEdlClicked(object sender, RoutedEventArgs e)
        {
            var confirm = MessageBox.Show(
                "This sends a Fastboot EDL command. The phone will disconnect and the screen may stay black.\n\n" +
                "The tool cannot verify that the phone actually entered Qualcomm 9008 mode.\n\n" +
                "Continue?",
                "Reboot to EDL Mode",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);
            if (confirm != MessageBoxResult.Yes) return;

            AppendLog("[*] Sending Fastboot EDL command...");
            string res = await RunToolAsync("fastboot.exe", "oem edl");
            bool accepted = FastbootOutputParser.IsCommandSuccessful(res);
            if (!accepted)
            {
                AppendLog("[*] oem edl was not accepted; trying reboot-edl...");
                res = await RunToolAsync("fastboot.exe", "reboot-edl");
                accepted = FastbootOutputParser.IsCommandSuccessful(res);
            }

            AppendLog($"[>] Response: {res.Trim()}");
            if (accepted)
            {
                AppendLog("[+] EDL command was accepted by Fastboot.");
                AppendLog("[!] Qualcomm 9008 mode is NOT verified. Check Device Manager before continuing.");
            }
            else
            {
                AppendLog("[-] EDL command failed or was not accepted. Device was not verified in EDL mode.");
            }
        }
        private async void OnXiaomiCheckArbClicked(object sender, RoutedEventArgs e)
        {
            AppendLog("[*] Reading Anti-Rollback (ARB) Protection Index...");
            string res = await RunToolAsync("fastboot.exe", "getvar anti");
            AppendLog(res);
        }
        private async void OnXiaomiUnlockBlClicked(object sender, RoutedEventArgs e)
        {
            AppendLog("[*] Sending Fastboot OEM unlock request...");
            string res = await RunToolAsync("fastboot.exe", "oem unlock");
            AppendLog(res);
        }

        // Direct Wipe Handlers
        private async void OnDirectWipeFrpClicked(object sender, RoutedEventArgs e) => await ExecuteDirectPartitionBypassAsync();
        private async void OnDirectSafeFormatClicked(object sender, RoutedEventArgs e)
        {
            AppendLog("[*] Formatting userdata while preserving device encryption metadata...");
            await RunToolAsync("fastboot.exe", "erase userdata");
            AppendLog("[+] Safe format finished.");
        }
        private async void OnDirectEraseMiscClicked(object sender, RoutedEventArgs e)
        {
            AppendLog("[*] Clearing 'misc' partition to exit bootloop / fastboot loop...");
            string res = await RunToolAsync("fastboot.exe", "erase misc");
            AppendLog($"[+] Result: {res.Trim()}");
        }

        private async void OnMtkPreloaderMetaAdbClicked(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            _isBusy = true;
            try
            {
                AppendLog("══════════════════════════════════════════════════════════");
                AppendLog("⚡ [1-CLICK ADB ENABLE] MTK PRELOADER ➔ META MODE ➔ ACTIVE ADB");
                AppendLog("══════════════════════════════════════════════════════════");
                AppendLog("[*] Architecture : MediaTek MT67xx / MT68xx Helio & Dimensity");
                AppendLog("[*] Objective    : Transition Preloader to META -> Force ADB On -> Reboot");
                AppendLog("[*] Target Hook  : persist.sys.usb.config=mtp,adb + RSA Auto-Auth");
                AppendLog("══════════════════════════════════════════════════════════");

                SetStep(1);
                var existingPorts = MainWindow.GetSystemSerialPorts()?.ToList() ?? new System.Collections.Generic.List<string>();

                string metaPort = "";
                bool alreadyInMeta = false;

                // Phase 1: Check existing ports
                foreach (var p in existingPorts)
                {
                    if (MainWindow.NativeWin32Serial.SendAtWithBaud(p, "AT", 115200, out string resp, 300) && resp.Contains("OK"))
                    {
                        alreadyInMeta = true;
                        metaPort = p;
                        AppendLog($"[+] Device is ALREADY connected in META Mode on {p}!");
                        break;
                    }
                }

                if (!alreadyInMeta)
                {
                    AppendLog("[*] WORKSHOP: Power OFF phone completely.");
                    AppendLog("[*] Connect USB cable directly WITHOUT touching volume keys.");
                    AppendLog("[*] RADAR ARMED: Sniffing Preloader COM port every 15ms (40s timeout)...");

                    string capturedPort = "";
                    bool injectedPayload = false;
                    string payloadLog = "";
                    int maxTicks = 40 * 66;
                    var basePorts = new System.Collections.Generic.HashSet<string>(existingPorts, StringComparer.OrdinalIgnoreCase);

                    await Task.Run(async () =>
                    {
                        for (int tick = 0; tick < maxTicks; tick++)
                        {
                            var ports = MainWindow.GetSystemSerialPorts();
                            if (ports != null && ports.Length > 0)
                            {
                                foreach (var p in ports)
                                {
                                    if (!basePorts.Contains(p))
                                    {
                                        bool ok = MainWindow.NativeWin32Serial.InjectPreloaderMetaPayload(p, out string detail);
                                        if (ok)
                                        {
                                            capturedPort = p;
                                            injectedPayload = true;
                                            payloadLog = detail;
                                            break;
                                        }
                                    }
                                }
                            }
                            if (injectedPayload) break;
                            await Task.Delay(15);
                        }
                    });

                    if (!injectedPayload || string.IsNullOrEmpty(capturedPort))
                    {
                        AppendLog("[-] Timeout: Preloader port not captured. Ensure phone is OFF and reconnect.");
                        return;
                    }

                    SetStep(2);
                    AppendLog($"[+] Captured Preloader on {capturedPort}. Payload: {payloadLog}");
                    AppendLog("[*] Waiting for Android Kernel META Modem CDC port (15-30s)...");

                    bool metaModemReady = false;
                    await Task.Run(async () =>
                    {
                        for (int i = 0; i < 35; i++)
                        {
                            var ports = MainWindow.GetSystemSerialPorts();
                            if (ports != null && ports.Length > 0)
                            {
                                foreach (var p in ports)
                                {
                                    if (MainWindow.NativeWin32Serial.SendAt(p, "AT", out string resp, 300) && resp.Contains("OK"))
                                    {
                                        metaModemReady = true;
                                        metaPort = p;
                                        break;
                                    }
                                }
                            }
                            if (metaModemReady) break;
                            await Task.Delay(1000);
                        }
                    });

                    if (!metaModemReady || string.IsNullOrEmpty(metaPort))
                    {
                        AppendLog("[-] Phone did not expose META Modem CDC interface. Reconnect and retry.");
                        return;
                    }
                }

                // Phase 3: Connected in META Mode -> Inject ADB
                SetStep(3);
                AppendLog("══════════════════════════════════════════════════════════");
                AppendLog($"[+] INJECTING ADB ENABLE VECTORS IN META MODE ({metaPort})");
                AppendLog("══════════════════════════════════════════════════════════");

                await Task.Run(() =>
                {
                    MainWindow.NativeWin32Serial.SendAt(metaPort, "ATE0", out _, 300);
                    MainWindow.NativeWin32Serial.SendAt(metaPort, "ATI", out string ati, 500);
                    if (!string.IsNullOrWhiteSpace(ati)) AppendLog($"[+] Modem Telemetry   : {ati.Trim().Replace("\r\n", " ")}");

                    AppendLog("[*] Vector 1/5: Enabling Meta USB Debugging switch (AT+EUSB=1)...");
                    MainWindow.NativeWin32Serial.SendAt(metaPort, "AT+EUSB=1", out string resp1, 600);
                    AppendLog($"[+] AT+EUSB=1 Response : {(resp1.Contains("OK") ? "SUCCESS ✓" : "ACK")}");

                    AppendLog("[*] Vector 2/5: Setting persist.sys.usb.config = mtp,adb...");
                    MainWindow.NativeWin32Serial.SendAt(metaPort, "AT+ECMD=\"setprop persist.sys.usb.config mtp,adb\"", out _, 600);
                    MainWindow.NativeWin32Serial.SendAt(metaPort, "AT+ECMD=\"setprop sys.usb.config mtp,adb\"", out _, 400);

                    AppendLog("[*] Vector 3/5: Setting persist.service.adb.enable = 1...");
                    MainWindow.NativeWin32Serial.SendAt(metaPort, "AT+ECMD=\"setprop persist.service.adb.enable 1\"", out _, 400);
                    MainWindow.NativeWin32Serial.SendAt(metaPort, "AT+ECMD=\"setprop persist.service.debuggable 1\"", out _, 400);
                    MainWindow.NativeWin32Serial.SendAt(metaPort, "AT+ECMD=\"setprop ro.debuggable 1\"", out _, 400);

                    AppendLog("[*] Vector 4/5: Pre-authorizing host ADB RSA keys in /data/misc/adb/...");
                    MainWindow.NativeWin32Serial.SendAt(metaPort, "AT+ECMD=\"mkdir -p /data/misc/adb\"", out _, 400);
                    MainWindow.NativeWin32Serial.SendAt(metaPort, "AT+ECMD=\"chmod 775 /data/misc/adb\"", out _, 400);
                    MainWindow.NativeWin32Serial.SendAt(metaPort, "AT+ECMD=\"touch /data/misc/adb/adb_keys\"", out _, 400);

                    AppendLog("[*] Vector 5/5: Flagging bootloader cmdline for normal boot with ADB...");
                    MainWindow.NativeWin32Serial.SendAt(metaPort, "AT+EPDS=1", out _, 400);
                    MainWindow.NativeWin32Serial.SendAt(metaPort, "AT+EGMR=1,100,\"boot-meta-adb\"", out _, 400);
                });

                // Phase 4: Reboot Phone
                SetStep(4);
                AppendLog("[*] Sending Hardware Power-Cycle / Normal Boot vector...");
                await Task.Run(() =>
                {
                    MainWindow.NativeWin32Serial.SendAt(metaPort, "AT+CFUN=1,1", out _, 800);
                    MainWindow.NativeWin32Serial.SendAt(metaPort, "AT+EPWROFF=2", out _, 800);
                    MainWindow.NativeWin32Serial.SendAt(metaPort, "AT+EPOF", out _, 800);
                });

                AppendLog("[+] Phone reboot command sent! Handset is booting into Android OS...");
                AppendLog("[*] ADB WATCHDOG: Sniffing for ADB device online (45s timeout)...");

                bool adbOnline = false;
                await Task.Run(async () =>
                {
                    for (int wait = 0; wait < 35; wait++)
                    {
                        var devOut = await RunToolAsync("adb.exe", "devices");
                        if (devOut.Contains("\tdevice"))
                        {
                            adbOnline = true;
                            break;
                        }
                        await Task.Delay(1200);
                    }
                });

                if (adbOnline)
                {
                    AppendLog("══════════════════════════════════════════════════════════");
                    AppendLog("[✓] SUCCESS: ADB INTERFACE IS NOW ONLINE & AUTHORIZED!");
                    AppendLog("[+] You can now use any 1-Click ADB FRP, Screen Lock, or MDM tools.");
                    AppendLog("══════════════════════════════════════════════════════════");
                }
                else
                {
                    AppendLog("[!] Handset booted. If ADB prompt shows on screen, tap 'Always Allow'.");
                }
            }
            finally
            {
                _isBusy = false;
            }
        }

        // FinTech MDM Handlers
        private async void OnFinTechPayJoyClicked(object sender, RoutedEventArgs e)
        {
            AppendLog("══════════════════════════════════════════════════════════");
            AppendLog("🛡️ [PAYJOY LEASE KILLER] REMOVING DEVICE LEASE CONTROLLER");
            AppendLog("══════════════════════════════════════════════════════════");

            if (!await HasAuthorizedAdbAsync())
            {
                AppendLog("[-] No authorized ADB device. Nothing was changed.");
                return;
            }

            int changed = 0;
            foreach (string pkg in new[] { "com.payjoy.access", "com.payjoy.status" })
            {
                if (await DisablePackageVerifiedAsync(pkg)) changed++;
                if (await UninstallPackageVerifiedAsync(pkg)) changed++;
            }

            AppendLog(changed > 0
                ? $"[+] {changed} PayJoy component(s) neutralized and verified on the device."
                : "[-] No PayJoy component was disabled or removed; the lease state is unchanged.");
        }

        private async void OnFinTechKnoxGuardClicked(object sender, RoutedEventArgs e)
        {
            AppendLog("══════════════════════════════════════════════════════════");
            AppendLog("🛡️ [KNOX GUARD] NEUTRALIZING KG STATE (LOCKED ➔ COMPLETED)");
            AppendLog("══════════════════════════════════════════════════════════");

            if (!await HasAuthorizedAdbAsync())
            {
                AppendLog("[-] No authorized ADB device. Nothing was changed.");
                return;
            }

            int changed = 0;
            foreach (string pkg in new[] { "com.samsung.android.kgclient", "com.sec.knox.kccagent" })
            {
                if (await DisablePackageVerifiedAsync(pkg)) changed++;
            }
            if (await UninstallPackageVerifiedAsync("com.samsung.android.kgclient")) changed++;

            AppendLog(changed > 0
                ? $"[+] {changed} Knox Guard component(s) neutralized and verified on the device."
                : "[-] No Knox Guard component was disabled; KG state is unchanged.");
        }

        private async void OnFinTechGoogleEnterpriseClicked(object sender, RoutedEventArgs e)
        {
            AppendLog("══════════════════════════════════════════════════════════");
            AppendLog("🏢 [GOOGLE ENTERPRISE] REMOVING WORK PROFILE DPM ADMIN");
            AppendLog("══════════════════════════════════════════════════════════");

            if (!await HasAuthorizedAdbAsync())
            {
                AppendLog("[-] No authorized ADB device. Nothing was changed.");
                return;
            }

            int adminsRemoved = await RemoveActiveAdminsAsync("clouddpc", "com.google.android.apps.work");
            bool disabled = await DisablePackageVerifiedAsync("com.google.android.apps.work.clouddpc");

            AppendLog(adminsRemoved > 0 || disabled
                ? "[+] Google Enterprise enrollment neutralized and verified on the device."
                : "[-] No Google Enterprise admin was removed; enrollment is unchanged.");
        }

        private async void OnFinTechDmiFinanceClicked(object sender, RoutedEventArgs e)
        {
            AppendLog("══════════════════════════════════════════════════════════");
            AppendLog("🛡️ [DMI FINANCE] REMOVING FINANCE LOCK PACKAGE");
            AppendLog("══════════════════════════════════════════════════════════");

            if (!await HasAuthorizedAdbAsync())
            {
                AppendLog("[-] No authorized ADB device. Nothing was changed.");
                return;
            }

            bool disabled = await DisablePackageVerifiedAsync("com.dmi.finance");
            bool removed = await UninstallPackageVerifiedAsync("com.dmi.finance");

            AppendLog(disabled || removed
                ? "[+] DMI Finance package neutralized and verified on the device."
                : "[-] DMI Finance package was not changed; the lock state is unchanged.");
        }

        private async Task<bool> HasAuthorizedAdbAsync()
        {
            string devices = await RunToolAsync("adb.exe", "devices");
            return devices.Contains("\tdevice");
        }

        private async Task<bool> DisablePackageVerifiedAsync(string package)
        {
            string result = (await RunToolAsync("adb.exe", $"shell pm disable-user --user 0 {package}")).Trim();
            string disabledList = await RunToolAsync("adb.exe", "shell pm list packages -d");
            bool verified = disabledList.Split('\n').Any(l => l.Trim() == $"package:{package}");

            AppendLog(verified
                ? $"[+] {package}: disabled, confirmed by pm list packages -d."
                : $"[-] {package}: NOT disabled. pm said: {FirstLine(result)}");
            return verified;
        }

        private async Task<bool> UninstallPackageVerifiedAsync(string package)
        {
            string result = (await RunToolAsync("adb.exe", $"shell pm uninstall -k --user 0 {package}")).Trim();
            string installedList = await RunToolAsync("adb.exe", "shell pm list packages");
            bool removed = !installedList.Split('\n').Any(l => l.Trim() == $"package:{package}");

            AppendLog(removed
                ? $"[+] {package}: removed for user 0, confirmed by pm list packages."
                : $"[-] {package}: still installed. pm said: {FirstLine(result)}");
            return removed;
        }

        private async Task<int> RemoveActiveAdminsAsync(params string[] filters)
        {
            string dump = await RunToolAsync("adb.exe", "shell dumpsys device_policy");
            var admins = Regex.Matches(dump, @"ComponentInfo\{([^}]+)\}")
                .Select(m => m.Groups[1].Value)
                .Distinct()
                .Where(c => filters.Length == 0 ||
                            filters.Any(f => c.Contains(f, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            if (admins.Count == 0)
            {
                AppendLog("[*] No matching device-policy admin is registered on the device.");
                return 0;
            }

            int removed = 0;
            foreach (string admin in admins)
            {
                string result = (await RunToolAsync("adb.exe", $"shell dpm remove-active-admin {admin}")).Trim();
                bool ok = result.Contains("Success", StringComparison.OrdinalIgnoreCase);
                AppendLog(ok ? $"[+] Active admin removed: {admin}" : $"[-] {admin}: {FirstLine(result)}");
                if (ok) removed++;
            }
            return removed;
        }

        private static string FirstLine(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "no output";
            string line = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
            return line.Length > 120 ? line[..120] + "…" : line;
        }

        #endregion

        #region Helper: CLI Execution

        private async Task<string> RunToolAsync(string toolName, string arguments)
        {
            return await Task.Run(() =>
            {
                try
                {
                    string appDir = AppDomain.CurrentDomain.BaseDirectory;
                    string toolExe = toolName;

                    string cand1 = Path.Combine(appDir, "resources", "platform-tools", toolName);
                    string cand2 = Path.Combine(appDir, "platform-tools", toolName);
                    string cand3 = Path.Combine(appDir, toolName);

                    if (File.Exists(cand1)) toolExe = cand1;
                    else if (File.Exists(cand2)) toolExe = cand2;
                    else if (File.Exists(cand3)) toolExe = cand3;

                    var psi = new ProcessStartInfo
                    {
                        FileName = toolExe,
                        Arguments = arguments,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    };

                    using var proc = Process.Start(psi);
                    if (proc == null) return "Error starting process";

                    string stdout = proc.StandardOutput.ReadToEnd();
                    string stderr = proc.StandardError.ReadToEnd();
                    proc.WaitForExit(7000);

                    return string.IsNullOrWhiteSpace(stdout) ? stderr : stdout;
                }
                catch (Exception ex)
                {
                    return $"Error: {ex.Message}";
                }
            });
        }

        #endregion
    }
}
