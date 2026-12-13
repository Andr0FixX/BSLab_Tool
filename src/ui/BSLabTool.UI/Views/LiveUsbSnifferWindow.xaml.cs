using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace BSLabTool.UI.Views
{
    public partial class LiveUsbSnifferWindow : Window
    {
        private readonly ObservableCollection<UsbPacketItem> _packets = new();
        private DateTime _startTime = DateTime.Now;

        public LiveUsbSnifferWindow()
        {
            InitializeComponent();
            GridPackets.ItemsSource = _packets;

            // The USB capture engine (UsbDk / WinUSB URB reader) is not implemented yet, so this
            // window never fabricates traffic. It shows an explicit empty state instead.
            TxtCaptureStatus.Text = "RADAR STATUS: NO CAPTURE DRIVER — LIVE USB CAPTURE NOT IMPLEMENTED (ROADMAP 6.5)";
            DotStatus.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FFB800"));
            BtnToggleCapture.IsEnabled = false;
            BtnToggleCapture.Content = "▶ CAPTURE UNAVAILABLE";

            UpdateMetrics();
        }

        private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                DragMove();
            }
        }

        private void OnMinimizeClicked(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void OnCloseClicked(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void UpdateMetrics()
        {
            int outCount = 0;
            int inCount = 0;

            foreach (var packet in _packets)
            {
                if (packet.Direction.Contains("OUT", StringComparison.Ordinal))
                    outCount++;
                else
                    inCount++;
            }

            TxtPacketCount.Text = $"TOTAL: {_packets.Count} | OUT (TX): {outCount} | IN (RX): {inCount}";
        }

        private void OnPacketSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (GridPackets.SelectedItem is UsbPacketItem packet)
            {
                DisplayHexDump(packet);
            }
        }

        private void DisplayHexDump(UsbPacketItem packet)
        {
            TxtSelectedPacketSummary.Text = $" // Packet #{packet.No} [{packet.Direction} {packet.Endpoint}] {packet.Length} Bytes";
            TxtHexDump.Text = FormatHexDump(packet.RawBytes);
        }

        private string FormatHexDump(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return "00000000: [EMPTY PAYLOAD]";

            var sb = new StringBuilder();
            int length = bytes.Length;

            for (int i = 0; i < length; i += 16)
            {
                sb.AppendFormat("{0:X8}: ", i);

                for (int j = 0; j < 16; j++)
                {
                    if (i + j < length)
                        sb.AppendFormat("{0:X2} ", bytes[i + j]);
                    else
                        sb.Append("   ");

                    if (j == 7) sb.Append(' ');
                }

                sb.Append(" | ");

                for (int j = 0; j < 16; j++)
                {
                    if (i + j < length)
                    {
                        byte b = bytes[i + j];
                        sb.Append((b >= 32 && b <= 126) ? (char)b : '.');
                    }
                }

                sb.AppendLine();
            }

            return sb.ToString();
        }

        private void OnToggleCaptureClicked(object sender, RoutedEventArgs e)
        {
            // Honest state: there is no capture engine to start or pause.
            MessageBox.Show(
                "Live USB capture is not implemented in this build.\n\n" +
                "It needs a UsbDk / WinUSB URB reader (roadmap 6.5). No packets are being recorded.",
                "Capture Not Available",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        private void OnClearClicked(object sender, RoutedEventArgs e)
        {
            _packets.Clear();
            _startTime = DateTime.Now;
            TxtHexDump.Clear();
            UpdateMetrics();
        }

        private void OnExportPcapClicked(object sender, RoutedEventArgs e)
        {
            if (_packets.Count == 0)
            {
                MessageBox.Show(
                    "Nothing to export — no packets have been captured.\n\n" +
                    "The capture engine is not implemented yet, so this buffer is always empty.",
                    "No Packets",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var dlg = new SaveFileDialog
            {
                Title = "Export Captured Packets to Hex Log",
                Filter = "Text Log (*.txt)|*.txt",
                FileName = $"BSLab_USB_Capture_{DateTime.Now:yyyyMMdd_HHmmss}.txt"
            };

            if (dlg.ShowDialog() != true)
                return;

            var sb = new StringBuilder();
            sb.AppendLine("===============================================================================");
            sb.AppendLine("BS LAB TOOL™ PRO — HARDWARE USB HEX SNIFFER LOG");
            sb.AppendLine($"Exported on: {DateTime.Now}");
            sb.AppendLine($"Total Packets: {_packets.Count}");
            sb.AppendLine("===============================================================================\n");

            foreach (var p in _packets)
            {
                sb.AppendLine($"#{p.No} [{p.TimeDelta}ms] {p.Direction} {p.Endpoint} {p.TransferType} ({p.Length} bytes)");
                sb.AppendLine($"Summary: {p.Summary}");
                sb.AppendLine(FormatHexDump(p.RawBytes));
                sb.AppendLine(new string('-', 70));
            }

            try
            {
                File.WriteAllText(dlg.FileName, sb.ToString());
                MessageBox.Show($"{_packets.Count} packet(s) written to:\n{dlg.FileName}", "Export Complete",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Export failed: {ex.Message}", "Export Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OnCopyHexPayloadClicked(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(TxtHexDump.Text))
            {
                Clipboard.SetText(TxtHexDump.Text);
                MessageBox.Show("Raw Hex Buffer copied to clipboard!", "Copied", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
    }

    public class UsbPacketItem
    {
        public int No { get; set; }
        public string TimeDelta { get; set; } = "0.0";
        public string Direction { get; set; } = "OUT ➔";
        public string Endpoint { get; set; } = "EP 0x01 OUT";
        public string TransferType { get; set; } = "BULK";
        public int Length { get; set; }
        public string Summary { get; set; } = string.Empty;
        public byte[] RawBytes { get; set; } = Array.Empty<byte>();
        public string DirectionColor { get; set; } = "#00F0FF";
    }
}
