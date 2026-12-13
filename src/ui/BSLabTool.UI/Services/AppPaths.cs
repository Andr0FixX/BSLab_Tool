using System;
using System.IO;

namespace BSLabTool.UI.Services
{
    /// <summary>
    /// Central path resolver. Legacy absolute paths from older builds are mapped
    /// under the actual application directory so installs are portable.
    /// </summary>
    public static class AppPaths
    {
        private const string LegacyRoot = @"C:\BSLab_Tool";

        public static string BaseDirectory =>
            AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        public static string UserDownloads =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

        public static string Resolve(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return BaseDirectory;

            string normalized = path.Replace('/', '\\');

            if (normalized.Equals(LegacyRoot, StringComparison.OrdinalIgnoreCase))
                return BaseDirectory;

            if (normalized.StartsWith(LegacyRoot + "\\", StringComparison.OrdinalIgnoreCase))
            {
                string relative = normalized.Substring(LegacyRoot.Length).TrimStart('\\');
                return Path.Combine(BaseDirectory, relative);
            }

            return path;
        }
    }
}
