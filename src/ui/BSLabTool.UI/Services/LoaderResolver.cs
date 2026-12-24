using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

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

        /// <summary>Resolve a Qualcomm firehose loader from the loader manifest by HWID or PK hash.</summary>
        public static string ResolveQualcommLoader(string hwid, string pkHash)
        {
            return ResolveManifestLoader(
                "qualcomm/loader_manifest.json",
                loader =>
                    HwIdMatches(loader, hwid ?? string.Empty) ||
                    string.Equals(GetString(loader, "pk_hash"), pkHash ?? string.Empty, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(GetString(loader, "pk_hash_sha384"), pkHash ?? string.Empty, StringComparison.OrdinalIgnoreCase));
        }

        public static bool TryResolveQualcommLoader(string hwid, string pkHash, out string path, out string reason)
        {
            path = ResolveQualcommLoader(hwid, pkHash);
            if (!string.IsNullOrWhiteSpace(path))
            {
                reason = string.Empty;
                return true;
            }
            reason = $"[QUALCOMM] No loader found for HWID={hwid} PKHash={pkHash}.";
            return false;
        }

        /// <summary>
        /// Match a Qualcomm Firehose programmer to the full 16-hex HW_ID
        /// (MSM_ID + OEM_ID + MODEL_ID), PK_HASH and optional storage type. Never
        /// falls back to a generic programmer for an unknown SoC: that is a brick risk.
        /// </summary>
        public static bool TryResolveQualcommProgrammer(
            string hwId,
            string oemId,
            string modelId,
            string pkHash,
            string? storageType,
            out string path,
            out string reason)
        {
            return TryResolveQualcommProgrammer(hwId, oemId, modelId, pkHash, storageType, out path, out reason, null);
        }

        /// <summary>
        /// Same matcher with an optional loader root so tests can use a temporary manifest.
        /// Match order: full 16-hex HW_ID + PK_HASH exact, then full HW_ID, then PK_HASH.
        /// Zero placeholders (00000000) never count as a match, and a matching MSM_ID
        /// alone is never enough when the OEM/model bits differ.
        /// </summary>
        internal static bool TryResolveQualcommProgrammer(
            string hwId,
            string oemId,
            string modelId,
            string pkHash,
            string? storageType,
            out string path,
            out string reason,
            string? loadersRoot)
        {
            string hwToken = BuildFullHwIdToken(hwId, oemId, modelId);
            string pkToken = NormalizeHexToken(pkHash, padTo8: false);
            string storage = (storageType ?? string.Empty).Trim().ToLowerInvariant();
            string root = string.IsNullOrWhiteSpace(loadersRoot) ? BaseLoadersRoot : loadersRoot!;

            bool hwUsable = hwToken.Length == 16 && IsUsableToken(hwToken.Substring(0, 8));
            bool pkUsable = IsUsableToken(pkToken);

            if (!hwUsable && !pkUsable)
            {
                path = string.Empty;
                reason = $"[EDL] Sahara HW_ID=0x{hwToken} PK_HASH is empty; no programmer matched. Cannot proceed.";
                return false;
            }

            bool StorageOk(JsonElement loader)
            {
                string loaderStorage = GetString(loader, "storage").ToLowerInvariant();
                return string.IsNullOrEmpty(storage) || string.IsNullOrEmpty(loaderStorage) ||
                    string.Equals(loaderStorage, storage, StringComparison.OrdinalIgnoreCase);
            }

            bool PkMatches(JsonElement loader) =>
                PkHashMatches(NormalizeHexToken(GetString(loader, "pk_hash"), padTo8: false), pkToken) ||
                PkHashMatches(NormalizeHexToken(GetString(loader, "pk_hash_sha384"), padTo8: false), pkToken);

            // 1. Exact HW_ID + PK_HASH pair.
            if (hwUsable && pkUsable)
            {
                path = ResolveManifestLoader(
                    "qualcomm/loader_manifest.json",
                    loader => StorageOk(loader) &&
                        HwIdMatches(loader, hwToken) &&
                        PkMatches(loader),
                    root);
                if (!string.IsNullOrWhiteSpace(path))
                {
                    reason = string.Empty;
                    return true;
                }
            }

            // 2. HW_ID only.
            if (hwUsable)
            {
                path = ResolveManifestLoader(
                    "qualcomm/loader_manifest.json",
                    loader => StorageOk(loader) && HwIdMatches(loader, hwToken),
                    root);
                if (!string.IsNullOrWhiteSpace(path))
                {
                    reason = string.Empty;
                    return true;
                }
            }

            // 3. PK_HASH only.
            if (pkUsable)
            {
                path = ResolveManifestLoader(
                    "qualcomm/loader_manifest.json",
                    loader => StorageOk(loader) && PkMatches(loader),
                    root);
                if (!string.IsNullOrWhiteSpace(path))
                {
                    reason = string.Empty;
                    return true;
                }
            }

            path = string.Empty;
            reason = $"[EDL] No programmer for HW_ID=0x{hwToken}. Cannot proceed.";
            return false;
        }

        /// <summary>
        /// Build the full 16-hex HW_ID: MSM_ID (8 hex) + OEM_ID (4 hex) + MODEL_ID (4 hex).
        /// A 16-hex hwId input is used directly.
        /// </summary>
        private static string BuildFullHwIdToken(string? hwId, string? oemId, string? modelId)
        {
            string rawHw = NormalizeHexToken(hwId, padTo8: false);
            if (rawHw.Length >= 16) return rawHw.Substring(0, 16);
            if (rawHw.Length == 0) return string.Empty;
            string msm = rawHw.PadLeft(8, '0');
            if (msm.Length > 8) msm = msm.Substring(msm.Length - 8);
            string oem = NormalizeHexToken(oemId, padTo8: false);
            if (oem.Length > 4) oem = oem.Substring(oem.Length - 4);
            oem = oem.PadLeft(4, '0');
            string model = NormalizeHexToken(modelId, padTo8: false);
            if (model.Length > 4) model = model.Substring(model.Length - 4);
            model = model.PadLeft(4, '0');
            return msm + oem + model;
        }

        /// <summary>
        /// The manifest stores a 16-hex (or older 8-hex) SHA256/SHA384 PK_HASH prefix,
        /// while Sahara returns the full 40/64/96-hex hash. Match an exact value, or a
        /// prefix of at least 8 hex digits. Zero placeholder tokens never match.
        /// </summary>
        internal static bool PkHashMatches(string? loaderPkHash, string? devicePkHash)
        {
            string loaderToken = NormalizeHexToken(loaderPkHash, padTo8: false);
            string deviceToken = NormalizeHexToken(devicePkHash, padTo8: false);
            if (!IsUsableToken(loaderToken) || !IsUsableToken(deviceToken)) return false;
            if (string.Equals(loaderToken, deviceToken, StringComparison.OrdinalIgnoreCase)) return true;
            return loaderToken.Length >= 8 &&
                   deviceToken.Length > loaderToken.Length &&
                   deviceToken.StartsWith(loaderToken, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Matches hwid, or a verified alternate HW_ID in hwid_aliases.</summary>
        private static bool HwIdMatches(JsonElement loader, string hwToken)
        {
            if (string.Equals(GetString(loader, "hwid"), hwToken, StringComparison.OrdinalIgnoreCase)) return true;
            if (loader.TryGetProperty("hwid_aliases", out var aliases) && aliases.ValueKind == JsonValueKind.Array)
            {
                foreach (var alias in aliases.EnumerateArray())
                {
                    if (alias.ValueKind == JsonValueKind.String &&
                        string.Equals(alias.GetString(), hwToken, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool IsUsableToken(string token)
        {
            if (string.IsNullOrWhiteSpace(token)) return false;
            foreach (char c in token)
            {
                if (c != '0') return true;
            }
            return false;
        }

        private static string NormalizeHexToken(string? value, bool padTo8)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            string s = value.Trim();
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
            s = s.Replace("-", string.Empty).Replace(" ", string.Empty).ToUpperInvariant();
            if (padTo8 && s.Length > 0 && s.Length < 8) s = s.PadLeft(8, '0');
            return s;
        }

        /// <summary>Resolve a MediaTek download agent from the loader manifest by chipset ID and brand.</summary>
        public static string ResolveMtkDa(string chipId, string brand, bool sbcOrDaaEnabled = false)
        {
            string resolved = ResolveManifestLoader(
                "mtk/loader_manifest.json",
                loader =>
                {
                    string loaderChip = GetString(loader, "chipset_id");
                    // Allow GENERIC chipset entries as a fallback for any chip.
                    if (!string.Equals(loaderChip, chipId ?? string.Empty, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(loaderChip, "GENERIC", StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }

                    string loaderBrand = GetString(loader, "brand");
                    string b = (brand ?? string.Empty).Trim().ToUpperInvariant();
                    bool brandMatch =
                        string.Equals(loaderBrand, brand ?? string.Empty, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(loaderBrand, "GENERIC", StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrWhiteSpace(b) && loaderBrand.ToUpperInvariant().Contains(b)) ||
                        (!string.IsNullOrWhiteSpace(b) && b.Contains(loaderBrand.ToUpperInvariant()));
                    if (!brandMatch)
                    {
                        return false;
                    }

                    if (sbcOrDaaEnabled && !GetBool(loader, "is_signed"))
                    {
                        return false;
                    }

                    return true;
                });

            if (sbcOrDaaEnabled && string.IsNullOrWhiteSpace(resolved))
            {
                // The caller logs the required SBC/DAA message; keep the resolver side-effect free.
            }

            if (string.IsNullOrWhiteSpace(resolved) && !string.Equals((brand ?? string.Empty).Trim(), "GENERIC", StringComparison.OrdinalIgnoreCase))
            {
                // Fallback to generic DA.
                resolved = ResolveMtkDa(chipId, "GENERIC", sbcOrDaaEnabled);
            }

            return resolved;
        }

        public static bool TryResolveMtkDa(string chipId, string brand, out string path, out string reason)
        {
            path = ResolveMtkDa(chipId, brand);
            if (!string.IsNullOrWhiteSpace(path))
            {
                reason = string.Empty;
                return true;
            }
            reason = $"[MTK] No DA found for chipset {chipId} brand {brand}.";
            return false;
        }

        /// <summary>Resolve a Huawei loader from the loader manifest by chipset.</summary>
        public static string ResolveHuaweiLoader(string chipset)
        {
            return ResolveManifestLoader(
                "huawei/loader_manifest.json",
                loader => string.Equals(GetString(loader, "chipset"), chipset ?? string.Empty, StringComparison.OrdinalIgnoreCase));
        }

        public static bool TryResolveHuaweiLoader(string chipset, out string path, out string reason)
        {
            path = ResolveHuaweiLoader(chipset);
            if (!string.IsNullOrWhiteSpace(path))
            {
                reason = string.Empty;
                return true;
            }
            reason = $"[HUAWEI] No loader found for chipset {chipset}.";
            return false;
        }

        /// <summary>Resolve a Kirin xloader from resources\loaders\kirin by chipset.</summary>
        public static string ResolveKirinXloader(string chipset)
        {
            string folder = KirinFolderName(chipset);
            if (string.IsNullOrWhiteSpace(folder)) return string.Empty;
            string dir = Path.Combine(BaseLoadersRoot, "kirin", folder);
            if (!Directory.Exists(dir)) return string.Empty;
            foreach (var name in new[] { "xloader_1.bin", "xloader_2.bin" })
            {
                string p = Path.Combine(dir, name);
                if (File.Exists(p)) return p;
            }
            return string.Empty;
        }

        public static bool TryResolveKirinXloader(string chipset, out string path, out string reason)
        {
            path = ResolveKirinXloader(chipset);
            if (!string.IsNullOrWhiteSpace(path))
            {
                reason = string.Empty;
                return true;
            }
            reason = $"[KIRIN] No xloader found for chipset={chipset}.";
            return false;
        }

        private static string KirinFolderName(string chipset)
        {
            if (string.IsNullOrWhiteSpace(chipset)) return string.Empty;
            string c = chipset.Trim().ToLowerInvariant().Replace("kirin", "");
            // map "65x" -> "KIRIN_65x", "710a" -> "KIRIN_710A"
            return "KIRIN_" + c.ToUpperInvariant();
        }


        private static string ResolveManifestLoader(
            string relativeManifestPath,
            Func<JsonElement, bool> predicate,
            string? loadersRoot = null)
        {
            string root = string.IsNullOrWhiteSpace(loadersRoot) ? BaseLoadersRoot : loadersRoot!;
            string manifestPath = Path.Combine(root, relativeManifestPath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(manifestPath))
            {
                return string.Empty;
            }

            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
                if (!document.RootElement.TryGetProperty("loaders", out var loaders) ||
                    loaders.ValueKind != JsonValueKind.Array)
                {
                    if (!document.RootElement.TryGetProperty("pits", out loaders) || loaders.ValueKind != JsonValueKind.Array)
                    {
                        return string.Empty;
                    }
                }

                foreach (var loader in loaders.EnumerateArray())
                {
                    if (!predicate(loader))
                    {
                        continue;
                    }

                    if (loader.TryGetProperty("path", out var pathElement))
                    {
                        string? relativePath = pathElement.GetString();
                        if (!string.IsNullOrWhiteSpace(relativePath))
                        {
                            return Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
                        }
                    }
                }
            }
            catch
            {
                return string.Empty;
            }

            return string.Empty;
        }

        private static string GetString(JsonElement element, string propertyName)
        {
            if (element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String)
            {
                return property.GetString() ?? string.Empty;
            }
            return string.Empty;
        }

        private static bool GetBool(JsonElement element, string propertyName)
        {
            if (element.TryGetProperty(propertyName, out var property))
            {
                if (property.ValueKind == JsonValueKind.True)
                {
                    return true;
                }
                if (property.ValueKind == JsonValueKind.False)
                {
                    return false;
                }
                if (property.ValueKind == JsonValueKind.String && bool.TryParse(property.GetString(), out bool parsed))
                {
                    return parsed;
                }
            }
            return false;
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
