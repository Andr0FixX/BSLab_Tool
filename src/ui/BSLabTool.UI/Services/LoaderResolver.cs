using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace BSLabTool.UI.Services
{
    /// <summary>
    /// Resolves chipset loaders from the runtime resources\loaders tree.
    /// No hardcoded absolute paths and no hardcoded per-model file names.
    /// A miss returns false so the caller can report UNSUPPORTED and abort.
    /// </summary>
    public static class LoaderResolver
    {
        public const string CodeChipsetLoadersMissing = "CHIPSET_LOADERS_MISSING";
        public const string CodeLoaderNotFound = "LOADER_NOT_FOUND";

        private static readonly string[] LoaderExtensions = { ".mbn", ".elf", ".bin" };
        private static readonly Dictionary<string, string[]> Index = new(StringComparer.OrdinalIgnoreCase);
        private static readonly object IndexLock = new();

        public static string BaseLoadersRoot =>
            Path.Combine(AppPaths.BaseDirectory, "resources", "loaders");

        public static string ChipsetRoot(string chipset) =>
            Path.Combine(BaseLoadersRoot, (chipset ?? string.Empty).Trim().ToLowerInvariant());

        public static bool ChipsetFolderExists(string chipset) =>
            !string.IsNullOrWhiteSpace(chipset) && Directory.Exists(ChipsetRoot(chipset));

        /// <summary>Resolve one loader for a chipset and an optional SoC keyword.</summary>
        public static bool TryResolve(string chipset, string? soc, out string path, out string reason)
        {
            var tokens = new List<string>();
            if (!string.IsNullOrWhiteSpace(soc))
            {
                tokens.Add(soc.Trim());
            }
            return TryResolve(chipset, tokens, out path, out reason);
        }

        /// <summary>
        /// Resolve one loader by searching real files for the given keywords.
        /// Search order: preferred brand folder, then the whole chipset folder.
        /// Files that need no guessing: a hit must contain a keyword in its path.
        /// </summary>
        public static bool TryResolve(
            string chipset,
            IEnumerable<string> tokens,
            out string path,
            out string reason,
            string? preferredFolder = null)
        {
            path = string.Empty;
            string root = ChipsetRoot(chipset);

            if (string.IsNullOrWhiteSpace(chipset) || !Directory.Exists(root))
            {
                reason = $"No {chipset} loaders bundled. Expected at {root} ({CodeChipsetLoadersMissing}).";
                return false;
            }

            var wanted = (tokens ?? Enumerable.Empty<string>())
                .Where(t => !string.IsNullOrWhiteSpace(t) && t.Trim().Length >= 3)
                .Select(t => t.Trim().ToLowerInvariant())
                .Distinct()
                .ToList();

            if (wanted.Count == 0)
            {
                reason = $"SoC/model keyword is unknown, so no {chipset} loader is guessed. Select a loader manually.";
                return false;
            }

            var scopes = new List<string[]>();
            if (!string.IsNullOrWhiteSpace(preferredFolder))
            {
                string brandDir = Path.Combine(root, preferredFolder.Trim().ToLowerInvariant());
                if (Directory.Exists(brandDir))
                {
                    scopes.Add(FindFiles(brandDir));
                }
            }
            scopes.Add(IndexChipset(root));

            foreach (var files in scopes)
            {
                foreach (string token in wanted)
                {
                    var hits = files
                        .Where(f => f.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0)
                        .OrderBy(f => f.IndexOf("peek", StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 0)
                        .ThenBy(f => f.Length)
                        .ToArray();
                    if (hits.Length > 0)
                    {
                        path = hits[0];
                        reason = string.Empty;
                        return true;
                    }
                }
            }

            reason = $"No loader matched {string.Join(", ", wanted)} under {root} ({CodeLoaderNotFound}).";
            return false;
        }

        /// <summary>Size and SHA256 text for an honest log line.</summary>
        public static string Describe(string path)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists)
                {
                    return "file missing";
                }
                using var stream = File.OpenRead(path);
                string hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
                return $"{info.Length} bytes, SHA256={hash}";
            }
            catch (Exception ex)
            {
                return $"size/hash not readable ({ex.Message})";
            }
        }

        private static string[] IndexChipset(string root)
        {
            lock (IndexLock)
            {
                if (Index.TryGetValue(root, out var cached))
                {
                    return cached;
                }
                var files = FindFiles(root);
                Index[root] = files;
                return files;
            }
        }

        private static string[] FindFiles(string dir)
        {
            try
            {
                return Directory.GetFiles(dir, "*.*", SearchOption.AllDirectories)
                    .Where(f => LoaderExtensions.Any(e => f.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
                    .ToArray();
            }
            catch
            {
                return Array.Empty<string>();
            }
        }
    }
}
