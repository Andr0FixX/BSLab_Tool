using System.IO;
using System.Linq;
using BSLabTool.UI.Services;
using FluentAssertions;
using Xunit;

namespace BSLabTool.Tests.Unit
{
    /// <summary>
    /// Pins the behaviour that keeps Temp Root honest: a model-only hit is never reported
    /// as support, a kernel-only hit is never support at all, and a device that could not
    /// be read never produces a "Supported" answer.
    /// </summary>
    public class TempRootCatalogTests
    {
        private static TempRootManifest BuildManifest()
        {
            return new TempRootManifest
            {
                Schema = 1,
                Loaders =
                {
                    new TempRootLoader
                    {
                        Id = "samsung-loader",
                        Name = "Samsung Loader",
                        Method = "GhostLock",
                        Cve = "CVE-2026-43499",
                        Url = "https://example.invalid/a.apk",
                        Sha = new string('a', 64),
                        Size = 1024,
                        SupportedDevices =
                        {
                            new TempRootDeviceEntry
                            {
                                Model = "SM-S928B",
                                Device = "Galaxy S24 Ultra",
                                Build = "`S928BXXS6DZF2`, `6.1.145`",
                                Status = "Tested",
                                Kernel = "6.1.145",
                                Kernels = { "6.1.145" },
                                Models = { "SM-S928B" }
                            }
                        }
                    },
                    new TempRootLoader
                    {
                        Id = "source-only",
                        Name = "Source Only",
                        Method = "DirtyFrag",
                        SupportedDevices =
                        {
                            new TempRootDeviceEntry
                            {
                                Model = "CPH2573",
                                Device = "OnePlus 12",
                                Build = "`6.1.157-android14-11`",
                                Status = "Tested",
                                Kernel = "6.1.157",
                                Kernels = { "6.1.157" },
                                Models = { "CPH2573" }
                            }
                        }
                    }
                }
            };
        }

        [Fact]
        public void Exact_build_and_kernel_is_reported_as_exact_build()
        {
            var matches = TempRootCatalog.Match(BuildManifest(), "SM-S928B", "S928BXXS6DZF2", "6.1.145");

            matches.Should().NotBeEmpty();
            matches[0].Kind.Should().Be(TempRootMatchKind.ExactBuild);
            matches[0].IsSupported.Should().BeTrue();
        }

        [Fact]
        public void Matching_model_and_kernel_with_a_different_build_is_only_kernel_match()
        {
            var matches = TempRootCatalog.Match(BuildManifest(), "SM-S928B", "S928BXXU6EZIF", "6.1.145");

            matches.Should().ContainSingle(m => m.Loader.Id == "samsung-loader");
            matches[0].Kind.Should().Be(TempRootMatchKind.KernelMatch);
            matches[0].IsSupported.Should().BeTrue();
        }

        [Fact]
        public void Matching_model_with_a_different_kernel_is_not_supported()
        {
            var matches = TempRootCatalog.Match(BuildManifest(), "SM-S928B", "S928BXXU6EZIF", "6.1.162");

            var hit = matches.Single(m => m.Loader.Id == "samsung-loader");
            hit.Kind.Should().Be(TempRootMatchKind.ModelOnly);
            hit.IsSupported.Should().BeFalse("a model-only hit is not evidence that the kernel is exploitable");
        }

        [Fact]
        public void Kernel_only_hit_is_not_reported_as_support()
        {
            // The same kernel ships on many unrelated models; a kernel match alone proves nothing.
            var matches = TempRootCatalog.Match(BuildManifest(), "SM-A000X", "", "6.1.145");

            matches.Should().NotContain(m => m.Loader.Id == "samsung-loader");
        }

        [Fact]
        public void Unknown_model_returns_no_matches()
        {
            var matches = TempRootCatalog.Match(BuildManifest(), "Nokia 3310", "TA-1032", "3.18.0");

            matches.Should().BeEmpty();
        }

        [Fact]
        public void Missing_device_identity_returns_no_matches()
        {
            TempRootCatalog.Match(BuildManifest(), null, null, null).Should().BeEmpty();
            TempRootCatalog.Match(BuildManifest(), "", "", "").Should().BeEmpty();
        }

        [Fact]
        public void Full_uname_release_matches_the_documented_short_release()
        {
            var matches = TempRootCatalog.Match(
                BuildManifest(),
                "SM-S928B",
                "S928BXXS6DZF2",
                "6.1.145-android14-11-3254743-abS9280ZCS6DZJ3");

            matches.Should().NotBeEmpty();
            matches[0].Kind.Should().Be(TempRootMatchKind.ExactBuild);
        }

        [Theory]
        [InlineData("6.1.145-android14-11", "6.1.145")]
        [InlineData("6.1.145", "6.1.145")]
        [InlineData("", "")]
        [InlineData(null, "")]
        public void BaseRelease_trims_the_uname_suffix(string? input, string expected)
        {
            TempRootCatalog.BaseRelease(input).Should().Be(expected);
        }

        [Fact]
        public void Loader_without_a_pinned_apk_is_not_installable()
        {
            var manifest = BuildManifest();
            manifest.Loaders.Single(l => l.Id == "samsung-loader").IsInstallable.Should().BeTrue();
            manifest.Loaders.Single(l => l.Id == "source-only").IsInstallable.Should().BeFalse();
        }

        [Fact]
        public void Shipped_manifest_loads_and_has_at_least_ten_real_loaders()
        {
            // Walk up from the test binary to the repository root.
            var dir = new DirectoryInfo(System.AppContext.BaseDirectory);
            for (int i = 0; i < 8 && dir != null && !File.Exists(Path.Combine(dir.FullName, "BSLabTool.sln")); i++)
            {
                dir = dir.Parent;
            }

            dir.Should().NotBeNull("the test must run from inside the repository");

            string path = Path.Combine(dir!.FullName, "resources", "temp_root", "loaders.json");
            File.Exists(path).Should().BeTrue($"the shipped manifest must exist at {path}");

            var manifest = TempRootCatalog.TryLoad(path);
            manifest.Should().NotBeNull();
            manifest!.Loaders.Count.Should().BeGreaterThanOrEqualTo(10);

            foreach (var loader in manifest.Loaders)
            {
                loader.Name.Should().NotBeNullOrWhiteSpace();
                loader.Method.Should().NotBeNullOrWhiteSpace();
                loader.Repo.Should().StartWith("https://github.com/");

                if (loader.IsInstallable)
                {
                    loader.Sha.Should().MatchRegex("^[0-9a-f]{64}$");
                    loader.Url.Should().StartWith("https://github.com/");
                }
            }
        }

        [Fact]
        public void Shipped_manifest_pins_at_least_eight_installable_loaders()
        {
            var dir = new DirectoryInfo(System.AppContext.BaseDirectory);
            for (int i = 0; i < 8 && dir != null && !File.Exists(Path.Combine(dir.FullName, "BSLabTool.sln")); i++)
            {
                dir = dir.Parent;
            }

            var manifest = TempRootCatalog.TryLoad(Path.Combine(dir!.FullName, "resources", "temp_root", "loaders.json"));

            manifest!.Loaders.Count(l => l.IsInstallable).Should().BeGreaterThanOrEqualTo(8);
            manifest.Loaders.Sum(l => l.SupportedDevices.Count).Should().BeGreaterThanOrEqualTo(50);
        }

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
        public void Shipped_manifest_has_at_least_thirty_loaders_with_real_metadata()
        {
            string path = Path.Combine(RepoRoot(), "resources", "temp_root", "loaders.json");
            var manifest = TempRootCatalog.TryLoad(path);

            manifest.Should().NotBeNull();
            manifest!.Loaders.Count.Should().BeGreaterThanOrEqualTo(30);
            manifest.Loaders.Select(l => l.Id).Should().OnlyHaveUniqueItems();

            foreach (var loader in manifest.Loaders)
            {
                loader.Id.Should().NotBeNullOrWhiteSpace();
                loader.Name.Should().NotBeNullOrWhiteSpace();
                loader.Method.Should().NotBeNullOrWhiteSpace();
                loader.KernelRange.Should().NotBeNullOrWhiteSpace();
                loader.Repo.Should().StartWith("https://github.com/");
                loader.SourceRepo.Should().Be(loader.Repo);
                loader.DownloadUrl.Should().NotBeNullOrWhiteSpace();
                TempRootVerification.IsKnown(loader.VerificationStatus)
                    .Should().BeTrue($"loader '{loader.Id}' has verification_status '{loader.VerificationStatus}'");
            }
        }

        [Fact]
        public void Shipped_compatibility_table_is_valid_and_matches_manifest_loaders()
        {
            string root = RepoRoot();
            string path = Path.Combine(root, "resources", "temp_root", "compatibility.json");
            File.Exists(path).Should().BeTrue($"the compatibility table must exist at {path}");

            var table = TempRootCompatibilityCatalog.TryLoad(path);
            table.Should().NotBeNull();
            table!.Entries.Count.Should().BeGreaterThanOrEqualTo(50);

            var manifest = TempRootCatalog.TryLoad(Path.Combine(root, "resources", "temp_root", "loaders.json"));
            var loaderIds = manifest!.Loaders.Select(l => l.Id).ToHashSet();

            foreach (var entry in table.Entries)
            {
                entry.Model.Should().NotBeNullOrWhiteSpace();
                entry.Loader.Should().NotBeNullOrWhiteSpace();
                entry.Brand.Should().NotBeNullOrWhiteSpace();
                entry.Source.Should().StartWith("https://github.com/");
                loaderIds.Should().Contain(entry.LoaderId);
                TempRootVerification.IsKnown(entry.Verification)
                    .Should().BeTrue($"entry '{entry.Loader}' has verification '{entry.Verification}'");
            }
        }

        [Fact]
        public void Shipped_compatibility_blanks_are_explained_by_a_note_and_nothing_else_is_blank()
        {
            string path = Path.Combine(RepoRoot(), "resources", "temp_root", "compatibility.json");
            var table = TempRootCompatibilityCatalog.TryLoad(path);

            foreach (var entry in table!.Entries)
            {
                bool kernelBlank = string.IsNullOrWhiteSpace(entry.Kernel);
                bool firmwareBlank = string.IsNullOrWhiteSpace(entry.Firmware);

                if (kernelBlank)
                    entry.Note.Should().Contain("kernel not documented upstream",
                        $"blank kernel on {entry.Loader} / {entry.Model} must say why it is blank");
                if (firmwareBlank)
                    entry.Note.Should().Contain("firmware not documented upstream",
                        $"blank firmware on {entry.Loader} / {entry.Model} must say why it is blank");
                if (!kernelBlank && !firmwareBlank)
                    entry.Note.Should().BeNullOrWhiteSpace(
                        $"complete row {entry.Loader} / {entry.Model} must not carry a blank-field note");
            }

            // Only the rows where upstream publishes no value may stay blank.
            table.Entries.Where(e => string.IsNullOrWhiteSpace(e.Kernel))
                .Select(e => $"{e.LoaderId}|{e.Model}")
                .Should().BeEquivalentTo(new[]
                {
                    "dirtyfrag|PD2301 / V2301A", // vivo.md: DirtyFrag row has no kernel
                    "dirtyfrag|sapphire",          // xiaomi.md: "Kernel and loader version: unknown"
                    "lspromise|Pixel 10",          // pixel.md: only KMI android15-6.6 / android16-6.12
                    "dfreroot|Galaxy S26"          // samsung.md: only build S942QOPU1AZDE, no kernel
                });

            table.Entries.Where(e => string.IsNullOrWhiteSpace(e.Firmware))
                .Select(e => $"{e.LoaderId}|{e.Model}")
                .Should().BeEquivalentTo(new[] { "findn2ksuchain|PGU110" });
        }

        [Fact]
        public void Shipped_compatibility_keeps_upstream_documented_kernels_and_firmware()
        {
            string path = Path.Combine(RepoRoot(), "resources", "temp_root", "compatibility.json");
            var table = TempRootCompatibilityCatalog.TryLoad(path);

            TempRootCompatibilityEntry Row(string loaderId, string model) =>
                table!.Entries.Single(e => e.LoaderId == loaderId && e.Model == model);

            // Values copied from the awesome-temporary-root device tables (2026-12-20).
            Row("dfroot", "PA2170 / DPD2106").Kernel.Should().Be("4.19.152-perf+");
            Row("galaxycrash", "SM-S948B").Kernel.Should().Be("6.12.69-android16-6-pee899be-abogkiS948BXXU4BZI6-4k");
            Row("galaxycrash", "SM-S948B").Firmware.Should().Contain("S948BXXU4BZI6");
            Row("rootmys23", "SM-S9110").Kernel.Should().Be("5.15.189-android13-8-33413713-abS9110ZHS8FZI1");
            Row("rootmys23", "SM-S9110").Firmware.Should().Contain("S9110ZHS8FZI1");
            Row("galaxyxrroot", "SM-I610").Kernel.Should().Be("5.10.240-android12-9-perf-33775878-abI610UES3AZJ2");
            Row("oppojailbreak", "PKT110").Kernel.Should().Be("6.6.118-android15-8-g9bc34d5b0c79-abogki537459655-4k");
            Row("infinitylock", "V2454A / PD2454").Kernel.Should().Be("6.6.127-android15-8-gd489d4ad2a70-abogki567717946-4k");
            Row("infinitylock", "V2454A / PD2454").Firmware.Should().Contain("PD2454_A_17.2.13.3.W10");
            Row("ghostlockapp", "24117RN76L").Kernel.Should().Be("6.12.30-android16-5-g6e872b4863d6-ab13847919-4k");
            Row("ghostlockapp", "24117RN76L").Firmware.Should().Contain("BP2A.250605.031.A3");
            Row("rootmys24", "SM-S928B").Kernel.Should().Be("6.1.162");
            Row("ghostlockgalaxy", "SM-F9560").Firmware.Should().Contain("F9560ZCS4DZH5");
            Row("ghostlocka17", "SM-A175F").Firmware.Should().Contain("A175FXXS3BZA5");
            Row("ghostlocka17", "SM-A175F").Firmware.Should().Contain("A175FXXS6CZG1");
            Row("ghostlockp50pro", "JAD-AL00").Kernel.Should().Be("5.4.86-qgki");
            Row("ghostlockp50pro", "JAD-AL00").Firmware.Should().Contain("3.0.0.205");
            Row("ghostlockmatepad11", "MatePad 11").Kernel.Should().Be("4.19.157");
            Row("ghostlockmatepad11", "MatePad 11").Firmware.Should().Contain("4.2.0.213");

            // Blank fields stay blank and say so instead of inventing a value.
            Row("infinitylock", "V2454A / PD2454").Note.Should().BeNullOrWhiteSpace();
            Row("findn2ksuchain", "PGU110").Firmware.Should().BeNullOrWhiteSpace();
            Row("findn2ksuchain", "PGU110").Note.Should().Be("firmware not documented upstream");
            Row("dirtyfrag", "sapphire").Kernel.Should().BeNullOrWhiteSpace();
            Row("dirtyfrag", "sapphire").Note.Should().Be("kernel not documented upstream");
        }

        [Theory]
        [InlineData("Tested", "verified")]
        [InlineData("Maintainer Verified", "verified")]
        [InlineData("Field-tested", "verified")]
        [InlineData("User Reported", "user-reported")]
        [InlineData("Experimental", "experimental")]
        [InlineData("Upstream profile", "experimental")]
        [InlineData("Unverified candidate", "experimental")]
        [InlineData("Documented", "unverified")]
        [InlineData("", "unverified")]
        [InlineData(null, "unverified")]
        public void Verification_labels_never_upgrade_an_unproven_status(string? input, string expected)
        {
            TempRootVerification.Normalize(input).Should().Be(expected);
        }

        [Fact]
        public void Compatibility_lookup_puts_kernel_match_first_and_requires_a_model_match()
        {
            var table = new TempRootCompatibility
            {
                Entries =
                {
                    new TempRootCompatibilityEntry
                    {
                        Brand = "samsung", Model = "SM-S928B", Firmware = "S928BXXS6DZF2", Kernel = "6.1.145",
                        Loader = "Root My Galaxy v0.2.65", LoaderId = "rootmygalaxy", Method = "GhostLock",
                        Verification = "verified", Source = "https://github.com/BuSung-dev/Root-My-Galaxy"
                    },
                    new TempRootCompatibilityEntry
                    {
                        Brand = "samsung", Model = "SM-S928B", Firmware = "S928BXXU6EZIF", Kernel = "6.1.162",
                        Loader = "Root My Galaxy v0.2.65", LoaderId = "rootmygalaxy", Method = "GhostLock",
                        Verification = "user-reported", Source = "https://github.com/BuSung-dev/Root-My-Galaxy"
                    }
                }
            };

            var rows = TempRootCompatibilityCatalog.Lookup(table, "SM-S928B", "6.1.162-android14-11", 8);

            rows.Should().HaveCount(2);
            rows[0].Kernel.Should().Be("6.1.162");
            TempRootCompatibilityCatalog.Lookup(table, "Pixel 10", "6.1.145", 8).Should().BeEmpty();
            TempRootCompatibilityCatalog.Lookup(table, "", "6.1.145", 8).Should().BeEmpty();
        }
    }
}
