using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;

namespace BSLabTool.UI.Services
{
    /// <summary>
    /// Detects a Direct ISP (eMMC/UFS) adapter attached to the PC.
    /// Detection is best-effort and name/VID based; a null result means "no adapter
    /// detected" and callers must NOT claim a chip was identified.
    /// </summary>
    public class IspAdapterInfo
    {
        public string Name { get; set; } = string.Empty;
        public string VidPid { get; set; } = string.Empty;
        public string ComPort { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
    }

    public static class IspAdapterDetector
    {
        private static readonly string[] AdapterKeywords =
        {
            "EasyJTAG", "Medusa", "UFI", "Hydra", "ISP", "JTAG",
            "FT2232", "FT232H", "CH341", "Direct ISP"
        };

        private static readonly string[] KnownVids =
        {
            "VID_0403", // FTDI
            "VID_1A86", // CH341
            "VID_0483", // ST (some adapters)
        };

        public static IspAdapterInfo? Detect()
        {
            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT * FROM Win32_PnPEntity");
                foreach (ManagementObject obj in searcher.Get())
                {
                    string name = obj["Name"]?.ToString() ?? string.Empty;
                    string pnpId = obj["PNPDeviceID"]?.ToString() ?? string.Empty;

                    bool nameMatch = AdapterKeywords.Any(k =>
                        name.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0);
                    bool vidMatch = KnownVids.Any(v =>
                        pnpId.IndexOf(v, StringComparison.OrdinalIgnoreCase) >= 0) &&
                        AdapterKeywords.Any(k =>
                            pnpId.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0 ||
                            name.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0);

                    if (!nameMatch && !vidMatch) continue;

                    // Prefer devices that expose a COM port, but accept USB storage adapters too.
                    string comPort = ExtractComPort(name);
                    string vidPid = ExtractVidPid(pnpId);

                    return new IspAdapterInfo
                    {
                        Name = string.IsNullOrWhiteSpace(name) ? "Unknown ISP adapter" : name,
                        VidPid = string.IsNullOrWhiteSpace(vidPid) ? "VID_????&PID_????" : vidPid,
                        ComPort = comPort,
                        Kind = nameMatch ? "name-match" : "vid-match"
                    };
                }
            }
            catch
            {
                // Detection must never throw; absence is reported as null.
            }

            // Fallback: scan removable USB storage drives for a labelled adapter.
            try
            {
                foreach (var drive in DriveInfo.GetDrives())
                {
                    if (drive.DriveType != DriveType.Removable) continue;
                    if (!drive.IsReady) continue;
                    string label = drive.VolumeLabel ?? string.Empty;
                    if (AdapterKeywords.Any(k => label.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        return new IspAdapterInfo
                        {
                            Name = label,
                            VidPid = "USB-STORAGE",
                            ComPort = drive.Name,
                            Kind = "removable-drive"
                        };
                    }
                }
            }
            catch
            {
            }

            return null;
        }

        public static string Describe(IspAdapterInfo? adapter)
        {
            if (adapter == null)
                return "[ISP] No ISP adapter detected. Connect Hydra/EasyJTAG/UFI.";
            string port = string.IsNullOrWhiteSpace(adapter.ComPort) ? "n/a" : adapter.ComPort;
            return $"[ISP] Adapter detected: {adapter.Name} ({adapter.VidPid}) port={port}";
        }

        private static string ExtractComPort(string name)
        {
            int comIndex = name.IndexOf("COM", StringComparison.OrdinalIgnoreCase);
            if (comIndex < 0) return string.Empty;
            int end = name.IndexOf(')', comIndex);
            if (end < 0) end = name.Length;
            return name.Substring(comIndex, end - comIndex).Trim();
        }

        private static string ExtractVidPid(string pnpId)
        {
            int vidIndex = pnpId.IndexOf("VID_", StringComparison.OrdinalIgnoreCase);
            if (vidIndex < 0) return string.Empty;
            int end = pnpId.IndexOf('&', vidIndex);
            if (end < 0) end = pnpId.Length;
            string vid = pnpId.Substring(vidIndex, end - vidIndex);
            int pidIndex = pnpId.IndexOf("PID_", StringComparison.OrdinalIgnoreCase);
            string pid = string.Empty;
            if (pidIndex >= 0)
            {
                int pidEnd = pnpId.IndexOf('&', pidIndex);
                if (pidEnd < 0) pidEnd = pnpId.Length;
                pid = pnpId.Substring(pidIndex, pidEnd - pidIndex);
            }
            return string.IsNullOrWhiteSpace(pid) ? vid : $"{vid}&{pid}";
        }
    }
}