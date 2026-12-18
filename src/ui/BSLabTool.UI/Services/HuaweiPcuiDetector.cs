using System;
using System.IO.Ports;
using System.Management;
using System.Linq;

namespace BSLabTool.UI.Services
{
    public class HuaweiPcuiPort
    {
        public string PortName { get; set; } = string.Empty;
        public string Chipset { get; set; } = string.Empty;
    }

    public static class HuaweiPcuiDetector
    {
        public static HuaweiPcuiPort? Detect()
        {
            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT * FROM Win32_PnPEntity WHERE Name LIKE '%HUAWEI USB COM 1.0%'");
                foreach (ManagementObject obj in searcher.Get())
                {
                    string name = obj["Name"]?.ToString() ?? string.Empty;
                    // Extract COM port
                    int comIndex = name.IndexOf("COM", StringComparison.OrdinalIgnoreCase);
                    string portName = string.Empty;
                    if (comIndex >= 0)
                    {
                        int end = name.IndexOf(')', comIndex);
                        if (end < 0) end = name.Length;
                        portName = name.Substring(comIndex, end - comIndex).Trim();
                    }
                    if (string.IsNullOrWhiteSpace(portName))
                    {
                        continue;
                    }
                    return new HuaweiPcuiPort { PortName = portName };
                }
            }
            catch
            {
            }
            return null;
        }
    }
}
