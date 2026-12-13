using System;
using System.Collections.Generic;

namespace BSLabTool.UI.Services
{
    public sealed class XiaomiDevicePreflightResult
    {
        public string Product { get; init; } = "";
        public string Unlocked { get; init; } = "";
        public string AntiRollback { get; init; } = "";
        public string CurrentSlot { get; init; } = "";
        public IReadOnlyList<string> BlockingFindings { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
        public bool IsSafeToFlash => BlockingFindings.Count == 0;
    }

    public static class XiaomiDevicePreflight
    {
        public static XiaomiDevicePreflightResult Evaluate(
            string productOutput,
            string unlockedOutput,
            string antiOutput,
            string slotOutput)
        {
            var blocking = new List<string>();
            var warnings = new List<string>();

            string product = FastbootOutputParser.GetVarValue(productOutput, "product");
            string unlocked = FastbootOutputParser.GetVarValue(unlockedOutput, "unlocked");
            string anti = FastbootOutputParser.GetVarValue(antiOutput, "anti");
            string slot = FastbootOutputParser.GetVarValue(slotOutput, "current-slot");

            if (string.IsNullOrWhiteSpace(product) || product.Equals("unknown", StringComparison.OrdinalIgnoreCase))
            {
                blocking.Add("Could not read the device product codename; refusing to flash.");
            }

            if (string.IsNullOrWhiteSpace(unlocked))
            {
                warnings.Add("Bootloader unlock state was not reported; verify it manually.");
            }
            else if (!FastbootOutputParser.IsUnlockedValue(unlocked))
            {
                blocking.Add($"Bootloader is locked (unlocked={unlocked}); flash_all.bat cannot run safely.");
            }

            if (string.IsNullOrWhiteSpace(anti))
            {
                warnings.Add("Anti-rollback index was not reported; verify the ROM is not a downgrade.");
            }
            else if (!anti.Trim().Equals("0", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"Anti-rollback index is {anti.Trim()}; downgrading firmware may permanently brick the device.");
            }

            return new XiaomiDevicePreflightResult
            {
                Product = product.Trim(),
                Unlocked = unlocked.Trim(),
                AntiRollback = anti.Trim(),
                CurrentSlot = slot.Trim(),
                BlockingFindings = blocking,
                Warnings = warnings
            };
        }
    }
}
