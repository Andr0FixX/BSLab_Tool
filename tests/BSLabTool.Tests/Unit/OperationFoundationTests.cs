using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BSLabTool.UI.Services;
using FluentAssertions;
using Xunit;

namespace BSLabTool.Tests.Unit
{
    public class OperationResultTests
    {
        [Fact]
        public void Succeeded_Without_Evidence_Is_Rejected()
        {
            var empty = OperationResult.EvidenceOf();

            Action act = () => OperationResult.Succeeded("QCN Backup", "QCN_OK", "done", empty);

            act.Should().Throw<ArgumentException>()
                .WithMessage("*evidence*");
        }

        [Fact]
        public void Succeeded_With_Evidence_Keeps_Status_And_Data()
        {
            var result = OperationResult.Succeeded(
                "QCN Backup",
                "QCN_OK",
                "Backup verified",
                ("sha256", "abc123"),
                ("sizeBytes", "4096"));

            result.Status.Should().Be(OperationStatus.Succeeded);
            result.IsSuccess.Should().BeTrue();
            result.Evidence.Should().ContainKey("sha256").WhoseValue.Should().Be("abc123");
            result.Evidence.Should().ContainKey("sizeBytes");
        }

        [Fact]
        public void Failure_And_Unverified_Are_Not_Success()
        {
            OperationResult.Failed("Flash", "FB_FAILED", "no okay").IsSuccess.Should().BeFalse();
            OperationResult.Unverified("Flash", "FB_UNKNOWN", "command sent").IsSuccess.Should().BeFalse();
            OperationResult.Unsupported("Relock", "not in this build").Status.Should().Be(OperationStatus.Unsupported);
            OperationResult.Cancelled("Dump", "aborted").Status.Should().Be(OperationStatus.Cancelled);
        }

        [Fact]
        public void Log_Line_Starts_With_Stable_Status_Token()
        {
            var ok = OperationResult.Succeeded("Dump", "DUMP_OK", "done", ("sha256", "f00"));
            var failed = OperationResult.Failed("Dump", "NO_PORT", "port missing");

            ok.ToLogLine().Should().StartWith("[OK] Dump");
            ok.ToLogLine().Should().Contain("sha256:f00");
            failed.ToLogLine().Should().StartWith("[FAILED] Dump (NO_PORT)");
            failed.ToLogLine().Should().Contain("evidence=none");
        }

        [Fact]
        public void WithDuration_Preserves_Outcome()
        {
            var result = OperationResult.Failed("Op", "X", "y").WithDuration(TimeSpan.FromMilliseconds(1234));

            result.Duration.TotalMilliseconds.Should().BeApproximately(1234, 0.1);
            result.Status.Should().Be(OperationStatus.Failed);
        }
    }

    public class HardwareOpRunnerTests : IDisposable
    {
        private readonly string _auditDir;
        private readonly HardwareOpRunner _runner;

        public HardwareOpRunnerTests()
        {
            _auditDir = Path.Combine(Path.GetTempPath(), "bslab_ops_" + Guid.NewGuid().ToString("N"));
            _runner = new HardwareOpRunner(new FileOperationAuditLog(_auditDir));
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_auditDir)) Directory.Delete(_auditDir, true);
            }
            catch
            {
                // best effort cleanup
            }
        }

        [Fact]
        public async Task Success_Result_Passes_Through_With_Duration()
        {
            var result = await _runner.RunAsync(
                "UnitTest.Success",
                _ => Task.FromResult(OperationResult.Succeeded("UnitTest.Success", "OK", "verified", ("sha256", "aa"))),
                TimeSpan.FromSeconds(5));

            result.IsSuccess.Should().BeTrue();
            result.Duration.Should().BeGreaterThan(TimeSpan.Zero);
        }

        [Fact]
        public async Task Throwing_Work_Becomes_Failed_Never_Success()
        {
            var result = await _runner.RunAsync(
                "UnitTest.Throw",
                _ => throw new InvalidOperationException("cable unplugged"),
                TimeSpan.FromSeconds(5));

            result.Status.Should().Be(OperationStatus.Failed);
            result.Code.Should().Be("EXCEPTION");
            result.Message.Should().Contain("cable unplugged");
        }

        [Fact]
        public async Task Null_Result_Is_Failed()
        {
            var result = await _runner.RunAsync(
                "UnitTest.Null",
                _ => Task.FromResult<OperationResult>(null!),
                TimeSpan.FromSeconds(5));

            result.Status.Should().Be(OperationStatus.Failed);
            result.Code.Should().Be("NULL_RESULT");
        }

        [Fact]
        public async Task Timeout_Produces_Timeout_Failure()
        {
            var result = await _runner.RunAsync(
                "UnitTest.Timeout",
                async ct =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), ct);
                    return OperationResult.Succeeded("UnitTest.Timeout", "OK", "should not happen", ("x", "y"));
                },
                TimeSpan.FromMilliseconds(80));

            result.Status.Should().Be(OperationStatus.Failed);
            result.Code.Should().Be("TIMEOUT");
        }

        [Fact]
        public async Task External_Cancellation_Produces_Cancelled()
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

            var result = await _runner.RunAsync(
                "UnitTest.Cancel",
                async ct => { await Task.Delay(TimeSpan.FromSeconds(30), ct); return null!; },
                TimeSpan.FromSeconds(30),
                externalToken: cts.Token);

            result.Status.Should().Be(OperationStatus.Cancelled);
            result.Code.Should().Be("CANCELLED");
        }

        [Fact]
        public async Task Audit_Record_Is_Written_With_Context_And_Evidence()
        {
            await _runner.RunAsync(
                "QCN Backup",
                _ => Task.FromResult(OperationResult.Succeeded(
                    "QCN Backup", "QCN_OK", "verified", ("sha256", "deadbeef"))),
                TimeSpan.FromSeconds(5),
                port: "COM7",
                mode: "QC_DIAG");

            Directory.Exists(_auditDir).Should().BeTrue();
            string[] files = Directory.GetFiles(_auditDir, "*.json");
            files.Should().HaveCount(1);

            string json = File.ReadAllText(files[0]);
            json.Should().Contain("\"status\": \"Succeeded\"");
            json.Should().Contain("\"port\": \"COM7\"");
            json.Should().Contain("\"mode\": \"QC_DIAG\"");
            json.Should().Contain("deadbeef");
        }

        [Fact]
        public async Task Audit_Write_Failure_Does_Not_Break_Operation()
        {
            string badPath = Path.Combine(_auditDir, "file.txt");
            Directory.CreateDirectory(_auditDir);
            File.WriteAllText(badPath, "not a directory");

            var runner = new HardwareOpRunner(new FileOperationAuditLog(badPath));
            var result = await runner.RunAsync(
                "UnitTest.BadAudit",
                _ => Task.FromResult(OperationResult.Failed("UnitTest.BadAudit", "X", "y")),
                TimeSpan.FromSeconds(5));

            result.Status.Should().Be(OperationStatus.Failed);
            result.Code.Should().Be("X");
        }
    }

    public class FeatureGateTests
    {
        [Fact]
        public void Real_Module_Has_No_Badge_And_Allows_Writes()
        {
            FeatureGate.BadgeText(FeatureGate.PartitionManager).Should().BeEmpty();
            FeatureGate.IsWriteAllowed(FeatureGate.PartitionManager).Should().BeTrue();
        }

        [Fact]
        public void Lab_And_Simulation_Modules_Block_Writes()
        {
            FeatureGate.ModeOf(FeatureGate.SamsungKnoxGuard).Should().Be(ModuleMode.Lab);
            FeatureGate.IsWriteAllowed(FeatureGate.SamsungKnoxGuard).Should().BeFalse();
            FeatureGate.BadgeText(FeatureGate.SamsungKnoxGuard).Should().Contain("LAB");

            FeatureGate.ModeOf(FeatureGate.CloudWallet).Should().Be(ModuleMode.Simulation);
            FeatureGate.BadgeText(FeatureGate.CloudWallet).Should().Contain("SIMULATION");
        }

        [Fact]
        public void Beta_Allows_Write_And_Carries_Badge()
        {
            FeatureGate.IsWriteAllowed(FeatureGate.NetworkBaseband).Should().BeTrue();
            FeatureGate.BadgeText(FeatureGate.NetworkBaseband).Should().Be("BETA");
        }

        [Fact]
        public void Unknown_Module_Is_Unsupported_With_Badge()
        {
            FeatureGate.ModeOf("Nonexistent.Module").Should().Be(ModuleMode.Unsupported);
            FeatureGate.IsWriteAllowed("Nonexistent.Module").Should().BeFalse();
            FeatureGate.BadgeText("Nonexistent.Module").Should().Be("UNSUPPORTED");
        }

        [Fact]
        public void LogBanner_Is_Null_For_Real_And_Text_Otherwise()
        {
            FeatureGate.LogBanner(FeatureGate.WorkshopPos).Should().BeNull();
            FeatureGate.LogBanner(FeatureGate.DirectIspJtag).Should().StartWith("MODULE STATUS:");
        }

        [Fact]
        public void Snapshot_Contains_Defaults_And_Overrides_Apply()
        {
            FeatureGate.Snapshot().Should().ContainKey(FeatureGate.FirmwareDownloader);

            ModuleMode original = FeatureGate.ModeOf(FeatureGate.FirmwareDownloader);
            try
            {
                FeatureGate.SetMode(FeatureGate.FirmwareDownloader, ModuleMode.Real);
                FeatureGate.ModeOf(FeatureGate.FirmwareDownloader).Should().Be(ModuleMode.Real);
                FeatureGate.IsWriteAllowed(FeatureGate.FirmwareDownloader).Should().BeTrue();
            }
            finally
            {
                FeatureGate.SetMode(FeatureGate.FirmwareDownloader, original);
            }
        }

        [Fact]
        public void Modules_Requiring_Badge_Excludes_Real_Modules()
        {
            var list = FeatureGate.ModulesRequiringBadge();
            list.Should().Contain(FeatureGate.SamsungKnoxGuard);
            list.Should().NotContain(FeatureGate.PartitionManager);
        }
    }

    public class DeviceProbeTests
    {
        [Theory]
        [InlineData("MediaTek USB Preloader / VCOM (COM5)", DeviceMode.MtkBrom)]
        [InlineData("Qualcomm HS-USB QDLoader 9008 (COM7)", DeviceMode.QcEdl)]
        [InlineData("SAMSUNG Mobile USB Modem (COM12)", DeviceMode.SamsungModem)]
        [InlineData("SPRD U2S Diag (COM9)", DeviceMode.UnisocDiag)]
        [InlineData("Android ADB Interface", DeviceMode.Adb)]
        [InlineData("Android Bootloader Interface (fastboot)", DeviceMode.Fastboot)]
        [InlineData("FT2232 ISP JTAG programmer", DeviceMode.IspJtag)]
        public void ClassifySerialPort_Resolves_Known_Drivers(string driver, DeviceMode expected)
        {
            DeviceProbe.ClassifySerialPort(driver, "COM1").Mode.Should().Be(expected);
        }

        [Fact]
        public void Unknown_Driver_Is_Not_Detected()
        {
            var info = DeviceProbe.ClassifySerialPort("USB Serial Device", "COM2");

            info.Mode.Should().Be(DeviceMode.Unknown);
            info.IsDetected.Should().BeFalse();
        }

        [Fact]
        public void Empty_Name_Returns_Unknown_Without_Throwing()
        {
            DeviceProbe.ClassifySerialPort("", null).Mode.Should().Be(DeviceMode.Unknown);
        }

        [Fact]
        public void DetectFromSerialPorts_Returns_First_Recognised_Interface()
        {
            var info = DeviceProbe.DetectFromSerialPorts(new[]
            {
                "USB Serial Device",
                "Qualcomm HS-USB QDLoader 9008",
                "MediaTek Preloader"
            });

            info.Mode.Should().Be(DeviceMode.QcEdl);
            info.IsDetected.Should().BeTrue();
        }

        [Fact]
        public void DetectFromSerialPorts_Handles_Null_And_Empty()
        {
            DeviceProbe.DetectFromSerialPorts(null).Mode.Should().Be(DeviceMode.Unknown);
            DeviceProbe.DetectFromSerialPorts(Array.Empty<string>()).Mode.Should().Be(DeviceMode.Unknown);
        }
    }
}
