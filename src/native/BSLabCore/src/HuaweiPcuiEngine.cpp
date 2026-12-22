#include "HuaweiPcuiEngine.h"
#include "KirinRescueEngine.h"
#include "WinSerialPort.h"
#include <chrono>
#include <thread>
#include <sstream>
#include <algorithm>

namespace BSLab {

namespace {
// Pulls the payload line out of an AT response: skips the echoed command,
// the final OK/ERROR line, and empty lines. A leading "+XXX:" prefix is removed.
std::string ExtractAtValue(const std::string& resp) {
    std::istringstream stream(resp);
    std::string line;
    while (std::getline(stream, line)) {
        while (!line.empty() && (line.back() == '\r' || line.back() == ' ' || line.back() == '\t')) line.pop_back();
        size_t first = line.find_first_not_of(" \t");
        if (first == std::string::npos) continue;
        line = line.substr(first);
        if (line.empty()) continue;
        if (line.rfind("AT", 0) == 0) continue;
        if (line == "OK" || line == "ERROR") continue;
        if (line.find("ERROR") != std::string::npos) continue;
        if (!line.empty() && line[0] == '+') {
            size_t colon = line.find(':');
            if (colon != std::string::npos) {
                line = line.substr(colon + 1);
                size_t v = line.find_first_not_of(" \t");
                line = (v == std::string::npos) ? "" : line.substr(v);
            }
        }
        while (!line.empty() && (line.back() == '\r' || line.back() == ' ')) line.pop_back();
        if (!line.empty()) return line;
    }
    return "";
}

std::string QueryAtValue(HuaweiPcuiEngine& engine, const std::string& port,
                         const std::string& primary, const std::string& fallback,
                         uint32_t timeout_ms) {
    std::string resp = engine.SendAtCommand(port, primary, timeout_ms);
    if (resp.find("OK") != std::string::npos) {
        std::string value = ExtractAtValue(resp);
        if (!value.empty()) return value;
    }
    if (!fallback.empty()) {
        resp = engine.SendAtCommand(port, fallback, timeout_ms);
        if (resp.find("OK") != std::string::npos) {
            return ExtractAtValue(resp);
        }
    }
    return "";
}
} // namespace

HuaweiPcuiEngine::HuaweiPcuiEngine(LogCallback logger)
    : m_logger(std::move(logger)) {
}

void HuaweiPcuiEngine::Log(int level, const std::string& msg) {
    if (m_logger) {
        m_logger(level, msg);
    }
}

std::string HuaweiPcuiEngine::FindPcuiPort() {
    auto ports = KirinRescueEngine::ScanHuaweiPorts();

    // 1. Strictly prioritize genuine PCUI port
    for (const auto& p : ports) {
        if (p.type == "PCUI") {
            return p.port;
        }
    }

    // 2. Fallback to any Huawei serial / modem port except DBAdapter
    for (const auto& p : ports) {
        std::string descLower = p.description;
        std::transform(descLower.begin(), descLower.end(), descLower.begin(), ::tolower);
        if (descLower.find("dbadapter") == std::string::npos &&
            (p.type == "Modem" || descLower.find("serial") != std::string::npos)) {
            return p.port;
        }
    }

    return "";
}

std::string HuaweiPcuiEngine::SendAtCommand(
    const std::string& port,
    const std::string& cmd,
    uint32_t timeout_ms
) {
    std::lock_guard<std::mutex> lock(m_portMutex);

    std::string framedCmd = cmd;
    if (framedCmd.length() < 2 || framedCmd.substr(framedCmd.length() - 2) != "\r\n") {
        framedCmd += "\r\n";
    }

    WinSerialPort serial;
    if (!serial.Open(port, 115200)) {
        return "ERROR: Failed to open port " + port;
    }

    serial.Purge();
    serial.Write(reinterpret_cast<const uint8_t*>(framedCmd.data()), framedCmd.length());

    std::string response;
    auto startTime = std::chrono::steady_clock::now();
    uint8_t ch = 0;

    while (true) {
        auto now = std::chrono::steady_clock::now();
        auto elapsed = std::chrono::duration_cast<std::chrono::milliseconds>(now - startTime).count();
        if (elapsed > timeout_ms) {
            break;
        }

        if (serial.ReadByte(ch, 50)) {
            response += static_cast<char>(ch);

            // Check terminators
            if (response.find("\r\nOK\r\n") != std::string::npos ||
                response.find("\r\nERROR\r\n") != std::string::npos ||
                response.find("+CME ERROR") != std::string::npos ||
                response.find("+CMS ERROR") != std::string::npos) {
                break;
            }
        }
    }

    serial.Close();
    return response;
}

bool HuaweiPcuiEngine::ReadDeviceInfo(
    const std::string& port,
    HuaweiDeviceInfo& out_info
) {
    std::string targetPort = port.empty() ? FindPcuiPort() : port;
    if (targetPort.empty()) {
        Log(4, "[Huawei PCUI] No active PCUI COM port found. Enable Manufacture Mode (*#*#2846579#*#*).");
        return false;
    }

    Log(0, "[Huawei PCUI] Probing AT Command Interface on " + targetPort + "...");

    // 1. Handshake
    std::string ping = SendAtCommand(targetPort, "AT", 1000);
    if (ping.find("ERROR: Failed to open port") != std::string::npos) {
        Log(4, "[Huawei PCUI] Failed to open port: " + targetPort);
        return false;
    }
    if (ping.find("OK") == std::string::npos) {
        Log(3, "[Huawei PCUI] Device did not acknowledge AT ping.");
    }

    // 2. Manufacturer / Model: AT+CGMI / AT+CGMM
    out_info.manufacturer = QueryAtValue(*this, targetPort, "AT+CGMI", "", 1500);
    out_info.model = QueryAtValue(*this, targetPort, "AT+CGMM", "", 1500);

    // 3. Serial number: AT^SN, fall back to AT+CGSN when the modem does not answer AT^SN
    out_info.serial_number = QueryAtValue(*this, targetPort, "AT^SN", "AT+CGSN", 1500);

    // 4. IMEI: AT+IMEI, fall back to AT+CGSN
    out_info.imei = QueryAtValue(*this, targetPort, "AT+IMEI", "", 1500);
    if (out_info.imei.empty()) {
        out_info.imei = QueryAtValue(*this, targetPort, "AT+CGSN", "", 1500);
    }

    // 5. Firmware version: AT+CGMR, fall back to AT^VERSION
    out_info.build_version = QueryAtValue(*this, targetPort, "AT+CGMR", "AT^VERSION", 1500);

    // 6. Battery level
    std::string batResp = SendAtCommand(targetPort, "AT+CBC", 1000);
    if (batResp.find("+CBC:") != std::string::npos) {
        size_t pos = batResp.find("+CBC:");
        size_t endLine = batResp.find("\r", pos);
        if (endLine != std::string::npos) {
            out_info.battery_level = batResp.substr(pos, endLine - pos);
        }
    }

    if (out_info.manufacturer.empty() && out_info.model.empty() && out_info.imei.empty() &&
        out_info.serial_number.empty() && out_info.build_version.empty()) {
        Log(3, "[Huawei PCUI] No telemetry data returned from " + targetPort);
        return false;
    }

    auto shown = [](const std::string& v) { return v.empty() ? std::string("(no response)") : v; };

    out_info.raw_responses = "MANUFACTURER: " + out_info.manufacturer + " | MODEL: " + out_info.model +
                            " | IMEI: " + out_info.imei + " | SERIAL: " + out_info.serial_number +
                            " | FIRMWARE: " + out_info.build_version;

    Log(2, "[HUAWEI] PCUI: Model=" + shown(out_info.model) + ", IMEI=" + shown(out_info.imei) +
           ", Serial=" + shown(out_info.serial_number) + ", Firmware=" + shown(out_info.build_version) + ".");
    Log(2, "[+] Huawei telemetry parsed from AT responses: " + out_info.raw_responses);

    // Kirin 659 (Mate 10 Lite / RNE-L21 and siblings) is not supported by the 710A Head Resend exploit.
    std::string hint = out_info.model + " " + out_info.build_version;
    std::transform(hint.begin(), hint.end(), hint.begin(), ::toupper);
    if (hint.find("RNE-L21") != std::string::npos || hint.find("RNE-L") != std::string::npos ||
        hint.find("659") != std::string::npos) {
        Log(2, "[HUAWEI] Kirin 659 detected. Use DLOAD or PotatoNV for bootloader unlock.");
    }
    return true;
}

bool HuaweiPcuiEngine::RebootToFastboot(const std::string& port) {
    std::string targetPort = port.empty() ? FindPcuiPort() : port;
    if (targetPort.empty()) {
        Log(4, "[Huawei PCUI] No port specified for reboot command.");
        return false;
    }

    Log(0, "[Huawei PCUI] Sending Fastboot Rescue Reboot command (AT^BOOT_RESCUE)...");
    std::string resp = SendAtCommand(targetPort, "AT^BOOT_RESCUE", 2000);
    if (resp.find("OK") == std::string::npos) {
        resp = SendAtCommand(targetPort, "AT^REBOOT=1", 2000);
    }

    if (resp.find("OK") == std::string::npos) {
        Log(3, "[Huawei PCUI] Neither reboot command was acknowledged (no OK); the device was not confirmed to reboot.");
        return false;
    }

    Log(2, "[+] [ACK] Reboot command accepted by the modem. Entering Rescue Mode is NOT read back - check the device screen.");
    return true;
}

} // namespace BSLab
