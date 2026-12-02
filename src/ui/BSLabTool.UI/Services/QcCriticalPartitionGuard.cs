using System;
using System.Linq;
using Microsoft.VisualBasic;

namespace BSLabTool.UI.Services
{
    public static class QcCriticalPartitionGuard
    {
        private static readonly string[] CriticalPartitionNames =
        {
            "xbl", "abl", "boot", "init_boot", "vendor_boot", "dtbo", "vbmeta",
            "modem", "md1img", "fsg", "frp", "persist", "seccfg", "nvram", "nvdata",
            "super", "system", "vendor", "product", "metadata", "userdata"
        };

        public static bool IsCritical(string? partitionName) =>
            !string.IsNullOrWhiteSpace(partitionName) &&
            CriticalPartitionNames.Any(c =>
            {
                var name = partitionName!.Trim();
                return name.Equals(c, StringComparison.OrdinalIgnoreCase) ||
                       name.StartsWith(c + "_", StringComparison.OrdinalIgnoreCase) ||
                       name.StartsWith(c + "-", StringComparison.OrdinalIgnoreCase);
            });

        public static bool Confirm(string partitionName, string operation)
        {
            if (!IsCritical(partitionName))
                return true;

            string typed = ShowInputDialog(
                $"CRITICAL PARTITION GUARD\n\n" +
                $"Partition: {partitionName}\n" +
                $"Operation: {operation}\n\n" +
                "This partition can brick the device or break boot/baseband/security state.\n" +
                $"Type '{partitionName}' to confirm, or leave blank/cancel to abort.");

            return string.Equals(typed?.Trim(), partitionName.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        public static bool Guard(string operationName, string confirmationWord, Action<string> log)
        {
            string typed = ShowInputDialog(
                $"DESTRUCTIVE OPERATION GUARD\n\n" +
                $"Operation: {operationName}\n\n" +
                "This action can erase security, account, or user data.\n" +
                $"Type '{confirmationWord}' to confirm, or leave blank/cancel to abort.");

            if (string.Equals(typed?.Trim(), confirmationWord.Trim(), StringComparison.OrdinalIgnoreCase))
                return true;

            log($"[*] {operationName} cancelled by destructive operation guard.");
            return false;
        }

        private static string ShowInputDialog(string prompt) =>
            Interaction.InputBox(prompt, "BSLab Tool Confirmation", string.Empty);
    }
}
