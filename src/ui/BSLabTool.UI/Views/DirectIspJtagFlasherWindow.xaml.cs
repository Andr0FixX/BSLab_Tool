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
            ReportUnavailable(
                "CONNECT & IDENTIFY",
                "The ISP transport layer does not exist in this build, so no CMD0/CMD1 was sent and no " +
                "CID or EXT_CSD register was read.");
        }

        private void OnReadDumpClicked(object sender, RoutedEventArgs e)
        {
            ReportUnavailable(
                "READ BOOT1/BOOT2 DUMP",
                "There is no ISP read path, so no partition was dumped and no file was written.");
        }

        private void OnWriteBootClicked(object sender, RoutedEventArgs e)
        {
            ReportUnavailable(
                "WRITE BOOTLOADER",
                "There is no ISP write path, so no boot partition was modified and no CRC check was run.");
        }

        private void OnWipeRpmbClicked(object sender, RoutedEventArgs e)
        {
            ReportUnavailable(
                "RPMB WIPE",
                "RPMB access needs authenticated ISP transport (and legal sign-off). Nothing was wiped.");
        }

        private void OnFactoryResetIspClicked(object sender, RoutedEventArgs e)
        {
            ReportUnavailable(
                "CHIP-LEVEL FACTORY RESET",
                "There is no ISP erase path, so no TRIM/ERASE was issued and no lock was removed.");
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
