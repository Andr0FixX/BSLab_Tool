using BSLabTool.UI.Services;
using FluentAssertions;
using Xunit;

namespace BSLabTool.Tests.Unit
{
    /// <summary>
    /// Parsing is the part of the Temp Root probe that can silently lie, so it is pinned
    /// against real captured ADB output shapes.
    /// </summary>
    public class TempRootDeviceProbeTests
    {
        private const string RealGetprop = @"[dalvik.vm.dex2oat-filter]: [speed]
[ro.boot.selinux]: [enforcing]
[ro.build.display.id]: [UP1A.231005.007.S928BXXS6DZF2]
[ro.build.version.release]: [14]
[ro.build.version.security_patch]: [2025-01-01]
[ro.product.cpu.abi]: [arm64-v8a]
[ro.product.device]: [e3q]
[ro.product.manufacturer]: [samsung]
[ro.product.model]: [SM-S928B]
[ro.product.name]: [e3qxxx]
[ro.serialno]: [R5CX1234ABC]
";

        [Fact]
        public void Parses_the_real_getprop_keys()
        {
            var info = TempRootDeviceProbe.Parse(RealGetprop, "6.1.145-android14-11-3254743-abS928BXXS6DZF2\n", "4096\n", "uid=2000(shell) gid=2000(shell)");

            info.Model.Should().Be("SM-S928B");
            info.Manufacturer.Should().Be("samsung");
            info.DeviceCodename.Should().Be("e3q");
            info.BuildDisplayId.Should().Be("UP1A.231005.007.S928BXXS6DZF2");
            info.AndroidRelease.Should().Be("14");
            info.SecurityPatch.Should().Be("2025-01-01");
            info.Abi.Should().Be("arm64-v8a");
            info.Selinux.Should().Be("enforcing");
            info.KernelRelease.Should().Be("6.1.145-android14-11-3254743-abS928BXXS6DZF2");
            info.KernelBase.Should().Be("6.1.145");
            info.PageSize.Should().Be("4096");
            info.RootShell.Should().BeFalse();
        }

        [Fact]
        public void Root_is_only_true_when_id_returns_uid_zero()
        {
            var info = TempRootDeviceProbe.Parse(RealGetprop, "6.1.145", "4096", "uid=0(root) gid=0(root) context=u:r:magisk:s0");
            info.RootShell.Should().BeTrue();
        }

        [Fact]
        public void Missing_properties_become_empty_strings_not_guesses()
        {
            var info = TempRootDeviceProbe.Parse("", "", "", "");

            info.Model.Should().BeEmpty();
            info.KernelRelease.Should().BeEmpty();
            info.BuildDisplayId.Should().BeEmpty();
            info.HasIdentity.Should().BeFalse();
        }

        [Fact]
        public void Adb_error_text_is_not_mistaken_for_a_kernel_release()
        {
            var info = TempRootDeviceProbe.Parse("", "error: no devices/emulators found\n", "adb: device offline\n", "error: closed");

            info.KernelRelease.Should().BeEmpty();
            info.PageSize.Should().BeEmpty();
        }

        [Theory]
        [InlineData("List of devices attached\nR5CX1234ABC\tdevice\n", "R5CX1234ABC")]
        [InlineData("List of devices attached\nR5CX1234ABC\tdevice product:e3q model:SM_S928B device:e3q\n", "R5CX1234ABC")]
        [InlineData("List of devices attached\nemulator-5554          device\n", "emulator-5554")]
        public void Finds_the_first_usable_serial(string output, string expected)
        {
            TempRootDeviceProbe.ParseFirstSerial(output).Should().Be(expected);
        }

        [Theory]
        [InlineData("List of devices attached\n\n")]
        [InlineData("List of devices attached\nR5CX1234ABC\tunauthorized\n")]
        [InlineData("List of devices attached\nR5CX1234ABC\toffline\n")]
        [InlineData("")]
        [InlineData(null)]
        public void Refuses_devices_that_are_not_ready(string? output)
        {
            TempRootDeviceProbe.ParseFirstSerial(output).Should().BeNull();
        }

        [Fact]
        public void Ai_context_contains_every_field_the_prompt_needs()
        {
            var info = TempRootDeviceProbe.Parse(RealGetprop, "6.1.145-android14-11", "4096", "uid=2000(shell)");
            info.Serial = "R5CX1234ABC";

            string context = info.ToAiContext();

            context.Should().Contain("SM-S928B");
            context.Should().Contain("6.1.145-android14-11");
            context.Should().Contain("4096");
            context.Should().Contain("UP1A.231005.007.S928BXXS6DZF2");
        }

        [Fact]
        public void Readable_block_marks_missing_fields_instead_of_blank_lines()
        {
            var info = new TempRootDeviceInfo { Model = "SM-S928B" };
            string block = info.ToReadableBlock();

            block.Should().Contain("SM-S928B");
            block.Should().Contain("(not reported)");
        }

        [Fact]
        public void Installer_cache_path_stays_inside_the_cache_directory()
        {
            var loader = new TempRootLoader { Id = "../../evil", Version = "v1" };
            string path = TempRootInstaller.CachePathFor(@"C:\app", loader);

            path.Should().StartWith(@"C:\app\temp_root_cache\");
            path.Should().NotContain("..");
        }
    }
}
