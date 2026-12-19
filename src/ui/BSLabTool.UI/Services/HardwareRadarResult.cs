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

    /// <summary>USB vendor ID from the PnP hardware ID (4 hex digits, e.g. "12D1"), or empty when unknown.</summary>
    public string UsbVendorId { get; set; } = "";

    /// <summary>USB product ID from the PnP hardware ID (4 hex digits), or empty when not present.</summary>
    public string UsbProductId { get; set; } = "";

    /// <summary>Hardware family derived from the USB VID/PID (Huawei, Samsung, Unisoc, MediaTek, Qualcomm, Google), or empty when unknown.</summary>
    public string HardwarePlatform { get; set; } = "";

    public HardwareRadarResult Copy() => (HardwareRadarResult)MemberwiseClone();
}
