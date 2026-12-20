using System;
using System.Collections.Generic;
using System.Linq;

namespace BSLabTool.UI.Services
{
    /// <summary>
    /// Builds the honest, deterministic Temp Root messages: the "no loader" answer and the
    /// compatibility answer. Kept free of UI and ADB so the exact wording can be unit tested.
    /// </summary>
    public static class TempRootAdvice
    {
        private static readonly Dictionary<string, string> BrandNames = new(StringComparer.OrdinalIgnoreCase)
        {
            ["HUAWEI"] = "Huawei",
            ["HONOR"] = "Honor",
            ["XIAOMI"] = "Xiaomi",
            ["SAMSUNG"] = "Samsung",
            ["ONEPLUS"] = "OnePlus",
            ["GOOGLE"] = "Google",
            ["MOTOROLA"] = "Motorola",
            ["VIVO"] = "vivo",
            ["OPPO"] = "OPPO",
            ["REALME"] = "realme"
        };

        private static readonly Dictionary<string, string> FriendlyModels = new(StringComparer.OrdinalIgnoreCase)
        {
            ["RNE-L21"] = "Mate 10 Lite",
            ["RNE-L01"] = "Mate 10 Lite",
            ["RNE-L03"] = "Mate 10 Lite",
            ["RNE-L23"] = "Mate 10 Lite"
        };

        /// <summary>Readable device name, e.g. "Huawei Mate 10 Lite" for manufacturer HUAWEI + model RNE-L21.</summary>
        public static string DisplayName(TempRootDeviceInfo? device)
        {
            if (device == null || !device.HasIdentity) return "Unknown device";

            string manufacturer = (device.Manufacturer ?? "").Trim();
            if (BrandNames.TryGetValue(manufacturer, out string? brand)) manufacturer = brand;

            string model = (device.Model ?? "").Trim();
            if (FriendlyModels.TryGetValue(model, out string? friendly)) model = friendly;
            else if (model.Length == 0) model = (device.DeviceCodename ?? "").Trim();

            string name = string.Join(" ", new[] { manufacturer, model }.Where(p => p.Length > 0));
            return name.Length == 0 ? "Unknown device" : name;
        }

        /// <summary>Major.minor kernel release, e.g. "4.9.77-android8" -> "4.9".</summary>
        public static string KernelShort(string? kernelRelease)
        {
            string baseRelease = TempRootCatalog.BaseRelease(kernelRelease);
            if (baseRelease.Length == 0) return "unknown";

            string[] parts = baseRelease.Split('.');
            if (parts.Length >= 2 && int.TryParse(parts[0], out _) && int.TryParse(parts[1], out _))
            {
                return parts[0] + "." + parts[1];
            }

            return baseRelease;
        }

        public static bool IsHuawei(TempRootDeviceInfo? device)
        {
            if (device == null) return false;
            return (device.Manufacturer ?? "").Contains("HUAWEI", StringComparison.OrdinalIgnoreCase)
                   || (device.Manufacturer ?? "").Contains("HONOR", StringComparison.OrdinalIgnoreCase)
                   || (device.DeviceCodename ?? "").StartsWith("HW", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// States a permanent root route only where one is well known. For Huawei Kirin phones
        /// that is PotatoNV (bootloader unlock code) plus Magisk.
        /// </summary>
        public static string PermanentRootHint(TempRootDeviceInfo? device)
        {
            return IsHuawei(device)
                ? "Permanent root: PotatoNV + Magisk."
                : "Permanent root: not determined by this tool.";
        }

        /// <summary>Exact honest log line when no temporary root loader covers the device.</summary>
        public static string BuildNoLoaderLine(TempRootDeviceInfo device)
        {
            return $"[TEMP ROOT] No temporary root loader for {DisplayName(device)} (kernel {KernelShort(device.KernelRelease)}). " +
                   PermanentRootHint(device);
        }

        /// <summary>
        /// Exact honest log line for Check Compatibility. Compatibility table rows win; when the
        /// table has no row, an exact manifest match is still reported. Otherwise "No loader found.".
        /// </summary>
        public static string BuildCompatibilityLine(
            TempRootDeviceInfo device,
            IReadOnlyList<TempRootCompatibilityEntry> tableRows,
            IReadOnlyList<TempRootMatch>? manifestMatches = null)
        {
            string name = DisplayName(device);

            if (tableRows != null && tableRows.Count > 0)
            {
                TempRootCompatibilityEntry first = tableRows[0];
                string kernel = string.IsNullOrWhiteSpace(first.Kernel) ? "kernel not published" : first.Kernel;
                string more = tableRows.Count > 1 ? $" (+{tableRows.Count - 1} more row(s))" : "";
                return $"[TEMP ROOT] Compatibility: {name} → {first.Loader} [{first.Verification}] ({first.Model}, {kernel}){more}";
            }

            TempRootMatch? supported = manifestMatches?.FirstOrDefault(m => m.IsSupported);
            if (supported != null)
            {
                return $"[TEMP ROOT] Compatibility: {name} → {supported.Loader.Name} [{supported.VerificationLabel}]";
            }

            return $"[TEMP ROOT] Compatibility: {name} → No loader found.";
        }
    }
}
