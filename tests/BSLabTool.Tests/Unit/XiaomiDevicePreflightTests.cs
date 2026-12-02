using BSLabTool.UI.Services;
using FluentAssertions;
using Xunit;

namespace BSLabTool.Tests.Unit
{
    public class XiaomiDevicePreflightTests
    {
        [Fact]
        public void Evaluate_AcceptsUnlockedDeviceWithZeroAntiRollback()
        {
            var result = XiaomiDevicePreflight.Evaluate(
                "(bootloader) product:sunfish",
                "(bootloader) unlocked:yes",
                "(bootloader) anti:0",
                "(bootloader) current-slot:a");

            result.IsSafeToFlash.Should().BeTrue();
            result.Product.Should().Be("sunfish");
            result.CurrentSlot.Should().Be("a");
            result.BlockingFindings.Should().BeEmpty();
        }

        [Theory]
        [InlineData("no")]
        [InlineData("false")]
        [InlineData("0")]
        public void Evaluate_BlocksLockedBootloader(string unlocked)
        {
            var result = XiaomiDevicePreflight.Evaluate(
                "product:sunfish",
                $"unlocked:{unlocked}",
                "anti:0",
                "");

            result.IsSafeToFlash.Should().BeFalse();
            result.BlockingFindings.Should().Contain(f => f.Contains("locked", System.StringComparison.OrdinalIgnoreCase));
        }

        [Theory]
        [InlineData("")]
        [InlineData("(bootloader) product:unknown")]
        public void Evaluate_BlocksMissingProductCodename(string productOutput)
        {
            var result = XiaomiDevicePreflight.Evaluate(productOutput, "unlocked:yes", "anti:0", "");

            result.IsSafeToFlash.Should().BeFalse();
            result.BlockingFindings.Should().Contain(f => f.Contains("product", System.StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void Evaluate_WarnsOnNonZeroAntiRollback_ButDoesNotBlock()
        {
            var result = XiaomiDevicePreflight.Evaluate(
                "product:sunfish",
                "unlocked:yes",
                "anti:1",
                "");

            result.IsSafeToFlash.Should().BeTrue();
            result.Warnings.Should().Contain(w => w.Contains("Anti-rollback", System.StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void Evaluate_WarnsWhenUnlockStateIsUnknown()
        {
            var result = XiaomiDevicePreflight.Evaluate(
                "product:sunfish",
                "",
                "anti:0",
                "");

            result.IsSafeToFlash.Should().BeTrue();
            result.Warnings.Should().Contain(w => w.Contains("unlock state", System.StringComparison.OrdinalIgnoreCase));
        }
    }
}
