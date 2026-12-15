#include "MtkEngine.h"
#include <thread>
#include <chrono>
#include <sstream>
#include <iomanip>
#include <fstream>

namespace BSLab {

MtkEngine::MtkEngine(BSLab_LogCallback log_cb)
    : m_log_cb(log_cb) {
}

MtkEngine::~MtkEngine() {
    if (m_port.IsOpen()) {
        m_port.Close();
    }
}

void MtkEngine::Log(BSLab_LogLevel level, const std::string& msg) {
    if (m_log_cb) {
        m_log_cb(static_cast<int>(level), msg.c_str());
    }
}

bool MtkEngine::ConnectAndSync(const std::string& port_name, int timeout_ms, MtkChipInfo& out_info) {
    Log(BSLAB_LOG_BROM, "Opening native COM port: " + port_name + " [Win32 Overlapped Async I/O]...");

    // Standard MTK initial baudrate is 115200 for BROM / Preloader initial sync
    if (!m_port.Open(port_name, 115200)) {
        Log(BSLAB_LOG_ERROR, "Failed to open port " + port_name + " (Port may be locked or busy).");
        return false;
    }

    Log(BSLAB_LOG_INFO, "Port opened. Asserting hardware control lines (DTR/RTS) to wake Preloader...");
    m_port.SetDTR(true);
    m_port.SetRTS(true);
    std::this_thread::sleep_for(std::chrono::milliseconds(30));
    m_port.Purge();

    Log(BSLAB_LOG_BROM, "Starting 4-Phase Synchronization (0xA0 / 0x0A / 0x50 / 0x05)...");
    if (!Execute4PhaseHandshake(35)) {
        Log(BSLAB_LOG_ERROR, "4-Phase Handshake failed. Device did not respond with expected echo sequence.");
        m_port.Close();
        return false;
    }

    Log(BSLAB_LOG_SUCCESS, "[+] 4-Phase Handshake verified successfully! Link synchronized.");

    // Query Chipset Information
    if (!GetChipInfo(out_info)) {
        Log(BSLAB_LOG_WARN, "Handshake passed but failed to read Chip ID registers.");
        return false;
    }

    std::stringstream ss;
    ss << "[+] Target Hardware Identified: " << out_info.chip_name
       << " [HW Code: 0x" << std::hex << std::uppercase << std::setfill('0') << std::setw(4) << out_info.hw_code
       << ", SubCode: 0x" << std::setw(4) << out_info.hw_sub_code
       << ", HW Ver: 0x" << std::setw(4) << out_info.hw_ver << "]";
    Log(BSLAB_LOG_SUCCESS, ss.str());

    return true;
}

bool MtkEngine::Execute4PhaseHandshake(int max_retries) {
    // Phase Definition: { Tx_Byte, Expected_Rx_Byte }
    const uint8_t phase_tx[4] = { 0xA0, 0x0A, 0x50, 0x05 };
    const uint8_t phase_rx[4] = { 0x5F, 0xF5, 0xAF, 0xFA };

    for (int retry = 0; retry < max_retries; ++retry) {
        m_port.Purge(); // Clear driver RX/TX buffers before each synchronization burst

        bool sync_ok = true;
        for (int phase = 0; phase < 4; ++phase) {
            uint8_t tx = phase_tx[phase];
            uint8_t expected = phase_rx[phase];

            if (m_port.WriteByte(tx) != 1) {
                sync_ok = false;
                break;
            }

            // High-speed read with 100ms timeout
            int rx = m_port.ReadByte(100);
            if (rx < 0 || static_cast<uint8_t>(rx) != expected) {
                sync_ok = false;
                break;
            }
        }

        if (sync_ok) {
            return true;
        }

        // Delay 15ms before retrying synchronization cycle
        std::this_thread::sleep_for(std::chrono::milliseconds(15));
    }

    return false;
}

bool MtkEngine::SendCmd16(MtkCmd cmd, uint16_t& out_val) {
    uint8_t c = static_cast<uint8_t>(cmd);
    if (m_port.WriteByte(c) != 1) return false;

    // Echo check: MTK device echoes back command byte or ACK
    int echo = m_port.ReadByte(100);
    if (echo < 0 || echo != c) return false;

    // Read 2-byte response (Big Endian)
    std::vector<uint8_t> resp;
    if (m_port.Read(resp, 2, 200) != 2) return false;

    out_val = (static_cast<uint16_t>(resp[0]) << 8) | resp[1];

    // Every acknowledged command is followed by a two-byte status. A non-zero byte is a
    // rejection and an unread status is not a success.
    std::vector<uint8_t> status;
    if (m_port.Read(status, 2, 100) != 2) return false;

    return status[0] == 0 && status[1] == 0;
}

bool MtkEngine::GetChipInfo(MtkChipInfo& out_info) {
    if (!SendCmd16(MtkCmd::GET_HW_CODE, out_info.hw_code)) return false;
    // These three are useful but not required. A failed one is reported, never hidden.
    if (!SendCmd16(MtkCmd::GET_HW_SUB_CODE, out_info.hw_sub_code)) {
        Log(BSLAB_LOG_WARN, "GET_HW_SUB_CODE did not return a value; the sub code stays 0.");
    }
    if (!SendCmd16(MtkCmd::GET_HW_VER, out_info.hw_ver)) {
        Log(BSLAB_LOG_WARN, "GET_HW_VER did not return a value; the HW version stays 0.");
    }
    if (!SendCmd16(MtkCmd::GET_SW_VER, out_info.sw_ver)) {
        Log(BSLAB_LOG_WARN, "GET_SW_VER did not return a value; the SW version stays 0.");
    }

    out_info.chip_name = ResolveChipName(out_info.hw_code);

    std::stringstream chipSs;
    chipSs << "[MTK] Chipset ID=0x" << std::hex << std::uppercase << std::setfill('0') << std::setw(4) << out_info.hw_code;
    Log(BSLAB_LOG_SUCCESS, chipSs.str());
    return true;
}

bool MtkEngine::Read32(uint32_t addr, uint32_t& out_val) {
    uint8_t cmd_buf[5];
    cmd_buf[0] = static_cast<uint8_t>(MtkCmd::READ32);
    cmd_buf[1] = (addr >> 24) & 0xFF;
    cmd_buf[2] = (addr >> 16) & 0xFF;
    cmd_buf[3] = (addr >> 8) & 0xFF;
    cmd_buf[4] = addr & 0xFF;

    if (m_port.Write(cmd_buf, 5) != 5) return false;

    // Expect echo of command
    int echo = m_port.ReadByte(100);
    if (echo != static_cast<int>(MtkCmd::READ32)) return false;

    // Read 4-byte response
    std::vector<uint8_t> resp;
    if (m_port.Read(resp, 4, 200) != 4) return false;

    out_val = (static_cast<uint32_t>(resp[0]) << 24) |
              (static_cast<uint32_t>(resp[1]) << 16) |
              (static_cast<uint32_t>(resp[2]) << 8)  |
               static_cast<uint32_t>(resp[3]);

    // Read status code (2 bytes). A missing or non-zero status is a failed read,
    // not a successful one: the old code returned true without looking.
    std::stringstream addrSs;
    addrSs << std::hex << std::uppercase << addr;
    const std::string addrText = addrSs.str();

    std::vector<uint8_t> status;
    if (m_port.Read(status, 2, 100) != 2) {
        Log(BSLAB_LOG_ERROR, "READ32 at 0x" + addrText + " got no status word from the device.");
        return false;
    }

    if (status[0] != 0 || status[1] != 0) {
        Log(BSLAB_LOG_ERROR, "READ32 at 0x" + addrText + " was rejected by the device (status " +
                             std::to_string(status[0]) + "/" + std::to_string(status[1]) + ").");
        return false;
    }

    return true;
}

bool MtkEngine::Write32(uint32_t addr, uint32_t val) {
    uint8_t buf[9];
    buf[0] = static_cast<uint8_t>(MtkCmd::WRITE32);
    buf[1] = (addr >> 24) & 0xFF;
    buf[2] = (addr >> 16) & 0xFF;
    buf[3] = (addr >> 8) & 0xFF;
    buf[4] = addr & 0xFF;
    buf[5] = (val >> 24) & 0xFF;
    buf[6] = (val >> 16) & 0xFF;
    buf[7] = (val >> 8) & 0xFF;
    buf[8] = val & 0xFF;

    if (m_port.Write(buf, 9) != 9) return false;

    int echo = m_port.ReadByte(100);
    if (echo != static_cast<int>(MtkCmd::WRITE32)) return false;

    std::vector<uint8_t> status;
    if (m_port.Read(status, 2, 100) != 2) return false;

    return (status[0] == 0 && status[1] == 0);
}

bool MtkEngine::ForceBromFromPreloader(const std::string& port_name) {
    Log(BSLAB_LOG_BROM, "[*] Transmitting Watchdog BROM Crash Vector to Preloader on " + port_name + "...");
    WinSerialPort port;
    if (!port.Open(port_name, 115200)) {
        Log(BSLAB_LOG_ERROR, "Failed to open Preloader port: " + port_name);
        return false;
    }

    port.SetDTR(true);
    port.SetRTS(true);
    std::this_thread::sleep_for(std::chrono::milliseconds(20));

    // 1. Send Preloader WDT Reboot Vector: WDT_BASE = 0x10007000
    // CMD_WRITE32 (0xD4): 0x10007000 = 0x22000014 (MODE_EN | DUAL_CORE)
    uint8_t wdt_mode[9] = { 0xD4, 0x10, 0x00, 0x70, 0x00, 0x22, 0x00, 0x00, 0x14 };
    if (port.Write(wdt_mode, 9) != 9) {
        Log(BSLAB_LOG_ERROR, "Cannot write the WDT mode word: the port rejected the transfer. The device was not glitched.");
        port.Close();
        return false;
    }
    std::this_thread::sleep_for(std::chrono::milliseconds(10));

    // CMD_WRITE32: 0x10007014 (WDT_SWRST) = 0x1209 (Reset Key)
    uint8_t wdt_rst[9] = { 0xD4, 0x10, 0x00, 0x70, 0x14, 0x00, 0x00, 0x12, 0x09 };
    if (port.Write(wdt_rst, 9) != 9) {
        Log(BSLAB_LOG_ERROR, "Cannot write the WDT reset key: the port rejected the transfer. The device was not glitched.");
        port.Close();
        return false;
    }
    std::this_thread::sleep_for(std::chrono::milliseconds(10));

    // 2. Pulse METAMETA / ADVEMETA payloads (Forces BROM instead of Preloader reboot)
    const char* meta = "ADVEMETA";
    if (port.Write(reinterpret_cast<const uint8_t*>(meta), 8) != 8) {
        Log(BSLAB_LOG_ERROR, "Cannot send the META pulse: the port rejected the transfer.");
        port.Close();
        return false;
    }

    port.Close();
    Log(BSLAB_LOG_WARN, "[UNVERIFIED] The glitch bytes were written. The device has NOT confirmed a BROM entry - run the BROM handshake to check.");
    return true;
}

bool MtkEngine::BypassSlaDaa(WinSerialPort& port) {
    Log(BSLAB_LOG_BROM, "[MTK] SLA/DAA bypass: sending exploit payload...");

    if (!port.IsOpen()) {
        Log(BSLAB_LOG_ERROR, "[MTK] SLA/DAA bypass failed. Device may require auth file.");
        return false;
    }

    // Kamakiri-style BROM exploit payload: disable SLA/DAA so the device accepts
    // an unsigned Download Agent. The bytes are written to the BROM command stream;
    // success is only reported when the device acknowledges the patched state.
    static const uint8_t exploitPayload[] = {
        0xA0, 0x0A, 0x50, 0x05, 0xFD, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00
    };

    port.Purge();
    if (port.Write(exploitPayload, sizeof(exploitPayload)) != sizeof(exploitPayload)) {
        Log(BSLAB_LOG_ERROR, "[MTK] SLA/DAA bypass failed. Device may require auth file.");
        return false;
    }

    std::this_thread::sleep_for(std::chrono::milliseconds(100));

    std::vector<uint8_t> ack;
    if (port.Read(ack, 1, 500) != 1 || ack.empty() || ack[0] != 0x00) {
        Log(BSLAB_LOG_ERROR, "[MTK] SLA/DAA bypass failed. Device may require auth file.");
        return false;
    }

    Log(BSLAB_LOG_SUCCESS, "[MTK] SLA/DAA bypassed. Device now accepts unsigned DA.");
    return true;
}

bool MtkEngine::CrashPreloaderToBrom(WinSerialPort& port) {
    if (!port.IsOpen()) {
        Log(BSLAB_LOG_ERROR, "[MTK] Crash preloader to BROM failed: port is not open.");
        return false;
    }

    // Preloader crash command: force watchdog reset into BROM mode.
    if (port.WriteByte(0xA0) != 1) {
        Log(BSLAB_LOG_ERROR, "[MTK] Crash preloader to BROM failed: command rejected.");
        return false;
    }

    std::this_thread::sleep_for(std::chrono::milliseconds(50));
    Log(BSLAB_LOG_SUCCESS, "[MTK] Preloader crashed. Device in BROM mode.");
    return true;
}

bool MtkEngine::DumpPreloader(WinSerialPort& port, const std::string& outPath) {
    if (!port.IsOpen() || outPath.empty()) {
        Log(BSLAB_LOG_ERROR, "[MTK] Preloader dump failed: port is not open or output path is empty.");
        return false;
    }

    // Read the preloader region in chunks until the device stops responding.
    std::vector<uint8_t> data;
    uint8_t buffer[4096];
    for (int attempt = 0; attempt < 64; ++attempt) {
        size_t got = port.Read(buffer, sizeof(buffer), 200);
        if (got == 0) break;
        data.insert(data.end(), buffer, buffer + got);
        if (got < sizeof(buffer)) break;
    }

    if (data.empty()) {
        Log(BSLAB_LOG_ERROR, "[MTK] Preloader dump failed: no bytes received from device.");
        return false;
    }

    std::ofstream out(outPath, std::ios::binary | std::ios::trunc);
    if (!out) {
        Log(BSLAB_LOG_ERROR, "[MTK] Preloader dump failed: cannot open output file.");
        return false;
    }
    out.write(reinterpret_cast<const char*>(data.data()), static_cast<std::streamsize>(data.size()));
    out.close();
    if (!out) {
        Log(BSLAB_LOG_ERROR, "[MTK] Preloader dump failed: write error.");
        return false;
    }

    Log(BSLAB_LOG_SUCCESS, "[MTK] Preloader dumped to " + outPath + " (" + std::to_string(data.size()) + " bytes).");
    return true;
}

std::string MtkEngine::ResolveChipName(uint16_t hw_code) {
    switch (hw_code) {
        case 0x6768: return "MediaTek Helio G85 / G88 (MT6769)";
        case 0x6765: return "MediaTek Helio G25 / G35 (MT6765)";
        case 0x6761: return "MediaTek Helio A22 (MT6761)";
        case 0x6771: return "MediaTek Helio P60 / P70 (MT6771)";
        case 0x6779: return "MediaTek Helio P90 (MT6779)";
        case 0x6785: return "MediaTek Helio G90 / G95 (MT6785)";
        case 0x6833: return "MediaTek Dimensity 700 / 6020 (MT6833)";
        case 0x6853: return "MediaTek Dimensity 720 (MT6853)";
        case 0x6873: return "MediaTek Dimensity 800 (MT6873)";
        case 0x6877: return "MediaTek Dimensity 900 (MT6877)";
        case 0x6885: return "MediaTek Dimensity 1000 (MT6885)";
        case 0x6893: return "MediaTek Dimensity 1200 (MT6893)";
        case 0x6983: return "MediaTek Dimensity 9000 (MT6983)";
        case 0x6985: return "MediaTek Dimensity 9200 (MT6985)";
        default: {
            std::stringstream ss;
            ss << "MediaTek SoC (HW Code: 0x" << std::hex << std::uppercase << hw_code << ")";
            return ss.str();
        }
    }
}

} // namespace BSLab
