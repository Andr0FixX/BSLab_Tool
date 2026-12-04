using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BSLabTool.UI.Core;
using FluentAssertions;
using Xunit;

namespace BSLabTool.Tests.Unit
{
    /// <summary>
    /// The Samsung MTP/AT FRP flow must only report success after the device reads the
    /// provisioning flags back. Sending the adb commands is not evidence that they applied.
    /// </summary>
    public class SamsungFrpFlowTests
    {
        private static Func<string, string, Task<string>> FakeCli(
            IDictionary<string, string> responses,
            IList<string> calls)
        {
            return (exe, args) =>
            {
                calls.Add(args);
                return Task.FromResult(responses.TryGetValue(args, out var value) ? value : string.Empty);
            };
        }

        private static Dictionary<string, string> VerifiedDevice()
        {
            return new Dictionary<string, string>
            {
                ["devices"] = "List of devices attached\nR58M12345\tdevice\n",
                ["shell settings get secure user_setup_complete"] = "1",
                ["shell settings get secure device_provisioned"] = "1",
                ["shell settings get secure secure_frp_mode"] = "0",
            };
        }

        [Fact]
        public async Task ResetFrp_VerifiedReadBack_ReportsSuccess()
        {
            var calls = new List<string>();
            var logs = new List<string>();

            bool ok = await SamsungMtpAtEngine.ResetFrpAsync(
                null, false, FakeCli(VerifiedDevice(), calls), logs.Add);

            ok.Should().BeTrue("all three provisioning flags were read back with the expected values");
            logs.Should().Contain(line => line.Contains("verified by read-back"));
            logs.Should().Contain(line => line.Contains("NOT verified until the device boots"));
            calls.Should().Contain("reboot");
        }

        [Fact]
        public async Task ResetFrp_UnverifiedReadBack_FailsWithoutClaimingRemoval()
        {
            var calls = new List<string>();
            var logs = new List<string>();
            var responses = VerifiedDevice();
            responses["shell settings get secure secure_frp_mode"] = "null";

            bool ok = await SamsungMtpAtEngine.ResetFrpAsync(
                null, false, FakeCli(responses, calls), logs.Add);

            ok.Should().BeFalse("the FRP flag could not be read back, so nothing may be claimed");
            logs.Should().Contain(line => line.Contains("INCOMPLETE"));
            logs.Should().Contain(line => line.Contains("could not be verified: secure secure_frp_mode"));
            logs.Should().NotContain(line => line.Contains("SUCCESSFUL"));
            calls.Should().NotContain("reboot");
        }

        [Fact]
        public async Task ResetFrp_RejectedCommand_FailsWithoutReboot()
        {
            var calls = new List<string>();
            var logs = new List<string>();
            var responses = VerifiedDevice();

            bool ok = await SamsungMtpAtEngine.ResetFrpAsync(
                null,
                false,
                (exe, args) =>
                {
                    calls.Add(args);
                    if (args.Contains("content insert"))
                        return Task.FromResult("Error while accessing provider:settings/secure");
                    return Task.FromResult(responses.TryGetValue(args, out var value) ? value : string.Empty);
                },
                logs.Add);

            ok.Should().BeFalse("a rejected write means the flags were not applied");
            logs.Should().Contain(line => line.Contains("write user_setup_complete failed"));
            logs.Should().NotContain(line => line.Contains("SUCCESSFUL"));
            calls.Should().NotContain("reboot");
        }
    }
}
