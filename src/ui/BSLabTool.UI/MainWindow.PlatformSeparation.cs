using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using BSLabTool.UI.Native;
using BSLabTool.UI.Services;

namespace BSLabTool.UI
{
    public partial class MainWindow
    {
        // ------------------------------------------------------------------
        // Separate engine data sources: Qualcomm and MediaTek never share lists.
        // ------------------------------------------------------------------
        private readonly List<GptPartitionModel> _mtkPartitions = new();
        private readonly List<GptPartitionModel> _qcPartitions = new();

        // Compact status card state for the active engine.
        private bool _moduleConnected;
        private string _moduleDeviceLabel = "—";
        private bool? _lastStatusMode;

        private const string DisabledEdlTooltip = "Disabled: connect device in EDL 9008 mode first";
        private const string DisabledHandshakeTooltip = "Disabled: handshake required first";
        private const string DisabledGptTooltip = "Disabled: GPT must be read first";
        private const string DisabledPartitionTooltip = "Disabled: select a partition first";

        private List<GptPartitionModel> ActivePartitions => IsQualcommMode ? _qcPartitions : _mtkPartitions;

        private static void SetButtonState(Button? button, bool enabled, string enabledTooltip, string disabledTooltip)
        {
            if (button == null) return;
            button.IsEnabled = enabled;
            button.ToolTip = enabled ? enabledTooltip : disabledTooltip;
        }

        private string ReadInfoEnabledTooltip => IsQualcommMode
            ? "Read Info: read Qualcomm EDL hardware info through Sahara/Firehose"
            : "Read Info: read MediaTek BROM hardware info";

        private string FlashEnabledTooltip => IsQualcommMode
            ? "Flash: flash Qualcomm firmware from rawprogram XML"
            : "Flash: flash MediaTek firmware from scatter file";

        private void RefreshStatusCard()
        {
            if (!_moduleConnected)
            {
                if (TxtStatusPort != null) TxtStatusPort.Text = "Port: —";
                if (TxtStatusDevice != null) TxtStatusDevice.Text = "Device: —";
                if (TxtStatusLoader != null) TxtStatusLoader.Text = IsQualcommMode ? "Loader: —" : "DA: —";
                if (TxtStatusState != null) TxtStatusState.Text = "Status: 🔴";
                if (TxtStatusMessage != null) { TxtStatusMessage.Text = string.Empty; TxtStatusMessage.ToolTip = null; }
                return;
            }
            if (TxtStatusPort != null)
            {
                string port = GetActivePortText();
                TxtStatusPort.Text = $"Port: {(string.IsNullOrWhiteSpace(port) ? "—" : port)}";
            }
            if (TxtStatusDevice != null)
            {
                string dev = string.IsNullOrWhiteSpace(_moduleDeviceLabel) ? "—" : _moduleDeviceLabel;
                TxtStatusDevice.Text = $"Device: {dev}";
            }
            if (TxtStatusLoader != null)
            {
                string active = ActiveLoaderPath;
                string name = string.IsNullOrWhiteSpace(active) ? "—" : Path.GetFileName(FullPathOf(active));
                if (string.IsNullOrWhiteSpace(name)) name = "—";
                TxtStatusLoader.Text = IsQualcommMode ? $"Loader: {name}" : $"DA: {name}";
            }
            if (TxtStatusState != null)
            {
                TxtStatusState.Text = $"Status: {(_moduleConnected ? "🟢" : "🔴")}";
            }
        }

        /// <summary>True while the Qualcomm/MediaTek module view is open. Background device detection must not switch the engine then.</summary>
        private bool IsModuleEngineTabActive => ViewMtk != null && ViewMtk.Visibility == Visibility.Visible;

        private string ActiveLoaderPath => IsQualcommMode
            ? (TxtQcLoaderPath?.Text?.Trim() ?? string.Empty)
            : (TxtDaPath?.Text?.Trim() ?? string.Empty);

        private string GetActivePortText()
        {
            string? port = IsQualcommMode ? TxtQcConnPort?.Text : TxtPort?.Text;
            if (string.IsNullOrWhiteSpace(port)) port = TxtPort?.Text;
            return (port ?? string.Empty).Trim();
        }

        private void SetActivePortText(string port)
        {
            if (string.IsNullOrWhiteSpace(port)) return;
            if (IsQualcommMode)
            {
                if (TxtQcConnPort != null) TxtQcConnPort.Text = port;
            }
            if (TxtPort != null && !TxtPort.IsFocused) TxtPort.Text = port;
        }

        private static string FullPathOf(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return string.Empty;
            try
            {
                string cleaned = path.Trim().Trim('"').Replace('/', Path.DirectorySeparatorChar);
                return Path.GetFullPath(Path.IsPathRooted(cleaned)
                    ? cleaned
                    : Path.Combine(AppPaths.BaseDirectory, cleaned));
            }
            catch
            {
                return path.Trim();
            }
        }

        private static bool IsUnderFolder(string fullPath, string root)
        {
            if (string.IsNullOrWhiteSpace(fullPath) || string.IsNullOrWhiteSpace(root)) return false;
            string normalizedRoot = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return fullPath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Qualcomm loaders only: .elf/.mbn under resources\loaders\qualcomm. Never a MediaTek DA.</summary>
        private static bool IsQualcommLoaderFile(string? path)
        {
            string full = FullPathOf(path);
            if (string.IsNullOrWhiteSpace(full)) return false;
            if (!IsUnderFolder(full, LoaderResolver.ChipsetRoot("qualcomm"))) return false;
            string ext = Path.GetExtension(full).ToLowerInvariant();
            if (ext != ".elf" && ext != ".mbn") return false;
            string name = Path.GetFileName(full);
            return !name.EndsWith(".da", StringComparison.OrdinalIgnoreCase) &&
                   name.IndexOf("MTK_DA", StringComparison.OrdinalIgnoreCase) < 0;
        }

        /// <summary>MediaTek loaders only: .da/.bin under resources\loaders\mtk. Never a Qualcomm Firehose programmer.</summary>
        private static bool IsMtkLoaderFile(string? path)
        {
            string full = FullPathOf(path);
            if (string.IsNullOrWhiteSpace(full)) return false;
            if (!IsUnderFolder(full, LoaderResolver.ChipsetRoot("mtk"))) return false;
            string ext = Path.GetExtension(full).ToLowerInvariant();
            if (ext == ".elf" || ext == ".mbn") return false;
            if (ext != ".da" && ext != ".bin") return false;
            string name = Path.GetFileName(full);
            return name.IndexOf("firehose", StringComparison.OrdinalIgnoreCase) < 0 &&
                   name.IndexOf("prog_", StringComparison.OrdinalIgnoreCase) != 0;
        }

        private static string ResolveDefaultQualcommLoader()
        {
            string root = LoaderResolver.ChipsetRoot("qualcomm");
            if (!Directory.Exists(root)) return string.Empty;
            try
            {
                var files = Directory.GetFiles(root, "*.*", SearchOption.AllDirectories)
                    .Where(f =>
                    {
                        string ext = Path.GetExtension(f).ToLowerInvariant();
                        return ext == ".elf" || ext == ".mbn";
                    })
                    .ToArray();
                var preferred = files
                    .Where(f =>
                    {
                        string n = Path.GetFileName(f).ToLowerInvariant();
                        return n.Contains("firehose") || n.Contains("fhprg");
                    })
                    .OrderByDescending(f => Path.GetFileName(f).IndexOf("prog_firehose", StringComparison.OrdinalIgnoreCase) >= 0)
                    .ThenBy(f => f.Length)
                    .ToArray();
                return preferred.FirstOrDefault() ?? files.OrderBy(f => f.Length).FirstOrDefault() ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private string ResolveDefaultMtkLoader()
        {
            string root = LoaderResolver.ChipsetRoot("mtk");
            if (!Directory.Exists(root)) return string.Empty;
            try
            {
                string brandDaDir = Path.Combine(root, "brand_da");
                if (Directory.Exists(brandDaDir))
                {
                    var das = Directory.GetFiles(brandDaDir, "*.da", SearchOption.TopDirectoryOnly);
                    if (das.Length > 0)
                    {
                        string brand = (_currentSelectedBrand ?? string.Empty).Trim().ToUpperInvariant();
                        string brandKey = brand.Contains("XIAOMI") || brand.Contains("REDMI") || brand.Contains("POCO") ? "XIAOMI"
                            : brand.Contains("OPPO") ? "OPPO"
                            : brand.Contains("REALME") ? "REALME"
                            : brand.Contains("VIVO") || brand.Contains("IQOO") ? "VIVO"
                            : brand.Contains("SAMSUNG") ? "samsung"
                            : brand.Contains("MOTOROLA") ? "MOTOROLA"
                            : brand.Contains("INFINIX") || brand.Contains("TECNO") || brand.Contains("ITEL") ? "INFINIX_TECNO"
                            : brand.Contains("HUAWEI") || brand.Contains("HONOR") ? "HUAWEI_HONOR"
                            : string.Empty;
                        if (!string.IsNullOrEmpty(brandKey))
                        {
                            var brandMatch = das.FirstOrDefault(f =>
                                Path.GetFileNameWithoutExtension(f).Equals(brandKey, StringComparison.OrdinalIgnoreCase));
                            if (!string.IsNullOrEmpty(brandMatch)) return brandMatch;
                        }
                        var generic = das.FirstOrDefault(f =>
                            Path.GetFileNameWithoutExtension(f).Equals("MTK", StringComparison.OrdinalIgnoreCase));
                        if (!string.IsNullOrEmpty(generic)) return generic;
                        return das.OrderBy(f => f.Length).First();
                    }
                }

                var anyDa = Directory.GetFiles(root, "*.da", SearchOption.AllDirectories);
                if (anyDa.Length > 0) return anyDa.OrderBy(f => f.Length).First();

                var fallbackBin = new[] { "MTK_DA_V6.bin", "MTK_DA_V5.bin", "MTK_AllInOne_DA_2625.bin" }
                    .Select(n => Path.Combine(root, n))
                    .FirstOrDefault(File.Exists);
                return fallbackBin ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private string EnsureQualcommLoaderSelected()
        {
            string current = TxtQcLoaderPath?.Text?.Trim() ?? string.Empty;
            if (IsQualcommLoaderFile(current)) return FullPathOf(current);
            string resolved = ResolveDefaultQualcommLoader();
            if (TxtQcLoaderPath != null)
            {
                TxtQcLoaderPath.Text = resolved;
                TxtQcLoaderPath.ToolTip = string.IsNullOrWhiteSpace(resolved) ? "No Qualcomm loader found in resources/loaders/qualcomm" : resolved;
            }
            return resolved;
        }

        private string EnsureMtkLoaderSelected()
        {
            string current = TxtDaPath?.Text?.Trim() ?? string.Empty;
            if (IsMtkLoaderFile(current))
            {
                if (string.IsNullOrWhiteSpace(TxtMtkDaPath?.Text)) SetMtkDaDisplay(FullPathOf(current));
                return FullPathOf(current);
            }
            string resolved = ResolveDefaultMtkLoader();
            if (!string.IsNullOrWhiteSpace(resolved) && IsMtkLoaderFile(resolved))
            {
                SetMtkDaDisplay(FullPathOf(resolved));
                return FullPathOf(resolved);
            }
            return string.Empty;
        }

        private void ClearMtkLoaderDisplayFields()
        {
            if (TxtMtkDaPath != null) { TxtMtkDaPath.Text = string.Empty; TxtMtkDaPath.ToolTip = null; }
            if (TxtMtkDaAutoBadge != null) TxtMtkDaAutoBadge.Visibility = Visibility.Collapsed;
            if (TxtMtkPreloaderPath != null) { TxtMtkPreloaderPath.Text = string.Empty; TxtMtkPreloaderPath.ToolTip = null; }
            if (TxtMtkPreloaderBadge != null) TxtMtkPreloaderBadge.Visibility = Visibility.Collapsed;
            if (TxtMtkStatusDa != null) TxtMtkStatusDa.Text = "DA: —";
            if (TxtMtkStatusPreloader != null) TxtMtkStatusPreloader.Text = "Preloader: —";
        }

        private bool EnsureActiveLoaderForEngine(out string loaderPath, string action)
        {
            loaderPath = FullPathOf(ActiveLoaderPath);
            if (IsQualcommMode)
            {
                if (!IsQualcommLoaderFile(loaderPath) || !File.Exists(loaderPath))
                {
                    AppendLog($"[-] No Qualcomm Firehose programmer selected (.elf/.mbn from resources/loaders/qualcomm). {action} aborted.");
                    return false;
                }
            }
            else
            {
                if (!IsMtkLoaderFile(loaderPath) || !File.Exists(loaderPath))
                {
                    AppendLog($"[-] No MediaTek DA selected (.da from resources/loaders/mtk). {action} aborted.");
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Qualcomm EDL connect with real Sahara IDs. The flow itself is in
        /// <see cref="QcEdlConnectFlow"/>; this method wires in the native calls.
        /// </summary>
        private (bool ok, string usedPath) ConnectQualcommEdlCore(
            string port,
            string? manualProgrammer,
            bool allowManual,
            Action<string> log)
        {
            var ops = new QcEdlConnectFlow.Ops
            {
                SaharaConnect = p =>
                {
                    var pk = new StringBuilder(128);
                    bool ok = BSLabBridge.BSLab_QC_SaharaConnect(p, out uint hwId, out uint oemId, out uint modelId, pk, pk.Capacity);
                    return (ok, hwId, oemId, modelId, pk.ToString());
                },
                ResolveProgrammer = (hwHex, oemHex, modelHex, pkHash, storage) =>
                {
                    bool ok = LoaderResolver.TryResolveQualcommProgrammer(hwHex, oemHex, modelHex, pkHash, storage, out string path, out string reason);
                    return (ok, path, reason);
                },
                BootFirehose = path => BSLabBridge.BSLab_QC_BootFirehose(path, _progressCallback),
                CloseSession = () => BSLabBridge.BSLab_QC_CloseSession(),
                FullPathOf = FullPathOf,
                IsLoaderFile = IsQualcommLoaderFile,
                FileExists = File.Exists
            };

            var result = QcEdlConnectFlow.Connect(port, manualProgrammer, allowManual, log, ops);
            return (result.Ok, result.UsedPath);
        }

        private Task<(bool ok, string usedPath)> ConnectQualcommEdlAsync(
            string port,
            string? manualProgrammer,
            bool allowManual,
            Action<string> log)
        {
            return Task.Run(() => ConnectQualcommEdlCore(port, manualProgrammer, allowManual, log));
        }

        private void SetQcLoaderDisplay(string path)
        {
            if (!string.IsNullOrWhiteSpace(path) && !IsQualcommLoaderFile(path))
            {
                AppendLog("[-] Rejected non-Qualcomm loader. Select a Firehose programmer (.elf/.mbn) from resources/loaders/qualcomm.");
                return;
            }
                            if (TxtQcLoaderPath != null)
                {
                    TxtQcLoaderPath.Text = string.IsNullOrWhiteSpace(path) ? string.Empty : FullPathOf(path);
                    TxtQcLoaderPath.ToolTip = string.IsNullOrWhiteSpace(path) ? null : FullPathOf(path);
                }
                if (TxtDaPath != null && IsQualcommMode)
                {
                    TxtDaPath.Text = string.IsNullOrWhiteSpace(path) ? string.Empty : FullPathOf(path);
                }
                RefreshStatusCard();
            }

        /// <summary>Applies the active engine UI: dedicated Advanced panels, dedicated loader and dedicated partition data.</summary>
        private void ApplyPlatformSeparationState()
        {
            bool qc = IsQualcommMode;

            if (_lastStatusMode != qc)
            {
                _lastStatusMode = qc;
                _moduleConnected = false;
                _moduleDeviceLabel = "—";
                if (TxtStatusMessage != null) { TxtStatusMessage.Text = string.Empty; TxtStatusMessage.ToolTip = null; }
            }

            if (PanelQcAdvanced != null) PanelQcAdvanced.Visibility = qc ? Visibility.Visible : Visibility.Collapsed;
            if (PanelMtkAdvanced != null) PanelMtkAdvanced.Visibility = qc ? Visibility.Collapsed : Visibility.Visible;

            if (qc)
            {
                string loader = EnsureQualcommLoaderSelected();
                if (TxtDaPath != null) TxtDaPath.Text = loader;
                ClearMtkLoaderDisplayFields();
                if (TxtQcPlatformInfo != null) TxtQcPlatformInfo.Text = "Platform: Qualcomm Snapdragon (EDL 9008)";
                if (TxtMtkStatusPreloader != null) TxtMtkStatusPreloader.Text = "Mode: EDL 9008";
                if (TxtMtkStatusDa != null) TxtMtkStatusDa.Text = $"Loader: {(string.IsNullOrWhiteSpace(loader) ? "—" : Path.GetFileName(loader))}";
                if (BtnMtkAutoDetect != null) BtnMtkAutoDetect.ToolTip = "Auto-Detect: find a Qualcomm EDL 9008 device (VID_05C6 PID_9008)";
            }
            else
            {
                string da = EnsureMtkLoaderSelected();
                if (TxtQcLoaderPath != null) { TxtQcLoaderPath.Text = string.Empty; TxtQcLoaderPath.ToolTip = null; }
                if (TxtDaPath != null) TxtDaPath.Text = da;
                if (TxtQcRawprogramPath != null) TxtQcRawprogramPath.Text = string.Empty;
                if (TxtMtkStatusPreloader != null)
                {
                    string pre = TxtMtkPreloaderPath?.Text?.Trim() ?? string.Empty;
                    TxtMtkStatusPreloader.Text = $"Preloader: {(string.IsNullOrWhiteSpace(pre) ? "—" : Path.GetFileName(pre))}";
                }
                if (TxtMtkStatusDa != null) TxtMtkStatusDa.Text = $"DA: {(string.IsNullOrWhiteSpace(da) ? "—" : Path.GetFileName(da))}";
                if (TxtSelectedModelInfo != null && !TxtSelectedModelInfo.Text.Contains("MediaTek", StringComparison.OrdinalIgnoreCase))
                {
                    TxtSelectedModelInfo.Text = "Platform: MediaTek (MTK)";
                }
                if (BtnMtkAutoDetect != null) BtnMtkAutoDetect.ToolTip = "Auto-Detect: find a MediaTek BROM device (VID_0E8D)";
            }

            // Disabled buttons always explain why they are disabled.
            SetButtonState(BtnMtkReadInfo, BtnMtkReadInfo?.IsEnabled == true, ReadInfoEnabledTooltip, DisabledHandshakeTooltip);
            SetButtonState(BtnMtkFlash, BtnMtkFlash?.IsEnabled == true, FlashEnabledTooltip, DisabledGptTooltip);

            RefreshStatusCard();
            RefreshPlatformPartitions();
            if (ViewUatPartition != null && ViewUatPartition.Visibility == Visibility.Visible)
            {
                SyncPartitionDoctorToPlatform();
            }
        }

        private void RefreshPlatformPartitions()
        {
            var list = ActivePartitions;
            if (GridPartitions != null)
            {
                GridPartitions.ItemsSource = null;
                GridPartitions.ItemsSource = list;
            }
            if (TxtPartCount != null)
            {
                TxtPartCount.Text = $" ({list.Count} Partitions Loaded)";
            }
            if (TxtPartSource != null)
            {
                TxtPartSource.Text = IsUnisocMode ? "Source: Unisoc loader table" : (IsQualcommMode ? "Source: Qualcomm Firehose GPT" : "Source: MediaTek DA GPT");
            }
            SetMtkGptReady(list.Count > 0);
            UpdateMtkPartitionActionState();
        }

        private void SyncPartitionDoctorToPlatform()
        {
            var active = ActivePartitions;
            _autoHubPartitions.Clear();
            _autoHubPartitions.AddRange(active);
            if (GridAutoHubPartitions != null)
            {
                GridAutoHubPartitions.ItemsSource = null;
                GridAutoHubPartitions.ItemsSource = _autoHubPartitions;
            }
            if (TxtPartSourceUat != null)
            {
                TxtPartSourceUat.Text = IsUnisocMode ? "Source: Unisoc loader table" : (IsQualcommMode ? "Source: Qualcomm Firehose GPT" : "Source: MediaTek DA GPT");
            }
            UpdateAutoHubPartCount();
        }

        private void StorePartitionsForEngine(bool qualcomm, IEnumerable<GptPartitionModel> items)
        {
            var target = qualcomm ? _qcPartitions : _mtkPartitions;
            target.Clear();
            target.AddRange(items);
            if (qualcomm == IsQualcommMode)
            {
                RefreshPlatformPartitions();
                if (ViewUatPartition != null && ViewUatPartition.Visibility == Visibility.Visible)
                {
                    SyncPartitionDoctorToPlatform();
                }
            }
        }

        // ------------------------------------------------------------------
        // Platform detection (VID/PID based)
        // ------------------------------------------------------------------

        private static string? ExtractPortFromText(string text)
        {
            var m = Regex.Match(text ?? string.Empty, @"COM\d+", RegexOptions.IgnoreCase);
            return m.Success ? m.Value.ToUpperInvariant() : null;
        }

        private static string? FindPortByPnp(Func<string, string, bool> predicate)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT Name, PNPDeviceID FROM Win32_PnPEntity");
                foreach (ManagementObject obj in searcher.Get())
                {
                    string name = obj["Name"]?.ToString() ?? string.Empty;
                    string pnp = (obj["PNPDeviceID"]?.ToString() ?? string.Empty).ToUpperInvariant();
                    if (!predicate(name, pnp)) continue;
                    string? port = ExtractPortFromText(name);
                    if (!string.IsNullOrWhiteSpace(port)) return port;
                }
            }
            catch { }
            return null;
        }

        private static string? FindQualcommEdlPort()
        {
            return FindPortByPnp((name, pnp) =>
                (pnp.Contains("VID_05C6") && pnp.Contains("PID_9008")) ||
                (name.IndexOf("QDLOADER", StringComparison.OrdinalIgnoreCase) >= 0 && name.IndexOf("9008", StringComparison.OrdinalIgnoreCase) >= 0) ||
                (name.IndexOf("QUSB_BULK", StringComparison.OrdinalIgnoreCase) >= 0 && name.IndexOf("COM", StringComparison.OrdinalIgnoreCase) >= 0));
        }

        private static string? FindMtkBromPort()
        {
            return FindPortByPnp((name, pnp) =>
                pnp.Contains("VID_0E8D") && name.IndexOf("COM", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private async Task RunPlatformAutoDetectAsync()
        {
            if (IsQualcommMode)
            {
                AppendLog("[QC] Auto-detecting Qualcomm EDL 9008 device (VID_05C6 PID_9008)...");
                string? port = FindQualcommEdlPort();
                if (string.IsNullOrEmpty(port))
                {
                    AppendLog("No Qualcomm device detected. Connect in EDL 9008 mode.");
                    UpdateMtkStatus("Status: [ERROR] | No Qualcomm device detected. Connect in EDL 9008 mode.");
                    SetMtkConnStatus(false);
                    return;
                }

                SetActivePortText(port);
                _moduleDeviceLabel = "Qualcomm EDL 9008";
                string loader = EnsureQualcommLoaderSelected();
                SetMtkConnStatus(true);
                if (TxtMtkDeviceInfo != null) TxtMtkDeviceInfo.Text = $"Device: Qualcomm EDL 9008 | Port: {port} | Mode: EDL 9008";
                if (TxtMtkStatusDa != null) TxtMtkStatusDa.Text = $"Loader: {(string.IsNullOrWhiteSpace(loader) ? "—" : Path.GetFileName(loader))}";
                UpdateMtkStatus($"Status: [READY] | Device: Qualcomm EDL 9008 | Loader: {(string.IsNullOrWhiteSpace(loader) ? "—" : Path.GetFileName(loader))}");
                SetMtkHandshakeReady();
                AppendLog($"[QC] Auto-Detected: Qualcomm EDL 9008 on {port}, Firehose: {(string.IsNullOrWhiteSpace(loader) ? "—" : Path.GetFileName(loader))}.");
                await Task.CompletedTask;
                return;
            }

            AppendLog("[MTK] Auto-detecting MediaTek BROM device (VID_0E8D)...");
            string? mtkPort = FindMtkBromPort();
            if (string.IsNullOrEmpty(mtkPort))
            {
                AppendLog("No MediaTek device detected. Connect in BROM/Preloader mode.");
                UpdateMtkStatus("Status: [ERROR] | No MediaTek device detected. Connect in BROM/Preloader mode.");
                SetMtkConnStatus(false);
                return;
            }

            SetActivePortText(mtkPort);
            ushort hwCode = 0;
            await Task.Run(() =>
            {
                try { BSLabBridge.BSLab_MTK_SyncHandshake(mtkPort, 1500, out hwCode); }
                catch { hwCode = 0; }
            });

            string chipId = hwCode != 0 ? $"0x{hwCode:X4}" : "GENERIC";
            string chipset = hwCode switch
            {
                0x6768 => "MT6768", 0x6765 => "MT6765", 0x6761 => "MT6761", 0x6833 => "MT6833",
                0x6877 => "MT6877", 0x6771 => "MT6771", 0x6785 => "MT6785", 0x6779 => "MT6779",
                0x6739 => "MT6739", 0 => "MediaTek BROM", _ => $"MT{hwCode:X4}"
            };
            _moduleDeviceLabel = chipset;
            SetMtkChipsetInfo(chipset);
            SetMtkConnStatus(true);

            string brand = CmbBrandSelector?.Text ?? _currentSelectedBrand ?? "GENERIC";
            string model = CmbModelSelector?.Text ?? _currentSelectedModel ?? "";
            string resolved = LoaderResolver.ResolveMtkDa(chipId, string.IsNullOrWhiteSpace(brand) ? "GENERIC" : brand);
            if (string.IsNullOrWhiteSpace(resolved) || !IsMtkLoaderFile(resolved)) resolved = ResolveDefaultMtkLoader();
            string daFile = string.Empty;
            if (!string.IsNullOrWhiteSpace(resolved) && IsMtkLoaderFile(resolved))
            {
                resolved = FullPathOf(resolved);
                daFile = Path.GetFileName(resolved);
                SetMtkDaDisplay(resolved);
                PreviewMtkDa(resolved);
            }
            string preloader = ResolveMtkPreloaderPath(brand, model);
            if (!string.IsNullOrWhiteSpace(preloader) && File.Exists(preloader)) SetMtkPreloaderDisplay(preloader);

            if (TxtMtkDeviceInfo != null)
            {
                TxtMtkDeviceInfo.Text = $"Device: {chipset} | Port: {mtkPort} | Mode: {(RbMtkPreloader?.IsChecked == true ? "Preloader" : "BROM")}";
            }
            UpdateMtkStatus($"Status: [READY] | Device: {chipset} | DA: {(string.IsNullOrEmpty(daFile) ? "—" : daFile)}");
            SetMtkHandshakeReady();
            AppendLog($"[MTK] Auto-Detected: {chipset} on {mtkPort}, DA: {(string.IsNullOrEmpty(daFile) ? "—" : daFile)}.");
        }

        // ------------------------------------------------------------------
        // Qualcomm Advanced Mode handlers (dedicated XML/rawprogram flash)
        // ------------------------------------------------------------------

        private void OnQcBrowseRawprogramClicked(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select Qualcomm rawprogram XML",
                Filter = "XML files (*.xml)|*.xml|All Files (*.*)|*.*"
            };
            if (dlg.ShowDialog() == true && TxtQcRawprogramPath != null)
            {
                TxtQcRawprogramPath.Text = dlg.FileName;
                AppendLog($"[QC] Rawprogram XML selected: {Path.GetFileName(dlg.FileName)}");
                string? dir = Path.GetDirectoryName(dlg.FileName);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    string patch = Path.Combine(dir, "patch0.xml");
                    if (File.Exists(patch))
                    {
                        AppendLog($"[QC] Patch XML found in same folder: {Path.GetFileName(patch)}");
                    }
                }
            }
        }

        private async void OnQcFlashFirmwareClicked(object sender, RoutedEventArgs e)
        {
            if (!IsQualcommMode)
            {
                AppendLog("[-] Qualcomm XML flash is only available on the Qualcomm tab.");
                return;
            }

            string port = GetActivePortText();
            string loader = ActiveLoaderPath;
            string rawprogram = TxtQcRawprogramPath?.Text?.Trim() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(port) || !port.StartsWith("COM", StringComparison.OrdinalIgnoreCase))
            {
                AppendLog("No Qualcomm device detected. Connect in EDL 9008 mode.");
                return;
            }
            if (!IsQualcommLoaderFile(loader) || !File.Exists(FullPathOf(loader)))
            {
                AppendLog("[-] No Qualcomm Firehose programmer selected. Browse a .elf/.mbn from resources/loaders/qualcomm. Nothing was flashed.");
                return;
            }
            if (string.IsNullOrWhiteSpace(rawprogram) || !File.Exists(rawprogram))
            {
                AppendLog("[-] No rawprogram XML selected. Browse rawprogram0.xml first. Nothing was flashed.");
                return;
            }

            AppendLog("[QC] Flash (XML/rawprogram) is not wired to the native engine in this build. Nothing was written.");
            AppendLog("[QC] Use Partition Manager or per-partition write for Qualcomm EDL operations.");
            await Task.CompletedTask;
        }
    }
}
