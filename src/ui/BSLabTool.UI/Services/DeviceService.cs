using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace BSLabTool.UI.Services;

/// <summary>
/// Encapsulates Windows device discovery. UI policy and visual updates remain in MainWindow.
/// </summary>
public sealed class DeviceService
{
    private readonly Func<string, (string description, string hardwareId)> _portDetails;
    private readonly Func<string, string> _toolPath;
    private readonly Func<string[]> _serialPorts;
    private readonly Func<string, string, string> _runTool;
    private readonly Action<string> _adbSerialDetected;
    private readonly object _stateLock = new();
    private HardwareRadarResult _lastResult = new();

    public DeviceService(
        Func<string, (string description, string hardwareId)> portDetails,
        Func<string, string> toolPath,
        Action<string>? adbSerialDetected = null,
        Func<string[]>? serialPorts = null,
        Func<string, string, string>? runTool = null)
    {
        _portDetails = portDetails ?? throw new ArgumentNullException(nameof(portDetails));
        _toolPath = toolPath ?? throw new ArgumentNullException(nameof(toolPath));
        _adbSerialDetected = adbSerialDetected ?? (_ => { });
        _serialPorts = serialPorts ?? ReadSerialPorts;
        _runTool = runTool ?? RunTool;
    }

    public HardwareRadarResult LastResult
    {
        get { lock (_stateLock) return _lastResult; }
        set { lock (_stateLock) _lastResult = value ?? new HardwareRadarResult(); }
    }

    public HardwareRadarResult Probe(bool checkCli)
    {
        var result = new HardwareRadarResult();
        try
        {
            string bestPort = "", bestDesc = "", bestUsb = "", bestMode = "";
            int bestScore = 0;
            foreach (string port in _serialPorts())
            {
                string cleanPort = port?.Trim() ?? "";
                if (cleanPort.Length == 0) continue;
                var (description, hardwareId) = _portDetails(cleanPort);
                string combined = $"{description} {hardwareId} {cleanPort}".ToUpperInvariant();
                int score = 1;
                string mode = "SERIAL COM";
                string usbName = string.IsNullOrEmpty(description) ? cleanPort : description;
                if (ContainsAny(combined, "SPRD", "U2S", "SCI", "1782"))
                {
                    if (ContainsAny(combined, "DIAG", "CALI"))
                    { score = 10; mode = "SPRD DIAG"; usbName = "SPRD U2S Diag (Calibration Port)"; }
                    else
                    { score = 9; mode = "UNISOC BROM"; usbName = "Unisoc Tiger BootROM (0x1782)"; }
                }
                else if (ContainsAny(combined, "0E8D", "MEDIATEK", "PRELOADER", "MTK"))
                { score = 8; mode = "MTK BROM"; usbName = "MediaTek High-Speed USB (0x0E8D)"; }
                else if (ContainsAny(combined, "05C6", "9008", "QDLOADER", "QUALCOMM"))
                { score = 8; mode = "EDL 9008"; usbName = "Qualcomm HS-USB QDLoader 9008 (0x05C6)"; }
                else if (ContainsAny(combined, "04E8", "SAMSUNG"))
                { score = 7; mode = "SAMSUNG USB"; usbName = "Samsung Mobile USB Modem (0x04E8)"; }
                else if (ContainsAny(combined, "12D1", "PCUI", "HUAWEI"))
                { score = 7; mode = "HUAWEI PCUI"; usbName = "Huawei PCUI / Kirin Interface (0x12D1)"; }
                if (score > bestScore)
                { bestScore = score; bestPort = cleanPort; bestDesc = description; bestUsb = usbName; bestMode = mode; }
            }
            if (bestScore > 0)
            {
                result.HasCom = result.HasUsb = true;
                result.ComPort = bestPort;
                result.ComDesc = string.IsNullOrEmpty(bestDesc) ? bestMode : bestDesc;
                result.UsbName = bestUsb;
                result.UsbMode = bestMode;
                LastResult = result;
                return result;
            }
        }
        catch { /* Device enumeration is best-effort. */ }

        if (checkCli)
        {
            try
            {
                string fastboot = _runTool("fastboot.exe", "devices");
                if (!string.IsNullOrWhiteSpace(fastboot) && fastboot.Contains("fastboot", StringComparison.OrdinalIgnoreCase))
                {
                    result.HasUsb = true;
                    result.UsbName = "Android Fastboot Bootloader (USB)";
                    result.UsbMode = "FASTBOOT";
                }
                else
                {
                    string adb = _runTool("adb.exe", "devices -l");
                    if (HasAdbDevice(adb))
                    {
                        result.HasUsb = true;
                        result.UsbName = "Android ADB Composite Interface (USB)";
                        result.UsbMode = "ADB ACTIVE";
                        ParseAdbDetails(adb, result);
                    }
                }
            }
            catch { /* Missing tools must not take down the UI polling loop. */ }
            LastResult = result;
        }
        else
        {
            HardwareRadarResult previous = LastResult;
            if (previous.HasUsb && !previous.HasCom)
            {
                result.HasUsb = true;
                result.UsbName = previous.UsbName;
                result.UsbMode = previous.UsbMode;
                result.DeviceBrand = previous.DeviceBrand;
                result.DeviceModel = previous.DeviceModel;
                result.DevicePlatform = previous.DevicePlatform;
            }
        }
        return result;
    }

    private string RunTool(string executable, string arguments)
    {
        var start = new ProcessStartInfo(_toolPath(executable), arguments)
        { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        using var process = Process.Start(start);
        if (process == null) return "";
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(3000))
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            return "";
        }
        Task.WaitAll(stdout, stderr);
        return stdout.Result;
    }

    private static string[] ReadSerialPorts()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DEVICEMAP\SERIALCOMM");
        if (key == null) return Array.Empty<string>();
        return key.GetValueNames()
            .Select(name => key.GetValue(name)?.ToString()?.Trim() ?? "")
            .Where(port => port.Length > 0)
            .ToArray();
    }

    private void ParseAdbDetails(string output, HardwareRadarResult result)
    {
        foreach (string line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[1].Equals("device", StringComparison.OrdinalIgnoreCase))
            {
                _adbSerialDetected(parts[0].Trim());
                break;
            }
        }
        result.DeviceModel = GetAdbValue(output, "model:").Replace("_", " ").Trim();
        result.DevicePlatform = GetAdbValue(output, "product:");
        string model = result.DeviceModel.ToUpperInvariant(), product = result.DevicePlatform.ToUpperInvariant();
        if (model.Contains("INFINIX") || product.Contains("INFINIX") || model.StartsWith("X6") || model.StartsWith("X5")) result.DeviceBrand = "INFINIX";
        else if (model.Contains("TECNO") || product.Contains("TECNO")) result.DeviceBrand = "TECNO";
        else if (model.Contains("CPH") || model.Contains("OPPO")) result.DeviceBrand = "OPPO";
        else if (model.Contains("V2") || model.Contains("VIVO")) result.DeviceBrand = "VIVO";
        else if (model.Contains("SM-") || model.Contains("SAMSUNG") || model.Contains("GALAXY")) result.DeviceBrand = "SAMSUNG";
        else if (model.Contains("REDMI") || model.Contains("XIAOMI") || model.Contains("POCO")) result.DeviceBrand = "XIAOMI";
        else if (model.Contains("ONEPLUS") || model.Contains("KB") || model.Contains("IN20")) result.DeviceBrand = "ONEPLUS";
        else if (model.Contains("RMX") || model.Contains("REALME")) result.DeviceBrand = "REALME";
        else if (model.Length > 0) result.DeviceBrand = "ANDROID";
    }

    private static bool HasAdbDevice(string output)
    {
        foreach (string line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[1].Equals("device", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string GetAdbValue(string output, string key)
    {
        int index = output.IndexOf(key, StringComparison.OrdinalIgnoreCase);
        if (index < 0) return "";
        string remaining = output[(index + key.Length)..].Trim();
        int end = remaining.IndexOfAny(new[] { ' ', '\t', '\r', '\n' });
        return end > 0 ? remaining[..end] : remaining;
    }

    private static bool ContainsAny(string value, params string[] tokens) => tokens.Any(value.Contains);
}
