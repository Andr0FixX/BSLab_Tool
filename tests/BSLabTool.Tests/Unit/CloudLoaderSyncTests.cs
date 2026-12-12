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
    }
}
