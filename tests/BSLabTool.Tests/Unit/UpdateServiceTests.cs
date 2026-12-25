using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using BSLabTool.UI.Services;
using FluentAssertions;
using Xunit;

namespace BSLabTool.Tests.Unit
{
    /// <summary>
    /// The auto-updater used to compare a hardcoded current version with a hardcoded
    /// latest tag, so it reported UP TO DATE unconditionally. These tests pin the
    /// real comparison that replaced it.
    /// </summary>
    public class UpdateServiceTests
    {
        [Theory]
        [InlineData("2.6.5", "2.6.4", 1)]
        [InlineData("2.6.4", "2.6.5", -1)]
        [InlineData("2.6.4", "2.6.4", 0)]
        [InlineData("v2.6.5", "2.6.4", 1)]
        [InlineData("2.7", "2.6.9", 1)]
        [InlineData("3.0", "2.99.99", 1)]
        [InlineData("2.6.4.1", "2.6.4", 1)]
        public void CompareVersions_OrdersRealVersions(string left, string right, int expected)
        {
            UpdateService.CompareVersions(left, right).Should().Be(expected);
        }

        [Fact]
        public void CompareVersions_TreatsMissingComponentsAsZero()
        {
            // "2.6" and "2.6.0" are the same release, not a downgrade.
            UpdateService.CompareVersions("2.6", "2.6.0").Should().Be(0);
            UpdateService.CompareVersions("2.6.0", "2.6").Should().Be(0);
        }

        [Fact]
        public void CompareVersions_IgnoresPreReleaseSuffix()
        {
            // A "-beta" tag still orders by its numeric core.
            UpdateService.CompareVersions("2.6.5-beta", "2.6.4").Should().Be(1);
            UpdateService.CompareVersions("2.6.4-beta", "2.6.4").Should().Be(0);
        }

        [Theory]
        [InlineData("v2.6.4", new[] { 2, 6, 4 })]
        [InlineData("2.6.4", new[] { 2, 6, 4 })]
        [InlineData("  V2.6.4  ", new[] { 2, 6, 4 })]
        [InlineData("2.6.4+build.7", new[] { 2, 6, 4 })]
        [InlineData("2.6.4-beta.1", new[] { 2, 6, 4 })]
        public void ParseVersionParts_ReadsTheNumericCore(string input, int[] expected)
        {
            UpdateService.ParseVersionParts(input).Should().Equal(expected);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData(null)]
        [InlineData("latest")]
        [InlineData("v")]
        public void ParseVersionParts_ReturnsEmptyForNonVersions(string? input)
        {
            UpdateService.ParseVersionParts(input).Should().BeEmpty();
            UpdateService.IsVersionLike(input).Should().BeFalse();
        }

        [Fact]
        public void DetermineState_ReportsUpdateAvailableWhenPublishedIsNewer()
        {
            UpdateService.DetermineState("2.6.4", "2.6.5").Should().Be(UpdateState.UpdateAvailable);
        }

        [Fact]
        public void DetermineState_ReportsUpToDateWhenEqual()
        {
            UpdateService.DetermineState("2.6.4", "v2.6.4").Should().Be(UpdateState.UpToDate);
        }

        [Fact]
        public void DetermineState_ReportsAheadWhenThisBuildIsNewer()
        {
            // A development build must not be offered a "downgrade update".
            UpdateService.DetermineState("2.7.0", "2.6.4").Should().Be(UpdateState.AheadOfPublished);
        }

        [Fact]
        public void DetermineState_IsUnknownWhenEitherVersionIsUnreadable()
        {
            // The critical honesty rule: no comparison means no "up to date" claim.
            UpdateService.DetermineState(string.Empty, "2.6.5").Should().Be(UpdateState.Unknown);
            UpdateService.DetermineState("2.6.4", string.Empty).Should().Be(UpdateState.Unknown);
            UpdateService.DetermineState("garbage", "2.6.5").Should().Be(UpdateState.Unknown);
            UpdateService.DetermineState(null, null).Should().Be(UpdateState.Unknown);
        }

        [Fact]
        public void TryParseReleaseInfo_ReadsTheDocumentedKeys()
        {
            const string json = """
            {
              "version": "2.6.4",
              "download_url": "https://example.test/BSLabTool_Setup.exe",
              "release_notes": "Latest fixes and improvements..."
            }
            """;

            UpdateService.TryParseReleaseInfo(json, out ReleaseInfo info, out string error)
                .Should().BeTrue(error);
            info.Version.Should().Be("2.6.4");
            info.DownloadUrl.Should().Be("https://example.test/BSLabTool_Setup.exe");
            info.ReleaseNotes.Should().Be("Latest fixes and improvements...");
            info.Unpublished.Should().BeFalse();
        }

        [Fact]
        public void TryParseReleaseInfo_RejectsADocumentWithoutAVersion()
        {
            UpdateService.TryParseReleaseInfo("""{"download_url":"https://x/y.exe"}""", out _, out string error)
                .Should().BeFalse();
            error.Should().Contain("version");
        }

        [Fact]
        public void TryParseReleaseInfo_RejectsBrokenJson()
        {
            UpdateService.TryParseReleaseInfo("{not json", out _, out string error).Should().BeFalse();
            error.Should().Contain("not valid JSON");
        }

        [Fact]
        public void TryParseReleaseInfo_RejectsAnEmptyDocument()
        {
            UpdateService.TryParseReleaseInfo("   ", out _, out string error).Should().BeFalse();
            error.Should().Contain("empty");
        }

        [Fact]
        public void TryParseReleaseInfo_ReadsTheUnpublishedFlag()
        {
            // A version can be announced before its installer is uploaded. The updater
            // must see that and refuse to offer a download that would 404.
            const string json = """
            {
              "version": "2.6.5",
              "download_url": "https://example.test/BSLabTool_Setup.exe",
              "unpublished": true
            }
            """;

            UpdateService.TryParseReleaseInfo(json, out ReleaseInfo info, out _).Should().BeTrue();
            info.Unpublished.Should().BeTrue();
            UpdateService.HasDownloadableInstaller(info).Should().BeFalse();
        }

        [Fact]
        public void HasDownloadableInstaller_RequiresAnAbsoluteUrl()
        {
            var good = new ReleaseInfo { Version = "2.6.4", DownloadUrl = "https://example.test/a.exe" };
            var relative = new ReleaseInfo { Version = "2.6.4", DownloadUrl = "a.exe" };
            var missing = new ReleaseInfo { Version = "2.6.4", DownloadUrl = "" };

            UpdateService.HasDownloadableInstaller(good).Should().BeTrue();
            UpdateService.HasDownloadableInstaller(relative).Should().BeFalse();
            UpdateService.HasDownloadableInstaller(missing).Should().BeFalse();
            UpdateService.HasDownloadableInstaller(null).Should().BeFalse();
        }

        [Fact]
        public void ReadRunningVersion_ReturnsSomethingComparable()
        {
            // The build stamps a real version, so the updater has a real "current" side.
            // If this ever returns empty, every check would report UNKNOWN.
            string version = UpdateService.ReadRunningVersion();
            UpdateService.IsVersionLike(version).Should().BeTrue(
                "the UI project must stamp a version so update checks can compare it");
        }

        [Fact]
        public void VersionStamps_MatchCsprojAndFeedNeverRunsAhead()
        {
            string root = FindRepoRoot();
            string csproj = File.ReadAllText(Path.Combine(root, "src", "ui", "BSLabTool.UI", "BSLabTool.UI.csproj"));
            Match match = Regex.Match(csproj, @"<Version>([^<]+)</Version>");
            match.Success.Should().BeTrue("csproj must define <Version> as the single source of truth");
            string projectVersion = match.Groups[1].Value.Trim();

            UpdateService.CompareVersions(UpdateService.ReadRunningVersion(), projectVersion)
                .Should().Be(0, "the built assembly version must match the csproj version");

            using var versionDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "version.json")));
            versionDoc.RootElement.GetProperty("version").GetString().Should().Be(projectVersion);
            string downloadUrl = versionDoc.RootElement.GetProperty("download_url").GetString() ?? string.Empty;
            downloadUrl.Should().EndWith($"/releases/download/v{projectVersion}/BSLabTool-win-Setup.exe");

            using var feedDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "releases.win.json")));
            string[] feedVersions = feedDoc.RootElement.GetProperty("Assets").EnumerateArray()
                .Select(a => a.GetProperty("Version").GetString() ?? string.Empty)
                .ToArray();
            feedVersions.Should().NotBeEmpty();
            foreach (string feedVersion in feedVersions)
            {
                UpdateService.CompareVersions(feedVersion, projectVersion).Should().BeLessOrEqualTo(0,
                    "the new release build creates the next Velopack feed; the checked-in feed must not be newer than csproj");
            }
        }

        [Fact]
        public void OtaManifest_IsDatabaseOnlyAndMatchesTheDatabaseHash()
        {
            string root = FindRepoRoot();
            string manifestPath = Path.Combine(root, "resources", "ota", "update_manifest.json");
            using var manifestDoc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            JsonElement manifest = manifestDoc.RootElement;

            foreach (string staleKey in new[] { "version", "app_version", "binary_update_url", "binary_sha256", "mandatory" })
            {
                manifest.TryGetProperty(staleKey, out _).Should().BeFalse(
                    $"legacy key '{staleKey}' must not keep a second app version or binary update URL");
            }

            byte[] dbBytes = File.ReadAllBytes(Path.Combine(root, "resources", "database", "brands_models.json"));
            string expectedSha = Convert.ToHexString(SHA256.HashData(dbBytes)).ToLowerInvariant();
            manifest.GetProperty("sha256").GetString().Should().Be(expectedSha);
            manifest.GetProperty("file_size").GetInt64().Should().Be(dbBytes.Length);
        }

        private static string FindRepoRoot()
        {
            string? dir = AppContext.BaseDirectory;
            while (!string.IsNullOrEmpty(dir))
            {
                if (File.Exists(Path.Combine(dir, "BSLabTool.sln"))) return dir;
                dir = Directory.GetParent(dir)?.FullName;
            }
            throw new DirectoryNotFoundException("Repository root (BSLabTool.sln) not found.");
        }
    }
}
