using BSLabTool.UI.Services;
using FluentAssertions;
using Xunit;

namespace BSLabTool.Tests.Unit;

public sealed class DeviceServiceTests
{
    [Fact]
    public void Probe_Selects_Highest_Priority_Serial_Device()
    {
        var service = new DeviceService(
            port => port == "COM3"
                ? ("Qualcomm HS-USB QDLoader", "VID_05C6")
                : ("Unisoc BROM", "VID_1782"),
            _ => "unused",
            serialPorts: () => new[] { "COM3", "COM4" },
            runTool: (_, _) => "");

        var result = service.Probe(checkCli: false);

        result.ComPort.Should().Be("COM4");
        result.UsbMode.Should().Be("UNISOC BROM");
        result.HasCom.Should().BeTrue();
    }

    [Fact]
    public void Probe_Parses_Adb_Identity_And_Reports_Selected_Serial()
    {
        string? selectedSerial = null;
        var service = new DeviceService(
            _ => ("", ""),
            _ => "unused",
            serial => selectedSerial = serial,
            serialPorts: () => Array.Empty<string>(),
            runTool: (exe, _) => exe == "fastboot.exe"
                ? ""
                : "List of devices attached\nABC123 device product:foo model:INFINIX_X6831\n");

        var result = service.Probe(checkCli: true);

        result.DeviceBrand.Should().Be("INFINIX");
        result.DeviceModel.Should().Be("INFINIX X6831");
        result.DevicePlatform.Should().Be("foo");
        selectedSerial.Should().Be("ABC123");
    }

    [Fact]
    public void Probe_NonCli_Tick_Retains_Last_Usb_Identity()
    {
        var service = new DeviceService(
            _ => ("", ""),
            _ => "unused",
            serialPorts: () => Array.Empty<string>(),
            runTool: (_, _) => "List of devices attached\nABC device product:foo model:SM-G991B\n");
        service.Probe(checkCli: true);

        var result = service.Probe(checkCli: false);

        result.HasUsb.Should().BeTrue();
        result.DeviceBrand.Should().Be("SAMSUNG");
        result.DeviceModel.Should().Be("SM-G991B");
    }
}
