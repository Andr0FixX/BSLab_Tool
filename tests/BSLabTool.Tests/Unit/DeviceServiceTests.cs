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
    public void Probe_Matches_Huawei_Vid_Even_When_Description_Is_Generic()
    {
        var service = new DeviceService(
            port => port == "COM52" ? ("USB Serial Device", "VID_12D1&SUBCLASS_13&PROT_21") : ("", ""),
            _ => "unused",
            serialPorts: () => new[] { "COM52" },
            runTool: (_, _) => "");

        var result = service.Probe(checkCli: false);

        result.ComPort.Should().Be("COM52");
        result.HardwarePlatform.Should().Be("Huawei");
        result.UsbVendorId.Should().Be("12D1");
        result.UsbName.Should().Contain("Huawei");
    }

    [Fact]
    public void Probe_Unknown_Com_Without_Vid_Is_Not_A_Hardware_Mode()
    {
        var service = new DeviceService(
            _ => ("Bluetooth Serial Port", ""),
            _ => "unused",
            serialPorts: () => new[] { "COM7" },
            runTool: (_, _) => "");

        var result = service.Probe(checkCli: false);

        result.ComPort.Should().Be("COM7");
        result.UsbMode.Should().Be("SERIAL COM");
        result.HardwarePlatform.Should().BeEmpty();
        result.UsbVendorId.Should().BeEmpty();
    }

    [Fact]
    public void Probe_Vid_Wins_Over_Conflicting_Description()
    {
        var service = new DeviceService(
            _ => ("Qualcomm HS-USB QDLoader", "VID_12D1"),
            _ => "unused",
            serialPorts: () => new[] { "COM52" },
            runTool: (_, _) => "");

        var result = service.Probe(checkCli: false);

        result.HardwarePlatform.Should().Be("Huawei");
        result.UsbMode.Should().NotContain("EDL");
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
