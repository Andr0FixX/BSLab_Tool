using System;
using System.Management;

namespace BSLabTool.UI.Services
{
    /// <summary>
    /// Checks whether a connected device is a Xiaomi device in Qualcomm EDL 9008 mode.
    /// VID_2717 is Xiaomi's USB vendor ID. Brand text (Xiaomi / Redmi / POCO) alone is
    /// not enough: the device must also show Qualcomm EDL evidence, so a Xiaomi phone
    /// in ADB or MTP mode never triggers an EDL auth message.
    /// </summary>
    public static class XiaomiEdlDetector
    {
        public static bool IsXiaomiEdl(string? name, string? pnpDeviceId)
        {
            string pnp = (pnpDeviceId ?? string.Empty).ToUpperInvariant();
            string text = (name ?? string.Empty).ToUpperInvariant();

            bool xiaomiBrand =
                pnp.Contains("VID_2717", StringComparison.Ordinal) ||
                text.Contains("XIAOMI", StringComparison.Ordinal) ||
                text.Contains("REDMI", StringComparison.Ordinal) ||
                text.Contains("POCO", StringComparison.Ordinal);

            // Qualcomm EDL evidence: the generic 9008 VID/PID, Xiaomi's own VID_2717 with
            // an EDL load, or the QDLoader 9008 device name.
            bool edlEvidence =
                pnp.Contains("VID_05C6&PID_9008", StringComparison.Ordinal) ||
                (pnp.Contains("VID_2717", StringComparison.Ordinal) &&
                 (pnp.Contains("PID_9008", StringComparison.Ordinal) || pnp.Contains("PID_900E", StringComparison.Ordinal))) ||
                (text.Contains("QDLOADER", StringComparison.Ordinal) && text.Contains("9008", StringComparison.Ordinal));

            return xiaomiBrand && edlEvidence;
        }

        /// <summary>Reads the present PnP device list and applies <see cref="IsXiaomiEdl"/>.</summary>
        public static bool IsConnected()
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(
                    "SELECT Name, PNPDeviceID FROM Win32_PnPEntity WHERE PNPDeviceID LIKE '%VID_2717%' OR PNPDeviceID LIKE '%PID_9008%' OR Name LIKE '%Xiaomi%' OR Name LIKE '%Redmi%' OR Name LIKE '%POCO%' OR Name LIKE '%QDLoader%'");
                foreach (ManagementObject obj in searcher.Get())
                {
                    string name = obj["Name"]?.ToString() ?? string.Empty;
                    string pnp = obj["PNPDeviceID"]?.ToString() ?? string.Empty;
                    if (IsXiaomiEdl(name, pnp)) return true;
                }
            }
            catch
            {
                // A WMI query failure is not evidence of an absent device; report false.
            }
            return false;
        }
    }
}
