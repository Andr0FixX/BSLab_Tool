using System;
using System.Collections.Generic;
using System.IO;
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

        public CloudLoaderManagerWindow()
        {
            InitializeComponent();

            if (FeatureGate.LogBanner(FeatureGate.CloudLoaderManager) is string badge)
            {
                AppendLog($"[{badge}]");
            }

            TxtTargetDir.Text = "Target folder: " + CloudLoaderSyncService.LoadersRoot;
            AppendLog("══════════════════════════════════════════════════════════");
            AppendLog("🌐 BS LAB TOOL PRO — CLOUD LOADER VAULT");
            AppendLog("══════════════════════════════════════════════════════════");
            AppendLog($"[*] Manifest URL: {CloudLoaderSyncService.DefaultManifestUrl}");
            AppendLog($"[*] Files are saved to: {CloudLoaderSyncService.LoadersRoot}");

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
                    CloudLoaderSyncService.DefaultManifestUrl, Http);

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
                FontSize = 11,
                Foreground = Brush("#FCA5A5"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4)
            });
        }

        private void BuildPackageRows()
        {
            PnlPackages.Children.Clear();
            _statusBlocks.Clear();
            _downloadButtons.Clear();

            if (_entries.Count == 0)
            {
                ShowPackageMessage("The manifest lists no loader. Nothing can be downloaded.");
                return;
            }

            foreach (CloudLoaderEntry entry in _entries)
            {
                PnlPackages.Children.Add(BuildPackageRow(entry));
            }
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
                FontSize = 24,
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            grid.Children.Add(icon);

            var text = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            text.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(entry.Chipset) ? entry.FileName : entry.Chipset,
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                Foreground = Brush("#F8FAFC"),
                TextWrapping = TextWrapping.Wrap
            });
            text.Children.Add(new TextBlock
            {
                Text = entry.FileName,
                FontSize = 10,
                Foreground = Brush("#94A3B8"),
                Margin = new Thickness(0, 2, 0, 2),
                TextWrapping = TextWrapping.Wrap
            });

            string status = DescribeLocalState(entry, out bool canDownload);
            var statusBlock = new TextBlock
            {
                Text = status,
                FontSize = 9.5,
                Foreground = Brush(canDownload ? "#38BDF8" : "#10B981"),
                TextWrapping = TextWrapping.Wrap
            };
            text.Children.Add(statusBlock);
            _statusBlocks[entry.FileName] = statusBlock;

            Grid.SetColumn(text, 1);
            grid.Children.Add(text);

            var button = new Button
            {
                Content = canDownload ? "⬇️ Download" : "✓ On disk",
                Style = (Style)FindResource("CloudDownloadButton"),
                Tag = entry.FileName,
                VerticalAlignment = VerticalAlignment.Center,
                IsEnabled = canDownload && !_isDownloading
            };
            button.Click += OnDownloadPackageClicked;
            _downloadButtons[entry.FileName] = button;

            Grid.SetColumn(button, 2);
            grid.Children.Add(button);

            return new Border
            {
                Background = Brush("#1E293B"),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 8),
                BorderBrush = Brush("#334155"),
                BorderThickness = new Thickness(1),
                Child = grid
            };
        }

        /// <summary>
        /// Real state of the file on disk: size and the SHA256 of the bytes that are
        /// there now, compared with the manifest hash.
        /// </summary>
        private static string DescribeLocalState(CloudLoaderEntry entry, out bool canDownload)
        {
            canDownload = true;
            string path = CloudLoaderSyncService.ResolveLocalPath(CloudLoaderSyncService.LoadersRoot, entry);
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

            if (string.IsNullOrWhiteSpace(entry.Sha256))
            {
                canDownload = false;
                return $"On disk ({length} bytes) — the manifest has no SHA256, so it is not verified";
            }

            string actual;
            try
            {
                using FileStream stream = File.OpenRead(path);
                actual = Convert.ToHexString(SHA256.HashData(stream));
            }
            catch (Exception ex)
            {
                canDownload = false;
                return $"On disk ({length} bytes) — hash read failed: {ex.Message}";
            }

            if (string.Equals(actual, entry.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                canDownload = false;
                return $"On disk ({length} bytes) — SHA256 verified";
            }

            return $"On disk ({length} bytes) — SHA256 MISMATCH, download again";
        }

        #endregion

        #region Download Engine

        private async void OnDownloadPackageClicked(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string fileName)
            {
                await RunSyncAsync(fileName);
            }
        }

        private async void OnDownloadAllClicked(object sender, RoutedEventArgs e)
            => await RunSyncAsync(null);

        private async System.Threading.Tasks.Task RunSyncAsync(string? onlyFileName)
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

            string what = onlyFileName ?? "all missing loaders";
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
                LoaderSyncReport report = await CloudLoaderSyncService.SyncAsync(
                    CloudLoaderSyncService.DefaultManifestUrl,
                    CloudLoaderSyncService.LoadersRoot,
                    Http,
                    System.Threading.CancellationToken.None,
                    onlyFileName == null ? null : new[] { onlyFileName },
                    LogFromWorker,
                    progress);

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
