using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace BSLabTool.UI.Services
{
    /// <summary>
    /// Resolves the folder that holds the shipped OEM driver packages. The single source
    /// of truth is <c>AppDomain.CurrentDomain.BaseDirectory\resources\drivers</c>; the
    /// other candidates only exist so a developer build can still find the packages.
    /// </summary>
    public static class DriverPackageLocator
    {
        /// <summary>
        /// Candidate roots in priority order. The first one that exists wins; when none
        /// exists the primary path is returned so the caller can report what it looked at.
        /// </summary>
        public static IReadOnlyList<string> Candidates()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            return new[]
            {
                Path.Combine(baseDir, "resources", "drivers"),
                Path.Combine(baseDir, "drivers"),
                Path.Combine(AppPaths.BaseDirectory, "resources", "drivers"),
                Path.Combine(AppPaths.BaseDirectory, "drivers"),
            };
        }

        /// <summary>The real driver root, or the primary candidate when none exists.</summary>
        public static string Resolve()
        {
            foreach (string candidate in Candidates())
            {
                if (Directory.Exists(candidate))
                {
                    return candidate;
                }
            }
            return Candidates()[0];
        }

        /// <summary>True when the resolved folder really exists.</summary>
        public static bool Exists() => Directory.Exists(Resolve());

        /// <summary>Every *.inf below the root, or an empty array when the folder is absent.</summary>
        public static string[] FindInfFiles(string? root = null)
        {
            string dir = string.IsNullOrWhiteSpace(root) ? Resolve() : root!;
            if (!Directory.Exists(dir))
            {
                return Array.Empty<string>();
            }
            return Directory.GetFiles(dir, "*.inf", SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        /// <summary>Every UsbDk *.msi below the root, or an empty array.</summary>
        public static string[] FindUsbDkMsi(string? root = null)
        {
            string dir = string.IsNullOrWhiteSpace(root) ? Resolve() : root!;
            if (!Directory.Exists(dir))
            {
                return Array.Empty<string>();
            }
            return Directory.GetFiles(dir, "*UsbDk*.msi", SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
    }
}
