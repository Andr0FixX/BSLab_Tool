using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BSLabTool.UI.Services;

namespace BSLabTool.UI.Views
{
    /// <summary>
    /// Cloud loader vault. It reads the real loader manifest and downloads the listed
    /// files with <see cref="CloudLoaderSyncService"/>; every byte, hash result and
    /// error shown here comes from that run. Nothing is simulated.
    /// </summary>
    public partial class CloudLoaderManagerWindow : Window
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

        private readonly Dictionary<string, TextBlock> _statusBlocks =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Button> _downloadButtons =
            new(StringComparer.OrdinalIgnoreCase);

        private List<CloudLoaderEntry> _entries = new();
        private bool _isDownloading;
        private bool _isLoadingManifest;
        private DateTime _syncStart = DateTime.UtcNow;
        private long _syncBytes;
        private readonly Dictionary<string, int> _loggedPercent =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>DeviceKey currently selected in the dropdown; empty means "all devices".</summary>
        private string _selectedDeviceKey = string.Empty;

        private const string SourceUnisoc = "Unisoc (FDL1 / FDL2)";
        private const string SourceQualcomm = "Qualcomm (Firehose)";
        private const string SourceMtk = "MediaTek (Download Agents)";

        private string _manifestUrl = CloudLoaderSyncService.DefaultManifestUrl;
        private string _loadersRoot = CloudLoaderSyncService.LoadersRoot;
        private bool _sourceInitialized;

        /// <summary>Entry keys shown in the list: "chipset/device/file", unique per row.</summary>
        private readonly Dictionary<string, CloudLoaderEntry> _rowEntries =
            new(StringComparer.OrdinalIgnoreCase);

        private const string AllDevicesLabel = "All devices (whole catalogue)";

        private readonly string? _initialSource;

        public CloudLoaderManagerWindow(string? initialSource = null)
        {
            _initialSource = initialSource;
            InitializeComponent();

            if (FeatureGate.LogBanner(FeatureGate.CloudLoaderManager) is string badge)
            {
                AppendLog($"[{badge}]");
            }

            CmbSource.Items.Add(SourceUnisoc);
            CmbSource.Items.Add(SourceQualcomm);
            CmbSource.Items.Add(SourceMtk);
            if (!string.IsNullOrWhiteSpace(_initialSource) &&
                CmbSource.Items.Contains(_initialSource))
            {
                CmbSource.SelectedItem = _initialSource;
            }
            else
            {
                CmbSource.SelectedIndex = 0;
            }
            _sourceInitialized = true;

            TxtTargetDir.Text = "Target folder: " + _loadersRoot;
            AppendLog("══════════════════════════════════════════════════════════");
            AppendLog("🌐 BS LAB TOOL PRO — CLOUD LOADER VAULT");
            AppendLog("══════════════════════════════════════════════════════════");
            AppendLog($"[*] Manifest URL: {_manifestUrl}");
            AppendLog($"[*] Files are saved to: {_loadersRoot}");

            Loaded += async (_, _) => await LoadManifestAsync(showDialog: false);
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

        #region Manifest

        private async void OnCheckUpdatesClicked(object sender, RoutedEventArgs e)
            => await LoadManifestAsync(showDialog: true);

        private async void OnSourceSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_sourceInitialized || CmbSource == null)
            {
                return;
            }
            if (_isDownloading)
            {
                AppendLog("[*] A download is running. The platform cannot be changed now.");
                return;
            }

            bool qualcomm = string.Equals(CmbSource.SelectedItem as string, SourceQualcomm, StringComparison.Ordinal);
            bool mtk = string.Equals(CmbSource.SelectedItem as string, SourceMtk, StringComparison.Ordinal);
            _manifestUrl = mtk ? CloudLoaderSyncService.MtkManifestUrl
                : (qualcomm ? CloudLoaderSyncService.QualcommManifestUrl : CloudLoaderSyncService.DefaultManifestUrl);
            _loadersRoot = (mtk || qualcomm) ? CloudLoaderSyncService.QualcommLoadersRoot : CloudLoaderSyncService.LoadersRoot;
            _entries = new List<CloudLoaderEntry>();
            _selectedDeviceKey = string.Empty;
            TxtTargetDir.Text = "Target folder: " + _loadersRoot;
            SetManifestState("IDLE", "#CBD5E1");
            SetHealth("NOT LOADED", "#F59E0B");
            AppendLog("──────────────────────────────────────────────────────────");
            AppendLog($"[*] Platform selected: {(qualcomm ? "Qualcomm" : "Unisoc")}");
            AppendLog($"[*] Manifest URL: {_manifestUrl}");
            AppendLog($"[*] Files are saved to: {_loadersRoot}");
            ShowPackageMessage("Loading the manifest...");
            await LoadManifestAsync(showDialog: false);
        }

        private async System.Threading.Tasks.Task LoadManifestAsync(bool showDialog)
        {
            if (_isDownloading)
            {
                AppendLog("[*] A download is running. The manifest is reloaded after it ends.");
                return;
            }

            if (_isLoadingManifest)
            {
                return;
            }

            _isLoadingManifest = true;
            BtnCheckUpdates.IsEnabled = false;
            SetManifestState("CHECKING", "#F59E0B");
            SetHealth("CHECKING", "#F59E0B");
            AppendLog("──────────────────────────────────────────────────────────");
            AppendLog("[*] Fetching the loader manifest...");

            try
            {
                ManifestFetchResult result = await CloudLoaderSyncService.FetchManifestAsync(
                    _manifestUrl, Http);

                if (!result.Fetched)
                {
                    AppendLog("[-] " + result.Message);
                    AppendLog("[-] No loader list is available. Nothing was downloaded.");
                    SetManifestState("UNREACHABLE", "#EF4444");
                    SetHealth("MANIFEST UNREACHABLE", "#EF4444");
                    ShowPackageMessage("The loader manifest could not be downloaded.\nNo file was changed.");
                    if (showDialog)
                    {
                        MessageBox.Show(this,
                            result.Message + "\n\nNo loader file was changed.",
                            "Manifest download failed",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }
                    return;
                }

                if (!result.Parsed)
                {
                    AppendLog("[-] " + result.Message);
                    AppendLog("[-] The manifest was reached but its content is not usable. Nothing was downloaded.");
                    SetManifestState("BAD CONTENT", "#EF4444");
                    SetHealth("MANIFEST REJECTED", "#EF4444");
                    ShowPackageMessage("The manifest was reached but its content is not usable.\nNothing was downloaded.");
                    if (showDialog)
                    {
                        MessageBox.Show(this,
                            result.Message + "\n\nNo loader file was changed.",
                            "Manifest rejected",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }
                    return;
                }

                if (!string.IsNullOrEmpty(result.Message))
                {
                    AppendLog("[!] " + result.Message);
                }

                _entries = result.Entries;
                AppendLog($"[+] Manifest OK: {_entries.Count} loader entr(ies).");
                SetManifestState("LOADED", "#10B981");
                SetHealth("MANIFEST LOADED", "#10B981");
                PopulateDeviceDropdown();
                BuildPackageRows();
            }
            catch (Exception ex)
            {
                AppendLog($"[-] Manifest fetch failed: {ex.Message}");
                SetManifestState("ERROR", "#EF4444");
                SetHealth("MANIFEST ERROR", "#EF4444");
                ShowPackageMessage("Manifest fetch failed:\n" + ex.Message);
            }
            finally
            {
                _isLoadingManifest = false;
                BtnCheckUpdates.IsEnabled = true;
            }
        }

        private void ShowPackageMessage(string text)
        {
            PnlPackages.Children.Clear();
            PnlPackages.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brush("#FECACA"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(8, 10, 8, 10)
            });
        }

        private void BuildPackageRows()
        {
            PnlPackages.Children.Clear();
            _statusBlocks.Clear();
            _downloadButtons.Clear();
            _rowEntries.Clear();

            if (_entries.Count == 0)
            {
                ShowPackageMessage("The manifest lists no loader. Nothing can be downloaded.");
                return;
            }

            List<CloudLoaderEntry> visible = VisibleEntries();
            if (visible.Count == 0)
            {
                ShowPackageMessage(_selectedDeviceKey.Length == 0
                    ? "The manifest lists no loader. Nothing can be downloaded."
                    : $"The manifest has no loader for '{_selectedDeviceKey}'.");
                return;
            }

            foreach (CloudLoaderEntry entry in visible)
            {
                PnlPackages.Children.Add(BuildPackageRow(entry));
            }
        }

        /// <summary>Entries of the selected device, or the whole catalogue when none is picked.</summary>
        private List<CloudLoaderEntry> VisibleEntries()
        {
            if (_selectedDeviceKey.Length == 0)
            {
                return _entries;
            }

            return _entries
                .Where(e => string.Equals(e.DeviceKey, _selectedDeviceKey, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        /// <summary>
        /// Fills the device dropdown from the real manifest: one row per device that
        /// actually has files, plus an "all devices" entry.
        /// </summary>
        private void PopulateDeviceDropdown()
        {
            if (CmbDevice == null)
            {
                return;
            }

            string previous = _selectedDeviceKey;
            CmbDevice.Items.Clear();
            CmbDevice.Items.Add(AllDevicesLabel);

            IReadOnlyList<(string DeviceKey, int FileCount)> devices =
                CloudLoaderSyncService.ListDevices(_entries);
            foreach ((string deviceKey, int fileCount) in devices)
            {
                CmbDevice.Items.Add($"{deviceKey}  ({fileCount} file{(fileCount == 1 ? "" : "s")})");
            }

            // Restore the previous selection when it still exists in the new manifest.
            int restored = -1;
            if (previous.Length > 0)
            {
                for (int i = 0; i < devices.Count; i++)
                {
                    if (string.Equals(devices[i].DeviceKey, previous, StringComparison.OrdinalIgnoreCase))
                    {
                        restored = i + 1;
                        break;
                    }
                }
            }

            CmbDevice.SelectedIndex = restored >= 0 ? restored : 0;
            AppendLog($"[+] Device list: {devices.Count} device(s) available in the manifest.");
        }

        private void OnDeviceSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbDevice == null || _isDownloading)
            {
                return;
            }

            string text = CmbDevice.SelectedItem as string ?? string.Empty;
            if (text == AllDevicesLabel || text.Length == 0)
            {
                _selectedDeviceKey = string.Empty;
                AppendLog("[*] Device filter cleared: the whole catalogue is listed.");
            }
            else
            {
                // Items look like "<chipset> / <device>  (3 files)"; the count is display-only.
                int cut = text.LastIndexOf("  (", StringComparison.Ordinal);
                _selectedDeviceKey = cut > 0 ? text[..cut].Trim() : text.Trim();
                AppendLog($"[*] Device selected: {_selectedDeviceKey}");
            }

            BuildPackageRows();
        }

        private Border BuildPackageRow(CloudLoaderEntry entry)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icon = new TextBlock
            {
                Text = "⚡",
                FontSize = 20,
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            grid.Children.Add(icon);

            var text = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };

            // Title: the chipset is the human-readable name; the file name is the payload.
            text.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(entry.Chipset) ? entry.FileName : entry.Chipset,
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                Foreground = Brush("#FFFFFF"),
                TextWrapping = TextWrapping.Wrap
            });

            text.Children.Add(new TextBlock
            {
                Text = entry.FileName,
                FontSize = 11.5,
                FontFamily = new FontFamily("Consolas, Lucida Console, Courier New"),
                Foreground = Brush("#E2E8F0"),
                Margin = new Thickness(0, 3, 0, 3),
                TextWrapping = TextWrapping.Wrap
            });

            // The device folder is what tells two identical file names apart.
            if (!string.IsNullOrEmpty(entry.Device))
            {
                text.Children.Add(new TextBlock
                {
                    Text = entry.DeviceKey,
                    FontSize = 10.5,
                    Foreground = Brush("#A5B4C8"),
                    Margin = new Thickness(0, 0, 0, 4),
                    TextWrapping = TextWrapping.Wrap
                });
            }

            string rowKey = RowKey(entry);
            _rowEntries[rowKey] = entry;

            string status = DescribeLocalState(entry, out bool canDownload);

            // Status as a pill: bright text on a tinted background, readable at a glance.
            var statusBlock = new TextBlock
            {
                Text = status,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brush(canDownload ? "#7DD3FC" : "#6EE7B7"),
                TextWrapping = TextWrapping.Wrap
            };
            text.Children.Add(new Border
            {
                Background = Brush(canDownload ? "#0C2B3E" : "#062A21"),
                BorderBrush = Brush(canDownload ? "#0E7490" : "#065F46"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(7, 2, 7, 2),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 1, 0, 0),
                Child = statusBlock
            });
            _statusBlocks[rowKey] = statusBlock;

            Grid.SetColumn(text, 1);
            grid.Children.Add(text);

            var button = new Button
            {
                Content = canDownload ? "⬇️ Download" : "✓ On disk",
                Style = (Style)FindResource("CloudDownloadButton"),
                Tag = rowKey,
                VerticalAlignment = VerticalAlignment.Center,
                MinWidth = 104,
                IsEnabled = canDownload && !_isDownloading
            };
            button.Click += OnDownloadPackageClicked;
            _downloadButtons[rowKey] = button;

            Grid.SetColumn(button, 2);
            grid.Children.Add(button);

            return new Border
            {
                Background = Brush("#16233A"),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 12, 14, 12),
                Margin = new Thickness(0, 0, 8, 9),
                BorderBrush = Brush("#334155"),
                BorderThickness = new Thickness(1),
                Child = grid
            };
        }

        /// <summary>
        /// Unique key for one manifest row. Two devices ship the same file names
        /// (fdl1-dl.bin appears 69 times), so the device folder must be part of the key.
        /// </summary>
        private static string RowKey(CloudLoaderEntry entry)
            => entry.DeviceKey + "|" + entry.FileName;

        /// <summary>
        /// Real state of the file on disk: size and the SHA256 of the bytes that are
        /// there now, compared with the manifest hash.
        /// </summary>
        private string DescribeLocalState(CloudLoaderEntry entry, out bool canDownload)
        {
            canDownload = true;
            string path = CloudLoaderSyncService.ResolveLocalPath(_loadersRoot, entry);
            if (path.Length == 0)
            {
                canDownload = false;
                return "Unsafe file name in the manifest — not usable";
            }

            if (!File.Exists(path))
            {
                return "Missing on disk — not downloaded";
            }

            long length;
            try
            {
                length = new FileInfo(path).Length;
            }
            catch (Exception ex)
            {
                return "On disk, but its size cannot be read: " + ex.Message;
            }

            LocalFileState state = CloudLoaderSyncService.VerifyLocalFile(path, entry.Sha256);
            switch (state)
            {
                case LocalFileState.Verified:
                    canDownload = false;
                    return $"On disk ({length} bytes) — SHA256 verified";

                case LocalFileState.NoHash:
                    canDownload = false;
                    return $"On disk ({length} bytes) — the manifest has no SHA256, so it is not verified";

                case LocalFileState.Mismatch:
                    return $"On disk ({length} bytes) — SHA256 MISMATCH, download again";

                case LocalFileState.Unreadable:
                    canDownload = false;
                    return $"On disk ({length} bytes) — the file cannot be hashed, so it is not verified";

                default:
                    return "Missing on disk — not downloaded";
            }
        }

        #endregion

        #region Download Engine

        private async void OnDownloadPackageClicked(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string rowKey && _rowEntries.TryGetValue(rowKey, out CloudLoaderEntry? entry))
            {
                await RunSyncAsync(entry);
            }
        }

        private async void OnDownloadAllClicked(object sender, RoutedEventArgs e)
            => await RunSyncAsync(null);

        private async System.Threading.Tasks.Task RunSyncAsync(CloudLoaderEntry? onlyEntry)
        {
            if (_isDownloading)
            {
                AppendLog("[*] A download is already running.");
                return;
            }

            if (_entries.Count == 0)
            {
                AppendLog("[-] No manifest is loaded, so no file can be downloaded.");
                MessageBox.Show(this,
                    "No manifest is loaded.\n\nUse \"Reload Manifest\" and check the log.",
                    "Nothing to download",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            _isDownloading = true;
            _syncStart = DateTime.UtcNow;
            _syncBytes = 0;
            _loggedPercent.Clear();
            SetButtonsEnabled(false);

            string what = onlyEntry != null
                ? $"{onlyEntry.DeviceKey} / {onlyEntry.FileName}"
                : (_selectedDeviceKey.Length > 0
                    ? $"all missing loaders for {_selectedDeviceKey}"
                    : "all missing loaders");
            TxtDownloadTaskTitle.Text = $"Downloading: {what}";
            TxtDownloadPercent.Text = "...";
            TxtDownloadBytes.Text = "0 MB / size unknown";
            TxtDownloadSpeed.Text = "Speed: measuring...";
            PbDownload.Value = 0;
            PbDownload.IsIndeterminate = true;

            AppendLog("──────────────────────────────────────────────────────────");
            AppendLog($"[*] Sync start: {what}");

            var progress = new Progress<LoaderSyncProgress>(ApplyProgress);

            try
            {
                string entryRelative = onlyEntry == null
                    ? string.Empty
                    : (string.IsNullOrEmpty(onlyEntry.RelativePath) ? onlyEntry.FileName : onlyEntry.RelativePath);
                // Qualcomm manifest is saved beside its loaders, so the resolver reads
                // the freshly fetched entries. Unisoc keeps its bundled manifest.
                string? saveManifestPath = string.Equals(_manifestUrl, CloudLoaderSyncService.QualcommManifestUrl, StringComparison.Ordinal)
                    ? System.IO.Path.Combine(_loadersRoot, "qualcomm", "loader_manifest.json")
                    : (string.Equals(_manifestUrl, CloudLoaderSyncService.MtkManifestUrl, StringComparison.Ordinal)
                        ? System.IO.Path.Combine(_loadersRoot, "mtk", "loader_manifest.json")
                        : null);
                LoaderSyncReport report = await CloudLoaderSyncService.SyncAsync(
                    _manifestUrl,
                    _loadersRoot,
                    Http,
                    System.Threading.CancellationToken.None,
                    null,
                    LogFromWorker,
                    progress,
                    // A single file is addressed by its exact path; "download all" honours
                    // the dropdown filter so one phone cannot pull the loaders of all others.
                    deviceKey: onlyEntry == null && _selectedDeviceKey.Length > 0 ? _selectedDeviceKey : null,
                    onlyRelativePaths: onlyEntry == null ? null : new[] { entryRelative },
                    saveManifestPath: saveManifestPath);

                foreach (string line in report.Downloaded)
                    AppendLog($"[+] Downloaded {line}");
                foreach (string line in report.Skipped)
                    AppendLog($"[*] {line}");
                foreach (string line in report.Failed)
                    AppendLog($"[-] {line}");

                if (!report.ManifestFetched)
                {
                    AppendLog($"[-] {report.Message}");
                    AppendLog("[-] No file was written.");
                    SetHealth("MANIFEST UNREACHABLE", "#EF4444");
                    MessageBox.Show(this,
                        report.Message + "\n\nNo loader file was written.",
                        "Download failed",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                else if (!report.ManifestParsed)
                {
                    AppendLog($"[-] {report.Message}");
                    AppendLog("[-] No file was written.");
                    SetHealth("MANIFEST REJECTED", "#EF4444");
                    MessageBox.Show(this,
                        report.Message + "\n\nNo loader file was written.",
                        "Manifest rejected",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                else if (report.Failed.Count > 0)
                {
                    AppendLog($"[!] {report.Message}");
                    SetHealth("SYNC INCOMPLETE", "#EF4444");
                    MessageBox.Show(this,
                        "These files did not download or did not verify:\n\n" +
                        string.Join("\n", report.Failed) +
                        "\n\nThe log shows the real error for each file.",
                        "Download failures",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                else if (report.Downloaded.Count == 0)
                {
                    AppendLog($"[*] {report.Message}");
                    AppendLog("[*] All manifest files are already on disk. Nothing was downloaded.");
                    SetHealth("ALL FILES ON DISK", "#10B981");
                }
                else
                {
                    AppendLog($"[+] {report.Message}");
                    SetHealth("DOWNLOADED", "#10B981");
                }
            }
            catch (Exception ex)
            {
                AppendLog($"[-] Sync failed: {ex.Message}");
                SetHealth("SYNC ERROR", "#EF4444");
                MessageBox.Show(this,
                    "The download stopped with an error:\n\n" + ex.Message +
                    "\n\nFiles already saved stay on disk. A partial file is not kept.",
                    "Download failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            finally
            {
                _isDownloading = false;
                PbDownload.IsIndeterminate = false;
                if (TxtDownloadPercent.Text == "...")
                {
                    TxtDownloadPercent.Text = "0%";
                }
                BuildPackageRows();
            }
        }

        /// <summary>Progress that comes from the real byte count of the running download.</summary>
        private void ApplyProgress(LoaderSyncProgress p)
        {
            TxtDownloadTaskTitle.Text = $"File {p.Index}/{p.Count}: {p.FileName}";
            _syncBytes = p.BytesReceived;

            if (p.TotalBytes > 0)
            {
                double percent = Math.Min(100.0, p.BytesReceived * 100.0 / p.TotalBytes);
                PbDownload.IsIndeterminate = false;
                PbDownload.Value = percent;
                TxtDownloadPercent.Text = percent.ToString("0.0") + "%";
                TxtDownloadBytes.Text = $"{ToMb(p.BytesReceived)} / {ToMb(p.TotalBytes)} MB";
            }
            else
            {
                PbDownload.IsIndeterminate = true;
                TxtDownloadPercent.Text = "?";
                TxtDownloadBytes.Text = $"{ToMb(p.BytesReceived)} MB / size unknown";
            }

            double seconds = (DateTime.UtcNow - _syncStart).TotalSeconds;
            TxtDownloadSpeed.Text = seconds > 0.3
                ? $"Speed: {p.BytesReceived / 1024.0 / 1024.0 / seconds:0.00} MB/s (average of this run)"
                : "Speed: measuring...";

            if (p.TotalBytes > 0)
            {
                int step = (int)(p.BytesReceived * 100 / p.TotalBytes) / 25 * 25;
                if (step > 0 && (!_loggedPercent.TryGetValue(p.FileName, out int seen) || step > seen))
                {
                    _loggedPercent[p.FileName] = step;
                    AppendLog($"[>] {p.FileName}: {step}% ({p.BytesReceived} of {p.TotalBytes} bytes)");
                }
            }
        }

        private static string ToMb(long bytes) => (bytes / 1024.0 / 1024.0).ToString("0.00");

        private void SetButtonsEnabled(bool enabled)
        {
            BtnDownloadAll.IsEnabled = enabled;
            BtnCheckUpdates.IsEnabled = enabled;
            if (CmbDevice != null)
            {
                CmbDevice.IsEnabled = enabled;
            }
            if (CmbSource != null)
            {
                CmbSource.IsEnabled = enabled;
            }
            foreach (Button button in _downloadButtons.Values)
            {
                button.IsEnabled = enabled;
            }
        }

        #endregion

        #region Status helpers

        private void SetManifestState(string text, string colorHex)
        {
            if (TxtManifestState == null) return;
            TxtManifestState.Text = text;
            TxtManifestState.Foreground = Brush(colorHex);
        }

        private void SetHealth(string text, string colorHex)
        {
            if (TxtStorageHealth == null) return;
            TxtStorageHealth.Text = text;
            TxtStorageHealth.Foreground = Brush(colorHex);
        }

        private static Brush Brush(string colorHex)
            => (Brush)new BrushConverter().ConvertFromString(colorHex)!;

        #endregion

        #region Logging

        /// <summary>Log line from a worker thread; it is moved to the UI thread.</summary>
        private void LogFromWorker(string message) => AppendLog(message);

        public void AppendLog(string message)
        {
            if (!Dispatcher.CheckAccess())
            {
                if (Dispatcher.HasShutdownStarted) return;
                Dispatcher.BeginInvoke(new Action(() => AppendLog(message)));
                return;
            }

            if (TxtConsoleLog == null) return;
            TxtConsoleLog.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}\n");
            TxtConsoleLog.ScrollToEnd();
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
