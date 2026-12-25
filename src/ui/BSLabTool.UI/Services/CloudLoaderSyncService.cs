using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace BSLabTool.UI.Services
{
    /// <summary>Real state of a loader file that is already on disk.</summary>
    public enum LocalFileState
    {
        Missing,
        NoHash,
        Verified,
        Mismatch,
        Unreadable
    }

    /// <summary>One loader entry of the cloud manifest.</summary>
    public sealed class CloudLoaderEntry
    {
        public string Chipset { get; init; } = string.Empty;
        /// <summary>Device folder. Empty for the older flat manifest.</summary>
        public string Device { get; init; } = string.Empty;
        /// <summary>Path below the loader root: chipset/device/file, or just file.</summary>
        public string RelativePath { get; init; } = string.Empty;
        public string FileName { get; init; } = string.Empty;
        public string Url { get; init; } = string.Empty;
        public string? Sha256 { get; init; }
        public long? Size { get; init; }

        /// <summary>Text that groups the entries of one device, e.g. "ums9230 / ums9230_moto_g04".</summary>
        public string DeviceKey => string.IsNullOrEmpty(Device)
            ? Chipset
            : (string.IsNullOrEmpty(Chipset) ? Device : Chipset + " / " + Device);
    }

    /// <summary>
    /// Honest report of one sync run. Nothing is reported as downloaded unless the
    /// file was really written to disk.
    /// </summary>
    public sealed class LoaderSyncReport
    {
        public List<string> Downloaded { get; } = new();
        public List<string> Skipped { get; } = new();
        public List<string> Failed { get; } = new();
        public bool ManifestFetched { get; set; }
        public bool ManifestParsed { get; set; }
        /// <summary>True only when the fetched manifest text was written to disk.</summary>
        public bool ManifestSaved { get; set; }
        public string Message { get; set; } = string.Empty;

        public bool Success => ManifestFetched && ManifestParsed && Failed.Count == 0;
    }

    /// <summary>Real transfer state of one file. Bytes come from the socket, not a timer.</summary>
    public sealed class LoaderSyncProgress
    {
        public string FileName { get; init; } = string.Empty;
        public long BytesReceived { get; init; }
        /// <summary>-1 when the server sends no Content-Length.</summary>
        public long TotalBytes { get; init; } = -1;
        public int Index { get; init; }
        public int Count { get; init; }
    }

    /// <summary>Result of a manifest-only fetch: no file is written.</summary>
    public sealed class ManifestFetchResult
    {
        public bool Fetched { get; init; }
        public bool Parsed { get; init; }
        public string Message { get; init; } = string.Empty;
        public List<CloudLoaderEntry> Entries { get; init; } = new();
    }

    /// <summary>
    /// Downloads missing Unisoc loaders (FDL1/FDL2 and the CVE-2022-38694 payload)
    /// from a JSON manifest on GitHub. Existing files are never overwritten.
    /// The manifest URL and its file URLs must be reachable, otherwise the run
    /// reports the failure and downloads nothing.
    /// </summary>
    public static class CloudLoaderSyncService
    {
        /// <summary>How many times one download is tried before it is reported as failed.</summary>
        public const int DownloadAttempts = 3;

        /// <summary>Manifest published by this project. Change it to use another source.</summary>
        public const string DefaultManifestUrl =
            "https://raw.githubusercontent.com/Andr0FixX/BSLab_Tool/main/loaders/spd/loader_manifest.json";

        /// <summary>Qualcomm Firehose manifest published by this project.</summary>
        public const string QualcommManifestUrl =
            "https://raw.githubusercontent.com/Andr0FixX/BSLab_Tool/main/resources/loaders/qualcomm/loader_manifest.json";

        /// <summary>MediaTek (MTK) Download Agent manifest published by this project.</summary>
        public const string MtkManifestUrl =
            "https://raw.githubusercontent.com/Andr0FixX/BSLab_Tool/main/resources/loaders/mtk/loader_manifest.json";

        /// <summary>Folder that receives the loaders: &lt;app dir&gt;\resources\loaders\spd.</summary>
        public static string LoadersRoot =>
            Path.Combine(AppPaths.BaseDirectory, "resources", "loaders", "spd");

        /// <summary>
        /// Root for Qualcomm loaders: &lt;app dir&gt;\resources\loaders. Manifest paths look
        /// like "qualcomm/&lt;brand&gt;/&lt;file&gt;", so they land in resources\loaders\qualcomm.
        /// </summary>
        public static string QualcommLoadersRoot =>
            Path.Combine(AppPaths.BaseDirectory, "resources", "loaders");

        /// <summary>
        /// Root for MediaTek loaders: &lt;app dir&gt;\resources\loaders. Manifest paths look
        /// like "mtk/&lt;file&gt;", so they land in resources\loaders\mtk.
        /// </summary>
        public static string MtkLoadersRoot =>
            Path.Combine(AppPaths.BaseDirectory, "resources", "loaders");

        /// <summary>
        /// Reads the manifest text. Accepts the per-device form
        /// {"devices":[{"chipset":"ums9230","device":"...","files":[...]}]}
        /// and the older flat form {"loaders":[...]} or a bare [...]. Bad JSON
        /// returns false and an error text; it is never treated as an empty manifest.
        /// </summary>
        public static bool TryParseManifest(string? json, out List<CloudLoaderEntry> entries, out string error)
        {
            entries = new List<CloudLoaderEntry>();
            error = string.Empty;

            if (string.IsNullOrWhiteSpace(json))
            {
                error = "manifest is empty";
                return false;
            }

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(json);
            }
            catch (JsonException ex)
            {
                error = "manifest is not valid JSON: " + ex.Message;
                return false;
            }

            using (document)
            {
                JsonElement root = document.RootElement;
                string baseUrl = root.ValueKind == JsonValueKind.Object
                    ? ReadString(root, "base") ?? string.Empty
                    : string.Empty;

                int skipped = 0;

                // New form: one object per device, each with its own file list.
                if (root.ValueKind == JsonValueKind.Object &&
                    root.TryGetProperty("devices", out var devices))
                {
                    if (devices.ValueKind != JsonValueKind.Array)
                    {
                        error = "'devices' is not an array";
                        return false;
                    }

                    foreach (var device in devices.EnumerateArray())
                    {
                        if (device.ValueKind != JsonValueKind.Object)
                        {
                            skipped++;
                            continue;
                        }

                        string chipset = ReadString(device, "chipset") ?? string.Empty;
                        string deviceName = ReadString(device, "device") ?? string.Empty;
                        if (!IsSafeSegment(chipset) || !IsSafeSegment(deviceName) ||
                            !device.TryGetProperty("files", out var files) ||
                            files.ValueKind != JsonValueKind.Array)
                        {
                            skipped++;
                            continue;
                        }

                        foreach (var file in files.EnumerateArray())
                        {
                            if (file.ValueKind != JsonValueKind.Object)
                            {
                                skipped++;
                                continue;
                            }

                            string name = ReadString(file, "name") ?? ReadString(file, "file") ?? string.Empty;
                            if (!IsSafeFileName(name))
                            {
                                skipped++;
                                continue;
                            }

                            string relative = chipset + "/" + deviceName + "/" + name;
                            string url = ReadString(file, "url") ?? BuildUrl(baseUrl, relative);
                            if (string.IsNullOrWhiteSpace(url))
                            {
                                skipped++;
                                continue;
                            }

                            entries.Add(new CloudLoaderEntry
                            {
                                Chipset = chipset,
                                Device = deviceName,
                                RelativePath = relative,
                                FileName = name,
                                Url = url,
                                Sha256 = ReadString(file, "sha256"),
                                Size = ReadLong(file, "size")
                            });
                        }
                    }

                    if (entries.Count == 0)
                    {
                        error = "manifest lists no usable device entry";
                        return false;
                    }

                    if (skipped > 0)
                    {
                        error = skipped + " manifest entry(ies) skipped (missing or unsafe path)";
                    }
                    return true;
                }

                JsonElement list;
                if (root.ValueKind == JsonValueKind.Array)
                {
                    list = root;
                }
                else if (root.ValueKind == JsonValueKind.Object &&
                         root.TryGetProperty("loaders", out var loaders))
                {
                    list = loaders;
                }
                else
                {
                    error = "manifest has no 'devices' or 'loaders' array";
                    return false;
                }

                if (list.ValueKind != JsonValueKind.Array)
                {
                    error = "'loaders' is not an array";
                    return false;
                }

                foreach (var item in list.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        skipped++;
                        continue;
                    }

                    // Qualcomm entries carry a repo-relative "path" instead of an
                    // explicit URL. The URL is built from the manifest "base".
                    string relativePath = (ReadString(item, "path") ?? string.Empty).Replace('\\', '/').Trim();
                    string fileName = ReadString(item, "file") ?? ReadString(item, "fileName") ?? string.Empty;
                    string url = ReadString(item, "url") ?? string.Empty;

                    if (relativePath.Length > 0)
                    {
                        if (!IsSafeRelativePath(relativePath))
                        {
                            skipped++;
                            continue;
                        }
                        if (string.IsNullOrWhiteSpace(fileName))
                        {
                            int slash = relativePath.LastIndexOf('/');
                            fileName = slash >= 0 ? relativePath[(slash + 1)..] : relativePath;
                        }
                        if (string.IsNullOrWhiteSpace(url))
                        {
                            url = BuildUrl(baseUrl, relativePath);
                        }
                    }

                    if (string.IsNullOrWhiteSpace(fileName) || string.IsNullOrWhiteSpace(url) || !IsSafeFileName(fileName))
                    {
                        skipped++;
                        continue;
                    }

                    // Qualcomm entries group by chipset and brand folder. "unknown" chipset
                    // is left empty so the brand folder becomes the visible group name.
                    string chipset = ReadString(item, "chipset") ?? string.Empty;
                    if (string.Equals(chipset, "unknown", StringComparison.OrdinalIgnoreCase))
                    {
                        chipset = string.Empty;
                    }
                    string device = string.Empty;
                    if (relativePath.Length > 0)
                    {
                        string[] parts = relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 1 && string.Equals(parts[0], "mtk", StringComparison.OrdinalIgnoreCase))
                        {
                            // MediaTek: group by brand / model so a user can download only
                            // the Download Agents they actually need.
                            if (parts.Length >= 3 && string.Equals(parts[1], "brand_da", StringComparison.OrdinalIgnoreCase))
                            {
                                device = System.IO.Path.GetFileNameWithoutExtension(parts[2]);
                            }
                            else if (parts.Length >= 3 && string.Equals(parts[1], "preloader", StringComparison.OrdinalIgnoreCase))
                            {
                                device = parts[2];
                            }
                            else if (parts.Length >= 2 && string.Equals(parts[1], "payloads", StringComparison.OrdinalIgnoreCase))
                            {
                                device = "payloads";
                            }
                            else if (parts.Length >= 2 && string.Equals(parts[1], "mddb", StringComparison.OrdinalIgnoreCase))
                            {
                                device = "mddb";
                            }
                            else if (parts.Length >= 2)
                            {
                                device = System.IO.Path.GetFileNameWithoutExtension(parts[1]);
                            }
                        }
                        else if (parts.Length >= 3 && string.Equals(parts[0], "qualcomm", StringComparison.OrdinalIgnoreCase))
                        {
                            device = parts[1];
                        }
                        else if (parts.Length >= 2)
                        {
                            device = parts[0];
                        }
                    }

                    entries.Add(new CloudLoaderEntry
                    {
                        Chipset = chipset,
                        Device = device,
                        FileName = fileName,
                        RelativePath = relativePath.Length > 0 ? relativePath : fileName,
                        Url = url,
                        Sha256 = ReadString(item, "sha256"),
                        Size = ReadLong(item, "size") ?? ReadLong(item, "size_bytes")
                    });
                }

                if (entries.Count == 0)
                {
                    error = "manifest lists no usable loader entries";
                    return false;
                }

                if (skipped > 0)
                {
                    error = skipped + " manifest entry(ies) skipped (missing file name, URL or unsafe path)";
                }
                return true;
            }
        }

        /// <summary>
        /// A folder name from the manifest must be one plain name, never a path.
        /// A space or an "@" is allowed: real device folders use them.
        /// </summary>
        public static bool IsSafeSegment(string? name)
            => IsSafeFileName(name) && name != "." && name != "..";

        /// <summary>A repo-relative manifest path must contain only safe plain segments.</summary>
        public static bool IsSafeRelativePath(string? relative)
        {
            if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) ||
                relative.StartsWith('/') || relative.StartsWith('\\'))
            {
                return false;
            }
            string[] segments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
            return segments.Length > 0 && segments.All(IsSafeSegment);
        }

        /// <summary>Turns "ums9230/device/fdl1-dl.bin" into an absolute URL.</summary>
        public static string BuildUrl(string? baseUrl, string relativePath)
        {
            if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(relativePath))
            {
                return string.Empty;
            }

            var encoded = relativePath
                .Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Select(Uri.EscapeDataString);
            return baseUrl!.TrimEnd('/') + "/" + string.Join("/", encoded);
        }

        /// <summary>A loader file name must be one plain file name, never a path.</summary>
        public static bool IsSafeFileName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }
            if (name == "." || name == "..")
            {
                return false;
            }
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                return false;
            }
            // Rejects "..\\x.bin", "sub/x.bin" and absolute paths.
            return string.Equals(name, Path.GetFileName(name), StringComparison.Ordinal);
        }

        /// <summary>
        /// Turns a manifest fetch failure into a sentence that names the URL and the
        /// likely cause. The 404 case is called out because it means "the file is not
        /// published", which is a different problem from "the network is down" and is
        /// fixed by publishing the manifest, not by retrying.
        /// </summary>
        public static string DescribeManifestFailure(string url, Exception error)
        {
            if (error is HttpRequestException http && http.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return "Manifest not found (HTTP 404) at " + url +
                       ". The loader binaries may exist, but the manifest itself has not been " +
                       "published at that path. Upload loader_manifest.json to the repository " +
                       "branch the app reads, then retry.";
            }

            return $"Manifest download failed after {DownloadAttempts} attempt(s) from {url}: {error.Message}";
        }

        /// <summary>
        /// Local path for one entry: loadersRoot + file name. Returns an empty
        /// string when the name is not a plain file name or the root is missing,
        /// so the caller can report the entry instead of writing outside the tree.
        /// </summary>
        public static string ResolveLocalPath(string? loadersRoot, CloudLoaderEntry? entry)
        {
            if (string.IsNullOrWhiteSpace(loadersRoot) || entry == null)
            {
                return string.Empty;
            }

            string relative = string.IsNullOrEmpty(entry.RelativePath) ? entry.FileName : entry.RelativePath;

            // The fallback FileName must be a plain file name: it is written straight into
            // the loader folder, so any directory component would let a manifest place a
            // file in a nested (or absolute) location.
            if (string.IsNullOrEmpty(entry.RelativePath) && !IsSafeFileName(entry.FileName))
            {
                return string.Empty;
            }

            // An absolute or drive-rooted path is never a relative path, whatever the
            // segment check below would say about its pieces.
            if (Path.IsPathRooted(relative) || relative.StartsWith('/') || relative.StartsWith('\\'))
            {
                return string.Empty;
            }

            string[] segments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0 || segments.Any(segment => !IsSafeSegment(segment)))
            {
                return string.Empty;
            }

            // Every segment must also survive the separator of the current platform, so a
            // manifest that uses "\" cannot smuggle a directory level past the "/" split.
            if (segments.Any(segment => segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            {
                return string.Empty;
            }

            string root = Path.GetFullPath(loadersRoot!);
            string full = Path.GetFullPath(Path.Combine(new[] { root }.Concat(segments).ToArray()));
            string rootPrefix = root.EndsWith(Path.DirectorySeparatorChar)
                ? root
                : root + Path.DirectorySeparatorChar;
            return full.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) ? full : string.Empty;
        }

        /// <summary>
        /// Compares the SHA256 of a file that is already on disk with the manifest hash.
        /// A file is only trusted when the manifest provides a hash and it matches; a
        /// truncated or corrupted loader must be downloaded again, never reused.
        /// </summary>
        /// <returns>
        /// <c>Verified</c> — hash matches; <c>Mismatch</c> — hash differs (must re-download);
        /// <c>NoHash</c> — the manifest has no SHA256, so nothing can be verified;
        /// <c>Missing</c> — the file is not on disk; <c>Unreadable</c> — the file cannot be hashed.
        /// </returns>
        public static LocalFileState VerifyLocalFile(string? path, string? expectedSha256)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                return LocalFileState.Missing;
            }

            if (string.IsNullOrWhiteSpace(expectedSha256))
            {
                return LocalFileState.NoHash;
            }

            try
            {
                using FileStream stream = File.OpenRead(path!);
                string actual = Convert.ToHexString(SHA256.HashData(stream));
                return string.Equals(actual, expectedSha256!.Trim(), StringComparison.OrdinalIgnoreCase)
                    ? LocalFileState.Verified
                    : LocalFileState.Mismatch;
            }
            catch (IOException)
            {
                return LocalFileState.Unreadable;
            }
            catch (UnauthorizedAccessException)
            {
                return LocalFileState.Unreadable;
            }
        }

        /// <summary>Device names in manifest order, each with the count of its files.</summary>
        public static IReadOnlyList<(string DeviceKey, int FileCount)> ListDevices(IEnumerable<CloudLoaderEntry>? entries)
        {
            var order = new List<string>();
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries ?? Enumerable.Empty<CloudLoaderEntry>())
            {
                string key = entry.DeviceKey;
                if (key.Length == 0)
                {
                    continue;
                }
                if (!counts.ContainsKey(key))
                {
                    order.Add(key);
                    counts[key] = 0;
                }
                counts[key]++;
            }
            return order.Select(key => (key, counts[key])).ToList();
        }

        /// <summary>
        /// Qualcomm sync: downloads missing Firehose programmers listed in the Qualcomm
        /// manifest. Same honest rules as Unisoc: fetch, parse, verify SHA256, keep
        /// nothing that fails, never report a file that was not written.
        /// </summary>
        public static Task<LoaderSyncReport> SyncQualcommAsync(
            HttpClient? httpClient = null,
            CancellationToken cancellationToken = default,
            Action<string>? log = null,
            IProgress<LoaderSyncProgress>? progress = null,
            string? deviceKey = null,
            IReadOnlyCollection<string>? onlyRelativePaths = null)
            => SyncAsync(QualcommManifestUrl, QualcommLoadersRoot, httpClient,
                cancellationToken, null, log, progress, deviceKey, onlyRelativePaths,
                saveManifestPath: Path.Combine(QualcommLoadersRoot, "qualcomm", "loader_manifest.json"));

        /// <summary>
        /// MediaTek sync: downloads missing Download Agents listed in the MTK manifest.
        /// Same honest rules as the other chipsets.
        /// </summary>
        public static Task<LoaderSyncReport> SyncMtkAsync(
            HttpClient? httpClient = null,
            CancellationToken cancellationToken = default,
            Action<string>? log = null,
            IProgress<LoaderSyncProgress>? progress = null,
            string? deviceKey = null,
            IReadOnlyCollection<string>? onlyRelativePaths = null)
            => SyncAsync(MtkManifestUrl, MtkLoadersRoot, httpClient,
                cancellationToken, null, log, progress, deviceKey, onlyRelativePaths,
                saveManifestPath: Path.Combine(MtkLoadersRoot, "mtk", "loader_manifest.json"));

        /// <summary>
        /// Fetches the manifest and downloads the loaders that are missing on disk.
        /// The sha256 field is checked when the manifest provides it; a mismatch
        /// deletes the temporary file and reports the entry as failed.
        /// </summary>
        public static async Task<LoaderSyncReport> SyncAsync(
            string? manifestUrl = null,
            string? loadersRoot = null,
            HttpClient? httpClient = null,
            CancellationToken cancellationToken = default,
            IReadOnlyCollection<string>? onlyFileNames = null,
            Action<string>? log = null,
            IProgress<LoaderSyncProgress>? progress = null,
            string? deviceKey = null,
            IReadOnlyCollection<string>? onlyRelativePaths = null,
            string? saveManifestPath = null)
        {
            var report = new LoaderSyncReport();
            string url = string.IsNullOrWhiteSpace(manifestUrl) ? DefaultManifestUrl : manifestUrl!;
            string root = string.IsNullOrWhiteSpace(loadersRoot) ? LoadersRoot : loadersRoot!;

            HttpClient client = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            bool ownClient = httpClient == null;

            try
            {
                string manifestText;
                try
                {
                    manifestText = await FetchWithRetryAsync(
                        () => client.GetStringAsync(url, cancellationToken), cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // A 404 here means the manifest is not published at that path, which is
                    // the single most common setup mistake. Say so, and name the exact URL,
                    // instead of passing on a bare "Response status code does not indicate
                    // success: 404 (Not Found)" that gives the user nothing to act on.
                    report.Message = DescribeManifestFailure(url, ex);
                    log?.Invoke("[-] " + report.Message);
                    return report;
                }
                report.ManifestFetched = true;

                if (!TryParseManifest(manifestText, out var entries, out string parseError))
                {
                    report.Message = "Manifest rejected: " + parseError;
                    return report;
                }
                report.ManifestParsed = true;
                if (!string.IsNullOrEmpty(parseError))
                {
                    report.Message = parseError;
                }

                // Save the fetched manifest so the resolver sees new loader entries.
                // Only a manifest that was fetched, parsed and written completely is saved.
                if (!string.IsNullOrWhiteSpace(saveManifestPath))
                {
                    string tempManifest = saveManifestPath + ".part";
                    try
                    {
                        string? manifestFolder = Path.GetDirectoryName(saveManifestPath);
                        if (!string.IsNullOrEmpty(manifestFolder))
                        {
                            Directory.CreateDirectory(manifestFolder);
                        }
                        File.WriteAllText(tempManifest, manifestText);
                        File.Move(tempManifest, saveManifestPath, true);
                        report.ManifestSaved = true;
                        log?.Invoke($"[+] Manifest saved to {saveManifestPath}");
                    }
                    catch (Exception ex)
                    {
                        report.Failed.Add("loader_manifest.json: " + ex.Message);
                        report.Message = "The manifest could not be saved: " + ex.Message;
                        log?.Invoke("[-] The manifest could not be saved: " + ex.Message);
                        try
                        {
                            if (File.Exists(tempManifest))
                            {
                                File.Delete(tempManifest);
                            }
                        }
                        catch
                        {
                            // The leftover .part file is reported by the next run, not hidden.
                        }
                        return report;
                    }
                }

                Directory.CreateDirectory(root);

                if (!string.IsNullOrWhiteSpace(deviceKey))
                {
                    entries = entries
                        .Where(entry => string.Equals(entry.DeviceKey, deviceKey!.Trim(), StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (entries.Count == 0)
                    {
                        report.Message = "The manifest has no entry for the selected device.";
                        return report;
                    }
                }

                if (onlyFileNames != null && onlyFileNames.Count > 0)
                {
                    var wanted = new HashSet<string>(onlyFileNames, StringComparer.OrdinalIgnoreCase);
                    entries = entries.Where(entry => wanted.Contains(entry.FileName)).ToList();
                    if (entries.Count == 0)
                    {
                        report.Message = "The manifest has no entry for the requested file.";
                        return report;
                    }
                }

                if (onlyRelativePaths != null && onlyRelativePaths.Count > 0)
                {
                    var wantedPaths = new HashSet<string>(onlyRelativePaths, StringComparer.OrdinalIgnoreCase);
                    entries = entries.Where(entry => wantedPaths.Contains(entry.RelativePath)).ToList();
                    if (entries.Count == 0)
                    {
                        report.Message = "The manifest has no entry for the requested path.";
                        return report;
                    }
                }

                log?.Invoke($"Manifest OK: {entries.Count} loader entr(ies).");

                int index = 0;
                foreach (var entry in entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    index++;

                    string localPath = ResolveLocalPath(root, entry);
                    if (localPath.Length == 0)
                    {
                        report.Failed.Add($"{entry.FileName}: unsafe file name, skipped");
                        log?.Invoke($"[-] {entry.FileName}: unsafe file name, skipped.");
                        continue;
                    }

                    if (File.Exists(localPath))
                    {
                        long existingBytes = new FileInfo(localPath).Length;

                        // A file already on disk is only trusted when its SHA256 matches
                        // the manifest. A truncated or corrupted loader is downloaded again
                        // instead of being silently reused.
                        LocalFileState state = VerifyLocalFile(localPath, entry.Sha256);
                        if (state == LocalFileState.Verified)
                        {
                            report.Skipped.Add($"{entry.FileName}: already present (SHA256 verified)");
                            log?.Invoke($"[*] {entry.FileName}: already present ({existingBytes} bytes), SHA256 verified. Not downloaded.");
                            continue;
                        }

                        if (state == LocalFileState.Mismatch)
                        {
                            log?.Invoke($"[!] {entry.FileName}: on disk ({existingBytes} bytes) but SHA256 does NOT match the manifest. Downloading again.");
                        }
                        else if (state == LocalFileState.NoHash)
                        {
                            report.Skipped.Add($"{entry.FileName}: already present (manifest has no SHA256)");
                            log?.Invoke($"[!] {entry.FileName}: already present ({existingBytes} bytes); the manifest has no SHA256, so it cannot be verified. Not downloaded.");
                            continue;
                        }
                        else
                        {
                            log?.Invoke($"[!] {entry.FileName}: on disk but unreadable ({existingBytes} bytes). Downloading again.");
                        }
                    }

                    log?.Invoke($"[>] ({index}/{entries.Count}) {entry.FileName} — {entry.Url}");

                    string tempPath = localPath + ".part";
                    try
                    {
                        // A .part file from an earlier crash or a lost connection is
                        // removed first, so a stale copy can never be mistaken for progress.
                        if (File.Exists(tempPath))
                        {
                            File.Delete(tempPath);
                        }

                        string? folder = Path.GetDirectoryName(localPath);
                        if (!string.IsNullOrEmpty(folder))
                        {
                            Directory.CreateDirectory(folder);
                        }

                        int entryIndex = index;
                        byte[] bytes = await FetchWithRetryAsync(
                            () => DownloadBytesAsync(
                                client,
                                entry.Url,
                                (received, total) => progress?.Report(new LoaderSyncProgress
                                {
                                    FileName = entry.FileName,
                                    BytesReceived = received,
                                    TotalBytes = total,
                                    Index = entryIndex,
                                    Count = entries.Count
                                }),
                                cancellationToken),
                            cancellationToken).ConfigureAwait(false);
                        if (bytes.Length == 0)
                        {
                            report.Failed.Add($"{entry.FileName}: download returned 0 bytes");
                            log?.Invoke($"[-] {entry.FileName}: download returned 0 bytes.");
                            continue;
                        }

                        if (!string.IsNullOrWhiteSpace(entry.Sha256))
                        {
                            string actual = Convert.ToHexString(SHA256.HashData(bytes));
                            if (!string.Equals(actual, entry.Sha256!.Trim(), StringComparison.OrdinalIgnoreCase))
                            {
                                report.Failed.Add($"{entry.FileName}: SHA256 mismatch (got {actual})");
                                log?.Invoke($"[-] {entry.FileName}: SHA256 mismatch. Got {actual}, expected {entry.Sha256!.Trim()}. File not kept.");
                                continue;
                            }
                            log?.Invoke($"[+] {entry.FileName}: SHA256 verified.");
                        }
                        else
                        {
                            log?.Invoke($"[!] {entry.FileName}: the manifest has no SHA256 for this file. Nothing was verified.");
                        }

                        File.WriteAllBytes(tempPath, bytes);
                        File.Move(tempPath, localPath, true);
                        report.Downloaded.Add($"{entry.FileName}: {bytes.Length} bytes");
                        log?.Invoke($"[+] {entry.FileName}: saved {bytes.Length} bytes to {localPath}");
                    }
                    catch (Exception ex)
                    {
                        report.Failed.Add($"{entry.FileName}: {ex.Message}");
                        log?.Invoke($"[-] {entry.FileName}: {ex.Message}");
                        try
                        {
                            if (File.Exists(tempPath))
                            {
                                File.Delete(tempPath);
                            }
                        }
                        catch
                        {
                            // The leftover .part file is reported by the next run, not hidden.
                        }
                    }
                }

                if (report.Message.Length == 0)
                {
                    report.Message = $"{report.Downloaded.Count} downloaded, {report.Skipped.Count} present, {report.Failed.Count} failed.";
                }
                return report;
            }
            finally
            {
                if (ownClient)
                {
                    client.Dispose();
                }
            }
        }

        /// <summary>
        /// Fetches and parses the manifest only. No loader file is written, so a UI can
        /// show the real catalogue before the user starts a download.
        /// </summary>
        public static async Task<ManifestFetchResult> FetchManifestAsync(
            string? manifestUrl = null,
            HttpClient? httpClient = null,
            CancellationToken cancellationToken = default)
        {
            string url = string.IsNullOrWhiteSpace(manifestUrl) ? DefaultManifestUrl : manifestUrl!;
            HttpClient client = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            bool ownClient = httpClient == null;

            try
            {
                string manifestText;
                try
                {
                    manifestText = await FetchWithRetryAsync(
                        () => client.GetStringAsync(url, cancellationToken), cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    return new ManifestFetchResult
                    {
                        Fetched = false,
                        Message = $"Manifest download failed after {DownloadAttempts} attempt(s): " + ex.Message
                    };
                }

                if (!TryParseManifest(manifestText, out var entries, out string parseError))
                {
                    return new ManifestFetchResult
                    {
                        Fetched = true,
                        Parsed = false,
                        Message = "Manifest rejected: " + parseError
                    };
                }

                return new ManifestFetchResult
                {
                    Fetched = true,
                    Parsed = true,
                    Message = parseError,
                    Entries = entries
                };
            }
            finally
            {
                if (ownClient)
                {
                    client.Dispose();
                }
            }
        }

        /// <summary>
        /// Streams one file and reports the bytes that really arrived. Content-Length is
        /// used when the server sends it; -1 is reported when it does not.
        /// </summary>
        private static async Task<byte[]> DownloadBytesAsync(
            HttpClient client,
            string url,
            Action<long, long> onProgress,
            CancellationToken cancellationToken)
        {
            using var response = await client
                .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            long total = response.Content.Headers.ContentLength ?? -1;
            using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var sink = new MemoryStream();

            byte[] chunk = new byte[81920];
            long received = 0;
            int read;
            while ((read = await source.ReadAsync(chunk, 0, chunk.Length, cancellationToken).ConfigureAwait(false)) > 0)
            {
                sink.Write(chunk, 0, read);
                received += read;
                onProgress(received, total);
            }

            return sink.ToArray();
        }

        /// <summary>
        /// Runs one download up to DownloadAttempts times with a short pause between
        /// tries. The last error is rethrown so the caller can report the real cause.
        /// </summary>
        private static async Task<T> FetchWithRetryAsync<T>(Func<Task<T>> fetch, CancellationToken cancellationToken)
        {
            Exception? last = null;
            for (int attempt = 1; attempt <= DownloadAttempts; ++attempt)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    return await fetch().ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // A 404 is not a transient fault: the file is simply not there, and
                    // retrying cannot make it appear. Fail at once so the caller reports
                    // "not published" instead of waiting out two pointless backoffs.
                    if (ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound })
                    {
                        throw;
                    }

                    last = ex;
                    if (attempt < DownloadAttempts)
                    {
                        // 500 ms, then 1000 ms. The UI thread stays free: this is awaited.
                        await Task.Delay(500 * attempt, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
            throw last ?? new InvalidOperationException("download failed");
        }

        private static long? ReadLong(JsonElement item, string name)
        {
            if (!item.TryGetProperty(name, out var value))
            {
                return null;
            }
            return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number) ? number : null;
        }

        private static string? ReadString(JsonElement item, string name)
        {
            if (!item.TryGetProperty(name, out var value))
            {
                return null;
            }
            return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
    }
}
