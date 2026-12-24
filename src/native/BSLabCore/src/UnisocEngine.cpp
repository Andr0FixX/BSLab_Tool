#include "UnisocEngine.h"
#include "WinUsbBulkTransport.h"
#include "GptParser.h"
#include "UniversalUnpackerEngine.h"
#include <windows.h>
#include <algorithm>
#include <sstream>
#include <thread>
#include <chrono>
#include <cctype>
#include <ctime>
#include <filesystem>
#include <fstream>
#include <system_error>

namespace BSLab {

namespace {

std::string ToLowerAscii(std::string value) {
    std::transform(value.begin(), value.end(), value.begin(),
        [](unsigned char c) { return static_cast<char>(std::tolower(c)); });
    return value;
}

std::string Trim(const std::string& value) {
    const auto first = value.find_first_not_of(" \t\r\n");
    if (first == std::string::npos) return std::string();
    const auto last = value.find_last_not_of(" \t\r\n");
    return value.substr(first, last - first + 1);
}

std::vector<std::string> SplitCsv(const std::string& csv) {
    std::vector<std::string> out;
    std::stringstream ss(csv);
    std::string item;
    while (std::getline(ss, item, ',')) {
        const std::string trimmed = Trim(item);
        if (!trimmed.empty()) out.push_back(trimmed);
    }
    return out;
}

std::string JsonEscape(const std::string& value) {
    std::string out;
    out.reserve(value.size() + 8);
    for (char ch : value) {
        const unsigned char c = static_cast<unsigned char>(ch);
        switch (c) {
            case '"':  out += "\\\""; break;
            case '\\': out += "\\\\"; break;
            case '\n': out += "\\n"; break;
            case '\r': out += "\\r"; break;
            case '\t': out += "\\t"; break;
            default:
                if (c < 0x20) {
                    static const char* digits = "0123456789abcdef";
                    out += "\\u00";
                    out.push_back(digits[(c >> 4) & 0x0F]);
                    out.push_back(digits[c & 0x0F]);
                } else {
                    out.push_back(ch);
                }
                break;
        }
    }
    return out;
}

std::string HexLower(const std::vector<uint8_t>& bytes) {
    static const char* digits = "0123456789abcdef";
    std::string out;
    out.reserve(bytes.size() * 2);
    for (uint8_t b : bytes) {
        out.push_back(digits[(b >> 4) & 0x0F]);
        out.push_back(digits[b & 0x0F]);
    }
    return out;
}

std::string NowUtcIso() {
    const std::time_t now = std::time(nullptr);
    std::tm tmUtc{};
#if defined(_MSC_VER)
    gmtime_s(&tmUtc, &now);
#else
    const std::tm* tmp = std::gmtime(&now);
    if (tmp) tmUtc = *tmp;
#endif
    char buf[32] = {0};
    std::strftime(buf, sizeof(buf), "%Y-%m-%dT%H:%M:%SZ", &tmUtc);
    return std::string(buf);
}

// Hashes a file already written to disk. The device contents are never
// re-read here, so this only proves the local copy is intact.
bool HashFile(const std::string& path, uint64_t size, std::string& outHex, std::string& outError) {
    outHex.clear();
    outError.clear();

    if (size > (256ull * 1024ull * 1024ull)) {
        outError = "file too large for in-memory hashing";
        return false;
    }

    std::ifstream in(path, std::ios::binary);
    if (!in) {
        outError = "cannot reopen written file";
        return false;
    }

    std::vector<uint8_t> bytes(static_cast<size_t>(size));
    if (size > 0) {
        in.read(reinterpret_cast<char*>(bytes.data()), static_cast<std::streamsize>(size));
        if (static_cast<uint64_t>(in.gcount()) != size) {
            outError = "short read while hashing";
            return false;
        }
    }

    outHex = HexLower(UniversalUnpackerEngine::Sha256(bytes.data(), bytes.size()));
    return !outHex.empty();
}

const BSLab::SpdPartitionEntry* FindEntry(const std::vector<BSLab::SpdPartitionEntry>& table,
                                         const std::string& name) {
    const std::string wanted = ToLowerAscii(name);
    for (const auto& entry : table) {
        if (ToLowerAscii(entry.name) == wanted) return &entry;
    }
    return nullptr;
}

} // namespace

const std::vector<std::string>& UnisocEngine::DefaultSecurityPartitions() {
    static const std::vector<std::string> kDefaults = {
        "l_fixnv1", "l_fixnv2", "l_runtimenv1", "l_runtimenv2",
        "prodnv", "miscdata", "phasecheck"
    };
    return kDefaults;
}

UnisocEngine::UnisocEngine(LogCallback logger)
    : m_logger(std::move(logger)) {}

UnisocEngine::~UnisocEngine() {
    // Destructor owns the port: the worker that used it must already be gone.
    Abort();
    CloseTransports();
}

IBslTransport& UnisocEngine::Port() {
    if (m_usb && m_usb->IsOpen()) {
        return *m_usb;
    }
    return m_serial;
}

bool UnisocEngine::IsTransportOpen() const {
    if (m_usb && m_usb->IsOpen()) return true;
    return m_serial.IsOpen();
}

void UnisocEngine::CloseTransports() {
    if (m_usb && m_usb->IsOpen()) {
        m_usb->Close();
    }
    if (m_serial.IsOpen()) {
        m_serial.Close();
    }
}

bool UnisocEngine::OpenUsbBulk() {
    if (m_usb && m_usb->IsOpen()) return true;

    if (!WinUsbBulkTransport::IsDevicePresent()) {
        // Nothing to open. This is the normal case for older Unisoc chips that
        // really do speak serial, so it is an info line, not an error.
        Log(0, "[UNISOC] No USB device " + WinUsbBulkTransport::DeviceLabel() +
               " is present on WinUSB. Trying the COM port.");
        return false;
    }

    auto usb = std::make_unique<WinUsbBulkTransport>();
    std::string error;
    if (!usb->Open(&error)) {
        Log(4, "[UNISOC] Device " + WinUsbBulkTransport::DeviceLabel() +
               " was found, but WinUSB could not open it: " + error);
        Log(4, "WinUSB bulk transport unavailable. The device is not bound to WinUSB "
               "(install the official SPRD COM driver, or WinUSB via the Driver Doctor).");
        return false;
    }

    Log(2, "[UNISOC] Using USB bulk transport (libusb/WinUSB) for BROM handshake.");
    Log(0, "[UNISOC] Bulk endpoints: " + usb->EndpointSummary());
    if (usb->IsSuperSpeed()) {
        // Detection only: the tool cannot change the physical USB link.
        Log(3, "[UNISOC] USB 3 SuperSpeed link detected (1024-byte bulk packets). "
               "The tool cannot switch the USB port. Use a USB 2.0 port or a USB 2.0 hub if reads time out.");
    }
    m_usb = std::move(usb);
    return true;
}

void UnisocEngine::Log(int level, const std::string& msg) {
    if (m_logger) {
        m_logger(level, msg);
    }
}

void UnisocEngine::Abort() {
    // The UI calls this from another thread. Closing the port here would free the
    // handle under the running read/write and can crash the app, so this only sets
    // the flag. The worker closes the port itself at the next chunk or round.
    m_abortRequested.store(true);
    m_fdlActive.store(false);
}

std::unique_ptr<SpdFdlEngine> UnisocEngine::CreateFdl() {
    auto fdl = std::make_unique<SpdFdlEngine>(Port(), [this](int lvl, const std::string& msg) {
        Log(lvl, msg);
    });
    fdl->SetFrameCheck(m_fdlActive.load()
        ? SpdBslProtocol::FrameCheck::Checksum
        : SpdBslProtocol::FrameCheck::Crc16);
    fdl->SetAbortFlag(&m_abortRequested);
    return fdl;
}

std::vector<UnisocPortInfo> UnisocEngine::ScanPorts() {
    std::vector<UnisocPortInfo> devices;

    HKEY hKey;
    if (RegOpenKeyExA(HKEY_LOCAL_MACHINE, "HARDWARE\\DEVICEMAP\\SERIALCOMM", 0, KEY_READ, &hKey) == ERROR_SUCCESS) {
        char valueName[256];
        DWORD valLen = sizeof(valueName);
        char data[256];
        DWORD dataLen = sizeof(data);
        DWORD index = 0;

        while (RegEnumValueA(hKey, index, valueName, &valLen, nullptr, nullptr, reinterpret_cast<LPBYTE>(data), &dataLen) == ERROR_SUCCESS) {
            std::string portName(data, dataLen > 0 ? (data[dataLen - 1] == '\0' ? dataLen - 1 : dataLen) : 0);
            std::string regKey(valueName, valLen);

            std::string lowerKey = regKey;
            std::transform(lowerKey.begin(), lowerKey.end(), lowerKey.begin(), ::tolower);

            bool isSpd = (lowerKey.find("spd") != std::string::npos ||
                          lowerKey.find("sprd") != std::string::npos ||
                          lowerKey.find("spreadtrum") != std::string::npos ||
                          lowerKey.find("unisoc") != std::string::npos);

            std::string desc = isSpd ? "SPRD U2S Diag / Download Port" : "Serial Communication Port";
            devices.push_back({ portName, desc, regKey });

            valLen = sizeof(valueName);
            dataLen = sizeof(data);
            index++;
        }
        RegCloseKey(hKey);
    }

    return devices;
}

bool UnisocEngine::Connect(
    const std::string& portName,
    const std::string& pacPath,
    ProgressCallback progressCb,
    int baudRate
) {
    if (baudRate <= 0) baudRate = 115200;
    std::lock_guard<std::mutex> lock(m_mutex);
    m_abortRequested.store(false);
    m_fdlActive.store(false);

    CloseTransports();

    Log(0, "Connecting to Unisoc Port: " + portName + " at " + std::to_string(baudRate) + " baud...");

    // Transport order is fixed and reported: the official SPRD USB-serial driver
    // (usb2ser.sys) exposes the BROM as a COM port and is tried first. WinUSB bulk
    // (Zadig / libwdi) is the fallback for a BROM bound to WinUSB instead.
    //
    // 1) Official SPRD COM driver first.
    const bool comOpened = m_serial.Open(portName, static_cast<uint32_t>(baudRate));
    if (comOpened) {
        Log(2, "[UNISOC] Using the official SPRD COM driver port " + portName +
               " (usb2ser.sys). This is the preferred transport.");
        m_serial.SetDtr(true);
        m_serial.SetRts(true);
        std::this_thread::sleep_for(std::chrono::milliseconds(50));
    } else {
        Log(0, "[UNISOC] COM port " + portName + " could not be opened; trying the WinUSB bulk transport.");
        // 2) Fallback: WinUSB bulk endpoints.
        if (!OpenUsbBulk()) {
            Log(4, "Failed to open port: " + portName +
                   " (no SPRD COM port and no usable WinUSB device).");
            return false;
        }
    }

    Port().SetBaudRate(static_cast<uint32_t>(baudRate));
    Port().Purge();

    // 1. Trap BSL 0x7E sync frames
    Log(0, "Sending BSL Sync Frames (0x7E) to trap Unisoc Bootloader...");
    if (progressCb) progressCb(10, 0, "BROM", "Trapping 0x7E Sync Frames...");

    size_t syncBytes = 0;
    // The logger is passed through so the CVE-2022-38694 exploit lines reach the UI.
    if (!SpdBslProtocol::SyncDevice(Port(), 30, &syncBytes, baudRate,
                                    [this](int lvl, const std::string& msg) { Log(lvl, msg); },
                                    [this]() { return m_abortRequested.load(); })) {
        // An Abort is not a hardware failure: report it as a stop, not a timeout.
        if (m_abortRequested.load()) {
            Log(3, "Handshake stopped by user. The transport is now closed.");
            CloseTransports();
            return false;
        }
        if (syncBytes == 0) {
            // Nothing at all came back: this port is not talking the BSL protocol.
            Log(4, "BSL sync failed: the port sent ZERO bytes in about 7s. This is normally the "
                   "SPRD Diag port of a running Android, or a charge-only cable - not BootROM.");
            Log(4, "Power the phone off, hold Volume Down, then plug the USB cable in again.");
        } else {
            Log(4, "BSL 0x7E sync failed: " + std::to_string(syncBytes) +
                   " byte(s) came back, but none carried a 0x7E frame delimiter.");
        }
        CloseTransports();
        return false;
    }

    if (m_abortRequested.load()) {
        Log(3, "Aborted by user after the 0x7E ACK. No FDL was loaded.");
        CloseTransports();
        return false;
    }

    Log(2, "[SYNC] Unisoc BSL Handshake Trapped Successfully (0x7E ACK Received)!");

    // 2. Connect Command (BROM framing: CRC16 trailer)
    uint16_t respType = 0;
    std::vector<uint8_t> respPayload;
    if (!SpdBslProtocol::SendCommand(Port(), SpdBslProtocol::CMD_CONNECT, nullptr, 0, respType, respPayload, 4000)) {
        Log(3, "BSL Connect Command reported warning or no ACK.");
    }

    // 3. If PAC provided, extract and load FDL1 & FDL2
    if (!pacPath.empty()) {
        // Done with the BROM session: FDL1/FDL2 carry the rest of the flow.
        Log(0, "Parsing PAC Archive: " + pacPath + "...");
        SpdPacInfo pacInfo;
        std::string err;
        if (!SpdPacParser::Parse(pacPath, pacInfo, err)) {
            Log(4, "PAC Parse Error: " + err);
            CloseTransports();
            return false;
        }

        // Find FDL1 & FDL2
        const SpdPacPartition* fdl1Part = nullptr;
        const SpdPacPartition* fdl2Part = nullptr;

        for (const auto& p : pacInfo.partitions) {
            std::string lower = p.name;
            std::transform(lower.begin(), lower.end(), lower.begin(), ::tolower);
            if (lower.find("fdl1") != std::string::npos) fdl1Part = &p;
            if (lower.find("fdl2") != std::string::npos) fdl2Part = &p;
        }

        if (fdl1Part) {
            std::vector<uint8_t> fdl1Data;
            if (!SpdPacParser::ExtractPartition(pacPath, *fdl1Part, fdl1Data, err)) {
                Log(4, "Failed to extract FDL1: " + err);
                CloseTransports();
                return false;
            }
            if (progressCb) progressCb(30, 0, "FDL1", "Streaming FDL1 to RAM...");

            auto fdl = CreateFdl(); // BROM session: CRC16 trailer
            if (!fdl->LoadFdl(fdl1Data.data(), fdl1Data.size(), SpdFdlEngine::FDL1_ADDR_TIGER, "FDL1")) {
                Log(4, "FDL1 execution failed.");
                CloseTransports();
                return false;
            }
            // FDL1 is now executing: every later command needs the checksum trailer.
            m_fdlActive.store(true);
        }

        if (fdl2Part) {
            std::vector<uint8_t> fdl2Data;
            if (!SpdPacParser::ExtractPartition(pacPath, *fdl2Part, fdl2Data, err)) {
                Log(4, "Failed to extract FDL2: " + err);
                CloseTransports();
                return false;
            }
            if (progressCb) progressCb(60, 0, "FDL2", "Streaming FDL2 to RAM...");

            auto fdl = CreateFdl(); // FDL1 session: checksum trailer
            if (!fdl->LoadFdl(fdl2Data.data(), fdl2Data.size(), SpdFdlEngine::FDL2_ADDR_TIGER, "FDL2")) {
                Log(4, "FDL2 execution failed.");
                CloseTransports();
                return false;
            }
            m_fdlActive.store(true);
        }

        Log(2, "FDL1 & FDL2 Bootloader Active: Storage & Partition Engine Ready!");
    } else if (!m_standaloneFdl1Path.empty() || !m_standaloneFdl2Path.empty()) {
        // No PAC: use the standalone loader files the caller registered.
        if (!LoadStandaloneFdl(progressCb)) {
            CloseTransports();
            return false;
        }
    }

    if (progressCb) progressCb(100, 100, "CONNECT", "Connected & FDL Active [OK]");
    return true;
}

bool UnisocEngine::FlashFirmware(
    const std::string& portName,
    const std::string& pacPath,
    bool rebootAfter,
    ProgressCallback progressCb
) {
    return FlashSelected(portName, pacPath, "", rebootAfter, progressCb);
}

bool UnisocEngine::FlashSelected(
    const std::string& portName,
    const std::string& pacPath,
    const std::string& partitionsCsv,
    bool rebootAfter,
    ProgressCallback progressCb
) {
    std::vector<std::string> wanted;
    for (const auto& item : SplitCsv(partitionsCsv)) {
        wanted.push_back(ToLowerAscii(item));
    }

    if (!Connect(portName, pacPath, progressCb)) {
        return false;
    }

    SpdPacInfo pacInfo;
    std::string err;
    if (!SpdPacParser::Parse(pacPath, pacInfo, err)) {
        Log(4, "PAC Parse Error: " + err);
        return false;
    }

    auto isWanted = [&wanted](const std::string& lowerName) {
        if (wanted.empty()) return true;
        return std::find(wanted.begin(), wanted.end(), lowerName) != wanted.end();
    };

    auto fdl = CreateFdl();

    uint64_t totalBytes = 0;
    for (const auto& p : pacInfo.partitions) {
        std::string lower = p.name;
        std::transform(lower.begin(), lower.end(), lower.begin(), ::tolower);
        if (p.is_download && p.file_size > 0 && lower.find("fdl") == std::string::npos && isWanted(lower)) {
            totalBytes += p.file_size;
        }
    }

    uint64_t bytesWritten = 0;
    int writtenParts = 0;
    size_t skippedParts = 0;

    for (const auto& p : pacInfo.partitions) {
        if (m_abortRequested.load()) {
            Log(3, "Operation aborted by user.");
            return false;
        }

        std::string lower = p.name;
        std::transform(lower.begin(), lower.end(), lower.begin(), ::tolower);
        if (!p.is_download || p.file_size == 0 || lower.find("fdl") != std::string::npos) {
            continue;
        }

        if (!isWanted(lower)) {
            skippedParts++;
            Log(0, "Skipping unselected partition: " + p.name);
            if (progressCb) progressCb(0, 0, p.name.c_str(), "SKIPPED (not selected)");
            continue;
        }

        std::vector<uint8_t> partData;
        if (!SpdPacParser::ExtractPartition(pacPath, p, partData, err)) {
            Log(4, "Failed to extract partition " + p.name + ": " + err);
            return false;
        }

        bool ok = fdl->WritePartition(p.name, partData.data(), partData.size(), [&](float pct, const std::string& status) {
            if (progressCb) {
                int filePct = static_cast<int>(pct * 100.0f);
                uint64_t currentOverall = bytesWritten + static_cast<uint64_t>(pct * static_cast<float>(p.file_size));
                int overallPct = totalBytes > 0 ? static_cast<int>((currentOverall * 100) / totalBytes) : filePct;
                progressCb(overallPct, filePct, p.name.c_str(), status.c_str());
            }
        });

        if (!ok) {
            Log(4, "Write failed on partition " + p.name);
            return false;
        }

        bytesWritten += p.file_size;
        writtenParts++;
    }

    if (writtenParts == 0) {
        Log(4, "No downloadable partition matched the selection; nothing was written.");
        return false;
    }

    Log(2, "Unisoc flash finished: " + std::to_string(writtenParts) + " partition(s) written, " +
           std::to_string(skippedParts) + " skipped. FDL write ACKs only - no read-back verify.");

    if (rebootAfter) {
        fdl->RebootDevice();
    }

    if (progressCb) progressCb(100, 100, "PASS", "Flash commands ACKed (not read-back verified)");
    return true;
}

bool UnisocEngine::ResetFRP(
    const std::string& portName,
    const std::string& pacPath,
    ProgressCallback progressCb
) {
    if (!Connect(portName, pacPath, progressCb)) {
        return false;
    }

    auto fdl = CreateFdl();

    Log(0, "Executing 1-Click FRP Unlock for Unisoc Device...");
    std::string erased;
    auto eraseIfPresent = [&](const char* name) {
        if (fdl->ErasePartition(name)) {
            if (!erased.empty()) erased += ", ";
            erased += name;
            return true;
        }
        return false;
    };
    bool ok = eraseIfPresent("persist") | eraseIfPresent("misc") | eraseIfPresent("frp");

    if (ok) {
        Log(2, "[ACK] Erase command for " + erased +
               " was acknowledged by the device. Lock state was NOT read back - FRP state is UNVERIFIED.");
        fdl->RebootDevice();
        std::string frpMsg = "FRP erase ACKed (" + erased + ") - not read-back verified";
        if (progressCb) progressCb(100, 100, "FRP", frpMsg.c_str());
        return true;
    } else {
        Log(4, "[!] FRP Reset Failed: no erase command was acknowledged.");
        return false;
    }
}

bool UnisocEngine::FactoryReset(
    const std::string& portName,
    const std::string& pacPath,
    ProgressCallback progressCb
) {
    if (!Connect(portName, pacPath, progressCb)) {
        return false;
    }

    auto fdl = CreateFdl();

    Log(0, "Executing 1-Click Factory Reset for Unisoc Device...");
    std::string erased;
    auto eraseIfPresent = [&](const char* name) {
        if (fdl->ErasePartition(name)) {
            if (!erased.empty()) erased += ", ";
            erased += name;
            return true;
        }
        return false;
    };
    bool ok1 = eraseIfPresent("userdata");
    bool ok2 = eraseIfPresent("cache");

    if (ok1 || ok2) {
        Log(2, "[ACK] Erase command for " + erased +
               " was acknowledged by the device. Erase result was NOT read back - factory reset is UNVERIFIED.");
        fdl->RebootDevice();
        std::string resetMsg = "Factory reset erase ACKed (" + erased + ") - not read-back verified";
        if (progressCb) progressCb(100, 100, "RESET", resetMsg.c_str());
        return true;
    } else {
        Log(4, "[!] Factory Reset Failed: no erase command was acknowledged.");
        return false;
    }
}

bool UnisocEngine::SetStandaloneFdlPaths(
    const std::string& fdl1Path,
    const std::string& fdl2Path
) {
    std::lock_guard<std::mutex> lock(m_mutex);
    m_standaloneFdl1Path = Trim(fdl1Path);
    m_standaloneFdl2Path = Trim(fdl2Path);

    if (!m_standaloneFdl1Path.empty()) {
        Log(0, "Standalone FDL1 registered: " + m_standaloneFdl1Path);
    }
    if (!m_standaloneFdl2Path.empty()) {
        Log(0, "Standalone FDL2 registered: " + m_standaloneFdl2Path);
    }
    return true;
}

bool UnisocEngine::LoadStandaloneFdl(ProgressCallback progressCb) {
    auto readWholeFile = [](const std::string& path, std::vector<uint8_t>& outData, std::string& outError) {
        outData.clear();
        outError.clear();
        std::ifstream in(path, std::ios::binary | std::ios::ate);
        if (!in) {
            outError = "cannot open file";
            return false;
        }
        const std::streamoff size = in.tellg();
        if (size <= 0) {
            outError = "file is empty";
            return false;
        }
        in.seekg(0, std::ios::beg);
        outData.resize(static_cast<size_t>(size));
        in.read(reinterpret_cast<char*>(outData.data()), static_cast<std::streamsize>(size));
        if (static_cast<std::streamoff>(in.gcount()) != size) {
            outError = "short read";
            return false;
        }
        return true;
    };

    if (!m_standaloneFdl1Path.empty()) {
        std::vector<uint8_t> fdl1Data;
        std::string err;
        if (!readWholeFile(m_standaloneFdl1Path, fdl1Data, err)) {
            Log(4, "Standalone FDL1 not loaded (" + err + "): " + m_standaloneFdl1Path);
            return false;
        }
        Log(0, "Streaming standalone FDL1 to RAM: " + m_standaloneFdl1Path);
        if (progressCb) progressCb(30, 0, "FDL1", "Streaming FDL1 to RAM...");

        auto fdl = CreateFdl(); // BROM session: CRC16 trailer
        if (!fdl->LoadFdl(fdl1Data.data(), fdl1Data.size(), SpdFdlEngine::FDL1_ADDR_TIGER, "FDL1")) {
            Log(4, "Standalone FDL1 execution failed.");
            return false;
        }
        // FDL1 is now executing: every later command needs the checksum trailer.
        m_fdlActive.store(true);
    }

    if (!m_standaloneFdl2Path.empty()) {
        std::vector<uint8_t> fdl2Data;
        std::string err;
        if (!readWholeFile(m_standaloneFdl2Path, fdl2Data, err)) {
            Log(4, "Standalone FDL2 not loaded (" + err + "): " + m_standaloneFdl2Path);
            return false;
        }
        Log(0, "Streaming standalone FDL2 to RAM: " + m_standaloneFdl2Path);
        if (progressCb) progressCb(60, 0, "FDL2", "Streaming FDL2 to RAM...");

        auto fdl = CreateFdl(); // FDL1 session: checksum trailer
        if (!fdl->LoadFdl(fdl2Data.data(), fdl2Data.size(), SpdFdlEngine::FDL2_ADDR_TIGER, "FDL2")) {
            Log(4, "Standalone FDL2 execution failed.");
            return false;
        }
        m_fdlActive.store(true);
    }

    Log(2, "Standalone FDL1 & FDL2 Bootloader Active: Storage & Partition Engine Ready!");
    return true;
}

bool UnisocEngine::EnsureSession(
    const std::string& portName,
    const std::string& pacPath,
    ProgressCallback progressCb
) {
    if (IsTransportOpen() && m_fdlActive.load()) {
        Log(0, "Reusing the active FDL session on the already-open port.");
        return true;
    }
    return Connect(portName, pacPath, progressCb);
}

bool UnisocEngine::ErasePartition(
    const std::string& portName,
    const std::string& pacPath,
    const std::string& partitionName,
    ProgressCallback progressCb
) {
    if (partitionName.empty()) {
        Log(4, "Erase refused: no partition name given.");
        return false;
    }

    if (!EnsureSession(portName, pacPath, progressCb)) {
        return false;
    }

    auto fdl = CreateFdl();
    if (progressCb) progressCb(50, 50, partitionName.c_str(), "Erasing (CMD_ERASE_FLASH)...");

    const bool ok = fdl->ErasePartition(partitionName);
    if (progressCb) {
        progressCb(100, 100, partitionName.c_str(),
                   ok ? "Erase ACKed - content NOT read back" : "Erase failed");
    }
    return ok;
}

bool UnisocEngine::FlashPartition(
    const std::string& portName,
    const std::string& pacPath,
    const std::string& partitionName,
    const std::string& imagePath,
    ProgressCallback progressCb
) {
    if (partitionName.empty()) {
        Log(4, "Flash refused: no partition name given.");
        return false;
    }
    if (imagePath.empty()) {
        Log(4, "Flash refused: no image path given.");
        return false;
    }

    // Load the image before the session is opened, so a bad file never touches the device.
    std::ifstream imageFile(imagePath, std::ios::binary | std::ios::ate);
    if (!imageFile) {
        Log(4, "Flash refused: image could not be opened: " + imagePath);
        return false;
    }
    const std::streamoff imageSize = imageFile.tellg();
    if (imageSize <= 0) {
        Log(4, "Flash refused: image is empty: " + imagePath);
        return false;
    }

    std::vector<uint8_t> image(static_cast<size_t>(imageSize));
    imageFile.seekg(0, std::ios::beg);
    if (!imageFile.read(reinterpret_cast<char*>(image.data()), static_cast<std::streamsize>(imageSize))) {
        Log(4, "Flash refused: the whole image could not be read: " + imagePath);
        return false;
    }
    imageFile.close();

    if (!EnsureSession(portName, pacPath, progressCb)) {
        return false;
    }

    auto fdl = CreateFdl();

    // Reject an oversized image against the loader's own size when it reports one.
    std::vector<SpdPartitionEntry> table;
    if (fdl->ReadDevicePartitionTable(table)) {
        const SpdPartitionEntry* entry = FindEntry(table, partitionName);
        if (!entry) {
            Log(4, "Flash refused: partition '" + partitionName + "' is not in the table the loader reports.");
            return false;
        }
        if (entry->size > 0 && image.size() > entry->size) {
            Log(4, "Flash refused: image is " + std::to_string(image.size()) +
                   " bytes but partition '" + partitionName + "' is " + std::to_string(entry->size) + " bytes.");
            return false;
        }
        if (entry->size > 0 && image.size() < entry->size) {
            Log(3, "Image is " + std::to_string(image.size()) + " of " + std::to_string(entry->size) +
                   " bytes for '" + partitionName + "'; the rest of the partition keeps its old content.");
        }
    } else {
        Log(3, "Partition table not reported by the loader: image size vs partition size was not checked.");
    }

    Log(0, "Writing " + std::to_string(image.size()) + " bytes into '" + partitionName + "'...");

    const bool ok = fdl->WritePartition(partitionName, image.data(), image.size(),
        [&](float pct, const std::string& status) {
            if (progressCb) {
                const int pctInt = static_cast<int>(pct * 100.0f);
                progressCb(pctInt, pctInt, partitionName.c_str(), status.c_str());
            }
        });

    if (!ok) {
        Log(4, "Write failed on partition '" + partitionName + "'; the device reported no ACK.");
        if (progressCb) progressCb(0, 0, partitionName.c_str(), "Flash FAILED (no ACK)");
        return false;
    }

    Log(2, "[ACK] Write of '" + partitionName + "' was acknowledged. Content was NOT read back - UNVERIFIED.");
    if (progressCb) {
        progressCb(100, 100, partitionName.c_str(), "Flash ACKed - not read back");
    }
    return true;
}

bool UnisocEngine::ReadPartition(
    const std::string& portName,
    const std::string& pacPath,
    const std::string& partitionName,
    uint64_t expectedSize,
    const std::string& outFilePath,
    ProgressCallback progressCb
) {
    if (partitionName.empty() || outFilePath.empty()) {
        Log(4, "Read refused: partition name or output path is empty.");
        return false;
    }
    if (expectedSize == 0) {
        Log(4, "Read refused: the expected size of '" + partitionName +
               "' is unknown, so a complete read cannot be proven.");
        return false;
    }

    if (!EnsureSession(portName, pacPath, progressCb)) {
        return false;
    }

    auto fdl = CreateFdl();
    const bool ok = fdl->ReadPartition(partitionName, expectedSize, outFilePath,
        [&](float pct, const std::string& status) {
            if (progressCb) {
                const int pctInt = static_cast<int>(pct * 100.0f);
                progressCb(pctInt, pctInt, partitionName.c_str(), status.c_str());
            }
        });

    if (progressCb) {
        progressCb(100, 100, partitionName.c_str(),
                   ok ? "Read complete - byte count verified" : "Read failed - no file kept");
    }
    return ok;
}

bool UnisocEngine::ReadGPT(
    const std::string& portName,
    const std::string& pacPath,
    UnisocGptResult& outResult,
    ProgressCallback progressCb
) {
    outResult = UnisocGptResult{};

    if (!EnsureSession(portName, pacPath, progressCb)) {
        return false;
    }

    auto fdl = CreateFdl();
    if (progressCb) progressCb(40, 40, "GPT", "Querying device partition table (0x2D)...");

    std::vector<SpdPartitionEntry> table;
    const bool haveTable = fdl->ReadDevicePartitionTable(table);
    if (!haveTable) {
        Log(4, "Partition table query failed: no partition name/size list was reported by the loader.");
        return false;
    }

    // Prefer a real UEFI GPT: read the partition that literally holds it.
    static const char* kGptCandidates[] = { "gpt", "pgpt", "sgpt" };
    for (const char* candidate : kGptCandidates) {
        if (m_abortRequested.load()) {
            Log(3, "GPT read aborted by user.");
            return false;
        }

        const SpdPartitionEntry* entry = FindEntry(table, candidate);
        if (!entry) continue;

        if (entry->size < 17408ull || entry->size > (4ull * 1024ull * 1024ull)) {
            Log(3, "Partition '" + std::string(candidate) + "' is " + std::to_string(entry->size) +
                   " bytes, which is not a plausible GPT area; not read.");
            continue;
        }

        std::vector<uint8_t> buffer;
        if (!fdl->ReadPartitionToBuffer(candidate, entry->size, buffer)) {
            Log(3, "Could not read partition '" + std::string(candidate) + "'; continuing with the loader table.");
            continue;
        }

        for (uint32_t sectorSize : { 512u, 4096u }) {
            std::vector<GptPartition> parsed;
            if (!GptParser::Parse(buffer.data(), buffer.size(), parsed, sectorSize)) continue;

            outResult.from_uefi_gpt = true;
            outResult.source_partition = candidate;
            outResult.sector_size = sectorSize;
            outResult.partitions.clear();

            for (const auto& part : parsed) {
                UnisocPartitionInfo info;
                info.index = part.index;
                info.name = part.name;
                info.start_lba = part.start_lba;
                info.end_lba = part.end_lba;
                info.sector_count = part.sector_count;
                info.size_bytes = part.size_bytes;
                info.size_str = part.size_str;
                info.filesystem = "gpt";
                info.is_slot_a = part.is_slot_a;
                info.is_slot_b = part.is_slot_b;
                outResult.partitions.push_back(info);
            }

            outResult.notes = "UEFI GPT parsed from partition '" + std::string(candidate) +
                              "' (" + std::to_string(sectorSize) + "-byte sectors). Header/entry CRCs were not re-validated.";
            Log(2, "[+] UEFI GPT parsed from '" + std::string(candidate) + "': " +
                   std::to_string(outResult.partitions.size()) + " partition(s), " +
                   std::to_string(sectorSize) + "-byte sectors. LBAs come from the on-device GPT.");
            Log(3, "[UNVERIFIED] GPT header and entry-array CRC32 values were not checked by this build.");
            if (progressCb) progressCb(100, 100, "GPT", "UEFI GPT parsed");
            return true;
        }

        Log(3, "Bytes read from '" + std::string(candidate) + "' carried no valid 'EFI PART' header at LBA 1 or 8.");
    }

    // Fallback: the loader's own partition list. Names and sizes only - no LBA.
    outResult.from_uefi_gpt = false;
    outResult.source_partition.clear();
    outResult.sector_size = 0;
    outResult.partitions.clear();

    for (size_t i = 0; i < table.size(); ++i) {
        UnisocPartitionInfo info;
        info.index = static_cast<int>(i);
        info.name = table[i].name;
        info.start_lba = 0;
        info.end_lba = 0;
        info.sector_count = 0;
        info.size_bytes = table[i].size;
        info.size_str = GptParser::FormatSize(table[i].size);
        info.filesystem = "device-table";
        outResult.partitions.push_back(info);
    }

    outResult.notes = "No readable gpt/pgpt/sgpt partition: this is the loader's name+size table. "
                      "Start LBA / sector count are 0 because the loader exposed no LBA map.";
    Log(3, "[UNVERIFIED] No UEFI GPT could be read. Showing the loader's name+size table only - "
           "every LBA is left 0 and no sector map was invented.");
    if (progressCb) progressCb(100, 100, "GPT", "Loader table only (no LBAs)");
    return !outResult.partitions.empty();
}

bool UnisocEngine::BackupSecurity(
    const std::string& portName,
    const std::string& pacPath,
    const std::string& outDir,
    const std::string& partitionsCsv,
    std::string& outManifestJson,
    ProgressCallback progressCb
) {
    outManifestJson.clear();

    if (outDir.empty()) {
        Log(4, "Security backup refused: no output directory given.");
        return false;
    }

    std::vector<std::string> wanted = SplitCsv(partitionsCsv);
    if (wanted.empty()) {
        wanted = DefaultSecurityPartitions();
    }

    if (!EnsureSession(portName, pacPath, progressCb)) {
        return false;
    }

    auto fdl = CreateFdl();

    if (progressCb) progressCb(20, 20, "NV", "Reading device partition table...");
    std::vector<SpdPartitionEntry> table;
    const bool haveTable = fdl->ReadDevicePartitionTable(table);
    if (!haveTable) {
        Log(3, "Device partition table unavailable: sizes are unknown, so no NV partition can be read or proven.");
    }

    std::error_code ec;
    std::filesystem::create_directories(outDir, ec);
    if (ec) {
        Log(4, "Cannot create backup directory '" + outDir + "': " + ec.message());
        return false;
    }

    struct Row {
        std::string name;
        std::string status;
        uint64_t bytes = 0;
        std::string sha256;
        std::string file;
        std::string detail;
    };

    std::vector<Row> rows;
    int verified = 0;
    int failed = 0;
    int notPresent = 0;
    int unknownSize = 0;
    int aborted = 0;

    for (size_t i = 0; i < wanted.size(); ++i) {
        const std::string& name = wanted[i];

        if (m_abortRequested.load()) {
            rows.push_back({ name, "ABORTED", 0, "", "", "operation aborted before this partition was attempted" });
            aborted++;
            continue;
        }

        const SpdPartitionEntry* entry = haveTable ? FindEntry(table, name) : nullptr;

        if (!haveTable) {
            rows.push_back({ name, "SIZE_UNKNOWN", 0, "", "", "no device partition table, so the size is unknown" });
            unknownSize++;
            Log(4, "Skipped '" + name + "': its size is unknown, and a guessed size is not accepted.");
            continue;
        }
        if (!entry) {
            rows.push_back({ name, "NOT_PRESENT", 0, "", "", "not reported by the loader" });
            notPresent++;
            Log(0, "'" + name + "' is not present on this device; skipped.");
            continue;
        }
        if (entry->size == 0) {
            rows.push_back({ name, "EMPTY_SIZE", 0, "", "", "loader reported size 0" });
            Log(3, "'" + name + "' was reported with size 0; nothing to read.");
            continue;
        }

        const std::string filePath = (std::filesystem::path(outDir) / (name + ".img")).string();
        const float base = static_cast<float>(i) / static_cast<float>(wanted.size());

        Log(0, "Backing up '" + name + "' (" + std::to_string(entry->size) + " bytes)...");
        const bool ok = fdl->ReadPartition(name, entry->size, filePath,
            [&](float pct, const std::string& status) {
                if (progressCb) {
                    const int overall = static_cast<int>(((base + (pct / static_cast<float>(wanted.size()))) * 80.0f)) + 20;
                    progressCb(std::min(overall, 99), static_cast<int>(pct * 100.0f), name.c_str(), status.c_str());
                }
            });

        if (!ok) {
            rows.push_back({ name, "READ_FAILED", 0, "", "", "streamed bytes were discarded; no file kept" });
            failed++;
            continue;
        }

        std::string sha;
        std::string hashError;
        const bool hashed = HashFile(filePath, entry->size, sha, hashError);
        rows.push_back({
            name,
            hashed ? "FILE_READ_VERIFIED" : "READ_OK_HASH_FAILED",
            entry->size,
            sha,
            (std::filesystem::path(outDir) / (name + ".img")).filename().string(),
            hashed ? "local file re-read and hashed" : ("hash failed: " + hashError)
        });

        if (hashed) {
            verified++;
            Log(2, "[+] '" + name + "' backed up (" + std::to_string(entry->size) + " bytes), SHA-256 " + sha);
        } else {
            failed++;
            Log(4, "'" + name + "' was read and written, but its local hash failed: " + hashError);
        }
    }

    // Manifest: written even for partial results so the outcome is auditable.
    std::ostringstream json;
    json << "{\n";
    json << "  \"tool\": \"BSLab Unisoc Security Backup\",\n";
    json << "  \"generated_utc\": \"" << NowUtcIso() << "\",\n";
    json << "  \"output_dir\": \"" << JsonEscape(outDir) << "\",\n";
    json << "  \"frame_check\": \"checksum (FDL)\",\n";
    json << "  \"partition_table\": \"" << (haveTable ? "device_table_name_size" : "unavailable") << "\",\n";
    json << "  \"summary\": { \"requested\": " << wanted.size()
         << ", \"file_read_verified\": " << verified
         << ", \"failed\": " << failed
         << ", \"not_present\": " << notPresent
         << ", \"size_unknown\": " << unknownSize
         << ", \"aborted\": " << aborted << " },\n";
    json << "  \"entries\": [\n";
    for (size_t i = 0; i < rows.size(); ++i) {
        const auto& row = rows[i];
        json << "    { \"name\": \"" << JsonEscape(row.name) << "\","
             << " \"status\": \"" << JsonEscape(row.status) << "\","
             << " \"bytes\": " << row.bytes << ","
             << " \"sha256\": \"" << JsonEscape(row.sha256) << "\","
             << " \"file\": \"" << JsonEscape(row.file) << "\","
             << " \"detail\": \"" << JsonEscape(row.detail) << "\" }"
             << (i + 1 < rows.size() ? "," : "") << "\n";
    }
    json << "  ],\n";
    json << "  \"verification\": \"Backed-up files were re-read from disk and hashed. The device partition contents were not re-read, so the device-side copy is not verified.\"\n";
    json << "}\n";

    outManifestJson = json.str();

    const std::string manifestPath = (std::filesystem::path(outDir) / "backup_manifest.json").string();
    std::ofstream manifest(manifestPath, std::ios::binary | std::ios::trunc);
    if (!manifest) {
        Log(4, "Backup files were written but the manifest could not be created at " + manifestPath + ".");
        return false;
    }
    manifest << outManifestJson;
    manifest.flush();
    const bool manifestOk = manifest.good();
    manifest.close();
    if (!manifestOk) {
        Log(4, "Manifest write to " + manifestPath + " did not complete cleanly.");
        return false;
    }

    Log(2, "[ACK] Security backup: " + std::to_string(verified) + " partition(s) read and hashed, " +
           std::to_string(failed) + " failed, " + std::to_string(notPresent) + " not present, " +
           std::to_string(unknownSize) + " unknown size, " + std::to_string(aborted) + " aborted.");
    Log(2, "Manifest: " + manifestPath);
    Log(3, "[UNVERIFIED] Device-side contents were not re-read: this proves the files were read "
           "completely and are intact locally, not that the phone matches them.");

    if (progressCb) {
        progressCb(100, 100, "BACKUP",
                   (failed == 0 && aborted == 0 && verified > 0)
                       ? "Backup complete (files hashed, device not re-read)"
                       : "Backup PARTIAL - see manifest");
    }

    return failed == 0 && aborted == 0 && verified > 0;
}

bool UnisocEngine::Reboot(const std::string& portName) {
    if (IsTransportOpen()) {
        return CreateFdl()->RebootDevice();
    }

    if (OpenUsbBulk()) {
        return CreateFdl()->RebootDevice();
    }

    if (!m_serial.Open(portName, 115200)) return false;
    Log(2, "[UNISOC] Using COM serial fallback.");
    auto fdl = CreateFdl();
    const bool ok = fdl->RebootDevice();
    CloseTransports();
    return ok;
}

} // namespace BSLab
