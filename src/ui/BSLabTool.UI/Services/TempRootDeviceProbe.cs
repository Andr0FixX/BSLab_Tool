using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace BSLabTool.UI.Services
{
    /// <summary>Everything the tool could actually read from a booted device over ADB.</summary>
    public sealed class TempRootDeviceInfo
    {
        public string Serial { get; set; } = "";
        public string Model { get; set; } = "";
        public string DeviceCodename { get; set; } = "";
        public string Manufacturer { get; set; } = "";
        public string BuildDisplayId { get; set; } = "";
        public string AndroidRelease { get; set; } = "";
        public string SecurityPatch { get; set; } = "";
        public string KernelRelease { get; set; } = "";
        public string PageSize { get; set; } = "";
        public string Abi { get; set; } = "";
        public string Selinux { get; set; } = "";
        public bool AdbConnected { get; set; }
        public bool RootShell { get; set; }

        /// <summary>Kernel release normalised to x.y.z for manifest comparison.</summary>
        public string KernelBase => TempRootCatalog.BaseRelease(KernelRelease);

        public bool HasIdentity => !string.IsNullOrWhiteSpace(Model) || !string.IsNullOrWhiteSpace(KernelRelease);

        public string ToAiContext()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Serial: {Serial}");
            sb.AppendLine($"Manufacturer: {Manufacturer}");
            sb.AppendLine($"Model: {Model}");
            sb.AppendLine($"Device codename: {DeviceCodename}");
            sb.AppendLine($"Build display id: {BuildDisplayId}");
            sb.AppendLine($"Android release: {AndroidRelease}");
            sb.AppendLine($"Security patch: {SecurityPatch}");
            sb.AppendLine($"Kernel release (uname -r): {KernelRelease}");
            sb.AppendLine($"Page size: {PageSize}");
            sb.AppendLine($"Primary ABI: {Abi}");
            sb.AppendLine($"SELinux: {Selinux}");
            sb.AppendLine($"ADB shell uid=0: {(RootShell ? "yes" : "no")}");
            return sb.ToString();
        }

        public string ToReadableBlock()
        {
            var sb = new StringBuilder();
            void Row(string label, string value)
                => sb.AppendLine($"{label,-22}{(string.IsNullOrWhiteSpace(value) ? "(not reported)" : value)}");

            Row("Serial", Serial);
            Row("Manufacturer", Manufacturer);
            Row("Model", Model);
            Row("Device codename", DeviceCodename);
            Row("Build display id", BuildDisplayId);
            Row("Android release", AndroidRelease);
            Row("Security patch", SecurityPatch);
            Row("Kernel release", KernelRelease);
            Row("Page size", PageSize);
            Row("Primary ABI", Abi);
            Row("SELinux", Selinux);
            Row("ADB root shell", RootShell ? "yes (uid=0)" : "no");
            return sb.ToString();
        }

        /// <summary>Compact pipe-separated block for the narrow device card. Long values wrap.</summary>
        public string ToCompactBlock()
        {
            string V(string value) => string.IsNullOrWhiteSpace(value) ? "(not reported)" : value.Trim();

            var sb = new StringBuilder();
            sb.AppendLine($"Serial: {V(Serial)}  |  Model: {V(Model)}");
            sb.AppendLine($"Manufacturer: {V(Manufacturer)}  |  Codename: {V(DeviceCodename)}");
            sb.AppendLine($"Android: {V(AndroidRelease)}  |  Build: {V(BuildDisplayId)}  |  SPL: {V(SecurityPatch)}");
            sb.AppendLine($"Kernel: {V(KernelRelease)}  |  Page: {V(PageSize)}  |  ABI: {V(Abi)}");
            sb.AppendLine($"SELinux: {V(Selinux)}  |  ADB shell: {(RootShell ? "uid=0 (root)" : "not root")}");
            return sb.ToString();
        }
    }

    /// <summary>
    /// Parses raw ADB output. Kept free of process launching so it can be unit tested
    /// against real captured output.
    /// </summary>
    public static class TempRootDeviceProbe
    {
        private static readonly Regex ModelPattern = new(@"^\[ro\.product\.model\]:\s*\[(.*?)\]\s*$", RegexOptions.Multiline);
        private static readonly Regex DevicePattern = new(@"^\[ro\.product\.device\]:\s*\[(.*?)\]\s*$", RegexOptions.Multiline);
        private static readonly Regex ManufacturerPattern = new(@"^\[ro\.product\.manufacturer\]:\s*\[(.*?)\]\s*$", RegexOptions.Multiline);
        private static readonly Regex BuildPattern = new(@"^\[ro\.build\.display\.id\]:\s*\[(.*?)\]\s*$", RegexOptions.Multiline);
        private static readonly Regex ReleasePattern = new(@"^\[ro\.build\.version\.release\]:\s*\[(.*?)\]\s*$", RegexOptions.Multiline);
        private static readonly Regex PatchPattern = new(@"^\[ro\.build\.version\.security_patch\]:\s*\[(.*?)\]\s*$", RegexOptions.Multiline);
        private static readonly Regex AbiPattern = new(@"^\[ro\.product\.cpu\.abi\]:\s*\[(.*?)\]\s*$", RegexOptions.Multiline);
        private static readonly Regex SelinuxPattern = new(@"^\[ro\.boot\.selinux\]:\s*\[(.*?)\]\s*$", RegexOptions.Multiline);

        /// <summary>Parses the output of <c>adb devices -l</c> and returns the first usable serial.</summary>
        public static string? ParseFirstSerial(string? adbDevicesOutput)
        {
            if (string.IsNullOrWhiteSpace(adbDevicesOutput)) return null;

            foreach (string raw in adbDevicesOutput.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase)) continue;
                if (line.StartsWith("*", StringComparison.Ordinal)) continue;
                if (line.StartsWith("adb server", StringComparison.OrdinalIgnoreCase)) continue;

                string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                if (!string.Equals(parts[1], "device", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(parts[0], "unauthorized", StringComparison.OrdinalIgnoreCase)) continue;

                return parts[0];
            }

            return null;
        }

        /// <summary>Parses the multi-line <c>getprop</c> dump into a device identity.</summary>
        public static TempRootDeviceInfo Parse(string getpropOutput, string unameOutput, string pageSizeOutput, string idOutput)
        {
            var info = new TempRootDeviceInfo
            {
                Model = First(ModelPattern, getpropOutput),
                DeviceCodename = First(DevicePattern, getpropOutput),
                Manufacturer = First(ManufacturerPattern, getpropOutput),
                BuildDisplayId = First(BuildPattern, getpropOutput),
                AndroidRelease = First(ReleasePattern, getpropOutput),
                SecurityPatch = First(PatchPattern, getpropOutput),
                Abi = First(AbiPattern, getpropOutput),
                Selinux = First(SelinuxPattern, getpropOutput),
                KernelRelease = CleanFirstLine(unameOutput),
                PageSize = CleanFirstLine(pageSizeOutput)
            };

            info.RootShell = (idOutput ?? "").Contains("uid=0", StringComparison.Ordinal);
            return info;
        }

        private static string First(Regex pattern, string? input)
        {
            if (string.IsNullOrWhiteSpace(input)) return "";
            Match m = pattern.Match(input);
            return m.Success ? m.Groups[1].Value.Trim() : "";
        }

        private static string CleanFirstLine(string? input)
        {
            if (string.IsNullOrWhiteSpace(input)) return "";
            foreach (string raw in input.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("error", StringComparison.OrdinalIgnoreCase)) continue;
                if (line.StartsWith("adb:", StringComparison.OrdinalIgnoreCase)) continue;
                return line;
            }

            return "";
        }
    }
}
