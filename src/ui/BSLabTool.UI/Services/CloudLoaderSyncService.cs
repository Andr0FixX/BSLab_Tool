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
    /// <summary>One loader entry of the cloud manifest.</summary>
    public sealed class CloudLoaderEntry
    {
        public string Chipset { get; init; } = string.Empty;
        public string FileName { get; init; } = string.Empty;
        public string Url { get; init; } = string.Empty;
        public string? Sha256 { get; init; }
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
            "https://raw.githubusercontent.com/Andr0FixX/BSLab_Tool/main/resources/loaders/spd/loader_manifest.json";

        /// <summary>Folder that receives the loaders: &lt;app dir&gt;\resources\loaders\spd.</summary>
        public static string LoadersRoot =>
            Path.Combine(AppPaths.BaseDirectory, "resources", "loaders", "spd");

        /// <summary>
        /// Reads the manifest text. Accepts either {"loaders":[...]} or a bare [...]
        /// array. Bad JSON returns false and an error text; it is never treated as
        /// an empty manifest.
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
                JsonElement list;
                if (document.RootElement.ValueKind == JsonValueKind.Array)
                {
                    list = document.RootElement;
                }
                else if (document.RootElement.ValueKind == JsonValueKind.Object &&
                         document.RootElement.TryGetProperty("loaders", out var loaders))
                {
                    list = loaders;
                }
                else
                {
                    error = "manifest has no 'loaders' array";
                    return false;
                }

                if (list.ValueKind != JsonValueKind.Array)
                {
                    error = "'loaders' is not an array";
                    return false;
                }

                int skipped = 0;
                foreach (var item in list.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        skipped++;
                        continue;
                    }

                    string fileName = ReadString(item, "file") ?? ReadString(item, "fileName") ?? string.Empty;
                    string url = ReadString(item, "url") ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(fileName) || string.IsNullOrWhiteSpace(url) || !IsSafeFileName(fileName))
                    {
                        skipped++;
                        continue;
                    }

                    entries.Add(new CloudLoaderEntry
                    {
                        Chipset = ReadString(item, "chipset") ?? string.Empty,
                        FileName = fileName,
                        Url = url,
                        Sha256 = ReadString(item, "sha256")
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
        /// Local path for one entry: loadersRoot + file name. Returns an empty
        /// string when the name is not a plain file name or the root is missing,
        /// so the caller can report the entry instead of writing outside the tree.
        /// </summary>
        public static string ResolveLocalPath(string? loadersRoot, CloudLoaderEntry? entry)
        {
            if (string.IsNullOrWhiteSpace(loadersRoot) || entry == null || !IsSafeFileName(entry.FileName))
            {
                return string.Empty;
            }
            return Path.Combine(loadersRoot!, entry.FileName);
        }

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
            IProgress<LoaderSyncProgress>? progress = null)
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
                    report.Message = $"Manifest download failed after {DownloadAttempts} attempt(s): " + ex.Message;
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

                Directory.CreateDirectory(root);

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
                        report.Skipped.Add($"{entry.FileName}: already present");
                        log?.Invoke($"[*] {entry.FileName}: already present ({existingBytes} bytes). Not downloaded.");
                        continue;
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
