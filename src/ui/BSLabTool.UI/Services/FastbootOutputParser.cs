using System;
using System.IO;
using System.Text.RegularExpressions;

namespace BSLabTool.UI.Services
{
    public static class FastbootOutputParser
    {
        public static bool IsDeviceListed(string output)
        {
            if (string.IsNullOrWhiteSpace(output)) return false;
            foreach (string line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && parts[1].Contains("fastboot", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        public static bool IsCommandSuccessful(string output)
        {
            if (string.IsNullOrWhiteSpace(output)) return false;
            string lower = output.ToLowerInvariant();
            if (lower.Contains("failed") || lower.Contains("error") || lower.Contains("unknown") ||
                lower.Contains("not found") || lower.Contains("not allowed") || lower.Contains("cancelled"))
            {
                return false;
            }
            return lower.Contains("okay") || lower.Contains("finished");
        }

        /// <summary>
        /// True when fastboot actually answered a device query, as opposed to a host-side
        /// error, an empty string or a waiting-for-device hint. Used so no value is invented
        /// when the phone is not in fastboot mode.
        /// </summary>
        public static bool IsFastbootAnswered(string output)
        {
            if (string.IsNullOrWhiteSpace(output)) return false;

            string trimmed = output.Trim();
            if (trimmed.StartsWith("[-]", StringComparison.Ordinal)) return false;

            string lower = trimmed.ToLowerInvariant();
            if (lower.Contains("waiting for device") || lower.Contains("no devices") ||
                lower.Contains("cannot open") || lower.Contains("not recognized") ||
                lower.Contains("is not recognized") || lower.Contains("command failed"))
            {
                return false;
            }

            return !lower.Contains("error:") && !lower.Contains("failed");
        }

        public static string GetVarValue(string output, string key)
        {
            if (string.IsNullOrWhiteSpace(output)) return "";
            foreach (string raw in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = raw.Trim();
                if (line.StartsWith("(bootloader)", StringComparison.OrdinalIgnoreCase))
                {
                    line = line.Substring("(bootloader)".Length).TrimStart();
                }

                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                if (!line.Substring(0, colon).Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) continue;

                return line.Substring(colon + 1).Trim();
            }
            return "";
        }

        public static bool IsUnlockedValue(string value)
        {
            return value.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
                   value.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                   value.Equals("1", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsFlashFailureLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return false;
            return line.Contains("FAILED", StringComparison.OrdinalIgnoreCase) ||
                   line.Contains("error:", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Finds the image-*.zip referenced by flash-all.bat's update command.
        /// Returns only the file name, or null when no update image is referenced.
        /// </summary>
        public static string? FindReferencedImageZip(string flashAllBatContent)
        {
            if (string.IsNullOrWhiteSpace(flashAllBatContent)) return null;

            foreach (string line in flashAllBatContent.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!line.Contains("update", StringComparison.OrdinalIgnoreCase)) continue;

                Match match = Regex.Match(line, "image-[^\"\\s]+?\\.zip", RegexOptions.IgnoreCase);
                if (match.Success)
                {
                    return Path.GetFileName(match.Value);
                }
            }

            return null;
        }
    }
}
