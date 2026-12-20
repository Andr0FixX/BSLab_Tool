using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BSLabTool.UI.Services
{
    /// <summary>
    /// One documented device report for a temporary-root loader.
    /// Every field comes from the upstream support table; nothing here is invented.
    /// </summary>
    public sealed class TempRootDeviceEntry
    {
        [JsonPropertyName("model")]
        public string Model { get; set; } = "";

        [JsonPropertyName("device")]
        public string Device { get; set; } = "";

        [JsonPropertyName("build")]
        public string Build { get; set; } = "";

        [JsonPropertyName("status")]
        public string Status { get; set; } = "";

        [JsonPropertyName("brand")]
        public string Brand { get; set; } = "";

        /// <summary>Primary kernel release extracted from the build string, e.g. "6.1.157".</summary>
        [JsonPropertyName("kernel")]
        public string Kernel { get; set; } = "";

        [JsonPropertyName("kernels")]
        public List<string> Kernels { get; set; } = new();

        /// <summary>Individual model codes parsed from the model cell ("SM-S928B", "CPH2573", ...).</summary>
        [JsonPropertyName("models")]
        public List<string> Models { get; set; } = new();

        /// <summary>Normalised verification label: verified, user-reported, experimental or unverified.</summary>
        [JsonPropertyName("verification")]
        public string Verification { get; set; } = "";
    }

    /// <summary>
    /// Maps upstream status labels to the four honest verification labels used across the
    /// Temp Root workspace and the compatibility table. Nothing is promoted to
    /// "verified" without a documented upstream hardware run.
    /// </summary>
    public static class TempRootVerification
    {
        public const string Verified = "verified";
        public const string UserReported = "user-reported";
        public const string Experimental = "experimental";
        public const string Unverified = "unverified";

        public static string Normalize(string? status)
        {
            string s = (status ?? "").Trim().ToLowerInvariant();
            return s switch
            {
                "tested" or "maintainer verified" or "field-tested" or "verified" => Verified,
                "user reported" or "user-reported" => UserReported,
                "experimental" or "upstream profile" or "unverified candidate" => Experimental,
                _ => Unverified
            };
        }

        public static int Rank(string? status)
        {
            return Normalize(status) switch
            {
                Verified => 3,
                UserReported => 2,
                Experimental => 1,
                _ => 0
            };
        }

        public static bool IsKnown(string? status)
        {
            string s = (status ?? "").Trim().ToLowerInvariant();
            return s is Verified or UserReported or Experimental or Unverified;
        }
    }

    /// <summary>
    /// One temporary-root loader: where to get it, how to verify it, and which devices
    /// the upstream project documents.
    /// </summary>
    public sealed class TempRootLoader
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = "";

        [JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonPropertyName("method")]
        public string Method { get; set; } = "";

        [JsonPropertyName("cve")]
        public string Cve { get; set; } = "";

        [JsonPropertyName("repo")]
        public string Repo { get; set; } = "";

        [JsonPropertyName("version")]
        public string Version { get; set; } = "";

        [JsonPropertyName("url")]
        public string Url { get; set; } = "";

        [JsonPropertyName("sha")]
        public string Sha { get; set; } = "";

        [JsonPropertyName("size")]
        public long Size { get; set; }

        [JsonPropertyName("apk_available")]
        public bool ApkAvailable { get; set; }

        [JsonPropertyName("apk_note")]
        public string ApkNote { get; set; } = "";

        [JsonPropertyName("support")]
        public string Support { get; set; } = "";

        [JsonPropertyName("notes")]
        public string Notes { get; set; } = "";

        /// <summary>Kernel families documented for this loader, e.g. "6.1–6.12", or "not specified".</summary>
        [JsonPropertyName("kernel_range")]
        public string KernelRange { get; set; } = "";

        /// <summary>Highest verification level among the loader's documented rows.</summary>
        [JsonPropertyName("verification_status")]
        public string VerificationStatus { get; set; } = "";

        /// <summary>Upstream source repository (same value as <see cref="Repo"/>; kept for the manifest schema).</summary>
        [JsonPropertyName("source_repo")]
        public string SourceRepo { get; set; } = "";

        /// <summary>Upstream release URL (pinned asset URL when one exists, otherwise the releases page).</summary>
        [JsonPropertyName("download_url")]
        public string DownloadUrl { get; set; } = "";

        [JsonPropertyName("supported_devices")]
        public List<TempRootDeviceEntry> SupportedDevices { get; set; } = new();

        /// <summary>True when the manifest carries a downloadable APK with a pinned SHA256.</summary>
        [JsonIgnore]
        public bool IsInstallable => !string.IsNullOrWhiteSpace(Url)
                                     && !string.IsNullOrWhiteSpace(Sha)
                                     && Size > 0;
    }

    public sealed class TempRootManifest
    {
        [JsonPropertyName("schema")]
        public int Schema { get; set; }

        [JsonPropertyName("updated")]
        public string Updated { get; set; } = "";

        [JsonPropertyName("source")]
        public string Source { get; set; } = "";

        [JsonPropertyName("warning")]
        public string Warning { get; set; } = "";

        [JsonPropertyName("loaders")]
        public List<TempRootLoader> Loaders { get; set; } = new();
    }

    /// <summary>How confident a loader match is for the connected device.</summary>
    public enum TempRootMatchKind
    {
        /// <summary>No loader lists this model, build or kernel.</summary>
        NotSupported = 0,

        /// <summary>The device could not be read, so nothing can be matched.</summary>
        Unknown = 1,

        /// <summary>A loader lists this model, but the kernel/build differs.</summary>
        ModelOnly = 2,

        /// <summary>Model and kernel both match a documented row.</summary>
        KernelMatch = 3,

        /// <summary>Model, kernel and build all match a documented row.</summary>
        ExactBuild = 4
    }

    public sealed class TempRootMatch
    {
        public TempRootMatch(TempRootLoader loader, TempRootMatchKind kind, TempRootDeviceEntry entry)
        {
            Loader = loader;
            Kind = kind;
            Entry = entry;
        }

        public TempRootLoader Loader { get; }
        public TempRootMatchKind Kind { get; }
        public TempRootDeviceEntry Entry { get; }

        public bool IsSupported => Kind == TempRootMatchKind.ExactBuild || Kind == TempRootMatchKind.KernelMatch;

        /// <summary>Verification label for the matched row (or for the loader when no row matched).</summary>
        public string VerificationLabel =>
            Kind == TempRootMatchKind.NotSupported || Kind == TempRootMatchKind.Unknown
                ? TempRootVerification.Normalize(Loader.VerificationStatus)
                : TempRootVerification.Normalize(Entry.Verification.Length > 0 ? Entry.Verification : Entry.Status);

        public string Describe()
        {
            return Kind switch
            {
                TempRootMatchKind.ExactBuild =>
                    $"{Loader.Name}: exact build match ({Entry.Device}, {Entry.Status}) [{VerificationLabel}].",
                TempRootMatchKind.KernelMatch =>
                    $"{Loader.Name}: model + kernel {Entry.Kernel} match ({Entry.Device}, {Entry.Status}) [{VerificationLabel}]. Build differs from the documented row.",
                TempRootMatchKind.ModelOnly =>
                    $"{Loader.Name}: model listed, but the documented kernel is {DescribeKernel(Entry)} and yours differs [{VerificationLabel}].",
                TempRootMatchKind.NotSupported =>
                    $"{Loader.Name}: no matching row.",
                _ => $"{Loader.Name}: cannot be evaluated without device data."
            };
        }

        private static string DescribeKernel(TempRootDeviceEntry e)
            => string.IsNullOrWhiteSpace(e.Kernel) ? "not published" : e.Kernel;
    }

    /// <summary>
    /// Loads <c>resources/temp_root/loaders.json</c> and matches a connected device against it.
    /// Matching is deliberately conservative: a model-only hit is never reported as support.
    /// </summary>
    public static class TempRootCatalog
    {
        public const string RelativeManifestPath = "resources/temp_root/loaders.json";

        private static readonly JsonSerializerOptions Options = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        /// <summary>Resolves the manifest next to the executable, or in the repository root during development.</summary>
        public static string ResolveManifestPath(string baseDirectory)
        {
            string direct = Path.Combine(baseDirectory, "resources", "temp_root", "loaders.json");
            if (File.Exists(direct)) return direct;

            // Walk up looking for the repository copy (bin/Debug/net8.0-windows -> repo root).
            var dir = new DirectoryInfo(baseDirectory);
            for (int i = 0; i < 6 && dir != null; i++)
            {
                string candidate = Path.Combine(dir.FullName, "resources", "temp_root", "loaders.json");
                if (File.Exists(candidate)) return candidate;
                dir = dir.Parent;
            }

            return direct;
        }

        public static TempRootManifest? TryLoad(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                string json = File.ReadAllText(path);
                var manifest = JsonSerializer.Deserialize<TempRootManifest>(json, Options);
                if (manifest?.Loaders == null) return null;

                foreach (var loader in manifest.Loaders)
                {
                    loader.SupportedDevices ??= new List<TempRootDeviceEntry>();

                    // Accept both the legacy keys (repo/url) and the catalog keys (source_repo/download_url).
                    if (string.IsNullOrWhiteSpace(loader.Repo)) loader.Repo = loader.SourceRepo ?? "";
                    if (string.IsNullOrWhiteSpace(loader.SourceRepo)) loader.SourceRepo = loader.Repo ?? "";
                    if (string.IsNullOrWhiteSpace(loader.DownloadUrl))
                    {
                        loader.DownloadUrl = !string.IsNullOrWhiteSpace(loader.Url)
                            ? loader.Url
                            : (string.IsNullOrWhiteSpace(loader.Repo) ? "" : loader.Repo.TrimEnd('/') + "/releases");
                    }

                    if (string.IsNullOrWhiteSpace(loader.KernelRange)) loader.KernelRange = "not specified";
                    if (string.IsNullOrWhiteSpace(loader.VerificationStatus))
                    {
                        loader.VerificationStatus = loader.SupportedDevices.Count == 0
                            ? TempRootVerification.Unverified
                            : HighestVerification(loader.SupportedDevices);
                    }
                    else
                    {
                        loader.VerificationStatus = TempRootVerification.Normalize(loader.VerificationStatus);
                    }

                    foreach (var entry in loader.SupportedDevices)
                    {
                        entry.Kernels ??= new List<string>();
                        entry.Models ??= new List<string>();
                        if (string.IsNullOrWhiteSpace(entry.Verification))
                            entry.Verification = TempRootVerification.Normalize(entry.Status);
                    }
                }

                return manifest;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Ranks every loader against a device and returns the strongest matches first.
        /// Returns an empty list when the device identity is missing.
        /// </summary>
        public static IReadOnlyList<TempRootMatch> Match(
            TempRootManifest manifest,
            string? model,
            string? build,
            string? kernel)
        {
            var results = new List<TempRootMatch>();
            if (manifest?.Loaders == null) return results;
            if (string.IsNullOrWhiteSpace(model) && string.IsNullOrWhiteSpace(kernel)) return results;

            foreach (var loader in manifest.Loaders)
            {
                TempRootMatch? best = null;
                foreach (var entry in loader.SupportedDevices)
                {
                    var kind = GradeEntry(entry, model, build, kernel);
                    if (kind == TempRootMatchKind.NotSupported) continue;
                    if (best == null || kind > best.Kind)
                    {
                        best = new TempRootMatch(loader, kind, entry);
                    }
                }

                if (best != null) results.Add(best);
            }

            return results
                .OrderByDescending(m => m.Kind)
                .ThenBy(m => m.Loader.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static string HighestVerification(IEnumerable<TempRootDeviceEntry> entries)
        {
            string best = TempRootVerification.Unverified;
            int bestRank = -1;
            foreach (var entry in entries)
            {
                string label = TempRootVerification.Normalize(entry.Status);
                if (string.Equals(entry.Status?.Trim(), "Not supported", StringComparison.OrdinalIgnoreCase)) continue;
                int rank = TempRootVerification.Rank(label);
                if (rank > bestRank)
                {
                    bestRank = rank;
                    best = label;
                }
            }

            return bestRank < 0 ? TempRootVerification.Unverified : best;
        }

        private static TempRootMatchKind GradeEntry(
            TempRootDeviceEntry entry, string? model, string? build, string? kernel)
        {
            bool modelHit = MatchesModel(entry, model);
            bool kernelHit = MatchesKernel(entry, kernel);
            bool buildHit = MatchesBuild(entry, build);

            if (modelHit && buildHit) return TempRootMatchKind.ExactBuild;
            if (modelHit && kernelHit) return TempRootMatchKind.KernelMatch;
            if (modelHit) return TempRootMatchKind.ModelOnly;

            // A kernel-only hit is not support: the same kernel ships on many unrelated models.
            return TempRootMatchKind.NotSupported;
        }

        private static bool MatchesModel(TempRootDeviceEntry entry, string? model)
        {
            if (string.IsNullOrWhiteSpace(model)) return false;
            string probe = model.Trim().ToUpperInvariant();

            foreach (var m in entry.Models.Concat(new[] { entry.Model }))
            {
                if (string.IsNullOrWhiteSpace(m)) continue;
                string candidate = m.Trim().ToUpperInvariant();
                if (candidate.Length == 0) continue;
                if (candidate == probe) return true;
                // Model codes are usually a prefix of the full marketing string.
                if (probe.Length >= 5 && candidate.Contains(probe, StringComparison.Ordinal)) return true;
                if (candidate.Length >= 5 && probe.Contains(candidate, StringComparison.Ordinal)) return true;
            }

            return false;
        }

        private static bool MatchesKernel(TempRootDeviceEntry entry, string? kernel)
        {
            if (string.IsNullOrWhiteSpace(kernel)) return false;
            string probe = kernel.Trim();

            foreach (var k in entry.Kernels.Concat(new[] { entry.Kernel }))
            {
                if (string.IsNullOrWhiteSpace(k)) continue;
                if (string.Equals(k.Trim(), probe, StringComparison.OrdinalIgnoreCase)) return true;
            }

            // A documented "6.1.157" should also match a full "6.1.157-android14-11-g..." uname.
            string probeBase = BaseRelease(probe);
            foreach (var k in entry.Kernels.Concat(new[] { entry.Kernel }))
            {
                if (string.IsNullOrWhiteSpace(k)) continue;
                if (string.Equals(BaseRelease(k.Trim()), probeBase, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        private static bool MatchesBuild(TempRootDeviceEntry entry, string? build)
        {
            if (string.IsNullOrWhiteSpace(build) || string.IsNullOrWhiteSpace(entry.Build)) return false;
            string probe = build.Trim().ToUpperInvariant();
            string documented = entry.Build.ToUpperInvariant();

            // Only compare build ids that look like a real build fingerprint fragment.
            if (probe.Length < 6) return false;
            return documented.Contains(probe, StringComparison.Ordinal);
        }

        /// <summary>Trims a full uname release down to its numeric x.y.z part.</summary>
        public static string BaseRelease(string? release)
        {
            if (string.IsNullOrWhiteSpace(release)) return "";
            string value = release.Trim();
            int dash = value.IndexOf('-');
            if (dash > 0) value = value.Substring(0, dash);
            return value;
        }
    }

    /// <summary>One row of the compatibility table: device + firmware + kernel -> loader.</summary>
    public sealed class TempRootCompatibilityEntry
    {
        [JsonPropertyName("brand")]
        public string Brand { get; set; } = "";

        [JsonPropertyName("model")]
        public string Model { get; set; } = "";

        [JsonPropertyName("firmware")]
        public string Firmware { get; set; } = "";

        [JsonPropertyName("kernel")]
        public string Kernel { get; set; } = "";

        [JsonPropertyName("loader")]
        public string Loader { get; set; } = "";

        [JsonPropertyName("loader_id")]
        public string LoaderId { get; set; } = "";

        [JsonPropertyName("method")]
        public string Method { get; set; } = "";

        [JsonPropertyName("verification")]
        public string Verification { get; set; } = "";

        [JsonPropertyName("source")]
        public string Source { get; set; } = "";

        /// <summary>Why a field is blank, e.g. "kernel not documented upstream". Empty on complete rows.</summary>
        [JsonPropertyName("note")]
        public string Note { get; set; } = "";
    }

    public sealed class TempRootCompatibility
    {
        [JsonPropertyName("schema")]
        public int Schema { get; set; }

        [JsonPropertyName("updated")]
        public string Updated { get; set; } = "";

        [JsonPropertyName("source")]
        public string Source { get; set; } = "";

        [JsonPropertyName("warning")]
        public string Warning { get; set; } = "";

        [JsonPropertyName("entries")]
        public List<TempRootCompatibilityEntry> Entries { get; set; } = new();
    }

    /// <summary>
    /// Loads <c>resources/temp_root/compatibility.json</c> and looks up a device by model,
    /// firmware and kernel. It is generated from the manifest's documented rows; it never
    /// adds a device that the upstream projects do not list.
    /// </summary>
    public static class TempRootCompatibilityCatalog
    {
        public const string RelativeCompatibilityPath = "resources/temp_root/compatibility.json";

        private static readonly JsonSerializerOptions Options = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        public static string ResolveCompatibilityPath(string baseDirectory)
        {
            string direct = Path.Combine(baseDirectory, "resources", "temp_root", "compatibility.json");
            if (File.Exists(direct)) return direct;

            var dir = new DirectoryInfo(baseDirectory);
            for (int i = 0; i < 6 && dir != null; i++)
            {
                string candidate = Path.Combine(dir.FullName, "resources", "temp_root", "compatibility.json");
                if (File.Exists(candidate)) return candidate;
                dir = dir.Parent;
            }

            return direct;
        }

        public static TempRootCompatibility? TryLoad(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                string json = File.ReadAllText(path);
                var table = JsonSerializer.Deserialize<TempRootCompatibility>(json, Options);
                if (table?.Entries == null) return null;
                table.Entries.RemoveAll(e => e == null);
                foreach (var entry in table.Entries)
                {
                    entry.Verification = TempRootVerification.Normalize(entry.Verification);
                }

                return table;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Finds compatibility rows for a model. Rows that also match the connected kernel
        /// come first; rows that only match the model are kept (the caller must label them).
        /// </summary>
        public static IReadOnlyList<TempRootCompatibilityEntry> Lookup(
            TempRootCompatibility? table,
            string? model,
            string? kernel,
            int limit = 8)
        {
            var results = new List<(TempRootCompatibilityEntry Entry, bool KernelHit)>();
            if (table?.Entries == null || string.IsNullOrWhiteSpace(model)) return Array.Empty<TempRootCompatibilityEntry>();

            string probe = model.Trim().ToUpperInvariant();
            string probeKernel = TempRootCatalog.BaseRelease(kernel);

            foreach (var entry in table.Entries)
            {
                if (string.IsNullOrWhiteSpace(entry.Model)) continue;
                string candidate = entry.Model.Trim().ToUpperInvariant();
                bool modelHit = candidate == probe
                    || (probe.Length >= 5 && candidate.Contains(probe, StringComparison.Ordinal))
                    || (candidate.Length >= 5 && probe.Contains(candidate, StringComparison.Ordinal));
                if (!modelHit) continue;

                bool kernelHit = !string.IsNullOrWhiteSpace(probeKernel)
                    && string.Equals(TempRootCatalog.BaseRelease(entry.Kernel), probeKernel, StringComparison.OrdinalIgnoreCase);

                results.Add((entry, kernelHit));
            }

            return results
                .OrderByDescending(r => r.KernelHit)
                .ThenByDescending(r => TempRootVerification.Rank(r.Entry.Verification))
                .ThenBy(r => r.Entry.Loader, StringComparer.OrdinalIgnoreCase)
                .Select(r => r.Entry)
                .Take(limit)
                .ToList();
        }
    }
}
