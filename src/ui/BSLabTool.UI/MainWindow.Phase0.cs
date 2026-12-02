using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BSLabTool.UI.Core;
using BSLabTool.UI.Native;
using BSLabTool.UI.Services;

namespace BSLabTool.UI
{
    /// <summary>
    /// Phase 0 — honesty layer and first real hardware wirings.
    ///
    /// Rules enforced here:
    ///  * nothing is reported as success without device/artifact evidence;
    ///  * a handler with no verified hardware path returns UNSUPPORTED and changes nothing;
    ///  * every operation is written to the audit log (logs/ops).
    /// </summary>
    public partial class MainWindow
    {
        private static readonly HardwareOpRunner HardwareOps = new HardwareOpRunner();

        private static readonly TimeSpan ShortOpTimeout = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan FlashOpTimeout = TimeSpan.FromMinutes(10);

        /// <summary>Logs an operation result in the stable single-line format.</summary>
        private void LogOperation(OperationResult result)
        {
            if (result == null) return;
            AppendLog(result.ToLogLine());
        }

        /// <summary>
        /// Records and reports a feature that is not wired to hardware yet.
        /// Returns the result so callers can early-return.
        /// </summary>
        private async Task<OperationResult> ReportUnsupportedAsync(
            string operationName,
            string reason,
            string? port = null,
            string? mode = null)
        {
            var result = await HardwareOps.RunAsync(
                operationName,
                _ => Task.FromResult(OperationResult.Unsupported(operationName, reason)),
                ShortOpTimeout,
                port,
                mode).ConfigureAwait(true);

            LogOperation(result);
            return result;
        }

        private bool ConfirmDestructive(string message, string title)
        {
            return MessageBox.Show(
                message,
                title,
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No) == MessageBoxResult.Yes;
        }

        private static string? ExtractComPort(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            var match = System.Text.RegularExpressions.Regex.Match(text, @"COM\d+", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return match.Success ? match.Value.ToUpperInvariant() : null;
        }

        private static string ComputeSha256(string path)
        {
            using var stream = File.OpenRead(path);
            byte[] hash = SHA256.HashData(stream);
            return Convert.ToHexString(hash);
        }

        // ====================================================================
        // Phase 5.1 — Samsung PIT (real LOKE write)
        // ====================================================================

        /// <summary>
        /// Writes the selected PIT to a Download-Mode device through the native Odin LOKE engine.
        /// Success requires a PIT ack from the device; a local hash and the parsed entry count
        /// are stored as evidence.
        /// </summary>
        private async void OnPitSurgicalWriteClicked(object sender, RoutedEventArgs e)
        {
            if (CmbSamsungPitModel?.SelectedItem == null)
            {
                AppendSamsungLog("[-] Select a Samsung PIT model first.");
                return;
            }

            string fileName = GetPitFileName(CmbSamsungPitModel.SelectedItem);
            string pitPath = GetPitFilePath(fileName);
            string display = CmbSamsungPitModel.SelectedItem is SamsungPitItem pitItem ? pitItem.DisplayText : fileName;

            if (string.IsNullOrWhiteSpace(pitPath) || !File.Exists(pitPath))
            {
                AppendSamsungLog($"[-] PIT file not found: {fileName}");
                AppendSamsungLog("[*] Load the PIT file first (PIT Doctor tab) before writing.");
                return;
            }

            string? comPort = ExtractComPort(TxtSamsungPort?.Text)
                              ?? SamsungOdinLokeFlasher.DetectSamsungDownloadComPort(TxtSamsungPort?.Text);

            if (string.IsNullOrEmpty(comPort))
            {
                AppendSamsungLog("[-] No Samsung Download Mode COM port detected. No write was performed.");
                AppendSamsungLog("[*] Put the phone in Download Mode (Vol- + Vol+ + USB) and install Samsung USB drivers.");
                LogOperation(OperationResult.Failed(
                    "Samsung.PitWrite",
                    "NO_PORT",
                    "No Samsung Download Mode COM port detected."));
                return;
            }

            if (!ConfirmDestructive(
                    $"Write PIT '{fileName}' to the device on {comPort}?\n\n" +
                    "This RE-PARTITIONS the storage. A wrong PIT for this exact model can brick the phone.\n\n" +
                    "Continue?",
                    "Confirm Samsung PIT Write"))
            {
                AppendSamsungLog("[*] PIT write cancelled by technician.");
                return;
            }

            AppendSamsungLog("══════════════════════════════════════════════════════");
            AppendSamsungLog($"[*] SURGICAL SAMSUNG PIT WRITE — {display}");
            AppendSamsungLog($"[*] PIT file : {fileName}");
            AppendSamsungLog($"[*] Port     : {comPort}");
            AppendSamsungLog("══════════════════════════════════════════════════════");

            var result = await HardwareOps.RunAsync(
                "Samsung.PitWrite",
                async ct =>
                {
                    var json = new StringBuilder(64 * 1024);
                    bool parsed = BSLabBridge.BSLab_Samsung_ParsePit(pitPath, json, json.Capacity, out int entryCount);
                    if (!parsed || entryCount <= 0)
                    {
                        return OperationResult.Failed(
                            "Samsung.PitWrite",
                            "PIT_INVALID",
                            $"PIT file could not be parsed ({fileName}). No write was sent.");
                    }

                    AppendSamsungLog($"[+] PIT validated: {entryCount} partition entries.");

                    var options = new OdinFlashOptions
                    {
                        PreferredPortText = comPort,
                        PitPath = pitPath,
                        RePartition = true,
                        AutoReboot = false,
                        FResetTime = false,
                        NandErase = false
                    };

                    OdinFlashResult flash = await Task.Run(() => SamsungOdinLokeFlasher.Flash(
                        options,
                        msg => Dispatcher.Invoke(() => AppendSamsungLog(msg)),
                        (pct, status) =>
                        {
                            if (pct % 10 == 0)
                                Dispatcher.Invoke(() => AppendSamsungLog($"[{pct}%] {status}"));
                        },
                        ct), ct);

                    if (!flash.Success)
                    {
                        return OperationResult.Failed(
                            "Samsung.PitWrite",
                            "PIT_WRITE_FAILED",
                            flash.Message,
                            OperationResult.EvidenceOf(
                                ("port", comPort),
                                ("pitEntries", entryCount.ToString())));
                    }

                    string sha = ComputeSha256(pitPath);
                    return OperationResult.Succeeded(
                        "Samsung.PitWrite",
                        "PIT_WRITE_OK",
                        $"PIT written and acknowledged by the device on {flash.ComPort} ({entryCount} entries).",
                        ("port", flash.ComPort),
                        ("pitEntries", entryCount.ToString()),
                        ("sha256", sha));
                },
                FlashOpTimeout,
                comPort,
                "SAMSUNG_LOKE");

            LogOperation(result);
            if (result.IsSuccess)
            {
                AppendSamsungLog("[+] PIT write acknowledged by the device. Reboot or flash firmware next.");
            }
            else
            {
                AppendSamsungLog($"[-] PIT write did not succeed ({result.Code}). No success is being claimed.");
            }
            AppendSamsungLog("══════════════════════════════════════════════════════");
        }

        // ====================================================================
        // Phase 5.4 (stop-gap for 0.1) — Qualcomm QCN / EFS honesty migration
        // ====================================================================

        private async void OnDiagBackupQcnClicked(object sender, RoutedEventArgs e)
        {
            string port = ExtractComPort(TxtDiagPort?.Text) ?? FindActiveQualcommPort();
            if (string.IsNullOrEmpty(port))
            {
                AppendLog("[-] Qualcomm Diag port not found. Select the Diag COM port first.");
                LogOperation(OperationResult.Failed("Qualcomm.QcnBackup", "NO_PORT", "No Qualcomm Diag port available."));
                return;
            }

            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "backups", "qualcomm_qcn", DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            Directory.CreateDirectory(dir);
            string qcnFile = Path.Combine(dir, "qualcomm_backup.qcn");

            var result = await HardwareOps.RunAsync(
                "Qualcomm.QcnBackup",
                async ct =>
                {
                    bool ok = await Task.Run(() => BSLabBridge.BSLab_QC_Diag_BackupQCN(
                        port,
                        qcnFile,
                        (total, file, part, status) => Dispatcher.Invoke(() =>
                            AppendLog($"[>] QCN {total}% | {status}"))), ct);

                    if (!ok)
                    {
                        return OperationResult.Failed(
                            "Qualcomm.QcnBackup",
                            "QCN_BACKUP_FAILED",
                            "Native QCN backup returned failure.",
                            OperationResult.EvidenceOf(("port", port)));
                    }

                    var info = new FileInfo(qcnFile);
                    if (!info.Exists || info.Length == 0)
                    {
                        return OperationResult.Failed(
                            "Qualcomm.QcnBackup",
                            "QCN_EMPTY",
                            "Backup reported success but produced no data. Treating as failure.",
                            OperationResult.EvidenceOf(("port", port), ("path", qcnFile)));
                    }

                    return OperationResult.Succeeded(
                        "Qualcomm.QcnBackup",
                        "QCN_BACKUP_OK",
                        $"QCN calibration backup written ({info.Length:N0} bytes).",
                        ("port", port),
                        ("sizeBytes", info.Length.ToString()),
                        ("sha256", ComputeSha256(qcnFile)),
                        ("path", qcnFile));
                },
                FlashOpTimeout,
                port,
                "QC_DIAG");

            LogOperation(result);
            if (result.IsSuccess)
                AppendLog($"[+] QCN backup verified: {qcnFile}");
        }

        private async void OnDiagRestoreQcnClicked(object sender, RoutedEventArgs e)
        {
            string port = ExtractComPort(TxtDiagPort?.Text) ?? FindActiveQualcommPort();

            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Qualcomm QCN (*.qcn;*.xqcn)|*.qcn;*.xqcn|All Files (*.*)|*.*",
                Title = "Select Qualcomm QCN Calibration File"
            };

            if (dlg.ShowDialog() != true) return;

            var result = await HardwareOps.RunAsync(
                "Qualcomm.QcnRestore",
                async ct =>
                {
                    if (string.IsNullOrEmpty(port))
                    {
                        return OperationResult.Failed(
                            "Qualcomm.QcnRestore",
                            "NO_PORT",
                            "No Qualcomm Diag port available.");
                    }

                    bool ok = await Task.Run(() => BSLabBridge.BSLab_QC_Diag_RestoreQCN(
                        port,
                        dlg.FileName,
                        "",
                        "",
                        (total, file, part, status) => Dispatcher.Invoke(() =>
                            AppendLog($"[>] QCN restore {total}% | {status}"))), ct);

                    if (!ok)
                    {
                        return OperationResult.Failed(
                            "Qualcomm.QcnRestore",
                            "QCN_RESTORE_FAILED",
                            "Native QCN restore returned failure.",
                            OperationResult.EvidenceOf(("port", port), ("file", Path.GetFileName(dlg.FileName))));
                    }

                    return OperationResult.Succeeded(
                        "Qualcomm.QcnRestore",
                        "QCN_RESTORE_OK",
                        "QCN written to the modem and acknowledged.",
                        ("port", port),
                        ("file", Path.GetFileName(dlg.FileName)),
                        ("sha256", ComputeSha256(dlg.FileName)));
                },
                FlashOpTimeout,
                port,
                "QC_DIAG");

            LogOperation(result);
        }

        private async void OnDiagResetEfsClicked(object sender, RoutedEventArgs e)
        {
            string port = ExtractComPort(TxtDiagPort?.Text) ?? FindActiveQualcommPort();

            if (!ConfirmDestructive(
                    "Wipe corrupt EFS partitions (modemst1, modemst2, fsg) over Fastboot?\n\n" +
                    "IMEI calibration is NOT restored automatically. A verified QCN is required afterwards.",
                    "Confirm EFS Reset"))
            {
                return;
            }

            var result = await HardwareOps.RunAsync(
                "Qualcomm.EfsReset",
                async ct =>
                {
                    string[] partitions = { "modemst1", "modemst2", "fsg" };
                    var responses = new StringBuilder();
                    int accepted = 0;

                    foreach (string part in partitions)
                    {
                        ct.ThrowIfCancellationRequested();
                        string output = await ExecuteCliAsync("fastboot.exe", $"erase {part}");
                        responses.Append($"{part}={(FastbootOutputParser.IsCommandSuccessful(output) ? "OKAY" : "FAILED")}; ");
                        if (FastbootOutputParser.IsCommandSuccessful(output)) accepted++;
                    }

                    if (accepted != partitions.Length)
                    {
                        return OperationResult.Failed(
                            "Qualcomm.EfsReset",
                            "EFS_ERASE_REJECTED",
                            $"Only {accepted}/{partitions.Length} erase commands were accepted: {responses}",
                            OperationResult.EvidenceOf(("port", port ?? "")));
                    }

                    return OperationResult.Unverified(
                        "Qualcomm.EfsReset",
                        "EFS_ERASED",
                        "All erase commands were accepted. IMEI/baseband state is NOT verified; restore a QCN and check the device.",
                        OperationResult.EvidenceOf(("response", responses.ToString()), ("port", port ?? "")));
                },
                FlashOpTimeout,
                port,
                "FASTBOOT");

            LogOperation(result);
        }

        // ====================================================================
        // Phase 0.1 — honesty gates for panels that have no verified path yet
        // ====================================================================

        private async void OnInspectHexSectorClicked(object sender, RoutedEventArgs e)
        {
            var selected = GetSelectedPartitionsFromGrid(GridPartitions);
            GptPartitionModel? targetPart = selected.FirstOrDefault() ?? GridPartitions?.SelectedItem as GptPartitionModel;

            if (targetPart == null)
            {
                MessageBox.Show("Please select a partition in the table to inspect its raw hex sector block.",
                    "Inspect Hex Sector", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            AppendLog("══════════════════════════════════════════════════════════════");
            AppendLog($"[*] RAW SECTOR INSPECTOR — partition '{targetPart.Name}'");
            AppendLog($"[*] Start LBA : 0x{targetPart.StartLba:X8} | End LBA : 0x{targetPart.EndLba:X8}");
            AppendLog($"[*] Size      : {targetPart.SizeStr} | Sectors : {targetPart.SectorCount:N0} ({targetPart.Filesystem})");

            var result = await HardwareOps.RunAsync(
                "Partition.HexInspect",
                _ => Task.FromResult(OperationResult.Unsupported(
                    "Partition.HexInspect",
                    "Live sector reading is not wired yet (Phase 2: device read engine). No bytes are shown because none were read.")),
                ShortOpTimeout,
                ExtractComPort(TxtPort?.Text),
                "HEX");

            LogOperation(result);
            AppendLog("[*] Use 'Dump Partition' to obtain real bytes on disk, then inspect the dumped image.");
            AppendLog("══════════════════════════════════════════════════════════════");
        }

        private async void OnDumpFullEmmcClicked(object sender, RoutedEventArgs e)
        {
            await ReportUnsupportedAsync(
                "Backup.FullStorageDump",
                "Full raw eMMC/UFS dump needs the device read engine (Phase 2). No file was written.");
        }

        private async void OnExtractWhatsAppKeyClicked(object sender, RoutedEventArgs e)
        {
            await ReportUnsupportedAsync(
                "WhatsApp.KeyExtract",
                "WhatsApp key extraction requires a rooted ADB session and is not implemented. No key was read.");
        }

        private async void OnCloneWhatsAppSessionClicked(object sender, RoutedEventArgs e)
        {
            await ReportUnsupportedAsync(
                "WhatsApp.SessionClone",
                "Session cloning is not implemented. No payload was created.");
        }

        private async void OnUatDiagConnectPortClicked(object sender, RoutedEventArgs e)
        {
            string port = ExtractComPort((CmbUatDiagPort?.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString()) ?? "";

            var result = await HardwareOps.RunAsync(
                "UAT.DiagConnect",
                _ =>
                {
                    var ports = GetSystemSerialPorts() ?? Array.Empty<string>();
                    bool present = !string.IsNullOrEmpty(port) && ports.Contains(port, StringComparer.OrdinalIgnoreCase);

                    return Task.FromResult(present
                        ? OperationResult.Succeeded(
                            "UAT.DiagConnect",
                            "DIAG_PORT_PRESENT",
                            $"Diagnostic port {port} is present on this PC.",
                            ("port", port),
                            ("availablePorts", string.Join(",", ports)))
                        : OperationResult.Failed(
                            "UAT.DiagConnect",
                            "DIAG_PORT_MISSING",
                            string.IsNullOrEmpty(port)
                                ? "No diagnostic COM port selected."
                                : $"{port} is not present. Available: {(ports.Length == 0 ? "none" : string.Join(",", ports))}.",
                            OperationResult.EvidenceOf(("availablePorts", string.Join(",", ports)))));
                },
                ShortOpTimeout,
                port,
                "QC_DIAG");

            LogOperation(result);
        }

        // ====================================================================
        // Phase 5.2 — Huawei fastboot helpers (real CLI, evidence-based)
        // ====================================================================

        private async Task<OperationResult> RunFastbootOpAsync(string operationName, string arguments)
        {
            AppendHuaweiLog($"[*] fastboot {arguments}");

            return await HardwareOps.RunAsync(
                operationName,
                async ct =>
                {
                    ct.ThrowIfCancellationRequested();
                    string output = await ExecuteCliAsync("fastboot.exe", arguments);
                    bool okay = FastbootOutputParser.IsCommandSuccessful(output);
                    string raw = string.IsNullOrWhiteSpace(output) ? "(no output)" : output.Trim();
                    AppendHuaweiLog($"[RAW] {raw}");

                    var evidence = OperationResult.EvidenceOf(
                        ("command", "fastboot " + arguments),
                        ("response", raw));

                    return okay
                        ? OperationResult.Succeeded(operationName, "FASTBOOT_OKAY",
                            $"fastboot {arguments} was acknowledged with OKAY.", evidence)
                        : OperationResult.Failed(operationName, "FASTBOOT_REJECTED",
                            $"fastboot {arguments} did not report OKAY; no state change is claimed.", evidence);
                },
                ShortOpTimeout,
                null,
                "FASTBOOT").ConfigureAwait(true);
        }

        private async Task<OperationResult> RunFastbootRebootAsync(string operationName, string arguments)
        {
            return await HardwareOps.RunAsync(
                operationName,
                async ct =>
                {
                    ct.ThrowIfCancellationRequested();
                    string output = await ExecuteCliAsync("fastboot.exe", arguments);
                    string raw = string.IsNullOrWhiteSpace(output) ? "(no output — device may have already rebooted)" : output.Trim();
                    AppendHuaweiLog($"[RAW] {raw}");

                    var evidence = OperationResult.EvidenceOf(
                        ("command", "fastboot " + arguments),
                        ("response", raw));

                    if (FastbootOutputParser.IsCommandSuccessful(output))
                    {
                        return OperationResult.Succeeded(operationName, "REBOOT_ACKED",
                            $"fastboot {arguments} was acknowledged.", evidence);
                    }

                    return OperationResult.Unverified(operationName, "REBOOT_UNCONFIRMED",
                        $"fastboot {arguments} produced no OKAY. The reboot may still have happened; verify the phone screen.", evidence);
                },
                ShortOpTimeout,
                null,
                "FASTBOOT").ConfigureAwait(true);
        }

        private async Task<OperationResult> ReadFastbootValueAsync(string operationName, string arguments)
        {
            return await HardwareOps.RunAsync(
                operationName,
                async ct =>
                {
                    ct.ThrowIfCancellationRequested();
                    string output = await ExecuteCliAsync("fastboot.exe", arguments);
                    bool answered = FastbootOutputParser.IsFastbootAnswered(output);
                    string raw = string.IsNullOrWhiteSpace(output) ? "(no response)" : output.Trim();

                    var evidence = OperationResult.EvidenceOf(
                        ("command", "fastboot " + arguments),
                        ("response", raw));

                    return answered
                        ? OperationResult.Succeeded(operationName, "RAW_RESPONSE",
                            "Value shown exactly as the device returned it.", evidence)
                        : OperationResult.Failed(operationName, "NO_FASTBOOT_RESPONSE",
                            "No fastboot response; no value is invented.", evidence);
                },
                ShortOpTimeout,
                null,
                "FASTBOOT").ConfigureAwait(true);
        }

        // ====================================================================
        // Huawei panels — no verified Kirin engine yet (Phase 5.2)
        // ====================================================================

        private async void OnHuaweiCom1HandshakeClicked(object sender, RoutedEventArgs e)
            => await ReportUnsupportedAsync("Huawei.Com1Handshake",
                "Kirin COM1/BootROM engine is not wired yet (Phase 5.2). No handshake was performed.", mode: "KIRIN_PCUI");

        private async void OnHuaweiCom1BootFastbootClicked(object sender, RoutedEventArgs e)
            => await ReportUnsupportedAsync("Huawei.BootFastboot",
                "Kirin xloader/fastboot injection is not wired yet (Phase 5.2). No loader was sent.", mode: "KIRIN_PCUI");

        private async void OnHuaweiCom1ResetFrpIdClicked(object sender, RoutedEventArgs e)
            => await ReportUnsupportedAsync("Huawei.ResetFrpId",
                "Huawei FRP / Huawei ID reset is not wired yet (Phase 5.2). No partition was written.", mode: "KIRIN_PCUI");

        private async void OnHuaweiCom1ReadOemInfoClicked(object sender, RoutedEventArgs e)
            => await ReportUnsupportedAsync("Huawei.ReadOemInfo",
                "OEMINFO read is not wired yet (Phase 5.2). No dump file was created.", mode: "KIRIN_PCUI");

        private async void OnHuaweiCom1WriteOemInfoClicked(object sender, RoutedEventArgs e)
            => await ReportUnsupportedAsync("Huawei.WriteOemInfo",
                "OEMINFO write is not wired yet (Phase 5.2). No partition was written.", mode: "KIRIN_PCUI");

        private async void OnHuaweiCom1ChangeVendorCountryClicked(object sender, RoutedEventArgs e)
            => await ReportUnsupportedAsync("Huawei.ChangeVendorCountry",
                "Vendor/country rewrite is not wired yet (Phase 5.2). No region change was performed.", mode: "KIRIN_PCUI");

        private async void OnHuaweiCom1DeadBootUnbrickClicked(object sender, RoutedEventArgs e)
            => await ReportUnsupportedAsync("Huawei.DeadBootUnbrick",
                "Dead-boot unbrick needs the Kirin BootROM engine (Phase 2/5.2). No partition was written.", mode: "KIRIN_PCUI");

        private async void OnHuaweiCom1FactoryWipeClicked(object sender, RoutedEventArgs e)
            => await ReportUnsupportedAsync("Huawei.FactoryWipe",
                "Low-level userdata wipe is not wired yet (Phase 5.2). No data was erased.", mode: "KIRIN_PCUI");

        private async void OnHuaweiManufactureReadImeiClicked(object sender, RoutedEventArgs e)
            => await ReportUnsupportedAsync("Huawei.ReadImei",
                "Live IMEI read is not wired yet (Phase 5.2). No hardcoded value is shown.", mode: "KIRIN_PCUI");

        private async void OnHuaweiManufactureWriteImeiClicked(object sender, RoutedEventArgs e)
            => await ReportUnsupportedAsync("Huawei.WriteImei",
                "IMEI write is not wired yet (Phase 5.2). No NV block was written.", mode: "KIRIN_PCUI");

        private async void OnHuaweiManufactureRepairMacClicked(object sender, RoutedEventArgs e)
            => await ReportUnsupportedAsync("Huawei.RepairMac",
                "MAC repair is not wired yet (Phase 5.2). No calibration block was written.", mode: "KIRIN_PCUI");

        private async void OnHuaweiManufactureRepairSnMeidClicked(object sender, RoutedEventArgs e)
            => await ReportUnsupportedAsync("Huawei.RepairSnMeid",
                "SN/MEID repair is not wired yet (Phase 5.2). No identifier block was written.", mode: "KIRIN_PCUI");

        // ====================================================================
        // Unisoc diag panel — no verified SPRD write engine wired yet (Phase 5.3)
        // ====================================================================

        private async void OnUnisocDiagWipeDataClicked(object sender, RoutedEventArgs e)
            => await ReportUnsupportedAsync("Unisoc.DiagWipeData",
                "SPRD diag factory wipe is not wired yet (Phase 5.3). No data was erased.", mode: "UNISOC_DIAG");

        private async void OnUnisocDiagReadImeiClicked(object sender, RoutedEventArgs e)
            => await ReportUnsupportedAsync("Unisoc.ReadImei",
                "SPRD diag IMEI read is not wired yet (Phase 5.3). No hardcoded value is shown.", mode: "UNISOC_DIAG");

        private async void OnUnisocDiagWriteImeiClicked(object sender, RoutedEventArgs e)
            => await ReportUnsupportedAsync("Unisoc.WriteImei",
                "SPRD NVRAM IMEI write is not wired yet (Phase 5.3). No block was written.", mode: "UNISOC_DIAG");
    }
}
