using System;
using System.Collections.Generic;
using System.IO;

namespace BSLabTool.UI.Services
{
    public static class PlatformToolsPreflight
    {
        public static readonly string[] RequiredFiles =
        {
            "fastboot.exe",
            "mke2fs.exe",
            "make_f2fs.exe",
            "AdbWinApi.dll",
            "AdbWinUsbApi.dll",
            "libwinpthread-1.dll"
        };

        public static IReadOnlyList<string> FindMissingFiles(string platformToolsDirectory)
        {
            var missing = new List<string>();
            if (string.IsNullOrWhiteSpace(platformToolsDirectory) || !Directory.Exists(platformToolsDirectory))
            {
                missing.AddRange(RequiredFiles);
                return missing;
            }

            foreach (string fileName in RequiredFiles)
            {
                if (!File.Exists(Path.Combine(platformToolsDirectory, fileName)))
                {
                    missing.Add(fileName);
                }
            }

            return missing;
        }

        /// <summary>
        /// Resolves the directory containing fastboot.exe. Prefers the supplied path,
        /// otherwise searches PATH. Returns null when fastboot cannot be found.
        /// </summary>
        public static string? ResolveFastbootDirectory(string? fastbootPath)
        {
            if (!string.IsNullOrWhiteSpace(fastbootPath) &&
                Path.IsPathRooted(fastbootPath) &&
                File.Exists(fastbootPath))
            {
                return Path.GetDirectoryName(fastbootPath);
            }

            string? path = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrWhiteSpace(path)) return null;

            foreach (string rawDirectory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string directory = rawDirectory.Trim().Trim('"');
                if (directory.Length == 0) continue;

                try
                {
                    if (File.Exists(Path.Combine(directory, "fastboot.exe")))
                    {
                        return directory;
                    }
                }
                catch
                {
                    // Ignore malformed PATH entries.
                }
            }

            return null;
        }
    }
}
