using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using BSLabTool.UI.Services;

namespace BSLabTool.UI
{
    /// <summary>Honest result of one database update check.</summary>
    public enum OtaSyncOutcome
    {
        Updated,
        UpToDate,
        Failed
    }

    public partial class MainWindow : Window
    {
        private const string GITHUB_RAW_MANIFEST = "https://raw.githubusercontent.com/Andr0FixX/BSLab_Tool/main/resources/ota/update_manifest.json";
        private const string GITHUB_RAW_DB = "https://raw.githubusercontent.com/Andr0FixX/BSLab_Tool/main/resources/database/brands_models.json";
        private const string LOCAL_OTA_MANIFEST = "http://127.0.0.1:8080/update_manifest.json";
        private const string LOCAL_OTA_DB = "http://127.0.0.1:8080/brands_models.json";

        private sealed record OtaDbManifest(string Sha256, long FileSize, int TotalModels, string ChangeLog);

        /// <summary>
        /// Database-only update check. Core application updates are handled by the
        /// Velopack in-app updater. A database file is replaced only after its SHA256
        /// matches the manifest, and success is reported only after the write worked.
        /// </summary>
        public async Task<OtaSyncOutcome> CheckForOtaUpdatesAsync()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string targetDb = Path.Combine(baseDir, "resources", "database", "brands_models.json");
            string stampFile = Path.Combine(baseDir, "resources", "ota", "applied_version.txt");
            string tempDb = targetDb + ".download";
            try
            {
                string manifestJson = string.Empty;
                string dbUrl = string.Empty;
                string sourceName = string.Empty;
                string userAgent = "BSLabTool-DB/" + UpdateService.ReadRunningVersion();

                // 1. GitHub raw manifest first.
                try
                {
                    using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
                    httpClient.DefaultRequestHeaders.Add("User-Agent", userAgent);
                    using var response = await httpClient.GetAsync(GITHUB_RAW_MANIFEST);
                    if (response.IsSuccessStatusCode)
                    {
                        manifestJson = await response.Content.ReadAsStringAsync();
                        dbUrl = GITHUB_RAW_DB;
                        sourceName = "GitHub Cloud";
                    }
                }
                catch
                {
                    // Offline or blocked; the local HTTP and cached paths below are tried.
                }

                // 2. Local Workshop AI Server fallback.
                if (string.IsNullOrWhiteSpace(manifestJson))
                {
                    try
                    {
                        using var httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
                        httpClient.DefaultRequestHeaders.Add("User-Agent", userAgent);
                        using var response = await httpClient.GetAsync(LOCAL_OTA_MANIFEST);
                        if (response.IsSuccessStatusCode)
                        {
                            manifestJson = await response.Content.ReadAsStringAsync();
                            dbUrl = LOCAL_OTA_DB;
                            sourceName = "Workshop AI Server";
                        }
                    }
                    catch
                    {
                        // Local server not running; fall through to the cached manifest.
                    }
                }

                // 3. Offline cached manifest. Local fallback stays database-only:
                // the cached manifest has no download source, and the local server
                // URL above points only at brands_models.json.
                string localManifest = Path.Combine(baseDir, "resources", "ota", "update_manifest.json");
                if (string.IsNullOrWhiteSpace(manifestJson) && File.Exists(localManifest))
                {
                    manifestJson = await File.ReadAllTextAsync(localManifest);
                    dbUrl = string.Empty;
                    sourceName = "Local Cache";
                }

                if (string.IsNullOrWhiteSpace(manifestJson))
                {
                    AppendAutoHubLog("[-] Database update check failed: no OTA manifest available (offline and no cache).");
                    return OtaSyncOutcome.Failed;
                }

                if (!TryParseOtaManifest(manifestJson, out OtaDbManifest manifest, out string manifestError))
                {
                    AppendAutoHubLog("[-] Database update check failed: " + manifestError);
                    return OtaSyncOutcome.Failed;
                }

                // Local database already matches the manifest hash: nothing to download.
                if (File.Exists(targetDb))
                {
                    string localHash = Sha256HexOfFile(targetDb);
                    if (string.Equals(localHash, manifest.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        await TryWriteStampAsync(stampFile, manifest.Sha256);
                        return OtaSyncOutcome.UpToDate;
                    }
                }

                if (string.IsNullOrWhiteSpace(dbUrl))
                {
                    AppendAutoHubLog("[-] Database update failed: only the cached manifest is available and it has no download source.");
                    return OtaSyncOutcome.Failed;
                }

                AppendAutoHubLog($"[*] Downloading database patch from {sourceName}...");
                byte[] dbBytes;
                using (var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) })
                {
                    client.DefaultRequestHeaders.Add("User-Agent", userAgent);
                    dbBytes = await client.GetByteArrayAsync(dbUrl);
                }

                if (manifest.FileSize > 0 && dbBytes.Length != manifest.FileSize)
                {
                    AppendAutoHubLog($"[-] Database update failed: size mismatch (expected {manifest.FileSize} bytes, got {dbBytes.Length}). File not replaced.");
                    return OtaSyncOutcome.Failed;
                }

                string downloadedHash = Sha256Hex(dbBytes);
                if (!string.Equals(downloadedHash, manifest.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    AppendAutoHubLog("[-] Database update failed: SHA256 mismatch. The downloaded file was not written.");
                    return OtaSyncOutcome.Failed;
                }

                string? dbDir = Path.GetDirectoryName(targetDb);
                if (!string.IsNullOrEmpty(dbDir))
                {
                    Directory.CreateDirectory(dbDir);
                }

                await File.WriteAllBytesAsync(tempDb, dbBytes);
                File.Move(tempDb, targetDb, true);

                await TryWriteStampAsync(stampFile, manifest.Sha256);
                InitSmartModelSelector();

                string shortHash = manifest.Sha256.Length >= 12 ? manifest.Sha256.Substring(0, 12) : manifest.Sha256;
                AppendAutoHubLog("══════════════════════════════════════════════════════════════");
                AppendAutoHubLog($"[+] Database patch applied from {sourceName}.");
                AppendAutoHubLog($"[+] Total active models: {manifest.TotalModels} | SHA256: {shortHash}...");
                if (!string.IsNullOrWhiteSpace(manifest.ChangeLog))
                {
                    AppendAutoHubLog("[+] Changes: " + manifest.ChangeLog);
                }
                AppendAutoHubLog("══════════════════════════════════════════════════════════════");
                return OtaSyncOutcome.Updated;
            }
            catch (Exception ex)
            {
                AppendAutoHubLog("[-] Database update failed: " + ex.Message);
                return OtaSyncOutcome.Failed;
            }
            finally
            {
                // Remove any failed or leftover download/stamp temp file.
                TryDeleteFile(tempDb);
                TryDeleteFile(stampFile + ".tmp");
            }
        }

        private static bool TryParseOtaManifest(string json, out OtaDbManifest manifest, out string error)
        {
            manifest = new OtaDbManifest(string.Empty, 0, 0, string.Empty);
            error = string.Empty;
            try
            {
                using var doc = JsonDocument.Parse(json);
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    error = "manifest is not a JSON object";
                    return false;
                }

                string sha = root.TryGetProperty("sha256", out var shaProp) && shaProp.ValueKind == JsonValueKind.String
                    ? (shaProp.GetString() ?? string.Empty).Trim().ToLowerInvariant()
                    : string.Empty;
                if (sha.Length != 64 || !IsHex(sha))
                {
                    error = "manifest has no valid 64-hex sha256";
                    return false;
                }

                long fileSize = 0;
                if (root.TryGetProperty("file_size", out var sizeProp) && sizeProp.ValueKind == JsonValueKind.Number)
                {
                    sizeProp.TryGetInt64(out fileSize);
                }

                int totalModels = 0;
                if (root.TryGetProperty("total_models", out var totalProp) && totalProp.ValueKind == JsonValueKind.Number)
                {
                    totalProp.TryGetInt32(out totalModels);
                }

                string changeLog = root.TryGetProperty("change_log", out var clProp) && clProp.ValueKind == JsonValueKind.String
                    ? clProp.GetString() ?? string.Empty
                    : string.Empty;

                manifest = new OtaDbManifest(sha, fileSize, totalModels, changeLog);
                return true;
            }
            catch (JsonException ex)
            {
                error = "manifest is not valid JSON: " + ex.Message;
                return false;
            }
        }

        private static bool IsHex(string value)
        {
            foreach (char c in value)
            {
                if (!Uri.IsHexDigit(c)) return false;
            }
            return true;
        }

        private static string Sha256Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

        private static string Sha256HexOfFile(string path)
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }

        private static async Task TryWriteStampAsync(string stampFile, string sha256)
        {
            string tempStamp = stampFile + ".tmp";
            try
            {
                if (File.Exists(stampFile))
                {
                    string existing = (await File.ReadAllTextAsync(stampFile)).Trim();
                    if (string.Equals(existing, sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        return;
                    }
                }

                string? dir = Path.GetDirectoryName(stampFile);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                await File.WriteAllTextAsync(tempStamp, sha256);
                File.Move(tempStamp, stampFile, true);
            }
            catch
            {
                // A stamp write failure does not change the database file; the next run
                // re-checks the real SHA256 and tries the stamp again.
                TryDeleteFile(tempStamp);
            }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // Best-effort cleanup only. The update result reports the real outcome.
            }
        }
    }
}
