using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace BSLabTool.UI.Services
{
    public sealed class XiaomiFlashScriptInspection
    {
        public bool IsValid => BlockedFindings.Count == 0;
        public string ScriptName { get; init; } = "";
        public string Sha256 { get; init; } = "";
        public int FastbootCommandCount { get; init; }
        public IReadOnlyList<string> BlockedFindings { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    }

    /// <summary>
    /// Validates a Xiaomi fastboot ROM script before execution. The filename must be
    /// exactly flash_all.bat, and the script must contain expected fastboot commands
    /// without dangerous lock/partition operations.
    /// </summary>
    public static class XiaomiFlashScriptInspector
    {
        private static readonly Regex FastbootCommand = new(
            @"\bfastboot(?:\.exe)?\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex CriticalFastbootCommand = new(
            @"\bfastboot(?:\.exe)?\b[^\r\n]*\b(?:oem\s+lock|flashing\s+lock|erase\s+persist|erase\s+modemst1|erase\s+modemst2|erase\s+fsg|flash\s+persist|flash\s+modemst1|flash\s+modemst2)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex ShellDanger = new(
            @"\b(?:diskpart|powershell|pwsh|curl|wget)\b|https?://",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex UserdataWipe = new(
            @"\bfastboot(?:\.exe)?\b[^\r\n]*\b(?:erase\s+userdata|\-w)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static XiaomiFlashScriptInspection Inspect(string scriptPath)
        {
            var blocked = new List<string>();
            var warnings = new List<string>();

            if (string.IsNullOrWhiteSpace(scriptPath) || !File.Exists(scriptPath))
            {
                blocked.Add("Script file does not exist.");
                return new XiaomiFlashScriptInspection
                {
                    ScriptName = Path.GetFileName(scriptPath ?? ""),
                    BlockedFindings = blocked
                };
            }

            string scriptName = Path.GetFileName(scriptPath);
            if (!scriptName.Equals("flash_all.bat", StringComparison.OrdinalIgnoreCase))
            {
                if (scriptName.Equals("flash_all_lock.bat", StringComparison.OrdinalIgnoreCase))
                {
                    blocked.Add("flash_all_lock.bat is blocked because it relocks the bootloader.");
                }
                else if (scriptName.Equals("flash_all_except_storage.bat", StringComparison.OrdinalIgnoreCase))
                {
                    blocked.Add("flash_all_except_storage.bat is not the expected full-flash script.");
                }
                else
                {
                    blocked.Add($"Unexpected script name: {scriptName}. Only flash_all.bat is allowed.");
                }
            }

            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(scriptPath);
            }
            catch (Exception ex)
            {
                blocked.Add($"Could not read script: {ex.Message}");
                return new XiaomiFlashScriptInspection
                {
                    ScriptName = scriptName,
                    BlockedFindings = blocked
                };
            }

            string hash = Convert.ToHexString(SHA256.HashData(bytes));
            string content;
            try
            {
                content = File.ReadAllText(scriptPath);
            }
            catch (Exception ex)
            {
                blocked.Add($"Could not decode script: {ex.Message}");
                return new XiaomiFlashScriptInspection
                {
                    ScriptName = scriptName,
                    Sha256 = hash,
                    BlockedFindings = blocked
                };
            }

            int fastbootCount = FastbootCommand.Matches(content).Count;
            if (fastbootCount == 0)
            {
                blocked.Add("No fastboot command was found in the script.");
            }

            if (CriticalFastbootCommand.IsMatch(content))
            {
                blocked.Add("Script contains a blocked lock or critical-partition fastboot command.");
            }

            foreach (string line in content.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string trimmed = line.Trim();
                if (IsCommentOrEcho(trimmed)) continue;

                if (ShellDanger.IsMatch(trimmed))
                {
                    blocked.Add($"Blocked shell/network command in script: {trimmed}");
                }
            }

            if (UserdataWipe.IsMatch(content))
            {
                warnings.Add("Script includes a userdata wipe command.");
            }

            if (content.Contains("pause", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add("Script contains pause; the runner redirects stdin to avoid hanging.");
            }

            return new XiaomiFlashScriptInspection
            {
                ScriptName = scriptName,
                Sha256 = hash,
                FastbootCommandCount = fastbootCount,
                BlockedFindings = blocked,
                Warnings = warnings
            };
        }

        private static bool IsCommentOrEcho(string line)
        {
            if (line.Length == 0) return true;
            if (line.StartsWith("@", StringComparison.Ordinal))
            {
                line = line.Substring(1).TrimStart();
                if (line.Length == 0) return true;
            }
            if (line.StartsWith("::", StringComparison.Ordinal)) return true;
            if (line.StartsWith("rem ", StringComparison.OrdinalIgnoreCase)) return true;
            if (line.StartsWith("rem", StringComparison.OrdinalIgnoreCase) && line.Length == 3) return true;
            if (line.StartsWith("echo", StringComparison.OrdinalIgnoreCase))
            {
                return line.Length == 4 || char.IsWhiteSpace(line[4]) || line[4] == '.';
            }
            return false;
        }
    }
}
