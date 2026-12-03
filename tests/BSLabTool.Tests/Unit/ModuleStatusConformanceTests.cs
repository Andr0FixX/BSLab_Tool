using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BSLabTool.UI.Services;
using FluentAssertions;
using Xunit;

namespace BSLabTool.Tests.Unit
{
    /// <summary>
    /// Guards the honesty contract at the source level:
    ///  1. the docs catalog covers every gated module,
    ///  2. the README table is exactly what FeatureGate renders (no doc drift),
    ///  3. every module window consults FeatureGate (ratchet over a known baseline),
    ///  4. fabricated-payload markers do not spread (ratchet over a known baseline).
    /// Baselines may only be edited when the debt is actually paid or a new module is
    /// deliberately registered, and the failure message says what to change.
    /// </summary>
    public class ModuleStatusConformanceTests
    {
        private const string UiProjectRelativePath = "src/ui/BSLabTool.UI";
        private const string ViewsRelativePath = "src/ui/BSLabTool.UI/Views";

        /// <summary>Views that still do not consult FeatureGate. This list must only shrink.</summary>
        private static readonly HashSet<string> UngatedViews = new(StringComparer.OrdinalIgnoreCase)
        {
            "AdminKeyGenWindow.xaml.cs",
            "AutoUpdaterDialogWindow.xaml.cs",
            "CloudResellerPortalWindow.xaml.cs",
            "LiveUsbSnifferWindow.xaml.cs",
            "NetworkBasebandSuiteWindow.xaml.cs",
            "PartitionManagerSuiteWindow.xaml.cs",
            "UniversalFrpWizardWindow.xaml.cs",
            "UsbDriverDoctorWindow.xaml.cs",
            "VirtualDeviceSimulatorWindow.xaml.cs",
            "VisualTestPointWindow.xaml.cs",
            "WorkshopPosBillingWindow.xaml.cs",
        };

        /// <summary>
        /// Known uses of <c>new Random()</c> in the UI. Each one is synthetic data in a path
        /// that reports a result to the technician, so the count must only go down.
        /// MainWindow.xaml.cs is clean: the fake prodnv dump, random IMEI and fake storage
        /// serial were removed, so that entry must not come back.
        /// </summary>
        private static readonly Dictionary<string, int> RandomMarkerBaseline = new(StringComparer.OrdinalIgnoreCase)
        {
            ["MainWindow.UatExtensions.cs"] = 1,
            ["OfficialFirmwareDownloaderWindow.xaml.cs"] = 1,
        };

        [Fact]
        public void Catalog_Covers_Every_Gated_Module()
        {
            var gated = FeatureGate.Snapshot().Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
            var described = ModuleStatusCatalog.All.Select(d => d.Id)
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();

            described.Should().BeEquivalentTo(
                gated,
                because: "every FeatureGate module needs a catalog entry so generated docs stay complete");

            ModuleStatusCatalog.All.Select(d => d.DisplayName).Should().OnlyHaveUniqueItems();
            ModuleStatusCatalog.All.Select(d => d.Note).Should().OnlyContain(note => note.Length > 20);
        }

        [Fact]
        public void Catalog_Uses_Stable_FeatureGate_Ids()
        {
            foreach (ModuleDescriptor descriptor in ModuleStatusCatalog.All)
            {
                FeatureGate.ModeOf(descriptor.Id).Should().NotBe(
                    ModuleMode.Unsupported,
                    $"{descriptor.Id} is documented but is not registered in FeatureGate");
            }
        }

        [Fact]
        public void Readme_Module_Status_Matches_FeatureGate()
        {
            string readmePath = Path.Combine(RepoRoot(), "README.md");
            File.Exists(readmePath).Should().BeTrue($"README.md should exist at {readmePath}");

            string readme = Normalize(File.ReadAllText(readmePath));
            string expected = Normalize(ModuleStatusReport.BuildMarkdown());

            readme.Should().Contain(
                expected,
                "the README module table is generated from FeatureGate; run " +
                "'dotnet run --project tools/ModuleStatusGen' and commit the result");
        }

        [Fact]
        public void Every_Module_View_Consults_FeatureGate_Or_Is_Baselined()
        {
            string viewsDir = Path.Combine(RepoRoot(), ViewsRelativePath);
            Directory.Exists(viewsDir).Should().BeTrue($"views directory should exist at {viewsDir}");

            var ungated = Directory.EnumerateFiles(viewsDir, "*.xaml.cs")
                .Where(path => !File.ReadAllText(path).Contains("FeatureGate", StringComparison.Ordinal))
                .Select(Path.GetFileName)
                .Where(name => name != null)
                .Select(name => name!)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var added = ungated.Except(UngatedViews, StringComparer.OrdinalIgnoreCase).ToList();
            var fixedOrRemoved = UngatedViews.Except(ungated, StringComparer.OrdinalIgnoreCase).ToList();

            added.Should().BeEmpty(
                "a new module window must consult FeatureGate (badge + write gate); " +
                "if the module is documented as Real, add the gate instead of the baseline");

            fixedOrRemoved.Should().BeEmpty(
                "these views now consult FeatureGate (or were deleted); remove them from UngatedViews");
        }

        [Fact]
        public void No_Stale_Editor_Artifacts_In_Source()
        {
            string srcDir = Path.Combine(RepoRoot(), "src");
            Directory.Exists(srcDir).Should().BeTrue($"source directory should exist at {srcDir}");

            string[] suffixes = { ".bak", ".cleaned", ".orig", ".rej" };

            var offenders = Directory.EnumerateFiles(srcDir, "*", SearchOption.AllDirectories)
                .Where(path => !IsBuildOutput(path))
                .Where(path => suffixes.Any(suffix =>
                    path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ||
                    path.IndexOf(suffix + "_", StringComparison.OrdinalIgnoreCase) >= 0))
                .Select(path => Path.GetRelativePath(RepoRoot(), path))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();

            offenders.Should().BeEmpty(
                "stale editor/backup copies of sources rot into fake implementations while looking authoritative; " +
                "delete them (git has the history) instead of keeping .bak_* / .cleaned files");
        }

        [Fact]
        public void Fabricated_Payload_Markers_Do_Not_Spread()
        {
            string uiDir = Path.Combine(RepoRoot(), UiProjectRelativePath);
            Directory.Exists(uiDir).Should().BeTrue($"UI project should exist at {uiDir}");

            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in Directory.EnumerateFiles(uiDir, "*.cs", SearchOption.AllDirectories))
            {
                if (IsBuildOutput(file)) continue;

                int count = CountOccurrences(File.ReadAllText(file), "new Random(");
                if (count > 0) counts[Path.GetFileName(file)] = count;
            }

            foreach (var (file, expected) in RandomMarkerBaseline)
            {
                counts.TryGetValue(file, out int actual);
                actual.Should().Be(
                    expected,
                    $"{file} uses synthetic data; new uses must be removed, and paid debt must be " +
                    "removed from RandomMarkerBaseline in the same commit");
            }

            var unexpected = counts.Keys.Except(RandomMarkerBaseline.Keys, StringComparer.OrdinalIgnoreCase).ToList();
            unexpected.Should().BeEmpty(
                "no UI file may introduce synthetic data into a reported result; " +
                "remove the marker or document the debt in RandomMarkerBaseline");
        }

        private static int CountOccurrences(string text, string token)
        {
            int count = 0;
            int index = 0;
            while ((index = text.IndexOf(token, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += token.Length;
            }

            return count;
        }

        private static bool IsBuildOutput(string path)
        {
            string normalized = path.Replace('\\', '/');
            return normalized.Contains("/bin/", StringComparison.OrdinalIgnoreCase) ||
                   normalized.Contains("/obj/", StringComparison.OrdinalIgnoreCase);
        }

        private static string Normalize(string value) =>
            value.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd();

        private static string RepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "BSLabTool.sln"))) return dir.FullName;
                dir = dir.Parent;
            }

            throw new InvalidOperationException(
                $"Could not locate BSLabTool.sln above '{AppContext.BaseDirectory}'.");
        }
    }
}
