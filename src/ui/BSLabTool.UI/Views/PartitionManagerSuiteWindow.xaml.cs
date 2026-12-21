using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using BSLabTool.UI.Native;
using BSLabTool.UI.Services;

namespace BSLabTool.UI.Views
{
    public partial class PartitionManagerSuiteWindow : Window
    {
        private readonly ObservableCollection<GptPartitionItem> _allPartitions = new();
        private readonly ObservableCollection<GptPartitionItem> _filteredPartitions = new();
        private readonly BSLabProgressCallback _progressCallback;

        private string? _loaderPath;
        private bool _busy;

        public PartitionManagerSuiteWindow()
            : this(string.Empty, false, false, null)
        {
        }

        public PartitionManagerSuiteWindow(string? initialPort, bool isQualcomm, string? loaderPath)
            : this(initialPort, isQualcomm, false, loaderPath)
        {
        }

        public PartitionManagerSuiteWindow(string? initialPort, bool isQualcomm, bool isUnisoc, string? loaderPath)
        {
            InitializeComponent();
            _progressCallback = OnNativeProgress;
            GridPartitions.ItemsSource = _filteredPartitions;

            _loaderPath = !string.IsNullOrWhiteSpace(loaderPath) && File.Exists(loaderPath) ? loaderPath : null;
            if (_loaderPath != null)
                TxtLoaderName.Text = Path.GetFileName(_loaderPath);

            CmbPlatform.SelectedIndex = isUnisoc ? 2 : (isQualcomm ? 1 : 0);
            RefreshPorts(initialPort);

            AppendLog("[*] BS LAB TOOL™ PRO — ADVANCED GPT PARTITION ENGINE (LIVE)");
            AppendLog("[*] Select platform, COM port and DA/programmer, then READ GPT TABLE.");
            AppendLog("[*] Dump/flash/erase talk directly to the device through BSLabCore.dll.");
            if (CmbPort.Items.Count == 0)
                AppendLog("[!] No COM port found. Connect the device in BROM/EDL mode and click ⟳.");
            UpdateStats();
        }

        private void OnPlatformSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsLoaded) return;
            _allPartitions.Clear();
            _filteredPartitions.Clear();
            UpdateStats();
            if (_loaderPath != null)
            {
                string ext = Path.GetExtension(_loaderPath).ToLowerInvariant();
                bool valid = IsUnisoc
                    ? ext == ".pac"
                    : IsQualcomm
                        ? (ext == ".elf" || ext == ".mbn")
                        : (ext == ".da" || ext == ".bin");
                if (!valid)
                {
                    _loaderPath = null;
                    TxtLoaderName.Text = "no loader";
                    AppendLog("[*] Loader cleared: it does not belong to the selected platform.");
                }
            }
            AppendLog($"[*] Platform switched: {PlatformName}. Partition list cleared.");
        }

        private bool IsQualcomm => CmbPlatform.SelectedIndex == 1;

        private bool IsUnisoc => CmbPlatform.SelectedIndex == 2;

        private string PlatformName => IsQualcomm
            ? "Qualcomm EDL"
            : IsUnisoc ? "Unisoc BROM / FDL" : "MediaTek BROM / DA";

        private string CurrentPort => (CmbPort.Text ?? string.Empty).Trim();

        // ────────────────────────────────────────────────────────────────
        // Connection helpers
        // ────────────────────────────────────────────────────────────────

        private void RefreshPorts(string? preferred = null)
        {
            var ports = MainWindow.GetSystemSerialPorts();
            string current = string.IsNullOrWhiteSpace(preferred) ? (CmbPort.Text ?? string.Empty) : preferred!;

            CmbPort.Items.Clear();
            foreach (var p in ports)
                CmbPort.Items.Add(p);

            if (!string.IsNullOrWhiteSpace(current) && ports.Contains(current, StringComparer.OrdinalIgnoreCase))
                CmbPort.Text = current;
            else if (!string.IsNullOrWhiteSpace(current))
                CmbPort.Text = current;
            else if (ports.Length > 0)
                CmbPort.Text = ports[0];

            AppendLog($"[*] COM ports: {(ports.Length == 0 ? "none detected" : string.Join(", ", ports))}");
        }

        private void OnRefreshPortsClicked(object sender, RoutedEventArgs e) => RefreshPorts();

        private void OnBrowseLoaderClicked(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = IsQualcomm
                    ? "Select Qualcomm Firehose Programmer (.mbn / .elf)"
                    : IsUnisoc
                        ? "Select Unisoc PAC firmware (.pac) — it holds FDL1 and FDL2"
                        : "Select MediaTek Download Agent (.bin / .da)",
                Filter = IsUnisoc
                    ? "PAC firmware (*.pac)|*.pac|All Files (*.*)|*.*"
                    : IsQualcomm
                        ? "Qualcomm Firehose (*.mbn;*.elf)|*.mbn;*.elf"
                        : "MediaTek DA (*.da;*.bin)|*.da;*.bin"
            };

            if (dlg.ShowDialog() == true)
            {
                string ext = Path.GetExtension(dlg.FileName).ToLowerInvariant();
                bool valid = IsUnisoc ? ext == ".pac" : IsQualcomm ? (ext == ".mbn" || ext == ".elf") : (ext == ".da" || ext == ".bin");
                if (!valid)
                {
                    AppendLog("[-] Rejected loader: wrong engine file type for " + PlatformName + ".");
                    return;
                }
                _loaderPath = dlg.FileName;
                TxtLoaderName.Text = Path.GetFileName(dlg.FileName);
                AppendLog($"[*] Loader selected: {dlg.FileName}");
            }
        }

        private bool RequirePort(out string port)
        {
            port = CurrentPort;
            if (!string.IsNullOrWhiteSpace(port))
                return true;

            AppendLog("[-] No COM port selected. Click ⟳ and pick the device port.");
            MessageBox.Show(
                "Select the device COM port first (click ⟳ to refresh).",
                "No Port Selected",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return false;
        }

        private bool RequireLoader()
        {
            if (!string.IsNullOrWhiteSpace(_loaderPath) && File.Exists(_loaderPath))
                return true;

            AppendLog(IsQualcomm
                ? "[-] No Firehose programmer selected. Click 'Loader…' and pick a .mbn/.elf."
                : IsUnisoc
                    ? "[-] No PAC firmware selected. Click 'Loader…' and pick a .pac: FDL1/FDL2 live inside it."
                    : "[-] No Download Agent selected. Click 'Loader…' and pick a DA (.bin/.da).");

            MessageBox.Show(
                IsQualcomm
                    ? "Select a Qualcomm Firehose programmer (.mbn / .elf) first."
                    : IsUnisoc
                        ? "Select the Unisoc PAC firmware (.pac) first."
                        : "Select a MediaTek Download Agent (DA) first.",
                "Loader Required",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return false;
        }

        private async Task<bool> EnsureMtkReadyAsync(string port)
        {
            if (!RequireLoader())
                return false;

            SetProgress(5, "Syncing BROM and streaming Download Agent...");
            bool ok = await Task.Run(() =>
            {
                try { return BSLabBridge.BSLab_MTK_LoadDA(port, _loaderPath!, _progressCallback); }
                catch { return false; }
            });

            if (!ok)
            {
                SetProgress(0, "DA load failed");
                AppendLog("[-] DA load / BROM sync failed. Check cable, driver, port and DA file.");
                return false;
            }

            // Prime the cached GPT so flash bounds and partition names are authoritative.
            await Task.Run(() =>
            {
                try
                {
                    var sb = new StringBuilder(262144);
                    BSLabBridge.BSLab_MTK_ReadGPT(port, sb, sb.Capacity, out _);
                }
                catch { }
            });

            return true;
        }

        private async Task<bool> EnsureQcReadyAsync(string port)
        {
            if (!RequireLoader())
                return false;

            SetProgress(5, "Sahara handshake and Firehose injection...");
            bool ok = await Task.Run(() =>
            {
                try { return BSLabBridge.BSLab_QC_ConnectEDL(port, _loaderPath!, _progressCallback); }
                catch { return false; }
            });

            if (!ok)
            {
                SetProgress(0, "EDL connect failed");
                AppendLog("[-] Qualcomm EDL connect failed (Sahara/Firehose). Device must be in 9008 mode.");
                return false;
            }

            return true;
        }

        private async Task<bool> EnsureUnisocReadyAsync(string port)
        {
            if (!RequireLoader())
                return false;

            SetProgress(5, "Unisoc BROM sync 0x7E and FDL1/FDL2 load...");
            bool ok = await Task.Run(() =>
            {
                try { return BSLabBridge.BSLab_Unisoc_Connect(port, _loaderPath!, _progressCallback, 115200); }
                catch (EntryPointNotFoundException)
                {
                    AppendLogThreadSafe("[-] The installed BSLabCore.dll has no Unisoc connect export; rebuild the native engine.");
                    return false;
                }
                catch { return false; }
            });

            if (!ok)
            {
                SetProgress(0, "Unisoc connect failed");
                AppendLog("[-] Unisoc BROM/FDL connect failed. Check the cable, the WinUSB driver for VID_1782, the port and the PAC.");
                return false;
            }

            return true;
        }

        // ────────────────────────────────────────────────────────────────
        // Window chrome
        // ────────────────────────────────────────────────────────────────

        private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
                DragMove();
        }

        private void OnMinimizeClicked(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void OnCloseClicked(object sender, RoutedEventArgs e) => Close();

        private void AppendLog(string message)
        {
            TxtLog.AppendText($"{message}\n");
            TxtLog.ScrollToEnd();
        }

        private void AppendLogThreadSafe(string message)
        {
            try
            {
                if (!Dispatcher.CheckAccess())
                {
                    Dispatcher.BeginInvoke(new Action(() => AppendLog(message)));
                    return;
                }
                AppendLog(message);
            }
            catch { }
        }

        private void SetProgress(double pct, string status)
        {
            try
            {
                if (!Dispatcher.CheckAccess())
                {
                    Dispatcher.BeginInvoke(new Action(() => SetProgress(pct, status)));
                    return;
                }
                ProgressTask.Value = Math.Clamp(pct, 0, 100);
                TxtStatus.Text = status;
            }
            catch { }
        }

        private void OnNativeProgress(int overallPct, int filePct, string partName, string statusText)
        {
            try
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    ProgressTask.Value = Math.Clamp(overallPct, 0, 100);
                    TxtStatus.Text = string.IsNullOrEmpty(partName) ? statusText : $"{partName}: {statusText}";
                    if (!string.IsNullOrEmpty(statusText) && statusText.Contains("MB/s"))
                        TxtSpeed.Text = statusText;
                }));
            }
            catch { }
        }

        private void UpdateStats()
        {
            int total = _allPartitions.Count;
            int selected = _allPartitions.Count(p => p.IsSelected);
            TxtPartitionStats.Text = $"PARTITIONS: {total} | SELECTED: {selected}";
        }

        // ────────────────────────────────────────────────────────────────
        // GPT scan
        // ────────────────────────────────────────────────────────────────

        private async void OnScanGptClicked(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            if (!RequirePort(out string port)) return;

            _busy = true;
            try
            {
                bool isQc = IsQualcomm;
                bool isUnisoc = IsUnisoc;
                AppendLog($"\n[*] Reading live partition table from {port} ({PlatformName})...");

                if (isUnisoc)
                {
                    if (!await EnsureUnisocReadyAsync(port)) return;
                    SetProgress(30, "Reading the device partition table (0x2D)...");
                }
                else
                {
                    SetProgress(15, "Reading GPT header (LBA 1)...");
                }

                string json = string.Empty;
                int count = 0;
                bool ok = false;

                string pacPath = _loaderPath ?? string.Empty;
                await Task.Run(() =>
                {
                    try
                    {
                        var sb = new StringBuilder(262144);
                        ok = isUnisoc
                            ? BSLabBridge.BSLab_Unisoc_ReadGPT(port, pacPath, sb, sb.Capacity, out count, _progressCallback)
                            : isQc
                                ? BSLabBridge.BSLab_QC_ReadGPT(port, sb, sb.Capacity, out count)
                                : BSLabBridge.BSLab_MTK_ReadGPT(port, sb, sb.Capacity, out count);
                        json = sb.ToString();
                    }
                    catch (Exception ex)
                    {
                        AppendLogThreadSafe($"[-] GPT read exception: {ex.Message}");
                        ok = false;
                    }
                });

                if (!ok || count <= 0)
                {
                    SetProgress(0, "GPT read failed");
                    AppendLog(isQc
                        ? "[-] Could not read GPT. Connect the device in EDL 9008, load a Firehose programmer and retry."
                        : isUnisoc
                            ? "[-] Could not read the partition table. Connect the device in Unisoc BROM, load the PAC and retry."
                            : "[-] Could not read GPT. Connect the device in BROM/Preloader, load a DA and retry.");
                    return;
                }

                var items = ParseGptJson(json);
                _allPartitions.Clear();
                int idx = 1;
                foreach (var item in items)
                {
                    item.Index = idx++;
                    item.PropertyChanged += (s, ev) => UpdateStats();
                    _allPartitions.Add(item);
                }

                ApplyFilter(TxtSearchFilter?.Text?.Trim() ?? string.Empty);
                UpdateStats();
                SetProgress(100, $"PARTITION SCAN COMPLETE // {_allPartitions.Count} PARTITIONS");
                AppendLog($"[+] Live partition table read OK: {_allPartitions.Count} partitions.");
                if (isUnisoc)
                {
                    AppendLog("[!] Unisoc entries that carry no UEFI GPT have a size only: start LBA, end LBA and sector count stay 0.");
                    AppendLog("[*] Dump, flash and erase use the partition name, not a sector address.");
                }
            }
            finally
            {
                _busy = false;
            }
        }

        private static List<GptPartitionItem> ParseGptJson(string json)
        {
            var list = new List<GptPartitionItem>();
            if (string.IsNullOrWhiteSpace(json))
                return list;

            try
            {
                using var doc = JsonDocument.Parse(json);

                // MediaTek and Qualcomm return a bare array. Unisoc returns an object
                // that wraps the array in "partitions".
                JsonElement array = doc.RootElement;
                if (array.ValueKind == JsonValueKind.Object)
                {
                    if (!array.TryGetProperty("partitions", out var parts) || parts.ValueKind != JsonValueKind.Array)
                        return list;
                    array = parts;
                }

                if (array.ValueKind != JsonValueKind.Array)
                    return list;

                foreach (var el in array.EnumerateArray())
                {
                    ulong start = ReadULong(el, "start_lba");
                    ulong end = ReadULong(el, "end_lba");
                    ulong sectors = ReadULong(el, "sector_count");
                    ulong bytes = ReadULong(el, "size_bytes");
                    ulong computed = end >= start ? end - start + 1 : 0;
                    string fs = ReadString(el, "filesystem");

                    list.Add(new GptPartitionItem
                    {
                        Name = ReadString(el, "name"),
                        StartLba = start,
                        EndLba = end,
                        SectorCount = sectors > 0 ? sectors : computed,
                        ByteSize = bytes > 0 ? bytes : computed * 512,
                        FileSystem = string.IsNullOrWhiteSpace(fs) ? "raw" : fs,
                        IsSelected = false
                    });
                }
            }
            catch { }

            return list;
        }

        private static ulong ReadULong(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var p))
                return 0;
            if (p.ValueKind == JsonValueKind.Number && p.TryGetUInt64(out ulong v))
                return v;
            if (p.ValueKind == JsonValueKind.String && ulong.TryParse(p.GetString(), out ulong s))
                return s;
            return 0;
        }

        private static string ReadString(JsonElement el, string name) =>
            el.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String
                ? p.GetString() ?? string.Empty
                : string.Empty;

        // ────────────────────────────────────────────────────────────────
        // Filters / selection
        // ────────────────────────────────────────────────────────────────

        private void ApplyFilter(string query)
        {
            _filteredPartitions.Clear();
            var matches = string.IsNullOrWhiteSpace(query)
                ? _allPartitions
                : _allPartitions.Where(p => p.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                                            || p.FileSystem.Contains(query, StringComparison.OrdinalIgnoreCase));

            foreach (var p in matches)
                _filteredPartitions.Add(p);

            UpdateStats();
        }

        private void OnSearchFilterChanged(object sender, TextChangedEventArgs e)
            => ApplyFilter(TxtSearchFilter.Text.Trim());

        private void OnFilterAllClicked(object sender, RoutedEventArgs e)
        {
            TxtSearchFilter.Text = string.Empty;
            ApplyFilter(string.Empty);
        }

        private void OnFilterBootClicked(object sender, RoutedEventArgs e) => FilterBy(p =>
            p.Name.Contains("boot", StringComparison.OrdinalIgnoreCase) ||
            p.Name.Contains("dtbo", StringComparison.OrdinalIgnoreCase) ||
            p.Name.Contains("recovery", StringComparison.OrdinalIgnoreCase));

        private void OnFilterSecurityClicked(object sender, RoutedEventArgs e) => FilterBy(p =>
            p.Name.Contains("nv", StringComparison.OrdinalIgnoreCase) ||
            p.Name.Contains("modemst", StringComparison.OrdinalIgnoreCase) ||
            p.Name.Contains("fsg", StringComparison.OrdinalIgnoreCase) ||
            p.Name.Contains("persist", StringComparison.OrdinalIgnoreCase) ||
            p.Name.Contains("frp", StringComparison.OrdinalIgnoreCase) ||
            p.Name.Contains("sec", StringComparison.OrdinalIgnoreCase));

        private void OnFilterSystemClicked(object sender, RoutedEventArgs e) => FilterBy(p =>
            p.Name.Contains("super", StringComparison.OrdinalIgnoreCase) ||
            p.Name.Contains("userdata", StringComparison.OrdinalIgnoreCase) ||
            p.Name.Contains("metadata", StringComparison.OrdinalIgnoreCase));

        private void FilterBy(Func<GptPartitionItem, bool> predicate)
        {
            _filteredPartitions.Clear();
            foreach (var p in _allPartitions.Where(predicate))
                _filteredPartitions.Add(p);
            UpdateStats();
        }

        private void OnSelectAllClicked(object sender, RoutedEventArgs e)
        {
            foreach (var p in _filteredPartitions) p.IsSelected = true;
            UpdateStats();
        }

        private void OnClearSelectionClicked(object sender, RoutedEventArgs e)
        {
            foreach (var p in _allPartitions) p.IsSelected = false;
            UpdateStats();
        }

        // ────────────────────────────────────────────────────────────────
        // Dump
        // ────────────────────────────────────────────────────────────────

        private async void OnDumpSelectedClicked(object sender, RoutedEventArgs e)
        {
            if (_busy) return;

            var selected = _allPartitions.Where(p => p.IsSelected).ToList();
            if (selected.Count == 0)
            {
                MessageBox.Show("Select at least one partition to dump.", "No Partition Selected",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string port = CurrentPort;
            _busy = true;
            try
            {
                bool nativeReady = false;
                bool nativeIsQc = false;
                bool nativeIsUnisoc = false;
                bool hasLoader = !string.IsNullOrWhiteSpace(_loaderPath) && File.Exists(_loaderPath);
                bool canNative = !string.IsNullOrWhiteSpace(port) && hasLoader;

                if (canNative && IsQualcomm)
                {
                    nativeReady = await EnsureQcReadyAsync(port);
                    nativeIsQc = true;
                    if (!nativeReady)
                        AppendLog("[!] Qualcomm EDL session could not start. Falling back to ADB root 'dd' pull.");
                }
                else if (canNative && IsUnisoc)
                {
                    nativeReady = await EnsureUnisocReadyAsync(port);
                    nativeIsUnisoc = true;
                    if (!nativeReady)
                        AppendLog("[!] Unisoc FDL session could not start. A Unisoc dump runs over BROM only, so no ADB fallback is tried.");
                }
                else if (canNative)
                {
                    nativeReady = await EnsureMtkReadyAsync(port);
                    if (!nativeReady)
                        AppendLog("[!] Native MTK dump could not start. Falling back to ADB 'dd' pull.");
                }
                else
                {
                    AppendLog("[*] No loader/port selected for a native dump → using ADB root 'dd' pull fallback.");
                }

                string outDir = Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory,
                    "backups", "partitions", DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                Directory.CreateDirectory(outDir);
                AppendLog($"[*] Dumping {selected.Count} partition(s) → {outDir}");

                int okCount = 0;
                int adbCount = 0;
                int index = 0;

                foreach (var part in selected)
                {
                    index++;
                    SetProgress((index - 1) * 100.0 / selected.Count, $"Dumping {part.Name}...");

                    string path = Path.Combine(outDir, $"{part.Name}.img");
                    bool dumped = false;
                    string method = string.Empty;

                    if (nativeReady && nativeIsUnisoc)
                    {
                        if (part.ByteSize == 0)
                        {
                            AppendLog($"[!] '{part.Name}' skipped: the loader reports no size, so a complete read cannot be proven.");
                        }
                        else
                        {
                            string pacPath = _loaderPath!;
                            await Task.Run(() =>
                            {
                                try
                                {
                                    dumped = BSLabBridge.BSLab_Unisoc_ReadPartition(
                                        port, pacPath, part.Name, part.ByteSize, path, _progressCallback);
                                }
                                catch (EntryPointNotFoundException)
                                {
                                    AppendLogThreadSafe("[-] The installed BSLabCore.dll has no Unisoc read export; rebuild the native engine.");
                                    dumped = false;
                                }
                                catch { dumped = false; }
                            });

                            long actual = -1;
                            try { actual = new FileInfo(path).Length; } catch { }

                            if (dumped && actual == (long)part.ByteSize)
                            {
                                method = "Unisoc FDL read (byte count matched)";
                            }
                            else
                            {
                                if (dumped)
                                    AppendLog($"[!] '{part.Name}': engine said OK but the file is {actual} bytes, expected {part.ByteSize}. Counting as FAILED.");
                                else
                                    AppendLog($"[-] Unisoc read failed for '{part.Name}'; no file was kept.");
                                dumped = false;
                            }
                        }
                    }
                    else if (nativeReady)
                    {
                        bool useQc = nativeIsQc;
                        await Task.Run(() =>
                        {
                            try
                            {
                                dumped = useQc
                                    ? BSLabBridge.BSLab_QC_ReadPartition(
                                        port, part.Name, part.StartLba, part.SectorCount, path, _progressCallback)
                                    : BSLabBridge.BSLab_MTK_DumpPartition(
                                        port, part.Name, part.StartLba, part.SectorCount, path, _progressCallback);
                            }
                            catch (EntryPointNotFoundException)
                            {
                                AppendLogThreadSafe("[-] The installed BSLabCore.dll has no Firehose read export; rebuild the native engine.");
                                dumped = false;
                            }
                            catch { dumped = false; }
                        });

                        if (dumped && File.Exists(path) && new FileInfo(path).Length > 0)
                        {
                            method = useQc ? "Native EDL (Firehose read)" : "Native BROM";
                        }
                        else
                        {
                            dumped = false;
                            AppendLog($"[!] Native dump failed for '{part.Name}'. Trying ADB 'dd' fallback...");
                        }
                    }

                    if (!dumped && !nativeIsUnisoc)
                    {
                        var adb = await TryAdbDumpAsync(part, path);
                        if (adb.Ok)
                        {
                            dumped = true;
                            method = adb.Method;
                            adbCount++;
                        }
                        else
                        {
                            AppendLog($"[-] Dump failed for '{part.Name}' (ADB): {adb.Detail}");
                        }
                    }

                    if (dumped)
                    {
                        okCount++;
                        long size = new FileInfo(path).Length;
                        string sha = await ComputeSha256Async(path);
                        AppendLog($"[+] {part.Name}.img via {method} ({size / 1024} KB)  SHA-256 {sha}");
                    }
                }

                SetProgress(100, $"DUMP COMPLETE // {okCount}/{selected.Count}");
                AppendLog($"[+] Dump finished: {okCount}/{selected.Count} saved to {outDir}" +
                          (adbCount > 0 ? $" ({adbCount} via ADB 'dd')" : string.Empty));
            }
            finally
            {
                _busy = false;
            }
        }

        // ────────────────────────────────────────────────────────────────
        // ADB 'dd' pull fallback (Qualcomm EDL, MediaTek backup path, no-loader)
        // ────────────────────────────────────────────────────────────────

        private static string ResolveAdbExecutable()
        {
            string local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "resources", "platform-tools", "adb.exe");
            if (File.Exists(local)) return local;

            string legacy = Path.Combine(AppPaths.BaseDirectory, @"resources\platform-tools\adb.exe");
            if (File.Exists(legacy)) return legacy;

            return "adb.exe";
        }

        private static async Task<(int ExitCode, string Output)> RunProcessAsync(
            string fileName, string arguments, int timeoutMs)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var proc = Process.Start(psi);
                if (proc == null)
                    return (-1, "Failed to start process.");

                var stdoutTask = proc.StandardOutput.ReadToEndAsync();
                var stderrTask = proc.StandardError.ReadToEndAsync();

                using var cts = new CancellationTokenSource(timeoutMs);
                try
                {
                    await proc.WaitForExitAsync(cts.Token);
                }
                catch (OperationCanceledException)
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    return (-1, $"Timed out after {timeoutMs / 1000}s.");
                }

                string stdout = (await stdoutTask).Trim();
                string stderr = (await stderrTask).Trim();
                return (proc.ExitCode, string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\n{stderr}".Trim());
            }
            catch (Exception ex)
            {
                return (-1, ex.Message);
            }
        }

        private static bool IsDdError(string output) =>
            output.Contains("Permission denied", StringComparison.OrdinalIgnoreCase) ||
            output.Contains("No such file", StringComparison.OrdinalIgnoreCase) ||
            output.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
            output.Contains("inaccessible", StringComparison.OrdinalIgnoreCase) ||
            output.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
            output.Contains("Timed out", StringComparison.OrdinalIgnoreCase);

        private static string Shorten(string text, int max = 160) =>
            string.IsNullOrWhiteSpace(text) ? "no output" :
            (text.Length <= max ? text.Replace('\n', ' ') : text[..max].Replace('\n', ' ') + "…");

        private async Task<(bool Ok, string Method, string Detail)> TryAdbDumpAsync(
            GptPartitionItem part, string outFilePath)
        {
            string adb = ResolveAdbExecutable();

            var (_, devices) = await RunProcessAsync(adb, "devices", 20000);
            if (devices.Contains("unauthorized", StringComparison.OrdinalIgnoreCase))
                return (false, "ADB", "device unauthorized — accept the USB debugging prompt on the phone");
            if (!devices.Contains("\tdevice", StringComparison.Ordinal))
                return (false, "ADB", "no ADB device online (USB debugging off, or phone not booted)");

            const int ddTimeoutMs = 900000;
            const int pullTimeoutMs = 900000;
            string byName = $"/dev/block/by-name/{part.Name}";
            string remote = $"/sdcard/{part.Name}.dump";
            bool usedRoot = false;

            // 1) root dd via su
            var root = await RunProcessAsync(adb, $"shell su -c 'dd if={byName} of={remote}'", ddTimeoutMs);
            string lastOutput = root.Output;
            bool ddOk = !IsDdError(root.Output);
            usedRoot = ddOk;

            // 2) plain dd (engineering/root shell builds)
            if (!ddOk)
            {
                var plain = await RunProcessAsync(adb, $"shell dd if={byName} of={remote}", ddTimeoutMs);
                ddOk = !IsDdError(plain.Output);
                lastOutput = plain.Output;
            }

            // 3) root dd into /data/local/tmp (scoped-storage devices)
            if (!ddOk)
            {
                remote = $"/data/local/tmp/{part.Name}.dump";
                var tmp = await RunProcessAsync(adb, $"shell su -c 'dd if={byName} of={remote}'", ddTimeoutMs);
                ddOk = !IsDdError(tmp.Output);
                usedRoot = ddOk;
                lastOutput = tmp.Output;
            }

            if (!ddOk)
                return (false, "ADB", $"dd failed (need root?): {Shorten(lastOutput)}");

            if (File.Exists(outFilePath))
            {
                try { File.Delete(outFilePath); } catch { }
            }

            var pull = await RunProcessAsync(adb, $"pull \"{remote}\" \"{outFilePath}\"", pullTimeoutMs);
            await RunProcessAsync(adb, $"shell rm -f \"{remote}\"", 30000);

            bool ok = File.Exists(outFilePath) && new FileInfo(outFilePath).Length > 0;
            return (ok, usedRoot ? "ADB root dd" : "ADB dd",
                ok ? "pulled" : $"pull failed: {Shorten(pull.Output)}");
        }

        private static async Task<string> ComputeSha256Async(string path)
        {
            using var sha = SHA256.Create();
            await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            byte[] hash = await sha.ComputeHashAsync(fs);
            return Convert.ToHexString(hash);
        }

        // ────────────────────────────────────────────────────────────────
        // Flash
        // ────────────────────────────────────────────────────────────────

        private async void OnWritePartitionClicked(object sender, RoutedEventArgs e)
        {
            if (_busy) return;

            var selected = _allPartitions.FirstOrDefault(p => p.IsSelected);
            if (selected == null)
            {
                MessageBox.Show("Select a target partition in the table to flash.", "Select Target Partition",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!RequirePort(out string port)) return;

            if (selected.Name.Contains("gpt", StringComparison.OrdinalIgnoreCase) ||
                selected.Name.Contains("bootloader", StringComparison.OrdinalIgnoreCase))
            {
                AppendLog($"[-] Refusing to flash partition table / bootloader block '{selected.Name}'.");
                return;
            }

            var dlg = new OpenFileDialog
            {
                Title = $"Select Raw Image to Write to [{selected.Name}]",
                Filter = "Disk Image (*.img;*.bin;*.raw)|*.img;*.bin;*.raw|All Files (*.*)|*.*"
            };
            if (dlg.ShowDialog() != true) return;

            // Header/type validation against the target partition before touching hardware.
            // Skipped on Unisoc: its loader table carries a name and a size, not a partition type.
            var errBuf = new StringBuilder(1024);
            bool verified = false;
            if (IsUnisoc)
            {
                verified = true;
                AppendLog("[*] Unisoc: image header check skipped (the loader table carries no partition type).");
            }
            else
            {
                await Task.Run(() =>
                {
                    try
                    {
                        verified = BSLabBridge.BSLab_PartitionDoctor_VerifyImageBeforeFlash(
                            selected.Name, dlg.FileName, errBuf, errBuf.Capacity);
                    }
                    catch { verified = false; }
                });
            }

            if (!verified)
            {
                string detail = errBuf.ToString().Trim();
                AppendLog($"[-] Image rejected for '{selected.Name}': {(string.IsNullOrWhiteSpace(detail) ? "signature/type mismatch" : detail)}");
                MessageBox.Show(
                    $"The selected image does not match partition '{selected.Name}'.\n\n{(string.IsNullOrWhiteSpace(detail) ? "Signature/type mismatch." : detail)}",
                    "Image Verification Failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return;
            }

            if (!QcCriticalPartitionGuard.Confirm(selected.Name, "flash"))
            {
                AppendLog($"[*] Flash cancelled by critical partition guard for '{selected.Name}'.");
                return;
            }

            var fi = new FileInfo(dlg.FileName);
            string flashQuestion = IsUnisoc
                ? $"Flash {fi.Name} to partition {selected.Name}? This overwrites data."
                : $"⚠️ CRITICAL WARNING ⚠️\n\nWrite '{fi.Name}' ({fi.Length / 1024 / 1024} MB)\nto partition [{selected.Name}] at LBA 0x{selected.StartLba:X8}?\n\nThis overwrites all data in the partition.";
            var confirm = MessageBox.Show(
                flashQuestion,
                "Confirm Raw Partition Flash",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;

            _busy = true;
            try
            {
                AppendLog($"\n[*] Flashing '{selected.Name}' ← {fi.FullName}");
                SetProgress(10, $"Flashing {selected.Name}...");

                if (IsQualcomm)
                {
                    if (!await EnsureQcReadyAsync(port)) return;

                    var auth = QcDestructiveService.AuthorizePartition(
                        QcDestructiveOperation.FlashPartition, selected.Name, "flash", AppendLog);
                    if (auth == null) return;

                    var result = await QcDestructiveService.FlashPartitionAsync(
                        auth, port, selected.Name, selected.StartLba, selected.SectorCount, dlg.FileName, _progressCallback);

                    if (result.IsSuccess)
                    {
                        AppendLog($"[+] '{selected.Name}' flashed — Firehose acknowledged every block write.");

                        SetProgress(95, $"Flash ACKed — re-reading {selected.Name} sector 0...");
                        string verdict = await VerifyFlashReadBackAsync(port, selected.Name, selected.StartLba, dlg.FileName);
                        AppendLog($"[*] Read-back: {verdict}");

                        if (verdict.StartsWith("READ-BACK MISMATCH", StringComparison.Ordinal))
                        {
                            SetProgress(100, "FLASH — NOT VERIFIED");
                            MessageBox.Show(
                                $"'{selected.Name}' was written but the read-back does not match the image.\n\n{verdict}",
                                "Flash Not Verified",
                                MessageBoxButton.OK,
                                MessageBoxImage.Error);
                        }
                        else
                        {
                            SetProgress(100, verdict.StartsWith("READ-BACK VERIFIED", StringComparison.Ordinal)
                                ? "FLASH COMPLETE // READ-BACK VERIFIED"
                                : "FLASH ACKED // UNVERIFIED");
                        }
                    }
                    else
                    {
                        SetProgress(0, $"Flash {result.Status}");
                        AppendLog($"[-] Flash '{selected.Name}' failed: {result.Status} {result.Message}");
                    }
                }
                else if (IsUnisoc)
                {
                    if (!await EnsureUnisocReadyAsync(port)) return;

                    if (selected.ByteSize > 0 && (ulong)fi.Length > selected.ByteSize)
                    {
                        SetProgress(0, "Flash refused");
                        AppendLog($"[-] Image rejected: {fi.Length} bytes is larger than partition '{selected.Name}' ({selected.FormattedSize}).");
                        return;
                    }

                    string pacPath = _loaderPath!;
                    bool flashed = false;
                    await Task.Run(() =>
                    {
                        try
                        {
                            flashed = BSLabBridge.BSLab_Unisoc_FlashPartition(
                                port, pacPath, selected.Name, dlg.FileName, _progressCallback);
                        }
                        catch (EntryPointNotFoundException)
                        {
                            AppendLogThreadSafe("[-] The installed BSLabCore.dll has no Unisoc flash export; rebuild the native engine.");
                            flashed = false;
                        }
                        catch { flashed = false; }
                    });

                    if (flashed)
                    {
                        SetProgress(100, "FLASH ACKED // UNVERIFIED");
                        AppendLog($"[ACK] '{selected.Name}' write was acknowledged by the Unisoc loader.");
                        AppendLog($"[UNVERIFIED] The partition was NOT read back. Dump '{selected.Name}' and compare SHA-256 to prove the content.");
                    }
                    else
                    {
                        SetProgress(0, "Flash failed");
                        AppendLog($"[-] Failed to flash '{selected.Name}': no ACK. Do not assume the image was written.");
                    }
                }
                else
                {
                    if (!await EnsureMtkReadyAsync(port)) return;

                    bool ok = false;
                    await Task.Run(() =>
                    {
                        try
                        {
                            ok = BSLabBridge.BSLab_MTK_FlashPartition(
                                port, selected.Name, selected.StartLba, dlg.FileName, _progressCallback);
                        }
                        catch { ok = false; }
                    });

                    if (ok)
                    {
                        SetProgress(95, $"Flash ACKed — re-reading {selected.Name} sector 0...");
                        AppendLog($"[+] '{selected.Name}' flashed (native ACK). Verifying by read-back...");

                        string verdict = await VerifyFlashReadBackAsync(port, selected.Name, selected.StartLba, dlg.FileName);
                        AppendLog($"[*] Read-back: {verdict}");

                        if (verdict.StartsWith("READ-BACK MISMATCH", StringComparison.Ordinal))
                        {
                            SetProgress(100, "FLASH — NOT VERIFIED");
                            MessageBox.Show(
                                $"'{selected.Name}' was written but the read-back does not match the image.\n\n{verdict}",
                                "Flash Not Verified",
                                MessageBoxButton.OK,
                                MessageBoxImage.Error);
                        }
                        else
                        {
                            SetProgress(100, verdict.StartsWith("READ-BACK VERIFIED", StringComparison.Ordinal)
                                ? "FLASH COMPLETE // READ-BACK VERIFIED"
                                : "FLASH ACKED // UNVERIFIED");
                        }
                    }
                    else
                    {
                        SetProgress(0, "Flash failed");
                        AppendLog($"[-] Failed to flash '{selected.Name}'.");
                    }
                }
            }
            finally
            {
                _busy = false;
            }
        }

        // ────────────────────────────────────────────────────────────────
        // Erase
        // ────────────────────────────────────────────────────────────────

        private async void OnErasePartitionClicked(object sender, RoutedEventArgs e)
        {
            if (_busy) return;

            var selected = _allPartitions.FirstOrDefault(p => p.IsSelected);
            if (selected == null)
            {
                MessageBox.Show("Select a partition in the table to wipe.", "Select Partition",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!RequirePort(out string port)) return;

            if (selected.Name.Contains("gpt", StringComparison.OrdinalIgnoreCase) ||
                selected.Name.Contains("bootloader", StringComparison.OrdinalIgnoreCase))
            {
                AppendLog($"[-] Refusing to erase partition table / bootloader block '{selected.Name}'.");
                return;
            }

            if (!QcCriticalPartitionGuard.Confirm(selected.Name, "erase"))
            {
                AppendLog($"[*] Erase cancelled by critical partition guard for '{selected.Name}'.");
                return;
            }

            var confirm = MessageBox.Show(
                $"⚠️ WARNING: ERASE PARTITION [{selected.Name}]\n\nZero-fill {selected.FormattedSize} at LBA 0x{selected.StartLba:X8}?\nThis is irreversible.",
                "Confirm Partition Erase",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;

            _busy = true;
            try
            {
                SetProgress(10, $"Erasing {selected.Name}...");

                if (IsQualcomm)
                {
                    if (!await EnsureQcReadyAsync(port)) return;

                    var auth = QcDestructiveService.AuthorizePartition(
                        QcDestructiveOperation.ErasePartition, selected.Name, "erase", AppendLog);
                    if (auth == null) return;

                    var result = await QcDestructiveService.ErasePartitionAsync(
                        auth, port, selected.Name, selected.StartLba, selected.SectorCount, _progressCallback);

                    if (result.IsSuccess)
                    {
                        AppendLog($"[+] '{selected.Name}' erase acknowledged by Firehose.");
                        SetProgress(95, $"Erase ACKed — re-reading {selected.Name} sector 0...");
                        string verdict = await VerifyEraseReadBackAsync(port, selected.Name, selected.StartLba);
                        AppendLog($"[*] Read-back: {verdict}");
                        SetProgress(100, verdict.StartsWith("READ-BACK VERIFIED", StringComparison.Ordinal)
                            ? "ERASE COMPLETE // READ-BACK VERIFIED"
                            : "ERASE ACKED // UNVERIFIED");
                    }
                    else
                    {
                        SetProgress(0, $"Erase {result.Status}");
                        AppendLog($"[-] Erase '{selected.Name}' failed: {result.Status} {result.Message}");
                    }
                }
                else if (IsUnisoc)
                {
                    if (!await EnsureUnisocReadyAsync(port)) return;

                    string pacPath = _loaderPath!;
                    bool erased = false;
                    await Task.Run(() =>
                    {
                        try
                        {
                            erased = BSLabBridge.BSLab_Unisoc_ErasePartition(
                                port, pacPath, selected.Name, _progressCallback);
                        }
                        catch (EntryPointNotFoundException)
                        {
                            AppendLogThreadSafe("[-] The installed BSLabCore.dll has no Unisoc erase export; rebuild the native engine.");
                            erased = false;
                        }
                        catch { erased = false; }
                    });

                    if (erased)
                    {
                        SetProgress(100, "ERASE ACKED // UNVERIFIED");
                        AppendLog($"[ACK] '{selected.Name}' erase was acknowledged by the Unisoc loader.");
                        AppendLog("[UNVERIFIED] Content was NOT read back, so the erase is not proven.");
                    }
                    else
                    {
                        SetProgress(0, "Erase failed");
                        AppendLog($"[-] Failed to erase '{selected.Name}': no ACK from the device.");
                    }
                }
                else
                {
                    if (!await EnsureMtkReadyAsync(port)) return;

                    bool ok = false;
                    await Task.Run(() =>
                    {
                        try
                        {
                            ok = BSLabBridge.BSLab_MTK_ErasePartition(
                                port, selected.Name, selected.StartLba, selected.SectorCount, _progressCallback);
                        }
                        catch { ok = false; }
                    });

                    if (ok)
                    {
                        SetProgress(95, $"Erase ACKed — re-reading {selected.Name} sector 0...");
                        string verdict = await VerifyEraseReadBackAsync(port, selected.Name, selected.StartLba);
                        AppendLog($"[*] Read-back: {verdict}");
                        SetProgress(100, verdict.StartsWith("READ-BACK VERIFIED", StringComparison.Ordinal)
                            ? "ERASE COMPLETE // READ-BACK VERIFIED"
                            : "ERASE ACKED // UNVERIFIED");
                    }
                    else
                    {
                        SetProgress(0, "Erase failed");
                        AppendLog($"[-] Failed to erase '{selected.Name}'.");
                    }
                }
            }
            finally
            {
                _busy = false;
            }
        }

        // ────────────────────────────────────────────────────────────────
        // Security backup
        // ────────────────────────────────────────────────────────────────

        private async void OnSecurityBackupClicked(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            if (!RequirePort(out string port)) return;

            if (IsQualcomm)
            {
                AppendLog("[-] Baseband/NV backup for Qualcomm is a DIAG/QCN operation, not an EDL one.");
                MessageBox.Show(
                    "Qualcomm baseband/QCN backup runs over the DIAG port.\n\nUse the Network & Baseband suite for QCN backup.",
                    "Use DIAG Suite",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            _busy = true;
            try
            {
                bool isUnisoc = IsUnisoc;
                if (isUnisoc)
                {
                    if (!await EnsureUnisocReadyAsync(port)) return;

                    string unisocFolder = Path.Combine(
                        AppDomain.CurrentDomain.BaseDirectory,
                        "backups", "security_nv", DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                    Directory.CreateDirectory(unisocFolder);

                    AppendLog($"\n[*] Unisoc NV / calibration backup → {unisocFolder}");
                    AppendLog("[*] Only partitions the loader reports with a known size are read.");
                    SetProgress(10, "Backing up security partitions...");

                    string pacPath = _loaderPath!;
                    var job = await Task.Run(() =>
                    {
                        var json = new StringBuilder(131072);
                        bool jobOk = false;
                        try
                        {
                            jobOk = BSLabBridge.BSLab_Unisoc_BackupSecurity(
                                port, pacPath, unisocFolder, string.Empty, json, json.Capacity, _progressCallback);
                        }
                        catch (EntryPointNotFoundException)
                        {
                            AppendLogThreadSafe("[-] The installed BSLabCore.dll has no Unisoc backup export; rebuild the native engine.");
                        }
                        catch (Exception ex)
                        {
                            AppendLogThreadSafe($"[-] Native Unisoc backup threw: {ex.Message}");
                        }
                        return (jobOk, json.ToString());
                    });

                    if (!job.Item1)
                    {
                        SetProgress(0, "Backup failed");
                        AppendLog("[-] Unisoc security backup FAILED. No partition is claimed as saved.");
                        return;
                    }

                    AppendLog($"[+] Unisoc security backup finished → {unisocFolder}");
                    AppendLog($"[*] Manifest: {Path.Combine(unisocFolder, "backup_manifest.json")}");
                    SetProgress(100, "SECURITY BACKUP COMPLETE");
                    return;
                }

                if (!await EnsureMtkReadyAsync(port)) return;

                string folder = Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory,
                    "backups", "security_nv", DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                Directory.CreateDirectory(folder);

                AppendLog($"\n[*] 1-Click NVRAM/NVDATA/persist backup → {folder}");
                SetProgress(10, "Backing up security partitions...");

                bool ok = await Task.Run(() =>
                {
                    try
                    {
                        return BSLabBridge.BSLab_MTK_BackupNVRAM(port, folder, _progressCallback);
                    }
                    catch { return false; }
                });

                if (ok)
                {
                    SetProgress(100, "SECURITY BACKUP COMPLETE");
                    AppendLog($"[+] Security backup saved to {folder}");
                }
                else
                {
                    SetProgress(0, "Backup failed");
                    AppendLog("[-] Security backup failed. Ensure the DA is loaded and the device stays connected.");
                }
            }
            finally
            {
                _busy = false;
            }
        }

        // ────────────────────────────────────────────────────────────────
        // Post-write read-back (device evidence, not narration)
        // ────────────────────────────────────────────────────────────────

        private const int ReadBackSectorSize = 512;

        /// <summary>
        /// Reads sector 0 of a partition back from the device.
        /// MediaTek uses the BROM dump path; Qualcomm uses the Firehose <read> path
        /// (roadmap 6.1). A missing/unreadable sector returns null so callers can
        /// report UNVERIFIED instead of claiming success.
        /// </summary>
        private async Task<byte[]?> ReadOneSectorAsync(string port, string partitionName, ulong startLba)
        {
            if (IsUnisoc)
            {
                // The Unisoc FDL reads whole partitions by name and size; one sector cannot be read alone.
                AppendLog("[!] Unisoc has no single-sector read, so a read-back check is not possible here.");
                return null;
            }

            string temp = Path.Combine(Path.GetTempPath(), $"bslab_readback_{Guid.NewGuid():N}.bin");
            bool isQc = IsQualcomm;

            try
            {
                bool ok = await Task.Run(() =>
                {
                    try
                    {
                        return isQc
                            ? BSLabBridge.BSLab_QC_ReadPartition(
                                port, partitionName, startLba, 1, temp, _progressCallback)
                            : BSLabBridge.BSLab_MTK_DumpPartition(
                                port, partitionName, startLba, 1, temp, _progressCallback);
                    }
                    catch (EntryPointNotFoundException)
                    {
                        AppendLogThreadSafe("[-] The installed BSLabCore.dll has no Firehose read export; rebuild the native engine.");
                        return false;
                    }
                    catch { return false; }
                });

                if (!ok || !File.Exists(temp))
                    return null;

                var info = new FileInfo(temp);
                if (info.Length < ReadBackSectorSize)
                    return null;

                byte[] buffer = new byte[ReadBackSectorSize];
                await using var fs = new FileStream(temp, FileMode.Open, FileAccess.Read, FileShare.Read);
                int read = await fs.ReadAsync(buffer);
                return read == ReadBackSectorSize ? buffer : null;
            }
            catch
            {
                return null;
            }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }

        private async Task<string> VerifyFlashReadBackAsync(
            string port, string partitionName, ulong startLba, string sourcePath)
        {
            byte[]? device = await ReadOneSectorAsync(port, partitionName, startLba);
            if (device == null)
                return "FAILED — sector 0 could not be re-read; flash status is UNVERIFIED.";

            byte[] source = new byte[ReadBackSectorSize];
            int sourceLen;
            try
            {
                await using var fs = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                sourceLen = await fs.ReadAsync(source);
            }
            catch (Exception ex)
            {
                return $"SKIPPED — source image could not be opened ({ex.Message}).";
            }

            if (sourceLen <= 0)
                return "SKIPPED — source image is empty.";

            if (!device.AsSpan(0, sourceLen).SequenceEqual(source.AsSpan(0, sourceLen)))
                return $"MISMATCH — device sector 0 differs from the flashed image ({sourceLen} B compared).";

            var magic = new StringBuilder(64);
            bool identified = false;
            try
            {
                identified = BSLabBridge.BSLab_PartitionDoctor_IdentifyMagic(
                    device, device.Length, magic, magic.Capacity);
            }
            catch { identified = false; }

            string magicText = identified && magic.Length > 0 ? magic.ToString() : "unrecognised";
            return $"VERIFIED — {sourceLen} B match, magic={magicText}.";
        }

        private async Task<string> VerifyEraseReadBackAsync(string port, string partitionName, ulong startLba)
        {
            byte[]? device = await ReadOneSectorAsync(port, partitionName, startLba);
            if (device == null)
                return "FAILED — sector 0 could not be re-read; erase status is UNVERIFIED.";

            bool allZero = true;
            foreach (byte b in device)
            {
                if (b != 0) { allZero = false; break; }
            }

            return allZero
                ? "VERIFIED — sector 0 reads back as all zero."
                : "MISMATCH — sector 0 still holds non-zero data; erase not confirmed.";
        }

        // ────────────────────────────────────────────────────────────────
        // Service operations: FRP reset / factory reset / abort
        // ────────────────────────────────────────────────────────────────

        private async void OnResetFrpClicked(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            if (!RequirePort(out string port)) return;

            bool isQc = IsQualcomm;
            if (!isQc && !RequireLoader()) return;

            QcDestructiveAuthorization? auth = null;
            if (isQc)
            {
                auth = QcDestructiveService.AuthorizeOperation(
                    QcDestructiveOperation.ResetFrp, "Qualcomm FRP reset", "RESET", AppendLog);
                if (auth == null) return;
            }
            else if (!QcCriticalPartitionGuard.Guard($"{PlatformName} FRP reset", "RESET", AppendLog))
            {
                return;
            }

            var frpPartition = _allPartitions.FirstOrDefault(
                p => p.Name.Equals("frp", StringComparison.OrdinalIgnoreCase));

            if (!isQc)
            {
                var confirm = MessageBox.Show(
                    $"⚠️ FRP RESET on {port} ({PlatformName})\n\n" +
                    "The FRP partition is erased through the loaded DA.\n" +
                    "User data is not touched, but the FRP lock state is cleared.\n\nContinue?",
                    "Confirm FRP Reset",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (confirm != MessageBoxResult.Yes) return;
            }

            _busy = true;
            try
            {
                SetProgress(10, "Resetting FRP...");
                AppendLog($"\n[*] FRP reset on {port} ({(isQc ? "Qualcomm EDL" : "MediaTek BROM")})...");

                if (isQc)
                {
                    if (!await EnsureQcReadyAsync(port)) return;

                    var result = await QcDestructiveService.ResetFrpAsync(auth!, port, _progressCallback);
                    if (result.IsSuccess)
                    {
                        AppendLog("[+] Firehose acknowledged the FRP erase command.");

                        if (frpPartition != null && IsQualcomm)
                        {
                            SetProgress(90, "Verifying FRP sector 0 over EDL...");
                            string qcVerdict = await VerifyEraseReadBackAsync(port, frpPartition.Name, frpPartition.StartLba);
                            AppendLog($"[*] Read-back: {qcVerdict}");
                            SetProgress(100, qcVerdict.StartsWith("READ-BACK VERIFIED", StringComparison.Ordinal)
                                ? "FRP VERIFIED" : "FRP UNVERIFIED");
                        }
                        else
                        {
                            SetProgress(100, "FRP RESET — NATIVE ACK");
                            AppendLog("[!] FRP partition is not in the loaded GPT, so sector 0 was not re-read. Status: UNVERIFIED.");
                        }
                    }
                    else
                    {
                        SetProgress(0, $"FRP reset {result.Status}");
                        AppendLog($"[-] FRP reset failed: {result.Status} {result.Message}");
                    }
                    return;
                }

                bool ok = false;
                if (IsUnisoc)
                {
                    string pacPath = _loaderPath!;
                    await Task.Run(() =>
                    {
                        try { ok = BSLabBridge.BSLab_Unisoc_ResetFRP(port, pacPath, _progressCallback); }
                        catch (EntryPointNotFoundException)
                        {
                            AppendLogThreadSafe("[-] The installed BSLabCore.dll has no Unisoc FRP export; rebuild the native engine.");
                            ok = false;
                        }
                        catch { ok = false; }
                    });

                    if (!ok)
                    {
                        SetProgress(0, "FRP reset failed");
                        AppendLog("[-] Unisoc FRP reset FAILED: no erase was acknowledged. Check the PAC, cable and BROM mode.");
                        return;
                    }

                    SetProgress(100, "FRP RESET — NATIVE ACK");
                    AppendLog("[ACK] Unisoc loader acknowledged the FRP erase.");
                    AppendLog("[!] Lock state was not read back, so the FRP state is UNVERIFIED.");
                    return;
                }

                await Task.Run(() =>
                {
                    try { ok = BSLabBridge.BSLab_MTK_ResetFRP(port, _loaderPath!, _progressCallback); }
                    catch { ok = false; }
                });

                if (!ok)
                {
                    SetProgress(0, "FRP reset failed");
                    AppendLog("[-] FRP reset failed. Check the DA, cable and that the device is in BROM mode.");
                    return;
                }

                AppendLog("[+] DA acknowledged the FRP erase.");

                if (frpPartition == null)
                {
                    SetProgress(100, "FRP RESET — UNVERIFIED");
                    AppendLog("[!] FRP partition is not in the loaded GPT, so sector 0 could not be re-read. Status: UNVERIFIED.");
                    return;
                }

                SetProgress(90, "Verifying FRP sector 0...");
                string verdict = await VerifyEraseReadBackAsync(port, frpPartition.Name, frpPartition.StartLba);
                AppendLog($"[*] Read-back: {verdict}");
                SetProgress(100, verdict.StartsWith("READ-BACK VERIFIED", StringComparison.Ordinal) ? "FRP VERIFIED" : "FRP UNVERIFIED");
            }
            finally
            {
                _busy = false;
            }
        }

        private async void OnFactoryResetClicked(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            if (!RequirePort(out string port)) return;

            bool isQc = IsQualcomm;
            if (!isQc && !RequireLoader()) return;

            var alsoFrp = MessageBox.Show(
                "Also erase the FRP partition?\n\nYes = userdata + FRP\nNo = userdata only",
                "Factory Reset Scope",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            bool wipeFrp = alsoFrp == MessageBoxResult.Yes;

            QcDestructiveAuthorization? auth = null;
            if (isQc)
            {
                auth = QcDestructiveService.AuthorizeOperation(
                    QcDestructiveOperation.FactoryReset, "Qualcomm factory reset", "RESET", AppendLog);
                if (auth == null) return;
            }
            else if (!QcCriticalPartitionGuard.Guard("MediaTek factory reset", "RESET", AppendLog))
            {
                return;
            }

            var confirm = MessageBox.Show(
                $"⚠️ FACTORY RESET on {port} ({PlatformName})\n\n" +
                $"Userdata will be wiped{(wipeFrp ? " and FRP cleared" : string.Empty)}.\n" +
                "This is irreversible. Continue?",
                "Confirm Factory Reset",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;

            _busy = true;
            try
            {
                SetProgress(10, "Factory reset in progress...");
                AppendLog($"\n[*] Factory reset on {port} (wipeFrp={wipeFrp}, mode={(isQc ? "edl" : "brom")})...");

                bool ok;
                if (isQc)
                {
                    if (!await EnsureQcReadyAsync(port)) return;

                    var result = await QcDestructiveService.FactoryResetAsync(
                        auth!, port, wipeFrp, _progressCallback);
                    ok = result.IsSuccess;
                    if (!ok)
                    {
                        SetProgress(0, $"Factory reset {result.Status}");
                        AppendLog($"[-] Factory reset failed: {result.Status} {result.Message}");
                        return;
                    }
                }
                else if (IsUnisoc)
                {
                    // The Unisoc factory reset always erases userdata and cache; the FRP
                    // choice is reported instead of being silently ignored.
                    if (wipeFrp)
                        AppendLog("[!] Unisoc factory reset does not erase FRP in this build. Use FRP RESET for that.");

                    ok = false;
                    string pacPath = _loaderPath!;
                    await Task.Run(() =>
                    {
                        try { ok = BSLabBridge.BSLab_Unisoc_FactoryReset(port, pacPath, _progressCallback); }
                        catch (EntryPointNotFoundException)
                        {
                            AppendLogThreadSafe("[-] The installed BSLabCore.dll has no Unisoc factory-reset export; rebuild the native engine.");
                            ok = false;
                        }
                        catch { ok = false; }
                    });

                    if (!ok)
                    {
                        SetProgress(0, "Factory reset failed");
                        AppendLog("[-] Unisoc factory reset FAILED: no erase was acknowledged. Check the PAC, cable and BROM mode.");
                        return;
                    }
                }
                else
                {
                    ok = false;
                    await Task.Run(() =>
                    {
                        try { ok = BSLabBridge.BSLab_MTK_FactoryReset(port, _loaderPath!, wipeFrp, _progressCallback); }
                        catch { ok = false; }
                    });

                    if (!ok)
                    {
                        SetProgress(0, "Factory reset failed");
                        AppendLog("[-] Factory reset failed. Check the DA, cable and BROM mode.");
                        return;
                    }
                }

                SetProgress(100, "FACTORY RESET — NATIVE ACK");
                AppendLog("[+] Factory reset acknowledged by the controller.");
                AppendLog("[!] Userdata is far too large to re-read here; the wipe is native-ACK only, not read-back verified.");
            }
            finally
            {
                _busy = false;
            }
        }

        private void OnAbortClicked(object sender, RoutedEventArgs e)
        {
            if (!_busy)
            {
                AppendLog("[*] Nothing is running — nothing to abort.");
                return;
            }

            try
            {
                if (IsQualcomm)
                {
                    BSLabBridge.BSLab_QC_Abort();
                    AppendLog("[*] Abort requested — Firehose read stops at the next 256 KB chunk " +
                              "(an in-progress partition write cannot be interrupted safely).");
                }
                else if (IsUnisoc)
                {
                    BSLabBridge.BSLab_Unisoc_Abort();
                    AppendLog("[*] Abort requested — the Unisoc FDL engine stops at the next chunk boundary.");
                }
                else
                {
                    BSLabBridge.BSLab_MTK_RequestAbort();
                    AppendLog("[*] Abort requested — the MTK engine stops at the next sector boundary.");
                }
            }
            catch (EntryPointNotFoundException)
            {
                AppendLog("[-] The installed BSLabCore.dll has no abort export for this mode; rebuild the native engine.");
            }
            catch (Exception ex)
            {
                AppendLog($"[-] Abort request could not be delivered: {ex.Message}");
            }
        }

        // ────────────────────────────────────────────────────────────────
        // Row actions / export
        // ────────────────────────────────────────────────────────────────

        private void OnRowDumpClicked(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is GptPartitionItem item)
            {
                foreach (var p in _allPartitions) p.IsSelected = false;
                item.IsSelected = true;
                UpdateStats();
                OnDumpSelectedClicked(sender, e);
            }
        }

        private void OnRowWriteClicked(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is GptPartitionItem item)
            {
                foreach (var p in _allPartitions) p.IsSelected = false;
                item.IsSelected = true;
                UpdateStats();
                OnWritePartitionClicked(sender, e);
            }
        }

        private void OnRowEraseClicked(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is GptPartitionItem item)
            {
                foreach (var p in _allPartitions) p.IsSelected = false;
                item.IsSelected = true;
                UpdateStats();
                OnErasePartitionClicked(sender, e);
            }
        }

        private void OnExportXmlClicked(object sender, RoutedEventArgs e)
        {
            if (_allPartitions.Count == 0)
            {
                MessageBox.Show("Read the GPT table first, then export.", "No Partitions",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dlg = new SaveFileDialog
            {
                Title = "Export Qualcomm rawprogram0.xml Partition Layout",
                Filter = "XML File (*.xml)|*.xml",
                FileName = "rawprogram0.xml"
            };
            if (dlg.ShowDialog() != true) return;

            var sb = new StringBuilder();
            sb.AppendLine("<?xml version=\"1.0\" ?>");
            sb.AppendLine("<data>");
            sb.AppendLine("  <!-- Generated by BS LAB TOOL PRO — GPT Partition Suite -->");

            foreach (var p in _allPartitions)
            {
                sb.AppendLine($"  <program SECTOR_SIZE_IN_BYTES=\"512\" file_sector_offset=\"0\" filename=\"{p.Name}.img\" label=\"{p.Name}\" num_partition_sectors=\"{p.SectorCount}\" physical_partition_number=\"0\" size_in_KB=\"{p.ByteSize / 1024}\" start_sector=\"{p.StartLba}\"/>");
            }
            sb.AppendLine("</data>");

            File.WriteAllText(dlg.FileName, sb.ToString());
            AppendLog($"[+] Exported rawprogram0.xml ({_allPartitions.Count} partitions) → {dlg.FileName}");
        }

        private void OnClearLogClicked(object sender, RoutedEventArgs e) => TxtLog.Clear();
    }

    public class GptPartitionItem : INotifyPropertyChanged
    {
        private bool _isSelected;

        public int Index { get; set; }
        public string Name { get; set; } = "";
        public ulong StartLba { get; set; }
        public ulong EndLba { get; set; }
        public ulong SectorCount { get; set; }
        public ulong ByteSize { get; set; }
        public string FileSystem { get; set; } = "raw";

        public string StartLbaHex => $"0x{StartLba:X8}";
        public string EndLbaHex => $"0x{EndLba:X8}";

        public string FormattedSize
        {
            get
            {
                if (ByteSize >= 1024L * 1024 * 1024)
                    return $"{(double)ByteSize / (1024 * 1024 * 1024):F2} GB";
                if (ByteSize >= 1024 * 1024)
                    return $"{(double)ByteSize / (1024 * 1024):F1} MB";
                return $"{ByteSize / 1024} KB";
            }
        }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
                }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
