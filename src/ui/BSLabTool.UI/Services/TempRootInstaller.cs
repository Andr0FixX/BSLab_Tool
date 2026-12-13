using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace BSLabTool.UI.Services
{
    /// <summary>Outcome of a loader download + SHA256 verification.</summary>
    public sealed class TempRootDownloadResult
    {
        public bool Success { get; init; }
        public string LocalPath { get; init; } = "";
        public string Message { get; init; } = "";
        public long Bytes { get; init; }
        public string ActualSha256 { get; init; } = "";
    }

    /// <summary>
    /// Downloads a temporary-root loader APK, verifies it against the manifest SHA256,
    /// and installs it over ADB. Nothing is installed unless the hash matches.
    /// </summary>
    public static class TempRootInstaller
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };

        /// <summary>Where verified loader APKs are cached between runs.</summary>
        public static string CacheDirectory(string baseDirectory)
            => Path.Combine(baseDirectory, "temp_root_cache");

        public static string CachePathFor(string baseDirectory, TempRootLoader loader)
        {
            string safe = string.Concat(loader.Id.Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_'));
            return Path.Combine(CacheDirectory(baseDirectory), $"{safe}-{loader.Version}.apk".Replace("--", "-"));
        }

        /// <summary>
        /// Downloads <paramref name="loader"/> into the cache and verifies SHA256.
        /// A cached file that already matches is reused without a network call.
        /// </summary>
        public static async Task<TempRootDownloadResult> DownloadAndVerifyAsync(
            TempRootLoader loader,
            string baseDirectory,
            IProgress<string>? progress = null,
            CancellationToken cancellationToken = default)
        {
            if (loader == null) throw new ArgumentNullException(nameof(loader));

            if (!loader.IsInstallable)
            {
                return new TempRootDownloadResult
                {
                    Success = false,
                    Message = $"'{loader.Name}' has no published APK asset with a pinned SHA256 in the manifest, so it cannot be downloaded automatically."
                };
            }

            string target = CachePathFor(baseDirectory, loader);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);

            if (File.Exists(target))
            {
                string cachedHash = await ComputeSha256Async(target, cancellationToken).ConfigureAwait(false);
                if (string.Equals(cachedHash, loader.Sha, StringComparison.OrdinalIgnoreCase))
                {
                    progress?.Report($"[*] Using verified cached APK: {target}");
                    return new TempRootDownloadResult
                    {
                        Success = true,
                        LocalPath = target,
                        Bytes = new FileInfo(target).Length,
                        ActualSha256 = cachedHash,
                        Message = "Cached APK already matches the manifest SHA256."
                    };
                }

                progress?.Report("[!] Cached APK does not match the manifest SHA256 — re-downloading.");
                TryDelete(target);
            }

            string temp = target + ".part";
            TryDelete(temp);

            progress?.Report($"[*] Downloading {loader.Name} {loader.Version} ({loader.Size:N0} bytes)");
            progress?.Report($"    {loader.Url}");

            try
            {
                using var response = await Http.GetAsync(loader.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    return new TempRootDownloadResult
                    {
                        Success = false,
                        Message = $"Download failed: HTTP {(int)response.StatusCode} {response.ReasonPhrase} for {loader.Url}"
                    };
                }

                long total = response.Content.Headers.ContentLength ?? loader.Size;
                long received = 0;
                int lastPercent = -1;

                await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
                await using (var destination = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                {
                    byte[] buffer = new byte[81920];
                    int read;
                    while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                        received += read;

                        if (total > 0)
                        {
                            int percent = (int)(received * 100 / total);
                            if (percent != lastPercent && percent % 10 == 0)
                            {
                                lastPercent = percent;
                                progress?.Report($"    ... {percent}% ({received:N0} / {total:N0} bytes)");
                            }
                        }
                    }
                }

                string actual = await ComputeSha256Async(temp, cancellationToken).ConfigureAwait(false);
                if (!string.Equals(actual, loader.Sha, StringComparison.OrdinalIgnoreCase))
                {
                    TryDelete(temp);
                    return new TempRootDownloadResult
                    {
                        Success = false,
                        ActualSha256 = actual,
                        Bytes = received,
                        Message = $"SHA256 mismatch — the file was discarded and nothing was installed.\n" +
                                  $"    expected {loader.Sha}\n" +
                                  $"    actual   {actual}"
                    };
                }

                File.Move(temp, target, overwrite: true);
                progress?.Report($"[+] SHA256 verified: {actual}");

                return new TempRootDownloadResult
                {
                    Success = true,
                    LocalPath = target,
                    Bytes = received,
                    ActualSha256 = actual,
                    Message = "Downloaded and SHA256-verified."
                };
            }
            catch (OperationCanceledException)
            {
                TryDelete(temp);
                return new TempRootDownloadResult { Success = false, Message = "Download cancelled." };
            }
            catch (Exception ex)
            {
                TryDelete(temp);
                return new TempRootDownloadResult
                {
                    Success = false,
                    Message = $"Download failed: {ex.GetType().Name}: {ex.Message}"
                };
            }
        }

        public static async Task<string> ComputeSha256Async(string path, CancellationToken cancellationToken = default)
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
            byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception)
            {
                // A locked leftover file is harmless; the next run overwrites it.
            }
        }
    }
}
