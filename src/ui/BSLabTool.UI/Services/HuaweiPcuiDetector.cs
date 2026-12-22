using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Management;
using System.Linq;

namespace BSLabTool.UI.Services
{
    public class HuaweiPcuiPort
    {
        public string PortName { get; set; } = string.Empty;
        public string Chipset { get; set; } = string.Empty;
        public string FriendlyName { get; set; } = string.Empty;
    }

    public static class HuaweiPcuiDetector
    {
        /// <summary>
        /// Finds the Huawei PCUI COM port (Manufacture Mode). Falls back to the
        /// HUAWEI USB COM 1.0 test-point port, then to a Huawei modem/serial port.
        /// Returns null when no Huawei COM port is present.
        /// </summary>
        public static HuaweiPcuiPort? Detect()
        {
            try
            {
                var found = new List<HuaweiPcuiPort>();
                using var searcher = new ManagementObjectSearcher(
                    "SELECT * FROM Win32_PnPEntity WHERE PNPDeviceID LIKE '%VID_12D1%' OR Name LIKE '%HUAWEI USB COM 1.0%' OR Name LIKE '%PCUI%'");
                foreach (ManagementObject obj in searcher.Get())
                {
                    string name = obj["Name"]?.ToString() ?? string.Empty;
                    string pnpId = obj["PNPDeviceID"]?.ToString() ?? string.Empty;
                    if (!name.Contains("HUAWEI", StringComparison.OrdinalIgnoreCase) &&
                        !name.Contains("PCUI", StringComparison.OrdinalIgnoreCase) &&
                        !pnpId.Contains("VID_12D1", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string portName = ExtractComPort(name);
                    if (string.IsNullOrWhiteSpace(portName)) continue;
                    found.Add(new HuaweiPcuiPort { PortName = portName, FriendlyName = name });
                }

                HuaweiPcuiPort? pcui = found.FirstOrDefault(p => p.FriendlyName.Contains("PCUI", StringComparison.OrdinalIgnoreCase));
                if (pcui != null) return pcui;

                HuaweiPcuiPort? com10 = found.FirstOrDefault(p => p.FriendlyName.Contains("USB COM 1.0", StringComparison.OrdinalIgnoreCase));
                if (com10 != null) return com10;

                return found.FirstOrDefault(p =>
                    !p.FriendlyName.Contains("DBAdapter", StringComparison.OrdinalIgnoreCase) &&
                    (p.FriendlyName.Contains("Modem", StringComparison.OrdinalIgnoreCase) ||
                     p.FriendlyName.Contains("Serial", StringComparison.OrdinalIgnoreCase) ||
                     p.FriendlyName.Contains("HUAWEI", StringComparison.OrdinalIgnoreCase)));
            }
            catch
            {
            }
            return null;
        }

        private static string ExtractComPort(string name)
        {
            int comIndex = name.IndexOf("COM", StringComparison.OrdinalIgnoreCase);
            if (comIndex < 0) return string.Empty;
            int end = name.IndexOf(')', comIndex);
            if (end < 0) end = name.Length;
            return name.Substring(comIndex, end - comIndex).Trim();
        }
    }
}
