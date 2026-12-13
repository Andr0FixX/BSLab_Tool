using BSLabTool.UI.Services;
using FluentAssertions;
using Xunit;

namespace BSLabTool.Tests.Unit
{
    public class AiAssistantSettingsTests
    {
        [Theory]
        [InlineData("free", "free")]
        [InlineData("FREE", "free")]
        [InlineData("paid", "paid")]
        [InlineData("Paid", "paid")]
        [InlineData("internal", "internal")]
        [InlineData("", "internal")]
        [InlineData("garbage", "internal")]
        [InlineData(null, "internal")]
        public void NormalizeProvider_Normalizes(string? input, string expected)
        {
            AiAssistantSettingsStore.NormalizeProvider(input).Should().Be(expected);
        }

        [Fact]
        public void ResolveActive_Internal_ReturnsEmpty()
        {
            var s = new AiAssistantSettings { PreferredProvider = "internal" };

            var (baseUrl, model, key) = AiAssistantSettingsStore.ResolveActive(s, "paid-key", "free-key");

            baseUrl.Should().Be("");
            model.Should().Be("");
            key.Should().Be("");
        }

        [Fact]
        public void ResolveActive_Free_UsesFreeFieldsAndEnvKey()
        {
            var s = new AiAssistantSettings
            {
                PreferredProvider = "free",
                FreeBaseUrl = "https://example.com/free",
                FreeModel = "gemini-test",
                FreeEncryptedApiKey = ""
            };

            var (baseUrl, model, key) = AiAssistantSettingsStore.ResolveActive(s, "paid-key", "free-env-key");

            baseUrl.Should().Be("https://example.com/free");
            model.Should().Be("gemini-test");
            key.Should().Be("free-env-key");
        }

        [Fact]
        public void ResolveActive_Free_FallsBackToDefaultsWhenEmpty()
        {
            var s = new AiAssistantSettings { PreferredProvider = "free" };

            var (baseUrl, model, _) = AiAssistantSettingsStore.ResolveActive(s, "", "");

            baseUrl.Should().Be(AiAssistantSettings.DefaultFreeBaseUrl);
            model.Should().Be(AiAssistantSettings.DefaultFreeModel);
        }

        [Fact]
        public void ResolveActive_Paid_UsesPaidFieldsAndEnvKey()
        {
            var s = new AiAssistantSettings
            {
                PreferredProvider = "paid",
                BaseUrl = "https://example.com/paid",
                Model = "paid-model",
                EncryptedApiKey = ""
            };

            var (baseUrl, model, key) = AiAssistantSettingsStore.ResolveActive(s, "paid-env-key", "free-key");

            baseUrl.Should().Be("https://example.com/paid");
            model.Should().Be("paid-model");
            key.Should().Be("paid-env-key");
        }

        [Fact]
        public void ResolveActive_Paid_FallsBackToDefaultsWhenEmpty()
        {
            var s = new AiAssistantSettings { PreferredProvider = "paid" };

            var (baseUrl, model, _) = AiAssistantSettingsStore.ResolveActive(s, "", "");

            baseUrl.Should().Be(AiAssistantSettings.DefaultPaidBaseUrl);
            model.Should().Be(AiAssistantSettings.DefaultPaidModel);
        }
    }
}