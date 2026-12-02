using BSLabTool.UI.Services;
using FluentAssertions;
using Xunit;

namespace BSLabTool.Tests.Unit
{
    public class FastbootOutputParserTests
    {
        [Fact]
        public void FindReferencedImageZip_UsesUpdateLine_NotDecoyZip()
        {
            const string bat = @"
@ECHO OFF
echo image-decoy-rq3a.zip
fastboot flash bootloader bootloader-sunfish-rq3a.img
fastboot reboot-bootloader
fastboot -w update image-sunfish-rq3a.210805.001.a1.zip
pause";

            FastbootOutputParser.FindReferencedImageZip(bat)
                .Should().Be("image-sunfish-rq3a.210805.001.a1.zip");
        }

        [Fact]
        public void FindReferencedImageZip_HandlesQuotedDp0Path()
        {
            const string bat = "\nfastboot update \"%~dp0image-oriole-tq3a.230805.001.zip\"\n";

            FastbootOutputParser.FindReferencedImageZip(bat)
                .Should().Be("image-oriole-tq3a.230805.001.zip");
        }

        [Fact]
        public void FindReferencedImageZip_IsCaseInsensitiveForZipExtension()
        {
            const string bat = "fastboot update image-bluejay-AP1A.240305.019.A1.ZIP";

            FastbootOutputParser.FindReferencedImageZip(bat)
                .Should().Be("image-bluejay-AP1A.240305.019.A1.ZIP");
        }

        [Fact]
        public void FindReferencedImageZip_ReturnsNull_WhenNoUpdateImageExists()
        {
            const string bat = @"
fastboot flash boot boot.img
archive does not contain 'boot.sig'
fastboot reboot";

            FastbootOutputParser.FindReferencedImageZip(bat).Should().BeNull();
        }

        [Theory]
        [InlineData("(bootloader) product:sunfish", "product", "sunfish")]
        [InlineData("(bootloader) product: sunfish", "product", "sunfish")]
        [InlineData("(bootloader) unlocked:no", "unlocked", "no")]
        [InlineData("unlocked: yes", "unlocked", "yes")]
        [InlineData("current-slot: a", "current-slot", "a")]
        public void GetVarValue_ParsesCapturedFastbootFormats(string output, string key, string expected)
        {
            FastbootOutputParser.GetVarValue(output, key).Should().Be(expected);
        }

        [Fact]
        public void GetVarValue_ReturnsEmpty_WhenVariableIsMissing()
        {
            FastbootOutputParser.GetVarValue("(bootloader) product:sunfish", "unlocked").Should().BeEmpty();
        }

        [Theory]
        [InlineData("yes", true)]
        [InlineData("true", true)]
        [InlineData("1", true)]
        [InlineData("no", false)]
        [InlineData("false", false)]
        [InlineData("0", false)]
        [InlineData("", false)]
        public void IsUnlockedValue_AcceptsSupportedUnlockedValues(string value, bool expected)
        {
            FastbootOutputParser.IsUnlockedValue(value).Should().Be(expected);
        }

        [Theory]
        [InlineData("ABC123\tfastboot", true)]
        [InlineData("ABC123 fastboot", true)]
        [InlineData("< waiting for any device >", false)]
        [InlineData("", false)]
        public void IsDeviceListed_DetectsOnlyRealFastbootDevices(string output, bool expected)
        {
            FastbootOutputParser.IsDeviceListed(output).Should().Be(expected);
        }

        [Theory]
        [InlineData("archive does not contain 'boot.sig'", false)]
        [InlineData("archive does not contain 'vendor_other.img'", false)]
        [InlineData("Warning: skip copying abl image avb footer (abl partition size: 0, abl image size: 1785856).", false)]
        [InlineData("Sending 'boot_a' (65536 KB) OKAY [ 1.900s]", false)]
        [InlineData("Writing 'boot_a' OKAY [ 0.118s]", false)]
        [InlineData("Writing 'abl' FAILED (remote: 'No such file or directory')", true)]
        [InlineData("fastboot: error: Command failed", true)]
        [InlineData("FAILED (remote: 'Flashing is not allowed in Lock State')", true)]
        public void IsFlashFailureLine_DoesNotTreatValidImageLinesAsFailures(string line, bool expected)
        {
            FastbootOutputParser.IsFlashFailureLine(line).Should().Be(expected);
        }
    }
}
