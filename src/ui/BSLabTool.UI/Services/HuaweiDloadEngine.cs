using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Text;

namespace BSLabTool.UI.Services
{
    /// <summary>One section inside a Huawei UPDATE.APP container.</summary>
    public sealed record HuaweiAppSection(string Name, long Offset, long Size);

    /// <summary>
    /// Huawei DLOAD (3-slot upgrade) helper.
    ///
    /// In Upgrade mode the phone flashes /dload/UPDATE.APP from a USB drive or SD card
    /// by itself. This class only does real, observable work: it detects Huawei USB
    /// devices, finds the /dload/UPDATE.APP package on a mounted drive, and parses
    /// the UPDATE.APP section table (magic 55 AA 5A A5). It never claims a flash.
    /// </summary>
    public static class HuaweiDloadEngine
    {
        private static readonly byte[] Magic = { 0x55, 0xAA, 0x5A, 0xA5 };
        private const int MaxHeaderSize = 1024;
        private const int MinHeaderSize = 76;

        /// <summary>Names that indicate a Huawei phone is in Upgrade / DLOAD or bootloader mode.</summary>
        private static readonly string[] UpgradeIndicators =
        {
            "USB COM 1.0", "Upgrade", "Download", "Fastboot", "Bootloader", "Android Adapter", "Android Bootloader"
        };

        public static bool LooksLikeUpgradeMode(string friendlyName)
        {
            if (string.IsNullOrWhiteSpace(friendlyName)) return false;
            if (friendlyName.Contains("PCUI", StringComparison.OrdinalIgnoreCase)) return false;
            return UpgradeIndicators.Any(i => friendlyName.Contains(i, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Present USB devices with Huawei VID_12D1. Returns friendly names.</summary>
        public static IReadOnlyList<string> DetectHuaweiUsbDevices()
        {
            var names = new List<string>();
            try
            {
                using var searcher = new ManagementObjectSearcher(
                    "SELECT * FROM Win32_PnPEntity WHERE PNPDeviceID LIKE '%VID_12D1%'");
                foreach (ManagementObject obj in searcher.Get())
                {
                    string name = obj["Name"]?.ToString() ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(name) && !names.Contains(name)) names.Add(name);
                }
            }
            catch
            {
            }
            return names;
        }

        /// <summary>
        /// Looks for &lt;drive&gt;\dload\UPDATE.APP on every ready drive (removable drives
        /// first). Returns the full path, or null when no /dload/ folder is found.
        /// </summary>
        public static string? FindDloadUpdateApp()
        {
            IEnumerable<DriveInfo> drives;
            try
            {
                drives = DriveInfo.GetDrives()
                    .Where(d => d.IsReady)
                    .OrderByDescending(d => d.DriveType == DriveType.Removable)
                    .ToList();
            }
            catch
            {
                return null;
            }

            foreach (DriveInfo drive in drives)
            {
                string? root = drive.RootDirectory?.FullName;
                if (string.IsNullOrWhiteSpace(root)) continue;
                try
                {
                    foreach (string dir in Directory.EnumerateDirectories(root))
                    {
                        if (!Path.GetFileName(dir).Equals("dload", StringComparison.OrdinalIgnoreCase)) continue;
                        foreach (string file in Directory.EnumerateFiles(dir))
                        {
                            if (Path.GetFileName(file).Equals("UPDATE.APP", StringComparison.OrdinalIgnoreCase))
                            {
                                return file;
                            }
                        }
                    }
                }
                catch
                {
                    // Drive not readable (no medium, permission): try the next one.
                }
            }
            return null;
        }

        /// <summary>
        /// Parses the section table of a Huawei UPDATE.APP. Returns an empty list when
        /// the file does not start with the Huawei magic or holds no valid section.
        /// </summary>
        public static IReadOnlyList<HuaweiAppSection> ParseUpdateAppSections(string path)
        {
            var sections = new List<HuaweiAppSection>();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return sections;

            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (fs.Length < MinHeaderSize) return sections;

                long pos = 0;
                long length = fs.Length;
                byte[] intBuf = new byte[4];
                byte[] nameBuf = new byte[16];

                while (pos + MinHeaderSize <= length)
                {
                    fs.Position = pos;
                    if (fs.Read(nameBuf, 0, 4) < 4) break;
                    if (nameBuf[0] != Magic[0] || nameBuf[1] != Magic[1] || nameBuf[2] != Magic[2] || nameBuf[3] != Magic[3])
                    {
                        pos++;
                        continue;
                    }

                    fs.Read(intBuf, 0, 4);
                    int headerSize = BitConverter.ToInt32(intBuf, 0);
                    if (headerSize < MinHeaderSize || headerSize > MaxHeaderSize)
                    {
                        pos++;
                        continue;
                    }

                    // Header layout: magic(4) headerSize(4) [16 bytes] payloadSize(4) [32 bytes] name(16) [rest]
                    fs.Position = pos + 8 + 16;
                    fs.Read(intBuf, 0, 4);
                    long payloadSize = BitConverter.ToUInt32(intBuf, 0);
                    fs.Position = pos + 8 + 16 + 4 + 32;
                    fs.Read(nameBuf, 0, 16);

                    string name = Encoding.ASCII.GetString(nameBuf).Split('\0')[0].Trim();
                    if (string.IsNullOrEmpty(name)) name = $"SECTION_{sections.Count + 1}";

                    long payloadOffset = pos + headerSize;
                    if (payloadSize < 0 || payloadOffset + payloadSize > length)
                    {
                        // Truncated or bogus section: stop instead of inventing one.
                        break;
                    }

                    sections.Add(new HuaweiAppSection(name, payloadOffset, payloadSize));
                    long next = payloadOffset + payloadSize;
                    long rem = payloadSize % 4;
                    if (rem != 0) next += 4 - rem;
                    pos = next;
                }
            }
            catch
            {
                return new List<HuaweiAppSection>();
            }

            return sections;
        }

        /// <summary>True when the section list holds a section whose name contains the slot name.</summary>
        public static bool HasSlot(IReadOnlyList<HuaweiAppSection> sections, string slot)
        {
            return sections.Any(s => s.Name.Contains(slot, StringComparison.OrdinalIgnoreCase));
        }
    }
}
