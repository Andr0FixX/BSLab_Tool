namespace BSLabTool.UI.Services;

/// <summary>Latest observed USB and serial device details used by the UI.</summary>
public sealed class HardwareRadarResult
{
    public bool HasCom { get; set; }
    public string ComPort { get; set; } = "";
    public string ComDesc { get; set; } = "";
    public bool HasUsb { get; set; }
    public string UsbName { get; set; } = "";
    public string UsbMode { get; set; } = "";
    public string DeviceBrand { get; set; } = "";
    public string DeviceModel { get; set; } = "";
    public string DevicePlatform { get; set; } = "";

    public HardwareRadarResult Copy() => (HardwareRadarResult)MemberwiseClone();
}
