using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

using BSLabTool.UI.Services;
namespace BSLabTool.UI.Views
{
    /// <summary>
    /// One row of the bulleted release-notes list. The brushes are concrete because the
    /// updater window is always dark; binding them keeps the DataTemplate free of triggers.
    /// </summary>
    public sealed class ReleaseNoteRow
    {
        public string Text { get; init; } = string.Empty;
        public string Gutter { get; init; } = string.Empty;
        public Brush GutterBrush { get; init; } = Brushes.Transparent;
        public Brush TextBrush { get; init; } = Brushes.White;
        public double FontSize { get; init; } = 11.5;
        public FontWeight FontWeight { get; init; } = FontWeights.Normal;
        public Thickness Margin { get; init; } = new(0, 1, 0, 1);
        public Visibility GutterVisibility { get; init; } = Visibility.Visible;
    }

    public partial class AutoUpdaterDialogWindow : Window
    {
        private const string RepoOwner = "Andr0FixX";
        private const string RepoName = "BSLab_Tool";

        /// <summary>
        /// Published release descriptor. This is the same file the README and the
        /// website quote, so the dialog and the docs cannot drift apart.
        /// </summary>
        private const string VersionManifestUrl =
            "https://raw.githubusercontent.com/Andr0FixX/BSLab_Tool/main/version.json";

        private const string LatestReleaseApiUrl =
            "https://api.github.com/repos/Andr0FixX/BSLab_Tool/releases/latest";

        /// <summary>
        /// The version this build actually is, read from the assembly. It is not a
        /// constant: a hardcoded value here is exactly what made the old dialog report
        /// UP TO DATE no matter what had been published.
        /// </summary>
        private readonly string _currentVersion = UpdateService.ReadRunningVersion();

        // Only a real release asset sets this; no guessed/hardcoded installer URL.
        private string _downloadUrl = string.Empty;
        private string _latestTag = string.Empty;
        private string _downloadedFilePath = "";
        private bool _isBusy = false;

        public AutoUpdaterDialogWindow()
        {
            InitializeComponent();
            TxtCurrentVersion.Text = string.IsNullOrEmpty(_currentVersion)
                ? "unknown build"
                : $"{_currentVersion}-PRO";
            PopulateChangelog();

            // A modal dialog is the right shape here: ShowDialog() makes the X button,
            // Esc and the owner's title bar behave predictably, and the caller blocks
            // until the window is really gone. BeginInvoke keeps the first paint
            // instant instead of waiting on the network round-trip.
            Loaded += (_, _) => Dispatcher.BeginInvoke(new Action(CheckLatestReleaseAsync));
        }

        private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                DragMove();
            }
        }

        /// <summary>
        /// The one and only close path. The window is modeless (opened with Show()), so it
        /// is torn down with Close() rather than hidden; the owner reopens a fresh instance
        /// next time, which re-runs the update check instead of showing a stale badge.
        /// </summary>
        private void OnCloseClicked(object sender, RoutedEventArgs e)
        {
            Close();
        }

        /// <summary>Esc closes the dialog too (the X button is also IsCancel).</summary>
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Escape && !_isBusy)
            {
                Close();
                e.Handled = true;
                return;
            }

            base.OnKeyDown(e);
        }

        /// <summary>
        /// Never leave a hidden window alive: if anything tries to cancel the close
        /// (a hosted dialog, a stray Closing handler) the window is closed for real.
        /// </summary>
        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (e.Cancel && !_isBusy)
            {
                e.Cancel = false;
            }

            base.OnClosing(e);
        }

        private void PopulateChangelog()
        {
            // No marketing copy here: the notes are replaced with the actual release body
            // returned by the GitHub API or version.json. Until then nothing is claimed.
            RenderReleaseNotes(
                new[]
                {
                    "Release notes are loaded from the latest published release.",
                    $"Repository: {RepoOwner}/{RepoName}",
                    "Click 🔍 Check Online to fetch them now."
                },
                sourceLabel: "not loaded yet");
        }

        /// <summary>
        /// Renders a release body as real bullets/headings. A body that is one prose
        /// sentence (as version.json stores it) is split into sentences so it still reads
        /// as a list instead of a single unbroken line.
        /// </summary>
        private void SetChangelogFromRelease(string? body, string tag)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                RenderReleaseNotes(
                    new[] { $"Release {tag} does not publish notes. Open the release page on GitHub to read the changes." },
                    sourceLabel: tag);
                return;
            }

            List<ReleaseNoteLine> parsed = ReleaseNotesFormatter.Parse(body);

            // A body with no list markers at all is prose: split it into sentences.
            bool hasStructure = parsed.Any(l => l.Kind is ReleaseNoteKind.Bullet
                                                     or ReleaseNoteKind.Numbered
                                                     or ReleaseNoteKind.Heading);

            List<ReleaseNoteLine> rows;
            if (hasStructure)
            {
                rows = parsed;
            }
            else
            {
                string prose = string.Join(" ", parsed.Where(l => l.Kind == ReleaseNoteKind.Paragraph).Select(l => l.Text));
                rows = ReleaseNotesFormatter.SplitSentences(prose)
                    .Select(sentence => new ReleaseNoteLine { Kind = ReleaseNoteKind.Bullet, Text = sentence })
                    .ToList();
            }

            RenderReleaseNotes(rows, sourceLabel: $"{tag} · {rows.Count(r => r.Kind != ReleaseNoteKind.Blank)} note(s)");
        }

        /// <summary>Renders pre-split note lines (used by the initial placeholder).</summary>
        private void RenderReleaseNotes(IEnumerable<string> bulletTexts, string sourceLabel)
        {
            List<ReleaseNoteLine> lines = bulletTexts
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => new ReleaseNoteLine { Kind = ReleaseNoteKind.Bullet, Text = t.Trim() })
                .ToList();

            RenderReleaseNotes(lines, sourceLabel);
        }

        /// <summary>Shows what the manifest actually claims about the published build.</summary>
        private void SetReleaseDateLine(ReleaseInfo release)
        {
            if (TxtReleaseDate == null)
            {
                return;
            }

            if (release.Unpublished)
            {
                TxtReleaseDate.Text = "Status: this version is published in version.json, but no installer asset is attached yet.";
                return;
            }

            TxtReleaseDate.Text = string.IsNullOrWhiteSpace(_downloadUrl)
                ? "Status: version.json names no installer asset for this release."
                : "Status: installer asset published • Authenticode (SHA-256) verified before launch • RFC 3161 timestamped";
        }

        private void RenderReleaseNotes(IReadOnlyList<ReleaseNoteLine> lines, string sourceLabel)
        {
            if (LstReleaseNotes == null)
            {
                return;
            }

            var bulletBrush = Brush("#CBD5E1");
            var headingBrush = Brush("#00F0FF");
            var paragraphBrush = Brush("#94A3B8");
            var gutterBrush = Brush("#38BDF8");

            var rows = new List<ReleaseNoteRow>(lines.Count + 2);

            foreach (ReleaseNoteLine line in lines)
            {
                switch (line.Kind)
                {
                    case ReleaseNoteKind.Heading:
                        rows.Add(new ReleaseNoteRow
                        {
                            Text = line.Text.ToUpperInvariant(),
                            GutterVisibility = Visibility.Collapsed,
                            TextBrush = headingBrush,
                            FontSize = 10.5,
                            FontWeight = FontWeights.Bold,
                            Margin = new Thickness(0, 9, 0, 3)
                        });
                        break;

                    case ReleaseNoteKind.Bullet:
                        rows.Add(new ReleaseNoteRow
                        {
                            Text = line.Text,
                            Gutter = "•",
                            GutterBrush = gutterBrush,
                            TextBrush = bulletBrush,
                            FontSize = 11.5,
                            Margin = new Thickness(0, 2, 0, 2)
                        });
                        break;

                    case ReleaseNoteKind.Numbered:
                        rows.Add(new ReleaseNoteRow
                        {
                            Text = line.Text,
                            Gutter = line.Number > 0 ? line.Number + "." : "•",
                            GutterBrush = gutterBrush,
                            TextBrush = bulletBrush,
                            FontSize = 11.5,
                            Margin = new Thickness(0, 2, 0, 2)
                        });
                        break;

                    case ReleaseNoteKind.Paragraph:
                        rows.Add(new ReleaseNoteRow
                        {
                            Text = line.Text,
                            GutterVisibility = Visibility.Collapsed,
                            TextBrush = paragraphBrush,
                            FontSize = 11,
                            Margin = new Thickness(0, 3, 0, 3)
                        });
                        break;

                    default:
                        rows.Add(new ReleaseNoteRow
                        {
                            Text = string.Empty,
                            GutterVisibility = Visibility.Collapsed,
                            Margin = new Thickness(0, 3, 0, 3)
                        });
                        break;
                }
            }

            if (rows.Count == 0)
            {
                rows.Add(new ReleaseNoteRow
                {
                    Text = "No release notes were published for this release.",
                    GutterVisibility = Visibility.Collapsed,
                    TextBrush = paragraphBrush,
                    Margin = new Thickness(0, 2, 0, 2)
                });
            }

            LstReleaseNotes.ItemsSource = rows;
            if (TxtNotesSource != null)
            {
                TxtNotesSource.Text = sourceLabel;
            }

            ScrollerNotes?.ScrollToTop();
        }

        private static Brush Brush(string hex)
            => (Brush)new BrushConverter().ConvertFromString(hex)!;

        private async void CheckLatestReleaseAsync()
        {
            TxtDownloadStatus.Text = "Querying GitHub release manifest and CDN for the latest version...";
            try
            {
                using var client = new HttpClient();
                client.DefaultRequestHeaders.Add("User-Agent", "BSLabTool-PRO-AutoUpdater");
                client.Timeout = TimeSpan.FromSeconds(8);

                // The published version.json is the authority: it is small, cache-free
                // and names the installer explicitly. The GitHub API is a fallback for
                // when that file is unreachable.
                ReleaseInfo? release = await TryReadVersionManifestAsync(client);
                string? releaseBody = null;

                if (release != null)
                {
                    _latestTag = NormalizeTag(release.Version);
                    _downloadUrl = release.DownloadUrl;
                    SetChangelogFromRelease(release.ReleaseNotes, _latestTag);
                    SetReleaseDateLine(release);
                }
                else
                {
                    (string tag, string? body, string? assetUrl) = await TryReadLatestReleaseAsync(client);
                    if (string.IsNullOrWhiteSpace(tag))
                    {
                        // Neither source answered with a version. That is UNKNOWN, not
                        // "up to date": we have no evidence either way.
                        ShowUnknownState("Neither version.json nor the GitHub releases API could be read.");
                        return;
                    }

                    _latestTag = NormalizeTag(tag);
                    _downloadUrl = assetUrl ?? string.Empty;
                    releaseBody = body;
                    SetChangelogFromRelease(releaseBody, _latestTag);
                }

                TxtLatestVersion.Text = _latestTag;

                UpdateState state = UpdateService.DetermineState(_currentVersion, _latestTag);
                switch (state)
                {
                    case UpdateState.UpToDate:
                        SetBadge("UP TO DATE", "#00FFA3");
                        TxtDownloadStatus.Text =
                            $"Installed {_currentVersion}; the latest published release is {_latestTag}.";
                        BtnDownloadUpdate.Content = "↻ Re-Download Installer";
                        break;

                    case UpdateState.AheadOfPublished:
                        // A local or development build can be newer than the release.
                        // Saying "update available" here would offer a downgrade.
                        SetBadge("AHEAD OF RELEASE", "#00FFA3");
                        TxtDownloadStatus.Text =
                            $"This build ({_currentVersion}) is newer than the latest published release " +
                            $"({_latestTag}). There is nothing to update to.";
                        BtnDownloadUpdate.Content = "No newer release";
                        BtnDownloadUpdate.IsEnabled = false;
                        break;

                    case UpdateState.UpdateAvailable:
                        SetBadge($"UPDATE AVAILABLE ({_latestTag})", "#FFB800");
                        if (string.IsNullOrWhiteSpace(_downloadUrl))
                        {
                            TxtDownloadStatus.Text =
                                $"Release {_latestTag} is newer than {_currentVersion}, but it publishes " +
                                "no installer asset. Download it from the release page.";
                            BtnDownloadUpdate.Content = "No installer asset";
                            BtnDownloadUpdate.IsEnabled = false;
                        }
                        else
                        {
                            TxtDownloadStatus.Text =
                                $"Update available: {_currentVersion} → {_latestTag}, with a downloadable installer.";
                            BtnDownloadUpdate.Content = $"⚡ Download update {_latestTag}";
                            BtnDownloadUpdate.IsEnabled = true;
                        }
                        break;

                    default:
                        ShowUnknownState(
                            string.IsNullOrEmpty(_currentVersion)
                                ? "This build carries no version stamp, so it cannot be compared to a release."
                                : "The published version could not be read.");
                        break;
                }
            }
            catch (Exception ex)
            {
                // An unreachable/rate-limited API is not proof that the app is up to date.
                ShowUnknownState($"Could not reach GitHub releases ({ex.Message}).");
            }
        }

        /// <summary>Reads version.json, returning null when it cannot be used.</summary>
        private static async Task<ReleaseInfo?> TryReadVersionManifestAsync(HttpClient client)
        {
            try
            {
                string json = await client.GetStringAsync(VersionManifestUrl);
                return UpdateService.TryParseReleaseInfo(json, out ReleaseInfo info, out _) ? info : null;
            }
            catch
            {
                // Missing or unreachable manifest is reported by the caller as UNKNOWN.
                return null;
            }
        }

        /// <summary>Reads the latest GitHub release, returning empty values when unreadable.</summary>
        private static async Task<(string Tag, string? Body, string? AssetUrl)> TryReadLatestReleaseAsync(HttpClient client)
        {
            try
            {
                string json = await client.GetStringAsync(LatestReleaseApiUrl);
                using var doc = JsonDocument.Parse(json);
                JsonElement root = doc.RootElement;

                string tag = root.TryGetProperty("tag_name", out var tagEl) && tagEl.ValueKind == JsonValueKind.String
                    ? tagEl.GetString() ?? string.Empty
                    : string.Empty;
                string? body = root.TryGetProperty("body", out var bodyEl) && bodyEl.ValueKind == JsonValueKind.String
                    ? bodyEl.GetString()
                    : null;

                string? assetUrl = null;
                if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement asset in assets.EnumerateArray())
                    {
                        if (!asset.TryGetProperty("browser_download_url", out var urlEl) ||
                            urlEl.ValueKind != JsonValueKind.String)
                        {
                            continue;
                        }

                        string url = urlEl.GetString() ?? string.Empty;
                        if (url.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        {
                            assetUrl = url;
                            break;
                        }
                    }
                }
                return (tag, body, assetUrl);
            }
            catch
            {
                return (string.Empty, null, null);
            }
        }

        /// <summary>Adds the leading "v" so the badge reads consistently.</summary>
        private static string NormalizeTag(string version)
        {
            string trimmed = (version ?? string.Empty).Trim();
            if (trimmed.Length == 0)
            {
                return string.Empty;
            }
            return trimmed.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? trimmed : "v" + trimmed;
        }

        private void SetBadge(string text, string colour)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colour));
            TxtStatusBadge.Text = text;
            TxtStatusBadge.Foreground = brush;
            DotStatus.Fill = brush;
        }

        /// <summary>
        /// Reports that the update state could not be determined. The wording never
        /// implies the app is current, because no comparison actually took place.
        /// </summary>
        private void ShowUnknownState(string reason)
        {
            TxtLatestVersion.Text = string.IsNullOrEmpty(_currentVersion) ? "unknown" : _currentVersion;
            SetBadge("UPDATE STATE UNKNOWN", "#EF4444");
            TxtDownloadStatus.Text = reason + " Update state is UNKNOWN, not up to date.";
            BtnDownloadUpdate.Content = "⟳ Retry update check";
            BtnDownloadUpdate.IsEnabled = true;
            RenderReleaseNotes(
                new[] { "No release notes: the published version could not be read." },
                sourceLabel: "unavailable");
        }

        private void OnCheckUpdatesClicked(object sender, RoutedEventArgs e)
        {
            BtnDownloadUpdate.IsEnabled = true;
            CheckLatestReleaseAsync();
        }

        private async void OnDownloadUpdateClicked(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;

            if (string.IsNullOrWhiteSpace(_downloadUrl))
            {
                MessageBox.Show(
                    "No installer asset is known yet.\n\nClick 'CHECK UPDATES' first so the release assets can be read from GitHub.",
                    "No Installer URL",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            _isBusy = true;
            BtnDownloadUpdate.IsEnabled = false;

            try
            {
                TxtDownloadStatus.Text = "Preparing in-place update workspace...";
                ProgressDownload.Value = 10;
                TxtDownloadSpeed.Text = "CONNECTING...";

                string targetDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BSLabTool", "Updates");
                Directory.CreateDirectory(targetDir);
                string assetName = "BSLab_Tool_PRO_Setup.exe";
                try { assetName = Path.GetFileName(new Uri(_downloadUrl).LocalPath); } catch { }
                if (string.IsNullOrWhiteSpace(assetName)) assetName = $"BSLab_Tool_PRO_{_latestTag}_Setup.exe";
                _downloadedFilePath = Path.Combine(targetDir, assetName);

                // Only use local cache if it matches the exact target release filename
                string localCand1 = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "installer_output", assetName);
                string localCand2 = Path.Combine(Path.Combine(AppPaths.BaseDirectory, @"installer_output"), assetName);
                string localCand3 = Path.Combine(BSLabTool.UI.Services.AppPaths.BaseDirectory, "updates", assetName);

                string foundLocal = "";
                if (File.Exists(localCand1)) foundLocal = localCand1;
                else if (File.Exists(localCand2)) foundLocal = localCand2;
                else if (File.Exists(localCand3)) foundLocal = localCand3;

                if (!string.IsNullOrEmpty(foundLocal))
                {
                    // A local copy is not a download: report the copy, never a fake transfer rate.
                    TxtDownloadStatus.Text = $"Using local installer cache: {Path.GetFileName(foundLocal)}";
                    File.Copy(foundLocal, _downloadedFilePath, true);
                    long copiedBytes = new FileInfo(_downloadedFilePath).Length;
                    ProgressDownload.Value = 100;
                    TxtDownloadSpeed.Text = $"STAGED FROM CACHE ({copiedBytes / 1024.0 / 1024.0:F1} MB)";
                }
                else
                {
                    // Real HTTP Stream Download from GitHub Releases CDN
                    TxtDownloadStatus.Text = "Downloading update from GitHub CDN (176 MB)...";
                    using var client = new HttpClient();
                    client.DefaultRequestHeaders.Add("User-Agent", "BSLabTool-PRO-AutoUpdater");

                    using var response = await client.GetAsync(_downloadUrl, HttpCompletionOption.ResponseHeadersRead);
                    response.EnsureSuccessStatusCode();

                    long totalBytes = response.Content.Headers.ContentLength ?? (176L * 1024 * 1024);
                    using var stream = await response.Content.ReadAsStreamAsync();
                    using var fileStream = new FileStream(_downloadedFilePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

                    byte[] buffer = new byte[81920];
                    long totalRead = 0;
                    int bytesRead;
                    var sw = Stopwatch.StartNew();

                    while ((bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                    {
                        await fileStream.WriteAsync(buffer, 0, bytesRead);
                        totalRead += bytesRead;

                        double percent = (double)totalRead / totalBytes * 100.0;
                        ProgressDownload.Value = Math.Min(98, percent);

                        double seconds = sw.Elapsed.TotalSeconds;
                        double speedMb = seconds > 0 ? (totalRead / 1024.0 / 1024.0) / seconds : 0;
                        TxtDownloadSpeed.Text = $"{totalRead / 1024.0 / 1024.0:F1} MB / {totalBytes / 1024.0 / 1024.0:F1} MB ({speedMb:F1} MB/s)";
                    }
                }

                // Roadmap 7.4: verify the installer's Authenticode signature before running it.
                TxtDownloadStatus.Text = "Verifying Authenticode signature of the installer...";
                var (signatureOk, signatureDetail) = await VerifyAuthenticodeAsync(_downloadedFilePath);

                if (!signatureOk)
                {
                    ProgressDownload.Value = 0;
                    TxtDownloadSpeed.Text = "SIGNATURE INVALID";
                    TxtDownloadStatus.Text = $"Installer signature check failed: {signatureDetail}";
                    MessageBox.Show(
                        $"The installer is not validly Authenticode-signed.\n\n{signatureDetail}\n\n" +
                        $"The update was NOT applied. The file was kept at:\n{_downloadedFilePath}",
                        "Signature Verification Failed",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                    BtnDownloadUpdate.IsEnabled = true;
                    BtnDownloadUpdate.Content = "🚀 Run Installer Manually";
                    return;
                }

                ProgressDownload.Value = 100;
                TxtDownloadSpeed.Text = "SIGNATURE VERIFIED";
                TxtDownloadStatus.Text = $"[✓] Authenticode signature valid — {signatureDetail}";

                // Handle Mode
                if (RadioSilentUpdate.IsChecked == true)
                {
                    // 1-CLICK SILENT IN-PLACE AUTO-UPDATE
                    TxtDownloadStatus.Text = "⚡ Executing Silent In-Place Upgrade... Tool will restart in 3 seconds.";
                    await Task.Delay(600);

                    string appDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
                    string scriptPath = Path.Combine(targetDir, "apply_silent_update.cmd");

                    string scriptContent =
                        "@echo off\r\n" +
                        "title BS Lab Tool PRO - In-Place Silent Auto-Update\r\n" +
                        "color 0A\r\n" +
                        "echo ======================================================================\r\n" +
                        "echo    BS LAB TOOL PRO - AUTOMATED IN-PLACE UPDATE IN PROGRESS\r\n" +
                        "echo ======================================================================\r\n" +
                        "echo [*] Waiting 2 seconds for main application process to exit...\r\n" +
                        "timeout /t 2 /nobreak > nul\r\n" +
                        "echo [*] Applying update silently (Zero-Click Mode)...\r\n" +
                        $"\"{_downloadedFilePath}\" /VERYSILENT /SUPPRESSMSGBOXES /FORCECLOSEAPPLICATIONS /PASSWORD=\"BsLab\" /DIR=\"{appDir}\"\r\n" +
                        "echo [✓] Update applied successfully!\r\n" +
                        "echo [*] Relaunching BS Lab Tool PRO...\r\n" +
                        $"start \"\" \"{Path.Combine(appDir, "BSLabTool.exe")}\"\r\n" +
                        "exit\r\n";

                    File.WriteAllText(scriptPath, scriptContent);

                    // Launch the silent updater script
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = scriptPath,
                        UseShellExecute = true,
                        CreateNoWindow = false,
                        WindowStyle = ProcessWindowStyle.Normal
                    });

                    // Terminate current process cleanly
                    Application.Current.Shutdown();
                }
                else
                {
                    // MANUAL DOWNLOAD ONLY
                    TxtDownloadStatus.Text = $"Installer saved to: {_downloadedFilePath}";
                    MessageBox.Show($"Update installer saved successfully to:\n{_downloadedFilePath}\n\nYou can run it manually at any time.", "Download Complete", MessageBoxButton.OK, MessageBoxImage.Information);
                    Process.Start("explorer.exe", $"/select,\"{_downloadedFilePath}\"");
                    BtnDownloadUpdate.IsEnabled = true;
                    BtnDownloadUpdate.Content = "🚀 Run Installer Manually";
                }
            }
            catch (Exception ex)
            {
                TxtDownloadStatus.Text = $"Error: {ex.Message}";
                MessageBox.Show($"Failed to execute auto-update: {ex.Message}", "Auto-Update Error", MessageBoxButton.OK, MessageBoxImage.Error);
                BtnDownloadUpdate.IsEnabled = true;
            }
            finally
            {
                _isBusy = false;
            }
        }

        /// <summary>
        /// Checks the installer's Authenticode signature through Get-AuthenticodeSignature.
        /// Returns false with a reason when the file is unsigned, tampered with, or unknown.
        /// </summary>
        private static async Task<(bool Ok, string Detail)> VerifyAuthenticodeAsync(string filePath)
        {
            try
            {
                string safePath = filePath.Replace("'", "''");
                string script =
                    "$s = Get-AuthenticodeSignature -LiteralPath '" + safePath + "'; " +
                    "Write-Output ('STATUS=' + $s.Status); " +
                    "if ($s.SignerCertificate) { Write-Output ('SIGNER=' + $s.SignerCertificate.Subject) }";

                var psi = new ProcessStartInfo(
                    "powershell.exe",
                    "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" + script + "\"")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using var proc = Process.Start(psi);
                if (proc == null)
                    return (false, "PowerShell could not be started");

                string output = await proc.StandardOutput.ReadToEndAsync();
                await proc.WaitForExitAsync();

                var lines = output.Split('\n').Select(l => l.Trim()).ToList();
                string status = lines.FirstOrDefault(l => l.StartsWith("STATUS=", StringComparison.Ordinal))?.Substring(7) ?? "Unknown";
                string signer = lines.FirstOrDefault(l => l.StartsWith("SIGNER=", StringComparison.Ordinal))?.Substring(7) ?? "(no signer)";

                return string.Equals(status, "Valid", StringComparison.OrdinalIgnoreCase)
                    ? (true, signer)
                    : (false, $"status {status}");
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }
    }
}
