using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace BSLabTool.UI.Services
{
    /// <summary>What a <c>version.json</c> document says about the newest release.</summary>
    public sealed class ReleaseInfo
    {
        /// <summary>Version as published, e.g. "2.6.4". Never empty when parsing succeeded.</summary>
        public string Version { get; init; } = string.Empty;

        /// <summary>Absolute installer URL. Empty when the document names none.</summary>
        public string DownloadUrl { get; init; } = string.Empty;

        public string ReleaseNotes { get; init; } = string.Empty;

        /// <summary>
        /// True when the publisher has not attached an installer to this version yet.
        /// The updater must then say "not published" rather than offer a download
        /// that would 404.
        /// </summary>
        public bool Unpublished { get; init; }
    }

    /// <summary>Result of comparing the running build against a published release.</summary>
    public enum UpdateState
    {
        /// <summary>The published version is the one that is running.</summary>
        UpToDate,
        /// <summary>The published version is newer than the running build.</summary>
        UpdateAvailable,
        /// <summary>The running build is newer than what is published (local/dev build).</summary>
        AheadOfPublished,
        /// <summary>No usable version could be read from either side.</summary>
        Unknown
    }

    /// <summary>
    /// Version arithmetic and <c>version.json</c> parsing for the auto-updater.
    ///
    /// The point of this type is that "am I up to date?" is answered by comparing two
    /// real version numbers, never by assuming. The previous dialog compared a
    /// hardcoded current version against a hardcoded latest tag, so it always said
    /// UP TO DATE regardless of what was published.
    /// </summary>
    public static class UpdateService
    {
        /// <summary>
        /// Compares two dotted version strings. Missing components count as zero, so
        /// "2.6" equals "2.6.0". A pre-release suffix ("-beta", "+build") is ignored
        /// for ordering, which matches how the releases are tagged here.
        /// </summary>
        /// <returns>1 when <paramref name="left"/> is newer, -1 when older, 0 when equal.</returns>
        public static int CompareVersions(string? left, string? right)
        {
            int[] a = ParseVersionParts(left);
            int[] b = ParseVersionParts(right);

            int length = Math.Max(a.Length, b.Length);
            for (int i = 0; i < length; i++)
            {
                int av = i < a.Length ? a[i] : 0;
                int bv = i < b.Length ? b[i] : 0;
                if (av > bv) return 1;
                if (av < bv) return -1;
            }
            return 0;
        }

        /// <summary>
        /// Splits "v2.6.4-beta" into [2,6,4]. A leading "v" and any "-"/"+" suffix are
        /// dropped. A string with no digits at all yields an empty array, which compares
        /// as all zeroes — callers that need to distinguish "unreadable" from "0.0.0"
        /// should check <see cref="IsVersionLike"/> first.
        /// </summary>
        public static int[] ParseVersionParts(string? version)
        {
            if (string.IsNullOrWhiteSpace(version))
            {
                return Array.Empty<int>();
            }

            string text = version!.Trim().TrimStart('v', 'V');

            // Cut any pre-release or build metadata: "2.6.4-beta.1" -> "2.6.4".
            int cut = text.IndexOfAny(new[] { '-', '+', ' ' });
            if (cut >= 0)
            {
                text = text.Substring(0, cut);
            }

            var parts = new List<int>();
            foreach (string piece in text.Split('.', StringSplitOptions.RemoveEmptyEntries))
            {
                if (int.TryParse(piece, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
                {
                    parts.Add(value);
                }
                else
                {
                    // A non-numeric component ends the comparison: "2.6.x" is read as 2.6.
                    break;
                }
            }
            return parts.ToArray();
        }

        /// <summary>True when the text contains at least one numeric version component.</summary>
        public static bool IsVersionLike(string? version) => ParseVersionParts(version).Length > 0;

        /// <summary>
        /// Decides the update state from the running and published versions.
        /// Returns <see cref="UpdateState.Unknown"/> when either side cannot be read,
        /// so an unreadable manifest is never reported as "up to date".
        /// </summary>
        public static UpdateState DetermineState(string? currentVersion, string? publishedVersion)
        {
            if (!IsVersionLike(currentVersion) || !IsVersionLike(publishedVersion))
            {
                return UpdateState.Unknown;
            }

            int comparison = CompareVersions(publishedVersion, currentVersion);
            if (comparison > 0) return UpdateState.UpdateAvailable;
            if (comparison < 0) return UpdateState.AheadOfPublished;
            return UpdateState.UpToDate;
        }

        /// <summary>
        /// Reads a <c>version.json</c> document. Accepts the documented keys
        /// (<c>version</c>, <c>download_url</c>, <c>release_notes</c>) and treats
        /// <c>unpublished</c> as a hint that no installer exists yet.
        /// </summary>
        public static bool TryParseReleaseInfo(string? json, out ReleaseInfo info, out string error)
        {
            info = new ReleaseInfo();
            error = string.Empty;

            if (string.IsNullOrWhiteSpace(json))
            {
                error = "version document is empty";
                return false;
            }

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(json);
            }
            catch (JsonException ex)
            {
                error = "version document is not valid JSON: " + ex.Message;
                return false;
            }

            using (document)
            {
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    error = "version document is not a JSON object";
                    return false;
                }

                string version = ReadString(root, "version");
                if (!IsVersionLike(version))
                {
                    error = "version document has no readable 'version' field";
                    return false;
                }

                info = new ReleaseInfo
                {
                    Version = version,
                    DownloadUrl = ReadString(root, "download_url"),
                    ReleaseNotes = ReadString(root, "release_notes"),
                    Unpublished = ReadBool(root, "unpublished")
                };
                return true;
            }
        }

        /// <summary>
        /// True when the updater can actually fetch the installer: a version is known,
        /// it is not marked unpublished, and a download URL is present.
        /// </summary>
        public static bool HasDownloadableInstaller(ReleaseInfo? info)
            => info != null &&
               !info.Unpublished &&
               !string.IsNullOrWhiteSpace(info.DownloadUrl) &&
               Uri.TryCreate(info.DownloadUrl, UriKind.Absolute, out _);

        /// <summary>Version of the running assembly, falling back to the informational version.</summary>
        public static string ReadRunningVersion()
        {
            try
            {
                var assembly = typeof(UpdateService).Assembly;
                string? informational = assembly
                    .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                    .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
                    .FirstOrDefault()?.InformationalVersion;

                if (IsVersionLike(informational))
                {
                    return informational!;
                }

                Version? version = assembly.GetName().Version;
                if (version != null)
                {
                    // A 0.0.0.0 default means the build carries no real version stamp.
                    if (version.Major != 0 || version.Minor != 0 || version.Build > 0)
                    {
                        return version.ToString();
                    }
                }
            }
            catch
            {
                // Reflection over our own assembly does not normally throw; if it does,
                // the caller gets an empty string and must treat the version as unknown.
            }
            return string.Empty;
        }

        private static string ReadString(JsonElement root, string name)
            => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;

        private static bool ReadBool(JsonElement root, string name)
        {
            if (!root.TryGetProperty(name, out var value))
            {
                return false;
            }
            return value.ValueKind == JsonValueKind.True ||
                   (value.ValueKind == JsonValueKind.String &&
                    bool.TryParse(value.GetString(), out bool parsed) && parsed);
        }
    }
}
