#pragma once

#include "WinSerialPort.h"
#include "../include/BSLabCore.h"
#include <string>
#include <vector>
#include <cstdint>
#include <functional>

namespace BSLab {

// Standard MTK Protocol Opcodes
enum class MtkCmd : uint8_t {
    GET_HW_CODE     = 0xFD,
    GET_HW_SUB_CODE = 0xFC,
    GET_HW_VER      = 0xFB,
    GET_SW_VER      = 0xFA,
    READ16          = 0xA2,
    WRITE16         = 0xA1,
    READ32          = 0xD1,
    WRITE32         = 0xD0,
    JUMP_DA         = 0xD5,
    SEND_DA         = 0xD7,
    GET_TARGET_CONFIG = 0xD8
};

struct MtkChipInfo {
    uint16_t hw_code = 0;
    uint16_t hw_sub_code = 0;
    uint16_t hw_ver = 0;
    uint16_t sw_ver = 0;
    std::string chip_name;
};

class MtkEngine {
public:
    MtkEngine(BSLab_LogCallback log_cb = nullptr);
    ~MtkEngine();

    // High-speed Win32 handshake with sub-millisecond precision
    bool ConnectAndSync(const std::string& port_name, int timeout_ms, MtkChipInfo& out_info);

    // Read Hardware registers
    bool GetChipInfo(MtkChipInfo& out_info);

    // Direct Preloader / BROM Handshake Sequence
    bool Execute4PhaseHandshake(int max_retries = 25);

    // BROM handshake: send 0xA0, wait for 0x5F (inverted echo), with retry.
    bool Handshake(WinSerialPort& port, const std::string& port_name = "");

    // Detect V5 vs V6 protocol from BROM response.
    int DetectProtocolVersion(WinSerialPort& port);

    // Carbonara exploit: DA2 hash bypass.
    bool RunCarbonaraExploit(WinSerialPort& port, const std::vector<uint8_t>& modifiedDa2);

    // EMI/DRAM init after DA1 upload.
    bool InitEmiDram(WinSerialPort& port, const std::vector<uint8_t>& emi_data);

    // Module audit log.
    void RunAudit();

    // Send single MTK protocol command with 16-bit response
    bool SendCmd16(MtkCmd cmd, uint16_t& out_val);

    // Send 32-bit memory read/write
    bool Read32(uint32_t addr, uint32_t& out_val);
    bool Write32(uint32_t addr, uint32_t val);

    // Preloader-to-BROM Force Glitch Vector (Without Testpoint)
    bool ForceBromFromPreloader(const std::string& port_name);

    // BROM SLA/DAA bypass (Kamakiri-style): disable SLA/DAA so unsigned DA is accepted.
    bool BypassSlaDaa(WinSerialPort& port);

    // Crash preloader and force device into BROM mode.
    bool CrashPreloaderToBrom(WinSerialPort& port);

    // Dump preloader region to a file.
    bool DumpPreloader(WinSerialPort& port, const std::string& outPath);

    // Logging helper
    void Log(BSLab_LogLevel level, const std::string& msg);

    // Port handle
    WinSerialPort& GetPort() { return m_port; }

private:
    WinSerialPort m_port;
    BSLab_LogCallback m_log_cb;
    int m_protocol_version = 6;

    std::string ResolveChipName(uint16_t hw_code);
};

} // namespace BSLab
