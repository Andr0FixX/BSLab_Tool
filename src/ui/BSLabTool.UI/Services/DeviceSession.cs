using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BSLabTool.UI.Services
{
    /// <summary>
    /// Transport/interface a device is currently exposing.
    /// </summary>
    public enum DeviceMode
    {
        Unknown = 0,
        Adb = 1,
        Fastboot = 2,
        MtkBrom = 3,
        QcEdl = 4,
        SamsungModem = 5,
        UnisocDiag = 6,
        IspJtag = 7
    }

    public sealed class DeviceSessionInfo
    {
        public DeviceSessionInfo(DeviceMode mode, string description, string? port = null)
        {
            Mode = mode;
            Description = description ?? string.Empty;
            Port = string.IsNullOrWhiteSpace(port) ? null : port;
        }

        public DeviceMode Mode { get; }
        public string Description { get; }
        public string? Port { get; }
        public bool IsDetected => Mode != DeviceMode.Unknown;

        public override string ToString() =>
            IsDetected ? $"{Mode} ({Port ?? "no port"}): {Description}" : "No device detected";
    }

    /// <summary>
    /// Phase 0.4 device abstraction. Phase 1 engines implement this so mode detection,
    /// connect/abort and result reporting live in one place instead of per-window.
    /// </summary>
    public interface IDeviceSession
    {
        DeviceMode Mode { get; }
        string? Port { get; }

        Task<DeviceSessionInfo> DetectAsync(CancellationToken cancellationToken = default);
        Task<OperationResult> ConnectAsync(CancellationToken cancellationToken = default);
        Task DisconnectAsync(CancellationToken cancellationToken = default);
        Task<OperationResult> AbortAsync(CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Pure classification of Windows serial-port device names into a device mode.
    /// Kept free of I/O so it can be unit tested without hardware.
    /// </summary>
    public static class DeviceProbe
    {
        public static DeviceSessionInfo ClassifySerialPort(string driverName, string? port = null)
        {
            string name = (driverName ?? string.Empty).Trim();
            if (name.Length == 0)
                return new DeviceSessionInfo(DeviceMode.Unknown, "No device", port);

            string lower = name.ToLowerInvariant();

            if (Matches(lower, "qcusb", "qualcomm", "9008", "qdloader", "hs-usb"))
                return new DeviceSessionInfo(DeviceMode.QcEdl, "Qualcomm EDL / Diag serial interface", port);

            if (Matches(lower, "mtk", "mediatek", "preloader", "brom"))
                return new DeviceSessionInfo(DeviceMode.MtkBrom, "MediaTek Preloader / BROM interface", port);

            if (Matches(lower, "sprd", "unisoc", "spreadtrum", "u2s"))
                return new DeviceSessionInfo(DeviceMode.UnisocDiag, "Unisoc SPD diagnostic interface", port);

            if (Matches(lower, "ssud", "samsung", "sec_", "modem"))
                return new DeviceSessionInfo(DeviceMode.SamsungModem, "Samsung modem / MTP AT interface", port);

            if (Matches(lower, "ftdi", "ft2232", "ch341", "isp"))
                return new DeviceSessionInfo(DeviceMode.IspJtag, "ISP / JTAG programmer", port);

            if (Matches(lower, "fastboot", "bootloader"))
                return new DeviceSessionInfo(DeviceMode.Fastboot, "Android fastboot interface", port);

            if (Matches(lower, "adb"))
                return new DeviceSessionInfo(DeviceMode.Adb, "Android debug bridge", port);

            return new DeviceSessionInfo(DeviceMode.Unknown, name, port);
        }

        /// <summary>
        /// Classifies a set of serial port names and returns the first recognised interface.
        /// Order is deterministic so the same bench always resolves to the same mode.
        /// </summary>
        public static DeviceSessionInfo DetectFromSerialPorts(IEnumerable<string>? portNames)
        {
            if (portNames == null) return new DeviceSessionInfo(DeviceMode.Unknown, "No serial ports");

            foreach (string name in portNames.Where(n => !string.IsNullOrWhiteSpace(n)))
            {
                DeviceSessionInfo info = ClassifySerialPort(name);
                if (info.IsDetected) return info;
            }

            return new DeviceSessionInfo(DeviceMode.Unknown, "No recognised device interface");
        }

        private static bool Matches(string value, params string[] tokens) =>
            tokens.Any(t => value.Contains(t, StringComparison.Ordinal));
    }
}
