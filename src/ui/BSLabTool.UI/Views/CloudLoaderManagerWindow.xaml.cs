using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BSLabTool.UI.Services;

namespace BSLabTool.UI.Views
{
    public partial class CloudLoaderManagerWindow : Window
    {
        private static readonly bool DemoOnly = !FeatureGate.IsWriteAllowed(FeatureGate.CloudLoaderManager);
        private bool _isDownloading = false;

        public CloudLoaderManagerWindow()
        {
            InitializeComponent();
            CheckLocalRepositoryStatus();
            if (FeatureGate.LogBanner(FeatureGate.CloudLoaderManager) is string badge) AppendLog($"[{badge}]");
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

        #region Status & Check Updates

        private void CheckLocalRepositoryStatus()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string mtkDir = Path.Combine(baseDir, "resources", "loaders", "mtk");
            string qcDir = Path.Combine(baseDir, "resources", "loaders", "qualcomm");
            string uniDir = Path.Combine(baseDir, "resources", "loaders", "unisoc");

            int mtkCount = Directory.Exists(mtkDir) ? Directory.GetFiles(mtkDir, "*.*", SearchOption.AllDirectories).Length : 0;
            int qcCount = Directory.Exists(qcDir) ? Directory.GetFiles(qcDir, "*.*", SearchOption.AllDirectories).Length : 0;
            int uniCount = Directory.Exists(uniDir) ? Directory.GetFiles(uniDir, "*.*", SearchOption.AllDirectories).Length : 0;

            AppendLog("══════════════════════════════════════════════════════════");
            AppendLog("🌐 BS LAB TOOL PRO — LOCAL LOADER REPOSITORY");
            AppendLog("══════════════════════════════════════════════════════════");
            AppendLog($"[+] MTK loaders on disk     : {mtkCount} file(s)");
            AppendLog($"[+] Qualcomm firehoses      : {qcCount} file(s)");
            AppendLog($"[+] Unisoc loaders          : {uniCount} file(s)");

            // No loader CDN endpoint exists in this build, so the cloud state is stated honestly.
            AppendLog("[*] Cloud CDN status        : NOT CONFIGURED (no loader manifest endpoint)");
        }

        private async void OnCheckUpdatesClicked(object sender, RoutedEventArgs e)
        {
            if (DemoOnly)
            {
                AppendLog("[DEMO ONLY] Cloud update check is disabled; no network request was made.");
                return;
            }

            // Both the manifest endpoint and the package host are part of Phase 3 infra that
            // does not exist yet, so no request is made and no version is invented.
            AppendLog("[!] SERVICE NOT CONFIGURED — no cloud loader manifest endpoint is set.");
            AppendLog("[-] No network request was made and no package was verified.");
            AppendLog("[*] Local loaders above are the only ones available in this build.");
            await Task.CompletedTask;
        }

        #endregion

        #region Download Engine

        private async void OnDownloadPackageClicked(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string tag)
            {
                await DownloadPackageAsync(tag);
            }
        }

        private async void OnDownloadAllClicked(object sender, RoutedEventArgs e)
        {
            // No package host exists in this build. Looping here could only paint fake progress,
            // so the real state is reported instead of a fabricated full sync.
            AppendLog("[!] SERVICE NOT CONFIGURED — no cloud package host is set.");
            AppendLog("[-] 0 of 5 packages were downloaded; nothing was written to disk.");
            AppendLog("[*] Add real loader files to the local folders listed above; they are used directly.");
            await Task.CompletedTask;
        }

        private async Task DownloadPackageAsync(string packageTag)
        {
            if (DemoOnly)
            {
                AppendLog("[DEMO ONLY] Loader download is disabled; no file was written.");
                return;
            }

            if (_isDownloading) return;
            _isDownloading = true;

            string name = packageTag switch
            {
                "MTK_DAS" => "MediaTek Android 15 Brand DAs (2026 Pack)",
                "QC_FIREHOSE" => "Qualcomm Snapdragon Firehose Vault",
                "UNISOC_LOADERS" => "Unisoc Tanggula SC9863A / T606 PAC Pack",
                "TESTPOINT_PACK" => "Interactive TestPoints 4K Photo Pack",
                "SAMSUNG_PIT" => "Samsung Official PIT Database",
                _ => packageTag
            };

            int totalMb = packageTag switch
            {
                "MTK_DAS" => 45,
                "QC_FIREHOSE" => 38,
                "UNISOC_LOADERS" => 24,
                "TESTPOINT_PACK" => 65,
                "SAMSUNG_PIT" => 18,
                _ => 20
            };

            string targetDir = packageTag switch
            {
                "MTK_DAS" => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "resources", "loaders", "mtk"),
                "QC_FIREHOSE" => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "resources", "loaders", "qualcomm"),
                "UNISOC_LOADERS" => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "resources", "loaders", "unisoc"),
                "TESTPOINT_PACK" => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "resources", "testpoints"),
                "SAMSUNG_PIT" => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "resources", "pit"),
                _ => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "resources", "loaders")
            };

            // There is no manifest, host or payload for this package in this build. A progress
            // animation and a "[PASS]" checksum here would both be invented, so neither happens.
            AppendLog("──────────────────────────────────────────────────────────");
            AppendLog($"[!] SERVICE NOT CONFIGURED — cannot download '{name}'.");
            AppendLog($"[-] Catalog lists {totalMb} MB; 0 bytes were transferred, so no SHA-256 exists to verify.");
            AppendLog($"[-] Nothing was written to {targetDir}.");
            AppendLog("[*] Drop real loader files into that folder yourself; local files are used directly.");

            if (TxtDownloadTaskTitle != null) TxtDownloadTaskTitle.Text = $"Not downloaded: {name} (no package host)";
            if (PbDownload != null) PbDownload.Value = 0;
            if (TxtDownloadPercent != null) TxtDownloadPercent.Text = "0%";
            if (TxtDownloadBytes != null) TxtDownloadBytes.Text = $"0 MB / {totalMb} MB";
            if (TxtDownloadSpeed != null) TxtDownloadSpeed.Text = "Speed: n/a — nothing transferred";

            _isDownloading = false;
            await Task.CompletedTask;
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
