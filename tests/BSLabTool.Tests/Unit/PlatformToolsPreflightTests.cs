using System;
using System.IO;
using BSLabTool.UI.Services;
using FluentAssertions;
using Xunit;

namespace BSLabTool.Tests.Unit
{
    public class PlatformToolsPreflightTests
    {
        [Fact]
        public void FindMissingFiles_ReturnsEmpty_WhenAllRequiredFilesExist()
        {
            string directory = CreateTempDirectory();
            try
            {
                foreach (string fileName in PlatformToolsPreflight.RequiredFiles)
                {
                    File.WriteAllText(Path.Combine(directory, fileName), "");
                }

                PlatformToolsPreflight.FindMissingFiles(directory).Should().BeEmpty();
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        [Fact]
        public void FindMissingFiles_ReportsMke2fsAndMakeF2fs()
        {
            string directory = CreateTempDirectory();
            try
            {
                foreach (string fileName in PlatformToolsPreflight.RequiredFiles)
                {
                    if (fileName is "mke2fs.exe" or "make_f2fs.exe") continue;
                    File.WriteAllText(Path.Combine(directory, fileName), "");
                }

                var missing = PlatformToolsPreflight.FindMissingFiles(directory);

                missing.Should().Contain("mke2fs.exe");
                missing.Should().Contain("make_f2fs.exe");
                missing.Should().HaveCount(2);
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        [Fact]
        public void FindMissingFiles_ReturnsAllRequiredFiles_WhenDirectoryIsMissing()
        {
            string missingDirectory = Path.Combine(Path.GetTempPath(), "bslab_missing_" + Guid.NewGuid().ToString("N"));

            var missing = PlatformToolsPreflight.FindMissingFiles(missingDirectory);

            missing.Should().BeEquivalentTo(PlatformToolsPreflight.RequiredFiles);
        }

        [Fact]
        public void ResolveFastbootDirectory_ReturnsDirectory_ForRootedFastbootPath()
        {
            string directory = CreateTempDirectory();
            try
            {
                string fastboot = Path.Combine(directory, "fastboot.exe");
                File.WriteAllText(fastboot, "");

                PlatformToolsPreflight.ResolveFastbootDirectory(fastboot).Should().Be(directory);
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        private static string CreateTempDirectory()
        {
            string directory = Path.Combine(Path.GetTempPath(), "bslab_platform_tools_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            return directory;
        }
    }
}
