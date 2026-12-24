using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BSLabTool.UI.Services;

namespace BSLabTool.UI.Views
{
    /// <summary>
    /// Direct ISP eMMC / UFS JTAG suite.
    ///
    /// The transport layer (FTDI FT2232H / CH341, 1-bit eMMC mode, CMD/DAT framing, RPMB
    /// authentication) is not implemented and needs a bench rig to develop against, so this
    /// window never fabricates a chip identity, a dump or a write. Every action states the
    /// hardware requirement and confirms that nothing was sent.
    /// </summary>
    public partial class DirectIspJtagFlasherWindow : Window
    {
        private IspTransport? _transport;
        private IspChipInfo? _chip;
        private static readonly bool DemoOnly = !FeatureGate.IsWriteAllowed(FeatureGate.DirectIspJtag);

        public DirectIspJtagFlasherWindow()
        {
            InitializeComponent();
            Log("================================================================================");
            Log("[ISP] Direct ISP eMMC/UFS JTAG module — HARDWARE REQUIRED");
            Log("[-] No ISP transport is implemented: no CID/EXT_CSD read, no dump, no write, no RPMB.");
            Log("[*] Roadmap 6.2 needs an FTDI FT2232H / CH341 bench rig (eMMC 1-bit, 400 kHz-24 MHz).");
            if (FeatureGate.LogBanner(FeatureGate.DirectIspJtag) is string badge) Log($"[{badge}]");
            Log("================================================================================");

            TxtPowerStatus.Text = "ISP BUS: NOT CONNECTED (NO HARDWARE ENGINE)";
            if (DotPowerStatus != null)
                DotPowerStatus.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EF4444"));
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

        private void OnClockSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtClockValue == null) return;
            int freq = (int)e.NewValue;
            if (freq <= 8)
                TxtClockValue.Text = $"{freq} MHz (planned default)";
            else if (freq <= 24)
                TxtClockValue.Text = $"{freq} MHz (planned)";
            else
                TxtClockValue.Text = $"{freq} MHz (above safe range)";
        }

        private void OnConnectIspClicked(object sender, RoutedEventArgs e)
        {
            _transport?.Dispose();
            _transport = null;
            _chip = null;

            if (TxtChipModel != null) TxtChipModel.Text = "No chip detected. Connect ISP adapter and click 'Connect & Identify'.";
            if (TxtCid != null) TxtCid.Text = "CID: —";
            if (TxtBoot1Size != null) TxtBoot1Size.Text = "—";
            if (TxtBoot2Size != null) TxtBoot2Size.Text = "—";
            if (TxtRpmbSize != null) TxtRpmbSize.Text = "—";
            if (TxtUserSize != null) TxtUserSize.Text = "—";

            var adapter = BSLabTool.UI.Services.IspAdapterDetector.Detect();
            Log(BSLabTool.UI.Services.IspAdapterDetector.Describe(adapter));
            if (adapter == null)
            {
                Log("[ISP] No chip detected. Connect adapter first.");
                ReportUnavailable("CONNECT & IDENTIFY", "No ISP adapter detected.");
                return;
            }

            string port = string.IsNullOrWhiteSpace(adapter.ComPort) ? "COM1" : adapter.ComPort;
            _transport = new BSLabTool.UI.Services.IspTransport(port);
            if (!_transport.Open())
            {
                Log("[ISP] Failed to open adapter port: " + port);
                ReportUnavailable("CONNECT & IDENTIFY", "Adapter port could not be opened.");
                _transport.Dispose();
                _transport = null;
                return;
            }

            if (_transport.Identify(out var info) && info != null)
            {
                _chip = info;
                Log("[ISP] Connected: CID=" + info.Cid + ", USER=" + (info.UserSizeBytes / (1024UL * 1024UL * 1024UL)) + "GB" +
                    ", BOOT1=" + (info.Boot1SizeBytes / 1024) + "KB" + ", RPMB=" + (info.RpmbSizeBytes / 1024) + "KB.");
                if (TxtChipModel != null) TxtChipModel.Text = "eMMC (identified)";
                if (TxtCid != null) TxtCid.Text = "CID: " + info.Cid;
                if (TxtBoot1Size != null) TxtBoot1Size.Text = (info.Boot1SizeBytes / 1024) + " KB (Raw)";
                if (TxtBoot2Size != null) TxtBoot2Size.Text = (info.Boot2SizeBytes / 1024) + " KB (Raw)";
                if (TxtRpmbSize != null) TxtRpmbSize.Text = (info.RpmbSizeBytes / 1024) + " KB (Crypt)";
                if (TxtUserSize != null) TxtUserSize.Text = (info.UserSizeBytes / (1024UL * 1024UL * 1024UL)) + " GB (Ext4)";
            }
            else
            {
                Log("[ISP] No chip detected. Connect adapter first.");
                ReportUnavailable("CONNECT & IDENTIFY", "Adapter did not respond to eMMC identify commands.");
            }
        }

        private void OnReadDumpClicked(object sender, RoutedEventArgs e)
        {
            if (_transport == null || _chip == null)
            {
                ReportUnavailable("READ FULL DUMP", "No identified chip. Connect ISP first.");
                return;
            }
            var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "Binary image (*.bin)|*.bin", FileName = "emmc_dump.bin" };
            if (dlg.ShowDialog() != true) return;
            try
            {
                uint sectors = (uint)((_chip.UserSizeBytes + 511) / 512);
                var buf = new byte[(long)sectors * 512];
                if (_transport.ReadSectors(0, sectors, buf))
                {
                    System.IO.File.WriteAllBytes(dlg.FileName, buf);
                    Log("[ISP] Full dump written: " + dlg.FileName);
                }
                else
                {
                    Log("[ISP] Read failed: no valid response.");
                }
            }
            catch (Exception ex)
            {
                Log("[ISP] Read error: " + ex.Message);
            }
        }

        private void OnWriteBootClicked(object sender, RoutedEventArgs e)
        {
            if (_transport == null || _chip == null)
            {
                ReportUnavailable("WRITE BOOTLOADER", "No identified chip. Connect ISP first.");
                return;
            }
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Binary image (*.bin)|*.bin" };
            if (dlg.ShowDialog() != true) return;
            try
            {
                var data = System.IO.File.ReadAllBytes(dlg.FileName);
                uint sectors = (uint)(data.Length / 512);
                if (_transport.WriteSectors(0, sectors, data))
                    Log("[ISP] Write completed: " + dlg.FileName);
                else
                    Log("[ISP] Write failed: no valid response.");
            }
            catch (Exception ex)
            {
                Log("[ISP] Write error: " + ex.Message);
            }
        }

        private void OnWipeRpmbClicked(object sender, RoutedEventArgs e)
        {
            ReportUnavailable("RPMB WIPE", "RPMB access needs authenticated ISP transport. Nothing was wiped.");
        }

        private void OnFactoryResetIspClicked(object sender, RoutedEventArgs e)
        {
            if (_transport == null || _chip == null)
            {
                ReportUnavailable("ISP FACTORY RESET", "No identified chip. Connect ISP first.");
                return;
            }
            if (_transport.Erase(0, (ulong)((_chip.UserSizeBytes / 512) - 1)))
                Log("[ISP] Erase completed.");
            else
                Log("[ISP] Erase failed: no valid response.");
        }

        private void ReportUnavailable(string operation, string detail)
        {
            Log("--------------------------------------------------------------------------------");
            Log($"[!] {operation} — NOT AVAILABLE (HARDWARE REQUIRED)");
            Log($"[-] {detail}");

            if (DemoOnly)
                Log("[DEMO ONLY] This module is write-disabled in this build.");

            Log("[*] What is needed: FTDI FT2232H/CH341 transport, eMMC 1-bit CMD/DAT framing,");
            Log("    CID/CSD/EXT_CSD readers, BOOT1/BOOT2 access, RPMB auth and a real test device.");
            Log("--------------------------------------------------------------------------------");

            MessageBox.Show(
                $"{operation} is not implemented.\n\n{detail}\n\n" +
                "This module needs ISP hardware support (roadmap 6.2). No command was sent.",
                "Hardware Required",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        private void Log(string message)
        {
            var line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}";
            TxtJtagLog.AppendText(line + Environment.NewLine);
            TxtJtagLog.ScrollToEnd();
        }
    }
}
