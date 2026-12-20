using System.Collections.Generic;
using System.IO;
using System.Linq;
using BSLabTool.UI.Services;
using FluentAssertions;
using Xunit;

namespace BSLabTool.Tests.Unit
{
    /// <summary>
    /// Pins the exact honest wording for a device with no temporary root loader
    /// (Huawei Mate 10 Lite, RNE-L21, Kirin 65x, kernel 4.9) and for Check Compatibility.
    /// </summary>
    public class TempRootAdviceTests
    {
        private static TempRootDeviceInfo Mate10Lite() => new()
        {
            Serial = "FFY5T17C19021007",
            Manufacturer = "HUAWEI",
            Model = "RNE-L21",
            DeviceCodename = "HW-RNE",
            BuildDisplayId = "RNE-L21 8.0.0.xxx",
            AndroidRelease = "8.0.0",
            KernelRelease = "4.9.77-android8-g0a1b2c3",
            AdbConnected = true
        };

        private static string RepoRoot()
        {
            var dir = new DirectoryInfo(System.AppContext.BaseDirectory);
            for (int i = 0; i < 8 && dir != null && !File.Exists(Path.Combine(dir.FullName, "BSLabTool.sln")); i++)
            {
                dir = dir.Parent;
            }

            dir.Should().NotBeNull("the test must run from inside the repository");
            return dir!.FullName;
        }

        [Fact]
        public void Huawei_mate_10_lite_gets_a_readable_display_name()
        {
            TempRootAdvice.DisplayName(Mate10Lite()).Should().Be("Huawei Mate 10 Lite");
        }

        [Theory]
        [InlineData("4.9.77-android8-g0a1b2c3", "4.9")]
        [InlineData("6.1.157-android14-11", "6.1")]
        [InlineData("4.19.0", "4.19")]
        [InlineData("", "unknown")]
        [InlineData(null, "unknown")]
        public void Kernel_short_uses_major_and_minor(string? release, string expected)
        {
            TempRootAdvice.KernelShort(release).Should().Be(expected);
        }

        [Fact]
        public void No_loader_line_for_huawei_mate_10_lite_is_exact()
        {
            TempRootAdvice.BuildNoLoaderLine(Mate10Lite()).Should().Be(
                "[TEMP ROOT] No temporary root loader for Huawei Mate 10 Lite (kernel 4.9). Permanent root: PotatoNV + Magisk.");
        }

        [Fact]
        public void Compatibility_line_for_huawei_mate_10_lite_with_no_rows_is_exact()
        {
            TempRootAdvice.BuildCompatibilityLine(Mate10Lite(), new List<TempRootCompatibilityEntry>())
                .Should().Be("[TEMP ROOT] Compatibility: Huawei Mate 10 Lite → No loader found.");
        }

        [Fact]
        public void Compatibility_line_reports_table_row_with_its_verification_label()
        {
            var row = new TempRootCompatibilityEntry
            {
                Brand = "samsung",
                Model = "SM-S928B",
                Kernel = "6.1.145",
                Loader = "Root My Galaxy v0.2.65",
                Verification = "verified"
            };

            TempRootAdvice.BuildCompatibilityLine(Mate10Lite(), new List<TempRootCompatibilityEntry> { row })
                .Should().Be("[TEMP ROOT] Compatibility: Huawei Mate 10 Lite → Root My Galaxy v0.2.65 [verified] (SM-S928B, 6.1.145)");
        }

        [Fact]
        public void Non_huawei_device_does_not_get_the_huawei_permanent_root_hint()
        {
            var pixel = new TempRootDeviceInfo
            {
                Manufacturer = "Google",
                Model = "Pixel 10",
                KernelRelease = "6.1.145-android16"
            };

            string line = TempRootAdvice.BuildNoLoaderLine(pixel);

            line.Should().StartWith("[TEMP ROOT] No temporary root loader for Google Pixel 10 (kernel 6.1).");
            line.Should().NotContain("PotatoNV");
        }

        [Fact]
        public void Shipped_catalog_has_no_temporary_root_loader_for_huawei_mate_10_lite()
        {
            string root = RepoRoot();
            var manifest = TempRootCatalog.TryLoad(Path.Combine(root, "resources", "temp_root", "loaders.json"));
            var table = TempRootCompatibilityCatalog.TryLoad(Path.Combine(root, "resources", "temp_root", "compatibility.json"));

            manifest.Should().NotBeNull();
            table.Should().NotBeNull();

            var device = Mate10Lite();
            var matches = TempRootCatalog.Match(manifest!, device.Model, device.BuildDisplayId, device.KernelRelease);
            matches.Where(m => m.IsSupported).Should().BeEmpty("no upstream project documents a temporary root loader for the Mate 10 Lite");

            TempRootCompatibilityCatalog.Lookup(table, device.Model, device.KernelRelease).Should().BeEmpty();

            // The shipped catalog must still carry 48 loaders and the label set.
            manifest!.Loaders.Count.Should().BeGreaterThanOrEqualTo(48);
            manifest.Loaders.Select(l => l.VerificationStatus).Distinct()
                .Should().OnlyContain(v => v == TempRootVerification.Verified
                                           || v == TempRootVerification.UserReported
                                           || v == TempRootVerification.Experimental
                                           || v == TempRootVerification.Unverified);

            TempRootAdvice.BuildCompatibilityLine(device, TempRootCompatibilityCatalog.Lookup(table, device.Model, device.KernelRelease), matches)
                .Should().Be("[TEMP ROOT] Compatibility: Huawei Mate 10 Lite → No loader found.");
        }
    }
}
