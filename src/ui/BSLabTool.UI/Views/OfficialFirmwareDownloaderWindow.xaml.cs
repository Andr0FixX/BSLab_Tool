using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BSLabTool.UI.Services;

namespace BSLabTool.UI.Views
{
    /// <summary>
    /// Interaction logic for OfficialFirmwareDownloaderWindow.xaml
    /// Layout only: no firmware API, download client or unpacker exists in this build, so every
    /// action reports SERVICE NOT CONFIGURED / NOT IMPLEMENTED instead of simulating one.
    /// </summary>
    public partial class OfficialFirmwareDownloaderWindow : Window
    {
        private readonly string _targetFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FirmwareVault");

        public OfficialFirmwareDownloaderWindow()
        {
            InitializeComponent();
            EnsureStorageVault();
            Log("================================================================================");
            Log("[ROM-ENGINE] Firmware downloader panel opened (no download engine in this build).");
            Log("[!] SERVICE NOT CONFIGURED — no firmware manifest endpoint or download engine exists in this build.");
            if (FeatureGate.LogBanner(FeatureGate.FirmwareDownloader) is string badge) Log($"[{badge}]");
            Log($"[ROM-ENGINE] Default Download Vault Directory: {_targetFolder}");
            Log("================================================================================");
        }

        private void EnsureStorageVault()
        {
            try
            {
                if (!Directory.Exists(_targetFolder))
                {
                    Directory.CreateDirectory(_targetFolder);
                }
            }
            catch { }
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

        private void OnBrandChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbBrand?.SelectedItem is ComboBoxItem item)
            {
                string? brand = item.Content?.ToString();
                if (string.IsNullOrWhiteSpace(brand)) return;
                if (brand.Contains("Samsung"))
                {
                    TxtModel.Text = "SM-S928B";
                    TxtBadgeOs.Text = "ANDROID 14 • ONE UI 6.1";
                    TxtRomTitle.Text = "Samsung Galaxy S24 Ultra (SM-S928B) — S928BXXU1AXCA";
                    TxtRomFilenames.Text = "File: SM-S928B_PAK_S928BXXU1AXCA_fac.zip (Size: 7.84 GB)";
                    TxtPda.Text = "S928BXXU1AXCA";
                    TxtCsc.Text = "S928BOXM1AXCA";
                    TxtPatch.Text = "2026-11-01";
                    TxtBinary.Text = "U1 (Bit 1)";
                }
                else if (brand.Contains("Xiaomi"))
                {
                    TxtModel.Text = "garnet (23122PCD1G)";
                    TxtBadgeOs.Text = "ANDROID 14 • HYPEROS 1.0";
                    TxtRomTitle.Text = "Redmi Note 13 Pro 5G Global (garnet) — OS1.0.8.0.UNRMIXM";
                    TxtRomFilenames.Text = "File: garnet_global_images_OS1.0.8.0.UNRMIXM_fastboot.tgz (Size: 6.95 GB)";
                    TxtPda.Text = "OS1.0.8.0.UNRMIXM";
                    TxtCsc.Text = "MIXM (Global)";
                    TxtPatch.Text = "2026-10-01";
                    TxtBinary.Text = "Fastboot TGZ";
                }
                else if (brand.Contains("Infinix") || brand.Contains("Tecno"))
                {
                    TxtModel.Text = "Infinix Note 30 Pro (X6833B)";
                    TxtBadgeOs.Text = "ANDROID 13 • XOS 13";
                    TxtRomTitle.Text = "Infinix Note 30 Pro (X6833B) Official MTK Factory Scatter";
                    TxtRomFilenames.Text = "File: X6833B-H894ABCD-T-GL-240218V2109.zip (Size: 5.40 GB)";
                    TxtPda.Text = "V2109_GL";
                    TxtCsc.Text = "GL (Global)";
                    TxtPatch.Text = "2026-09-01";
                    TxtBinary.Text = "Scatter MT6789";
                }
                else if (brand.Contains("Oppo") || brand.Contains("Realme"))
                {
                    TxtModel.Text = "CPH2363 (Reno 8 / F21 Pro)";
                    TxtBadgeOs.Text = "ANDROID 14 • COLOROS 14";
                    TxtRomTitle.Text = "Oppo F21 Pro (CPH2363) Official Service Center OFP Firmware";
                    TxtRomFilenames.Text = "File: CPH2363export_11_F.19_202610200000.ofp (Size: 8.12 GB)";
                    TxtPda.Text = "F.19";
                    TxtCsc.Text = "EXPORT (Open)";
                    TxtPatch.Text = "2026-10-01";
                    TxtBinary.Text = "OFP Factory";
                }
                else if (brand.Contains("Vivo"))
                {
                    TxtModel.Text = "V2250 (Vivo V27 5G)";
                    TxtBadgeOs.Text = "ANDROID 14 • FUNTOUCH OS 14";
                    TxtRomTitle.Text = "Vivo V27 5G (PD2269F) Official PD Fastboot Flash Pack";
                    TxtRomFilenames.Text = "File: PD2269F_EX_A_14.0.12.3.W30.V000L1.zip (Size: 6.80 GB)";
                    TxtPda.Text = "14.0.12.3";
                    TxtCsc.Text = "W30_EX";
                    TxtPatch.Text = "2026-10-15";
                    TxtBinary.Text = "PD Fastboot";
                }
                else if (brand.Contains("OnePlus"))
                {
                    TxtModel.Text = "CPH2581 (OnePlus 12)";
                    TxtBadgeOs.Text = "ANDROID 15 • OXYGENOS 15";
                    TxtRomTitle.Text = "OnePlus 12 (CPH2581) Full OxygenOS 15 OTA Payload Package";
                    TxtRomFilenames.Text = "File: CPH2581_15.0.0.200(EX01)_OTA.zip (Size: 7.91 GB)";
                    TxtPda.Text = "15.0.0.200";
                    TxtCsc.Text = "EX01 (Global)";
                    TxtPatch.Text = "2026-11-01";
                    TxtBinary.Text = "Payload.bin";
                }

                Log($"[BRAND] Preset selected: {brand} | Target Model: {TxtModel.Text}");
            }
        }

        private void OnCheckFirmwareClicked(object sender, RoutedEventArgs e)
        {
            string model = TxtModel.Text.Trim();
            string region = (CmbRegion.SelectedItem as ComboBoxItem)?.Content.ToString() ?? "PAK";

            // The firmware API (signed manifest + CDN) is Phase 3 infrastructure and is not
            // configured in this build, so no request is made and no link/hash is invented.
            Log($"[SEARCH] Model '{model}', region '{region}' requested.");
            Log("[!] SERVICE NOT CONFIGURED — no firmware manifest endpoint is set in this build.");
            Log("[-] No server was queried. No checksum, build or download link was produced.");

            MessageBox.Show(
                "Firmware download service is not configured.\n\nNo server was queried and no download link was generated.",
                "Service Not Configured",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        private void OnStartDownloadClicked(object sender, RoutedEventArgs e)
        {
            // There is no HTTP/CDN client in this build, so no byte is transferred and no
            // progress value can be derived from a real transfer.
            Log("--------------------------------------------------------------------------------");
            Log("[UNSUPPORTED] Firmware download engine is not implemented in this build.");
            Log("[-] No server was contacted, no byte was written and no progress was produced.");
            Log("[*] The progress bar stays at 0 until a real downloader reports bytes received.");

            PrgDownload.Value = 0;
            TxtDownloadProgressPct.Text = "0.0% (NO TRANSFER)";
            TxtDownloadSpeed.Text = "• NOT IMPLEMENTED";
            TxtDownloadedBytes.Text = "0 B / unknown";

            MessageBox.Show(
                "Firmware download is not implemented in this build.\n\nNo server was contacted, no file was written and no progress was simulated.",
                "Not Implemented",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        private void OnPauseDownloadClicked(object sender, RoutedEventArgs e)
        {
            Log("[-] No download engine is running: there is nothing to pause.");
            TxtDownloadSpeed.Text = "• NOT IMPLEMENTED";
        }

        private void OnOpenFolderClicked(object sender, RoutedEventArgs e)
        {
            try
            {
                EnsureStorageVault();
                Process.Start(new ProcessStartInfo
                {
                    FileName = _targetFolder,
                    UseShellExecute = true
                });
                Log($"[EXPLORER] Opened Download Vault directory: {_targetFolder}");
            }
            catch (Exception ex)
            {
                Log($"[!] Could not open folder: {ex.Message}");
            }
        }

        private void Log(string message)
        {
            var line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}";
            TxtRomLog.AppendText(line + Environment.NewLine);
            TxtRomLog.ScrollToEnd();
        }
    }
}
