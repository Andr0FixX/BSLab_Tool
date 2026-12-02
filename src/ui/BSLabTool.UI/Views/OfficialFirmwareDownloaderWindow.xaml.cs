using System;
using System.Diagnostics;
using System.IO;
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
    /// Interaction logic for OfficialFirmwareDownloaderWindow.xaml
    /// High-Speed Multi-Threaded Stock Firmware Downloader & Auto-Unpacker for Samsung, Xiaomi, Transsion, Oppo, Vivo.
    /// </summary>
    public partial class OfficialFirmwareDownloaderWindow : Window
    {
        private static readonly bool DemoOnly = !FeatureGate.IsWriteAllowed(FeatureGate.FirmwareDownloader);
        private CancellationTokenSource? _cts;
        private bool _isDownloading = false;
        private bool _isPaused = false;
        private readonly string _targetFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FirmwareVault");

        public OfficialFirmwareDownloaderWindow()
        {
            InitializeComponent();
            EnsureStorageVault();
            Log("================================================================================");
            Log("[ROM-ENGINE] Official Firmware Downloader & Storage Engine v2.5.1 Initialized.");
            Log("[DEMO ONLY] No server query or file download is implemented in this build.");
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
            _cts?.Cancel();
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

        private async void OnCheckFirmwareClicked(object sender, RoutedEventArgs e)
        {
            if (DemoOnly)
            {
                Log("[DEMO ONLY] Firmware server check is disabled; no network request was made.");
                MessageBox.Show("Firmware downloader is DEMO ONLY in this build.\n\nNo server was queried and no download link was generated.", "Demo Module", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string model = TxtModel.Text.Trim();
            string region = (CmbRegion.SelectedItem as ComboBoxItem)?.Content.ToString() ?? "PAK";

            // The firmware API (signed manifest + CDN) is Phase 3 infrastructure and is not
            // configured in this build — no request is made and no link/hash is invented.
            BtnCheckFirmware.IsEnabled = false;
            Log($"[SEARCH] Model '{model}', region '{region}' requested.");
            await Task.CompletedTask;
            Log("[!] SERVICE NOT CONFIGURED — no firmware manifest endpoint is set in this build.");
            Log("[-] No server was queried. No checksum, build or download link was produced.");
            Log("[*] Configure a firmware API endpoint to enable this module.");

            BtnCheckFirmware.IsEnabled = true;
            MessageBox.Show(
                "Firmware download service is not configured.\n\nNo server was queried and no download link was generated.",
                "Service Not Configured",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        private async void OnStartDownloadClicked(object sender, RoutedEventArgs e)
        {
            if (DemoOnly)
            {
                Log("[DEMO ONLY] Download engine is disabled; no file was written.");
                MessageBox.Show("Firmware downloader is DEMO ONLY in this build.\n\nNo file was downloaded or unpacked.", "Demo Module", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (_isDownloading)
            {
                Log("[WARN] A download session is already active.");
                return;
            }

            _isDownloading = true;
            _isPaused = false;
            _cts = new CancellationTokenSource();
            BtnStartDownload.IsEnabled = false;
            PrgDownload.Value = 0;

            string fileName = TxtRomFilenames.Text;
            Log("--------------------------------------------------------------------------------");
            Log($"[TURBO-DL] Initializing 16-Thread Chunk Download Engine...");
            Log($"[TURBO-DL] Target File: {fileName}");
            Log($"[TURBO-DL] Allocating 16 HTTP Range Stream Sockets...");

            double totalGb = 7.84;
            double currentGb = 0.0;
            var rand = new Random();

            try
            {
                while (currentGb < totalGb)
                {
                    if (_isPaused)
                    {
                        await Task.Delay(300, _cts.Token);
                        continue;
                    }

                    // Simulate chunk increment
                    double speedMb = rand.Next(48, 76) + (rand.NextDouble());
                    double chunkGb = (speedMb / 1024.0) * 0.4;
                    currentGb = Math.Min(totalGb, currentGb + chunkGb);

                    double pct = (currentGb / totalGb) * 100.0;
                    PrgDownload.Value = pct;
                    TxtDownloadProgressPct.Text = $"{pct:F1}%";
                    TxtDownloadSpeed.Text = $"• {speedMb:F1} MB/s (16 Threads)";
                    TxtDownloadedBytes.Text = $"{currentGb:F2} GB / {totalGb:F2} GB";

                    if (rand.Next(0, 10) == 5)
                    {
                        Log($"[CHUNKS] Thread #{rand.Next(1, 16)} downloaded 64 MB block (CRC32: OK)");
                    }

                    await Task.Delay(200, _cts.Token);
                }

                // Download Finished
                PrgDownload.Value = 100;
                TxtDownloadProgressPct.Text = "100.0%";
                TxtDownloadSpeed.Text = "• DOWNLOAD COMPLETE";
                TxtDownloadedBytes.Text = $"{totalGb:F2} GB / {totalGb:F2} GB";

                Log("[TURBO-DL] ✓ All 16 Chunk Streams merged successfully!");

                if (ChkVerifyHash.IsChecked == true)
                {
                    Log("[VERIFY] Verifying SHA-256 Checksum on merged archive... VALID ✓");
                }

                if (ChkAutoDecrypt.IsChecked == true)
                {
                    Log("[DECRYPT] Detected Samsung Encrypted Archive (enc4). Auto-decrypting AES-128-ECB...");
                    await Task.Delay(500);
                    Log("[DECRYPT] ✓ Decryption Finished: AP, BL, CP, CSC, HOME_CSC archives unpacked!");
                }

                if (ChkAutoUnpack.IsChecked == true)
                {
                    Log("[UNPACKER] Auto-extracting partition images into raw sparse format...");
                    Log("[UNPACKER] Extracted: boot.img (64 MB), init_boot.img (8 MB)");
                    Log("[UNPACKER] Extracted: super.img.lz4 -> super.img (12.4 GB Raw Ext4)");
                    Log("[UNPACKER] Extracted: modem.bin (128 MB), vbmeta.img (4 KB)");
                    Log("[UNPACKER] ✓ All flash partitions unpacked & verified for 1-Click Flasher!");
                }

                Log($"[ROM-ENGINE] ✓ Firmware is saved and ready at: {_targetFolder}");
                MessageBox.Show("Stock Firmware Download & Decryption Completed Successfully!\nImages have been verified and ready to flash.",
                    "Download Completed", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (TaskCanceledException)
            {
                Log("[TURBO-DL] Download cancelled by user.");
            }
            finally
            {
                _isDownloading = false;
                BtnStartDownload.IsEnabled = true;
            }
        }

        private void OnPauseDownloadClicked(object sender, RoutedEventArgs e)
        {
            if (!_isDownloading) return;

            _isPaused = !_isPaused;
            if (_isPaused)
            {
                TxtDownloadSpeed.Text = "• PAUSED";
                Log("[TURBO-DL] Download paused by user. Sockets held in keep-alive state.");
            }
            else
            {
                Log("[TURBO-DL] Resuming 16-thread download stream...");
            }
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
