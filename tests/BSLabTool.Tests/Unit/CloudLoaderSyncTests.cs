using System;
using System.Collections.Generic;
using System.IO;
using BSLabTool.UI.Services;
using FluentAssertions;
using Xunit;

namespace BSLabTool.Tests.Unit
{
    public class CloudLoaderSyncTests
    {
        private const string Manifest = """
        {
          "version": 1,
          "loaders": [
            {
              "chipset": "UMS9230 / Tiger T612",
              "file": "custom_exec_no_verify_65015f08.bin",
              "url": "https://example.com/custom_exec_no_verify_65015f08.bin",
              "sha256": "32D8B796FF484C168D7FC63D9ED75D056D0833B55C7D65FBDAF2C548474F3C62"
            },
            {
              "chipset": "Tiger",
              "file": "fdl1_tiger.bin",
              "url": "https://example.com/fdl1_tiger.bin"
            }
          ]
        }
        """;

        [Fact]
        public void TryParseManifest_ReadsChipsetFileAndUrl()
        {
            bool ok = CloudLoaderSyncService.TryParseManifest(Manifest, out var entries, out string error);

            ok.Should().BeTrue();
            error.Should().BeEmpty();
            entries.Should().HaveCount(2);
            entries[0].Chipset.Should().Be("UMS9230 / Tiger T612");
            entries[0].FileName.Should().Be("custom_exec_no_verify_65015f08.bin");
            entries[0].Url.Should().Be("https://example.com/custom_exec_no_verify_65015f08.bin");
            entries[0].Sha256.Should().StartWith("32D8B796");
            entries[1].Sha256.Should().BeNull();
        }

        [Fact]
        public void TryParseManifest_AcceptsBareArray()
        {
            bool ok = CloudLoaderSyncService.TryParseManifest(
                """[{"file":"fdl2_tiger.bin","url":"https://example.com/fdl2_tiger.bin"}]""",
                out var entries,
                out string error);

            ok.Should().BeTrue();
            error.Should().BeEmpty();
            entries.Should().ContainSingle().Which.FileName.Should().Be("fdl2_tiger.bin");
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("{not json")]
        [InlineData("{\"version\":1}")]
        [InlineData("{\"loaders\":\"none\"}")]
        [InlineData("{\"loaders\":[]}")]
        public void TryParseManifest_RejectsUnusableManifest(string json)
        {
            bool ok = CloudLoaderSyncService.TryParseManifest(json, out var entries, out string error);

            ok.Should().BeFalse();
            error.Should().NotBeEmpty();
            entries.Should().BeEmpty();
        }

        [Fact]
        public void TryParseManifest_SkipsEntriesWithUnsafeFileNames()
        {
            bool ok = CloudLoaderSyncService.TryParseManifest(
                """[{"file":"../../evil.bin","url":"https://example.com/evil.bin"},{"file":"ok.bin","url":"https://example.com/ok.bin"}]""",
                out var entries,
                out string error);

            ok.Should().BeTrue();
            entries.Should().ContainSingle().Which.FileName.Should().Be("ok.bin");
            error.Should().Contain("skipped");
        }

        [Fact]
        public void ResolveLocalPath_JoinsFileNameUnderLoadersRoot()
        {
            var entry = new CloudLoaderEntry { FileName = "fdl1_tiger.bin", Url = "https://example.com/x" };

            string path = CloudLoaderSyncService.ResolveLocalPath(@"C:\app\resources\loaders\spd", entry);

            path.Should().Be(Path.Combine(@"C:\app\resources\loaders\spd", "fdl1_tiger.bin"));
        }

        [Theory]
        [InlineData("..\\evil.bin")]
        [InlineData("../evil.bin")]
        [InlineData("sub/evil.bin")]
        [InlineData(@"C:\Windows\evil.bin")]
        [InlineData("..")]
        [InlineData("")]
        public void ResolveLocalPath_RefusesPathsOutsideTheLoaderFolder(string fileName)
        {
            var entry = new CloudLoaderEntry { FileName = fileName, Url = "https://example.com/x" };

            string path = CloudLoaderSyncService.ResolveLocalPath(@"C:\app\resources\loaders\spd", entry);

            path.Should().BeEmpty();
        }

        [Fact]
        public void ResolveLocalPath_RefusesEmptyRoot()
        {
            var entry = new CloudLoaderEntry { FileName = "fdl1_tiger.bin", Url = "https://example.com/x" };

            CloudLoaderSyncService.ResolveLocalPath("", entry).Should().BeEmpty();
        }

        [Fact]
        public void LoadersRoot_EndsWithSpdFolder()
        {
            CloudLoaderSyncService.LoadersRoot.Should().EndWith(Path.Combine("resources", "loaders", "spd"));
        }

        [Fact]
        public void DefaultManifestUrl_IsHttpsJsonLocation()
        {
            CloudLoaderSyncService.DefaultManifestUrl.Should().StartWith("https://");
            CloudLoaderSyncService.DefaultManifestUrl.Should().EndWith(".json");
        }

        // ── Pillar 2: multi-device manifest ───────────────────────────────────────

        private const string MultiDeviceManifest = """
        {
          "version": 2,
          "base": "https://example.com/loaders/spd/",
          "devices": [
            {
              "chipset": "ums9230",
              "device": "ums9230_realme_note50",
              "files": [
                { "name": "fdl1-dl.bin", "sha256": "AA11" },
                { "name": "fdl2-dl.bin", "sha256": "BB22" }
              ]
            },
            {
              "chipset": "sc9863a",
              "device": "sc9863a_hisense_v40",
              "files": [
                { "name": "fdl1-dl.bin", "sha256": "CC33" }
              ]
            }
          ]
        }
        """;

        [Fact]
        public void TryParseManifest_V2_ReadsEveryDeviceWithItsOwnRelativePath()
        {
            bool ok = CloudLoaderSyncService.TryParseManifest(MultiDeviceManifest, out var entries, out string error);

            ok.Should().BeTrue(error);
            entries.Should().HaveCount(3);

            entries[0].DeviceKey.Should().Be("ums9230 / ums9230_realme_note50");
            entries[0].RelativePath.Should().Be("ums9230/ums9230_realme_note50/fdl1-dl.bin");
            entries[0].Url.Should().Be("https://example.com/loaders/spd/ums9230/ums9230_realme_note50/fdl1-dl.bin");

            entries[2].DeviceKey.Should().Be("sc9863a / sc9863a_hisense_v40");
            entries[2].RelativePath.Should().Be("sc9863a/sc9863a_hisense_v40/fdl1-dl.bin");
        }

        [Fact]
        public void ListDevices_ReturnsEachDeviceOnceInManifestOrder()
        {
            CloudLoaderSyncService.TryParseManifest(MultiDeviceManifest, out var entries, out _);

            var devices = CloudLoaderSyncService.ListDevices(entries);

            devices.Should().HaveCount(2);
            devices[0].DeviceKey.Should().Be("ums9230 / ums9230_realme_note50");
            devices[0].FileCount.Should().Be(2);
            devices[1].DeviceKey.Should().Be("sc9863a / sc9863a_hisense_v40");
            devices[1].FileCount.Should().Be(1);
        }

        [Fact]
        public void ListDevices_EmptyManifest_ReturnsEmpty()
        {
            CloudLoaderSyncService.ListDevices(null).Should().BeEmpty();
            CloudLoaderSyncService.ListDevices(new List<CloudLoaderEntry>()).Should().BeEmpty();
        }

        [Fact]
        public void ResolveLocalPath_KeepsEachDeviceInItsOwnFolder()
        {
            CloudLoaderSyncService.TryParseManifest(MultiDeviceManifest, out var entries, out _);
            string root = Path.Combine(Path.GetTempPath(), "bslab_loaders");

            string note50 = CloudLoaderSyncService.ResolveLocalPath(root, entries[0]);
            string hisense = CloudLoaderSyncService.ResolveLocalPath(root, entries[2]);

            // Same file name, two devices: they must never collide on disk.
            note50.Should().EndWith(Path.Combine("ums9230", "ums9230_realme_note50", "fdl1-dl.bin"));
            hisense.Should().EndWith(Path.Combine("sc9863a", "sc9863a_hisense_v40", "fdl1-dl.bin"));
            note50.Should().NotBe(hisense);
        }

        [Theory]
        [InlineData("../../evil.bin")]
        [InlineData("ums9230/../../evil.bin")]
        [InlineData("/etc/passwd")]
        [InlineData("..")]
        public void ResolveLocalPath_RefusesTraversalInsideRelativePath(string relative)
        {
            var entry = new CloudLoaderEntry
            {
                Chipset = "ums9230",
                Device = "x",
                RelativePath = relative,
                FileName = "fdl1-dl.bin",
                Url = "https://example.com/x"
            };

            CloudLoaderSyncService.ResolveLocalPath(@"C:\app\resources\loaders\spd", entry).Should().BeEmpty();
        }

        [Fact]
        public void VerifyLocalFile_ReportsMissingForAbsentFile()
        {
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".bin");

            CloudLoaderSyncService.VerifyLocalFile(path, "ABCD").Should().Be(LocalFileState.Missing);
        }

        [Fact]
        public void VerifyLocalFile_ReportsVerifiedWhenHashMatches()
        {
            string path = Path.GetTempFileName();
            try
            {
                File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4 });
                string hash = Convert.ToHexString(
                    System.Security.Cryptography.SHA256.HashData(new byte[] { 1, 2, 3, 4 }));

                CloudLoaderSyncService.VerifyLocalFile(path, hash).Should().Be(LocalFileState.Verified);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void VerifyLocalFile_ReportsMismatchForCorruptedFile()
        {
            string path = Path.GetTempFileName();
            try
            {
                // A truncated loader: the bytes on disk are not the bytes the manifest signed.
                File.WriteAllBytes(path, new byte[] { 9, 9 });

                CloudLoaderSyncService.VerifyLocalFile(path, "0011223344556677")
                    .Should().Be(LocalFileState.Mismatch);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void VerifyLocalFile_ReportsNoHashWhenManifestHasNone()
        {
            string path = Path.GetTempFileName();
            try
            {
                File.WriteAllBytes(path, new byte[] { 7 });

                CloudLoaderSyncService.VerifyLocalFile(path, null).Should().Be(LocalFileState.NoHash);
                CloudLoaderSyncService.VerifyLocalFile(path, "   ").Should().Be(LocalFileState.NoHash);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void VerifyLocalFile_TreatsEmptyPathAsMissing()
        {
            CloudLoaderSyncService.VerifyLocalFile("", "ABCD").Should().Be(LocalFileState.Missing);
            CloudLoaderSyncService.VerifyLocalFile(null, "ABCD").Should().Be(LocalFileState.Missing);
        }

        // ── Qualcomm cloud sync ───────────────────────────────────────────────────

        private const string QualcommManifest = """
        {
          "base": "https://example.com/resources/loaders",
          "loaders": [
            {
              "name": "prog_emmc_firehose_QM215.mbn",
              "hwid": "UNKNOWN",
              "pk_hash": "UNKNOWN",
              "msm_id": "unknown",
              "chipset": "unknown",
              "size_bytes": 417944,
              "sha256": "AA11",
              "path": "qualcomm/schok/prog_emmc_firehose_QM215.mbn"
            },
            {
              "name": "fhprg.bin",
              "hwid": "000560E1",
              "pk_hash": "00000000",
              "msm_id": "8917",
              "chipset": "msm8917",
              "size_bytes": 10,
              "sha256": "BB22",
              "path": "qualcomm/qualcomm/factory/msm8917/fhprg.bin"
            }
          ]
        }
        """;

        [Fact]
        public void TryParseManifest_QualcommEntriesUsePathBaseAndBrandFolder()
        {
            bool ok = CloudLoaderSyncService.TryParseManifest(QualcommManifest, out var entries, out string error);

            ok.Should().BeTrue(error);
            entries.Should().HaveCount(2);

            entries[0].DeviceKey.Should().Be("schok");
            entries[0].RelativePath.Should().Be("qualcomm/schok/prog_emmc_firehose_QM215.mbn");
            entries[0].FileName.Should().Be("prog_emmc_firehose_QM215.mbn");
            entries[0].Url.Should().Be("https://example.com/resources/loaders/qualcomm/schok/prog_emmc_firehose_QM215.mbn");
            entries[0].Size.Should().Be(417944);

            entries[1].DeviceKey.Should().Be("msm8917 / qualcomm");
            entries[1].RelativePath.Should().Be("qualcomm/qualcomm/factory/msm8917/fhprg.bin");
            entries[1].Url.Should().Be("https://example.com/resources/loaders/qualcomm/qualcomm/factory/msm8917/fhprg.bin");
        }

        [Fact]
        public void TryParseManifest_QualcommSkipsUnsafePaths()
        {
            bool ok = CloudLoaderSyncService.TryParseManifest(
                """{"base":"https://example.com/resources/loaders","loaders":[{"path":"../evil.bin"},{"path":"qualcomm/x/ok.bin"}]}""",
                out var entries,
                out string error);

            ok.Should().BeTrue();
            entries.Should().ContainSingle().Which.RelativePath.Should().Be("qualcomm/x/ok.bin");
            error.Should().Contain("skipped");
        }

        [Fact]
        public void QualcommManifestUrl_AndRoot_PointToQualcommTree()
        {
            CloudLoaderSyncService.QualcommManifestUrl.Should().StartWith("https://");
            CloudLoaderSyncService.QualcommManifestUrl.Should().EndWith("/resources/loaders/qualcomm/loader_manifest.json");
            CloudLoaderSyncService.QualcommLoadersRoot.Should().EndWith(Path.Combine("resources", "loaders"));
        }
    }
}
