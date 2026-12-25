using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

using BSLabTool.UI.Services;
using Velopack;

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
        /// Velopack update feed. Velopack reads releases.win.json from this URL and
        /// downloads the full or delta package named in that manifest.
        /// </summary>
        private const string UpdateFeedUrl =
            "https://github.com/Andr0FixX/BSLab_Tool/releases/latest/download";

        /// <summary>
        /// The version this build actually is, read from the assembly. It is not a
        /// constant: a hardcoded value here is exactly what made the old dialog report
        /// UP TO DATE no matter what had been published.
        /// </summary>
        private readonly string _currentVersion = UpdateService.ReadRunningVersion();

        private UpdateManager? _manager;
        private UpdateInfo? _pendingUpdate;
        private string _latestTag = string.Empty;
        private bool _isDownloaded = false;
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
            Loaded += (_, _) => Dispatcher.BeginInvoke(new Action(() => _ = CheckLatestReleaseAsync()));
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

        /// <summary>Writes a real updater log line to Trace and logs\updater.log.</summary>
        private void Log(string message)
        {
            Trace.WriteLine(message);
            try
            {
                string logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs");
                Directory.CreateDirectory(logDir);
                File.AppendAllText(
                    Path.Combine(logDir, "updater.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
            }
            catch { }
        }

        private static string FormatSize(long bytes)
        {
            if (bytes >= 1024L * 1024 * 1024) return $"{bytes / 1024.0 / 1024.0 / 1024.0:F2} GB";
            if (bytes >= 1024L * 1024) return $"{bytes / 1024.0 / 1024.0:F1} MB";
            if (bytes >= 1024) return $"{bytes / 1024.0:F1} KB";
            return $"{bytes} B";
        }

        private void PopulateChangelog()
        {
            // No marketing copy here: the notes are replaced with the actual release body
            // returned by the latest published release. Until then nothing is claimed.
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
        /// sentence is split into sentences so it still reads as a list instead of a
        /// single unbroken line.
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

        private async Task CheckLatestReleaseAsync()
        {
            if (_isBusy) return;
            _isBusy = true;
            BtnCheckUpdates.IsEnabled = false;
            BtnDownloadUpdate.IsEnabled = false;
            TxtDownloadStatus.Text = "Checking for updates with Velopack...";
            TxtReleaseDate.Text = "Status: checking for updates with Velopack";
            try
            {
                _manager = new UpdateManager(UpdateFeedUrl);
                UpdateInfo? updates = await _manager.CheckForUpdatesAsync();

                if (updates == null)
                {
                    Log("[VELOPACK] No updates available.");
                    _pendingUpdate = null;
                    _isDownloaded = false;
                    string current = _manager.CurrentVersion?.ToString() ?? _currentVersion;
                    _latestTag = NormalizeTag(current);
                    TxtLatestVersion.Text = _latestTag;
                    SetBadge("UP TO DATE", "#00FFA3");
                    TxtReleaseDate.Text = $"Status: installed {_currentVersion}; no newer release is published.";
                    TxtDownloadStatus.Text =
                        $"Installed {_currentVersion}; the latest published release is {_latestTag}.";
                    BtnDownloadUpdate.Content = "No updates available";
                    BtnDownloadUpdate.IsEnabled = false;
                    SetChangelogFromRelease(null, _latestTag);
                    return;
                }

                _pendingUpdate = updates;
                _isDownloaded = false;
                VelopackAsset asset = updates.TargetFullRelease;
                _latestTag = NormalizeTag(asset.Version.ToString());
                Log($"[VELOPACK] Update available: {asset.Version}");
                TxtLatestVersion.Text = _latestTag;
                TxtReleaseDate.Text = $"Status: update {_latestTag} available" +
                    (asset.Size > 0 ? $" ({FormatSize(asset.Size)} full package)" : "");
                SetChangelogFromRelease(asset.NotesMarkdown, _latestTag);
                SetBadge($"UPDATE AVAILABLE ({_latestTag})", "#FFB800");
                TxtDownloadStatus.Text = $"Update available: {_currentVersion} → {_latestTag}.";
                BtnDownloadUpdate.Content = $"⚡ Update to {_latestTag}";
                BtnDownloadUpdate.IsEnabled = true;
            }
            catch (Exception ex)
            {
                _pendingUpdate = null;
                _isDownloaded = false;
                Log($"[VELOPACK] Update check failed: {ex.Message}");
                TxtReleaseDate.Text = "Status: update check failed";
                ShowUnknownState($"Velopack could not check for updates ({ex.Message}).");
            }
            finally
            {
                BtnCheckUpdates.IsEnabled = true;
                _isBusy = false;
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
            _ = CheckLatestReleaseAsync();
        }

        private async void OnDownloadUpdateClicked(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;

            if (_pendingUpdate == null || _manager == null)
            {
                // The button shows "Retry update check" after a failed check.
                await CheckLatestReleaseAsync();
                return;
            }

            _isBusy = true;
            BtnDownloadUpdate.IsEnabled = false;
            BtnCheckUpdates.IsEnabled = false;

            try
            {
                VelopackAsset asset = _pendingUpdate.TargetFullRelease;

                if (_isDownloaded)
                {
                    // Manual mode: the user downloaded the package, now asks to apply it.
                    TxtDownloadStatus.Text = "Applying update and restarting...";
                    Log("[VELOPACK] Applying update and restarting...");
                    _manager.ApplyUpdatesAndRestart(asset);
                    return;
                }

                TxtDownloadStatus.Text = $"Downloading update {_latestTag} with Velopack...";
                ProgressDownload.Value = 0;
                TxtDownloadSpeed.Text = "0%";

                await _manager.DownloadUpdatesAsync(_pendingUpdate, percent =>
                {
                    Log($"[VELOPACK] Download progress: {percent}%");
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        ProgressDownload.Value = percent;
                        TxtDownloadSpeed.Text = $"{percent}%";
                    }));
                });

                Log("[VELOPACK] Delta update downloaded.");
                ProgressDownload.Value = 100;
                TxtDownloadSpeed.Text = "DOWNLOAD COMPLETE";

                if (RadioSilentUpdate.IsChecked == true)
                {
                    // Auto mode: apply the downloaded package and restart now.
                    TxtDownloadStatus.Text = "Update downloaded. Applying and restarting...";
                    Log("[VELOPACK] Applying update and restarting...");
                    _manager.ApplyUpdatesAndRestart(asset);
                    return;
                }

                // Manual mode: report the real download result and wait for the user.
                _isDownloaded = true;
                TxtDownloadStatus.Text =
                    $"Update {_latestTag} downloaded" +
                    (asset.Size > 0 ? $" ({FormatSize(asset.Size)})" : "") +
                    ". Click 'Apply update & restart' to finish.";
                BtnDownloadUpdate.Content = "⚡ Apply update & restart";
                BtnDownloadUpdate.IsEnabled = true;
                Log("[VELOPACK] Update downloaded in manual mode. Waiting for the user to apply.");
            }
            catch (Exception ex)
            {
                Log($"[VELOPACK] Update failed: {ex.Message}");
                TxtDownloadStatus.Text = $"Error: {ex.Message}";
                TxtDownloadSpeed.Text = string.Empty;
                MessageBox.Show(
                    $"Failed to download or apply the update: {ex.Message}",
                    "Auto-Update Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                BtnDownloadUpdate.IsEnabled = true;
            }
            finally
            {
                BtnCheckUpdates.IsEnabled = true;
                _isBusy = false;
            }
        }
    }
}
