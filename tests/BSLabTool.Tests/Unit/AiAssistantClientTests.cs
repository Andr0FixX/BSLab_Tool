using BSLabTool.UI.Services;
using FluentAssertions;
using Xunit;

namespace BSLabTool.Tests.Unit
{
    public class AiAssistantClientTests
    {
        private const string ValidJsonContent = @"{
  ""title"": ""Bootloop Diagnosis"",
  ""diagnosis"": ""Device stuck in bootloop after OTA."",
  ""root_cause"": ""Corrupted boot partition."",
  ""risk"": ""HIGH - write to boot partition"",
  ""confidence"": ""medium"",
  ""steps"": [""Read boot_a partition"", ""Compare hashes""],
  ""commands"": [""adb shell getprop ro.build.version.release""],
  ""safety"": [""Backup boot partition first""],
  ""action"": ""adb_read_info""
}";

        [Fact]
        public void ParseStructuredContent_ValidJson_ParsesAllFields()
        {
            var reply = AiAssistantClient.ParseStructuredContent(ValidJsonContent);

            reply.Title.Should().Be("Bootloop Diagnosis");
            reply.Diagnosis.Should().Be("Device stuck in bootloop after OTA.");
            reply.RootCause.Should().Be("Corrupted boot partition.");
            reply.Risk.Should().Be("HIGH - write to boot partition");
            reply.Confidence.Should().Be("medium");
            reply.Steps.Should().Equal("Read boot_a partition", "Compare hashes");
            reply.Commands.Should().Equal("adb shell getprop ro.build.version.release");
            reply.SafetyGuards.Should().Equal("Backup boot partition first");
            reply.SuggestedAction.Should().Be("adb_read_info");
        }

        [Fact]
        public void ParseStructuredContent_ProseAnswer_FallsBackToFreeForm()
        {
            const string prose = "The device is fine, just reboot it.";

            var reply = AiAssistantClient.ParseStructuredContent(prose);

            reply.Title.Should().Be("🤖 AI DIAGNOSIS (FREE-FORM ANSWER)");
            reply.Diagnosis.Should().Be(prose);
            reply.Steps.Should().BeEmpty();
        }

        [Fact]
        public void ParseStructuredContent_MalformedJson_FallsBackToFreeForm()
        {
            const string malformed = "{ this is not valid json at all";

            var reply = AiAssistantClient.ParseStructuredContent(malformed);

            reply.Title.Should().Be("🤖 AI DIAGNOSIS (FREE-FORM ANSWER)");
            reply.Diagnosis.Should().Be(malformed);
        }

        [Theory]
        [InlineData("adb_read_info", "AdbReadInfo")]
        [InlineData("adb_fastboot_master", "AdbFastbootMaster")]
        [InlineData("soc_architecture", "SocArchitecture")]
        [InlineData("partition_doctor", "PartitionDoctor")]
        [InlineData("manual_review", "ManualReview")]
        [InlineData("flash", "ManualReview")]
        [InlineData("erase", "ManualReview")]
        [InlineData("frp", "ManualReview")]
        [InlineData("unlock_bootloader", "ManualReview")]
        [InlineData("", "ManualReview")]
        [InlineData("DELETE_PARTITION", "ManualReview")]
        public void MapSuggestedAction_MapsReadOnlyAndDestructive(string action, string expected)
        {
            AiAssistantClient.MapSuggestedAction(action).Should().Be(expected);
        }
    }
}