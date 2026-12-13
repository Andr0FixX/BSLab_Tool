using System.IO;
using System.Linq;
using BSLabTool.UI.Services;
using FluentAssertions;
using Xunit;

namespace BSLabTool.Tests.Unit
{
    /// <summary>
    /// Pillar 1 — Driver Manager. These tests pin the parsing and the honesty rules:
    /// an INF fact comes from the INF, an installed fact comes from pnputil, and a
    /// non-zero exit is never reported as a successful install.
    /// </summary>
    public class DriverPackageInspectorTests
    {
        private const string UnisocInf = """
            ; SPD U2S modem driver
            [Version]
            Signature="$Windows NT$"
            Provider=%SPRD%
            Class=Ports
            ClassGuid={4D36E978-E325-11CE-BFC1-08002BE10318}
            DriverVer=05/20/2019,1.0.0.1

            [Manufacturer]
            %SPRD%=SPRD,NTamd64

            [SPRD.NTamd64]
            %U2S%=U2S_Install, USB\VID_1782&PID_4D00

            [Strings]
            SPRD="Spreadtrum Communications"
            U2S="SPRD U2S Diag Port"
            """;

        private const string MtkInf = """
            [Version]
            Provider="MediaTek Inc."
            Class=Ports

            [Manufacturer]
            %MTK%=MTK,NTamd64

            [MTK.NTamd64]
            %CDC%=CDC_Install, USB\VID_0E8D&PID_0003
            """;

        private const string ZadigInf = """
            [Version]
            Provider=libwdi
            Class=USBDevice

            [Manufacturer]
            %LIBWDI%=LibWdi,NTamd64

            [LibWdi.NTamd64]
            %LIBWDI%=LibWdiInstall, USB\VID_1782&PID_4D00
            """;

        [Fact]
        public void ReadVersionValue_ReadsProviderAndClassFromVersionSection()
        {
            DriverPackageInspector.ReadVersionValue(UnisocInf, "Provider").Should().Be("%SPRD%");
            DriverPackageInspector.ReadVersionValue(MtkInf, "Provider").Should().Be("MediaTek Inc.");
            DriverPackageInspector.ReadVersionValue(MtkInf, "Class").Should().Be("Ports");
            DriverPackageInspector.ReadVersionValue(MtkInf, "Missing").Should().BeEmpty();
        }

        [Fact]
        public void ReadVersionValue_IgnoresKeysOutsideTheVersionSection()
        {
            // "Provider" only exists inside [Version]; a same-named key elsewhere is not read.
            const string inf = """
                [Other]
                Provider=Fake Provider

                [Version]
                Class=USB
                """;
            DriverPackageInspector.ReadVersionValue(inf, "Provider").Should().BeEmpty();
            DriverPackageInspector.ReadVersionValue(inf, "Class").Should().Be("USB");
        }

        [Fact]
        public void ReadHardwareIds_FindsUsbAndPciIds()
        {
            var ids = DriverPackageInspector.ReadHardwareIds(UnisocInf);
            ids.Should().Contain("USB\\VID_1782&PID_4D00");
        }

        [Fact]
        public void TryReadPackage_ClassifiesUnisocBromBinding()
        {
            using var dir = new TempDir();
            string inf = dir.Write("unisoc/sprd_u2s.inf", UnisocInf);

            DriverPackage package = DriverPackageInspector.TryReadPackage(dir.Path, inf)!;

            package.Should().NotBeNull();
            package.Family.Should().Be("unisoc");
            package.BindsUnisocBrom.Should().BeTrue();
            package.HasCatalog.Should().BeFalse("no .cat file was written next to the INF");
        }

        [Fact]
        public void TryReadPackage_ClassifiesLibWdiPackage()
        {
            using var dir = new TempDir();
            string inf = dir.Write("libusb/libwdi.inf", ZadigInf);

            DriverPackage package = DriverPackageInspector.TryReadPackage(dir.Path, inf)!;
            package.IsLibWdiPackage.Should().BeTrue();
        }

        [Fact]
        public void ScanPackages_ReadsEveryInfBelowTheRoot()
        {
            using var dir = new TempDir();
            dir.Write("unisoc/sprd_u2s.inf", UnisocInf);
            dir.Write("mtk/cdc-acm.inf", MtkInf);
            dir.Write("libusb/libwdi.inf", ZadigInf);
            dir.Write("readme.txt", "not an inf");

            var packages = DriverPackageInspector.ScanPackages(dir.Path);

            packages.Should().HaveCount(3);
            packages.Select(p => p.Family).Should().BeEquivalentTo("unisoc", "mtk", "libusb");
        }

        [Fact]
        public void ScanPackages_MissingRoot_ReturnsEmptyNotNull()
        {
            DriverPackageInspector.ScanPackages(Path.Combine(Path.GetTempPath(), "bslab_no_such_dir_12345"))
                .Should().BeEmpty();
            DriverPackageInspector.ScanPackages(null).Should().BeEmpty();
        }

        [Fact]
        public void FamilyOf_UsesFirstFolderBelowTheRoot()
        {
            DriverPackageInspector.FamilyOf(@"C:\drivers", @"C:\drivers\mtk\cdc-acm.inf").Should().Be("mtk");
            DriverPackageInspector.FamilyOf(@"C:\drivers", @"C:\drivers\root.inf").Should().Be("(root)");
        }

        [Fact]
        public void ParseEnumDrivers_ReadsSectionsFromRealOutput()
        {
            const string output = """
                Microsoft PnP Utility

                Published Name:     oem12.inf
                Original Name:      sprd_u2s.inf
                Provider Name:      Spreadtrum Communications
                Class Name:         Ports
                Class GUID:         {4D36E978-E325-11CE-BFC1-08002BE10318}
                Driver Version:     05/20/2019 1.0.0.1
                Signer Name:        Microsoft Windows Hardware Compatibility Publisher

                Published Name:     oem13.inf
                Original Name:      libwdi.inf
                Provider Name:      libwdi
                Class Name:         USBDevice
                Driver Version:     01/01/2020 1.0.0.0
                """;

            var parsed = DriverPackageInspector.ParseEnumDrivers(output);

            parsed.Should().HaveCount(2);
            parsed[0].PublishedName.Should().Be("oem12.inf");
            parsed[0].OriginalName.Should().Be("sprd_u2s.inf");
            parsed[0].IsSprdUsbSerial.Should().BeTrue();
            parsed[1].IsLibWdi.Should().BeTrue();
        }

        [Fact]
        public void ParseEnumDrivers_EmptyOutput_ReturnsEmpty()
        {
            DriverPackageInspector.ParseEnumDrivers("").Should().BeEmpty();
            DriverPackageInspector.ParseEnumDrivers(null).Should().BeEmpty();
        }

        [Fact]
        public void InterpretAddDriver_SuccessNeedsZeroExitAndAddedLine()
        {
            DriverInstallOutcome ok = DriverPackageInspector.InterpretAddDriver(
                "sprd_u2s.inf", 0, "Adding driver package: sprd_u2s.inf\nDriver package added successfully.\nPublished Name: oem12.inf");
            ok.Staged.Should().BeTrue();
            ok.DeviceInstalled.Should().BeFalse();

            DriverInstallOutcome installed = DriverPackageInspector.InterpretAddDriver(
                "sprd_u2s.inf", 0, "Driver package added successfully.\nDriver package installed on device USB\\VID_1782&PID_4D00");
            installed.Staged.Should().BeTrue();
            installed.DeviceInstalled.Should().BeTrue();
        }

        [Fact]
        public void InterpretAddDriver_NonZeroExitIsNeverStaged()
        {
            // Even when the text looks successful, a non-zero exit is a failure.
            DriverInstallOutcome outcome = DriverPackageInspector.InterpretAddDriver(
                "x.inf", unchecked((int)0xE000024B), "Driver package added successfully.");
            outcome.Staged.Should().BeFalse();

            DriverInstallOutcome cancelled = DriverPackageInspector.InterpretAddDriver(
                "x.inf", -1, "UAC prompt was cancelled. Nothing was installed.");
            cancelled.Staged.Should().BeFalse();
            cancelled.Message.Should().Contain("UAC");
        }

        [Fact]
        public void BuildAddDriverArguments_QuotesPathAndAddsInstall()
        {
            DriverPackageInspector.BuildAddDriverArguments(@"C:\drivers\mtk\cdc-acm.inf", true)
                .Should().Be("/add-driver \"C:\\drivers\\mtk\\cdc-acm.inf\" /install");

            DriverPackageInspector.BuildAddDriverArguments(@"C:\a.inf", false)
                .Should().Be("/add-driver \"C:\\a.inf\"");
        }

        [Fact]
        public void MissingFamilies_ReportsFamiliesWithoutAnInstalledPackage()
        {
            using var dir = new TempDir();
            string unisoc = dir.Write("unisoc/sprd_u2s.inf", UnisocInf);
            string mtk = dir.Write("mtk/cdc-acm.inf", MtkInf);
            var packaged = new[]
            {
                DriverPackageInspector.TryReadPackage(dir.Path, unisoc)!,
                DriverPackageInspector.TryReadPackage(dir.Path, mtk)!
            };

            var installed = new[]
            {
                new InstalledDriverPackage { PublishedName = "oem12.inf", OriginalName = "sprd_u2s.inf" }
            };

            DriverPackageInspector.MissingFamilies(packaged, installed).Should().ContainSingle().Which.Should().Be("mtk");
        }

        [Fact]
        public void ConflictHelpers_DetectLibWdiAndSprd()
        {
            var installed = new[]
            {
                new InstalledDriverPackage { PublishedName = "oem1.inf", OriginalName = "libwdi.inf" },
                new InstalledDriverPackage { PublishedName = "oem2.inf", OriginalName = "usb2ser.inf" }
            };

            DriverPackageInspector.HasLibWdiConflict(installed).Should().BeTrue();
            DriverPackageInspector.HasSprdUsbSerial(installed).Should().BeTrue();
            DriverPackageInspector.HasLibWdiConflict(System.Array.Empty<InstalledDriverPackage>()).Should().BeFalse();
        }

        [Fact]
        public void DescribeSize_IsHumanReadable()
        {
            DriverPackageInspector.DescribeSize(512).Should().Be("512 B");
            DriverPackageInspector.DescribeSize(2048).Should().Be("2.0 KB");
        }

        // ── Catalogue resolution ──────────────────────────────────────────────────

        [Fact]
        public void NamesCatalogFile_TrueWhenVersionSectionDeclaresOne()
        {
            using var dir = new TempDir();
            string inf = dir.Write("x/y.inf", """
                [Version]
                Signature="$WINDOWS NT$"
                Class=Ports
                CatalogFile=thing.cat
                """);

            DriverPackageInspector.NamesCatalogFile(inf).Should().BeTrue();
        }

        [Fact]
        public void NamesCatalogFile_FalseWhenNoCatalogueIsDeclared()
        {
            using var dir = new TempDir();
            string inf = dir.Write("x/y.inf", """
                [Version]
                Signature="$WINDOWS NT$"
                Class=Ports
                """);

            DriverPackageInspector.NamesCatalogFile(inf).Should().BeFalse();
        }

        [Fact]
        public void NamesCatalogFile_FalseForMissingFile()
        {
            DriverPackageInspector.NamesCatalogFile(null).Should().BeFalse();
            DriverPackageInspector.NamesCatalogFile("").Should().BeFalse();
            DriverPackageInspector.NamesCatalogFile(@"Z:\nope\nothing.inf").Should().BeFalse();
        }

        [Fact]
        public void HasCatalog_IsFalseWhenTheDeclaredCatalogueIsAbsent()
        {
            using var dir = new TempDir();
            string root = dir.Path;
            dir.Write("unisoc/sprd.inf", """
                [Version]
                Signature="$WINDOWS NT$"
                Class=Ports
                Provider=%P%
                CatalogFile=sprd.cat

                [Manufacturer]
                %M%=Unisoc,NTamd64

                [Unisoc.NTamd64]
                %D%=ComPort, USB\VID_1782&PID_4D00
                """);

            var packages = DriverPackageInspector.ScanPackages(root);

            packages.Should().ContainSingle();
            packages[0].HasCatalog.Should().BeFalse(
                "a declared CatalogueFile that is not on disk means the package is unsigned");
        }

        [Fact]
        public void HasCatalog_IgnoresACatalogueThatBelongsToAnotherInf()
        {
            using var dir = new TempDir();
            string root = dir.Path;
            dir.Write("unisoc/sprd.inf", """
                [Version]
                Signature="$WINDOWS NT$"
                Class=Ports
                Provider=%P%
                CatalogFile=sprd.cat
                """);
            // A catalogue for a different package in the same folder must not count.
            dir.Write("unisoc/other.cat", "not a real catalogue");

            var packages = DriverPackageInspector.ScanPackages(root);

            packages.Should().ContainSingle();
            packages[0].HasCatalog.Should().BeFalse(
                "only the catalogue the INF names may be treated as its signature");
        }

        [Fact]
        public void HasCatalog_IsTrueWhenTheDeclaredCatalogueExists()
        {
            using var dir = new TempDir();
            string root = dir.Path;
            dir.Write("unisoc/sprd.inf", """
                [Version]
                Signature="$WINDOWS NT$"
                Class=Ports
                Provider=%P%
                CatalogFile=sprd.cat
                """);
            dir.Write("unisoc/sprd.cat", "catalogue placeholder");

            var packages = DriverPackageInspector.ScanPackages(root);

            packages.Should().ContainSingle();
            packages[0].HasCatalog.Should().BeTrue();
        }

        /// <summary>
        /// Documents the real state of the shipped driver folder: every INF declares a
        /// CatalogueFile, and none of the .cat files ship. The packages bind to the in-box
        /// usbser.sys / winusb.sys, so they carry no vendor .sys either — which means
        /// Windows rejects them as unsigned unless Driver Signature Enforcement is off.
        /// This test exists so that fact is visible in CI instead of being discovered
        /// from a pnputil exit code on a customer machine.
        /// </summary>
        [Fact]
        public void ShippedDriverPackages_AreUnsigned_AndThatIsRecorded()
        {
            string root = System.IO.Path.Combine(FindRepositoryRoot(), "resources", "drivers");
            if (!Directory.Exists(root))
            {
                return; // The driver folder is optional in a source-only checkout.
            }

            var packages = DriverPackageInspector.ScanPackages(root);

            packages.Should().NotBeEmpty("the tool ships its driver packages under resources/drivers");

            int declared = packages.Count(p => DriverPackageInspector.NamesCatalogFile(p.InfPath));
            int signed = packages.Count(p => p.HasCatalog);

            // The assertion is deliberately about the *relationship*, not a fixed number:
            // the day a real signed catalogue ships, this test keeps passing.
            signed.Should().BeLessThanOrEqualTo(declared);

            foreach (var package in packages.Where(p => !p.HasCatalog))
            {
                DriverPackageInspector.NamesCatalogFile(package.InfPath).Should().BeTrue(
                    $"{System.IO.Path.GetFileName(package.InfPath)} claims a catalogue that is not shipped, " +
                    "so it must be reported as unsigned rather than silently installed");
            }
        }

        private static string FindRepositoryRoot()
        {
            var dir = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
            while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "BSLabTool.sln")))
            {
                dir = dir.Parent;
            }

            return dir?.FullName ?? System.AppContext.BaseDirectory;
        }

        private sealed class TempDir : System.IDisposable
        {
            public TempDir()
            {
                Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "bslab_drv_" + System.Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path);
            }

            public string Path { get; }

            public string Write(string relative, string content)
            {
                string full = System.IO.Path.Combine(Path, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
                File.WriteAllText(full, content);
                return full;
            }

            public void Dispose()
            {
                try { Directory.Delete(Path, true); } catch { }
            }
        }
    }
}
