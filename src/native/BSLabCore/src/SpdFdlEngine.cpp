#include "SpdFdlEngine.h"
#include "SpdBslProtocol.h"
#include <chrono>
#include <thread>
#include <algorithm>
#include <cctype>
#include <filesystem>
#include <fstream>
#include <system_error>
#include <utility>

namespace BSLab {

namespace {
constexpr uint32_t READ_MIDST_CHUNK = 0x8000; // 32 KiB requested per READ_MIDST
constexpr size_t   PARTITION_RECORD_SIZE = 76; // name[72 UTF-16LE] + size[4 LE]

std::string ToLower(std::string value) {
    std::transform(value.begin(), value.end(), value.begin(),
        [](unsigned char c) { return static_cast<char>(std::tolower(c)); });
    return value;
}
} // namespace

SpdFdlEngine::SpdFdlEngine(IBslTransport& serialPort, LogCallback logger)
    : m_port(serialPort), m_logger(std::move(logger)) {}

void SpdFdlEngine::Log(int level, const std::string& msg) {
    if (m_logger) {
        m_logger(level, msg);
    }
}

void SpdFdlEngine::SetFrameCheck(SpdBslProtocol::FrameCheck mode) {
    m_checkMode = mode;
}

SpdBslProtocol::FrameCheck SpdFdlEngine::GetFrameCheck() const {
    return m_checkMode;
}

void SpdFdlEngine::SetAbortFlag(const std::atomic<bool>* abortFlag) {
    m_abortFlag = abortFlag;
}

void SpdFdlEngine::RequestAbort() {
    m_abortRequested.store(true);
}

bool SpdFdlEngine::IsAborted() const {
    if (m_abortRequested.load()) return true;
    return m_abortFlag && m_abortFlag->load();
}

std::string SpdFdlEngine::Hex16(uint16_t value) {
    static const char* digits = "0123456789ABCDEF";
    std::string out;
    out.push_back(digits[(value >> 12) & 0x0F]);
    out.push_back(digits[(value >> 8) & 0x0F]);
    out.push_back(digits[(value >> 4) & 0x0F]);
    out.push_back(digits[value & 0x0F]);
    return out;
}

void SpdFdlEngine::AppendLe32(std::vector<uint8_t>& out, uint32_t value) {
    out.push_back(static_cast<uint8_t>(value & 0xFF));
    out.push_back(static_cast<uint8_t>((value >> 8) & 0xFF));
    out.push_back(static_cast<uint8_t>((value >> 16) & 0xFF));
    out.push_back(static_cast<uint8_t>((value >> 24) & 0xFF));
}

std::vector<uint8_t> SpdFdlEngine::EncodePartitionName(const std::string& name) {
    // The loader expects a fixed 72-byte field: up to 35 UTF-16LE characters
    // plus a NUL terminator, zero padded.
    std::vector<uint8_t> out;
    out.reserve(72);
    const size_t maxChars = 35;
    for (size_t i = 0; i < name.size() && i < maxChars; ++i) {
        out.push_back(static_cast<uint8_t>(name[i] & 0xFF));
        out.push_back(0x00);
    }
    out.resize(72, 0x00);
    return out;
}

bool SpdFdlEngine::SendFdl(
    uint16_t cmdType,
    const uint8_t* payload,
    size_t payloadLen,
    uint16_t& outRespType,
    std::vector<uint8_t>& outRespPayload,
    uint32_t timeoutMs
) {
    return SpdBslProtocol::Transact(
        m_port, cmdType, payload, payloadLen, outRespType, outRespPayload, timeoutMs, m_checkMode);
}

bool SpdFdlEngine::LoadFdl(
    const uint8_t* fdlData,
    size_t fdlSize,
    uint32_t loadAddr,
    const std::string& fdlName,
    ProgressCallback progressCb
) {
    if (!fdlData || fdlSize == 0 || !m_port.IsOpen()) {
        Log(4, fdlName + " Load Error: empty data or the transport is closed.");
        return false;
    }

    // FDL1 runs in BROM, which only speaks the CRC16 trailer.
    if (ToLower(fdlName).find("fdl1") != std::string::npos) {
        m_checkMode = SpdBslProtocol::FrameCheck::Crc16;
    }

    Log(0, "Initiating " + fdlName + " Transfer (" + std::to_string(fdlSize) + " bytes at RAM: 0x" + std::to_string(loadAddr) + ")...");

    // 1. START DATA: [addr: uint32 BE, length: uint32 BE]
    uint8_t startPayload[8];
    startPayload[0] = static_cast<uint8_t>((loadAddr >> 24) & 0xFF);
    startPayload[1] = static_cast<uint8_t>((loadAddr >> 16) & 0xFF);
    startPayload[2] = static_cast<uint8_t>((loadAddr >> 8) & 0xFF);
    startPayload[3] = static_cast<uint8_t>(loadAddr & 0xFF);

    startPayload[4] = static_cast<uint8_t>((fdlSize >> 24) & 0xFF);
    startPayload[5] = static_cast<uint8_t>((fdlSize >> 16) & 0xFF);
    startPayload[6] = static_cast<uint8_t>((fdlSize >> 8) & 0xFF);
    startPayload[7] = static_cast<uint8_t>(fdlSize & 0xFF);

    uint16_t respType = 0;
    std::vector<uint8_t> respPayload;
    if (!SendFdl(SpdBslProtocol::CMD_START_DATA, startPayload, 8, respType, respPayload, 5000) ||
        respType != SpdBslProtocol::REP_ACK) {
        Log(4, fdlName + " Start Data rejected by device.");
        return false;
    }

    // 2. MID DATA: send chunks
    size_t offset = 0;
    while (offset < fdlSize) {
        if (IsAborted()) {
            Log(3, fdlName + " transfer aborted by user at offset " + std::to_string(offset) + ".");
            return false;
        }

        size_t chunkSize = std::min<size_t>(FDL_CHUNK_SIZE, fdlSize - offset);
        if (!SendFdl(SpdBslProtocol::CMD_MID_DATA, fdlData + offset, chunkSize, respType, respPayload, 4000) ||
            respType != SpdBslProtocol::REP_ACK) {
            Log(4, "Error streaming " + fdlName + " chunk at offset " + std::to_string(offset));
            return false;
        }

        offset += chunkSize;
        if (progressCb) {
            float pct = static_cast<float>(offset) / static_cast<float>(fdlSize);
            progressCb(pct, "Streaming " + fdlName + " to RAM...");
        }
    }

    // 3. END DATA
    if (!SendFdl(SpdBslProtocol::CMD_END_DATA, nullptr, 0, respType, respPayload, 4000) ||
        respType != SpdBslProtocol::REP_ACK) {
        Log(4, fdlName + " End Data rejected.");
        return false;
    }

    // 4. EXEC DATA: Execute FDL in RAM
    Log(0, "Executing " + fdlName + " in target RAM...");
    if (SendFdl(SpdBslProtocol::CMD_EXEC_DATA, nullptr, 0, respType, respPayload, 5000) &&
        respType == SpdBslProtocol::REP_ACK) {
        Log(2, "[+] [ACK] " + fdlName + " EXEC_DATA accepted by the loader. The loader's runtime state is not read back.");
        std::this_thread::sleep_for(std::chrono::milliseconds(300));

        // Once FDL1 runs, the download agent expects the checksum trailer.
        if (ToLower(fdlName).find("fdl1") != std::string::npos) {
            m_checkMode = SpdBslProtocol::FrameCheck::Checksum;
        }
        return true;
    } else {
        Log(3, fdlName + " Exec Data reported warning.");
        return false;
    }
}

std::string SpdFdlEngine::ReadChipInfo() {
    if (!m_port.IsOpen()) {
        Log(4, "Chip type query skipped: the BSL transport is not open.");
        return std::string();
    }

    uint16_t respType = 0;
    std::vector<uint8_t> respPayload;
    if (!SendFdl(SpdBslProtocol::CMD_READ_CHIP_TYPE, nullptr, 0, respType, respPayload, 3000)) {
        Log(4, "Chip type query failed: no verified READ_CHIP_TYPE reply (timeout or frame/checksum error).");
        return std::string();
    }

    if (respType != SpdBslProtocol::REP_READ_CHIP_TYPE && respType != SpdBslProtocol::REP_ACK) {
        Log(4, "Chip type query refused by the loader (reply 0x" + Hex16(respType) + ").");
        return std::string();
    }

    std::string chip;
    for (uint8_t b : respPayload) {
        if (b >= 0x20 && b < 0x7F) chip.push_back(static_cast<char>(b));
    }

    if (chip.empty()) {
        Log(4, "Chip type reply (0x" + Hex16(respType) + ", " + std::to_string(respPayload.size()) +
               " bytes) contained no printable text. Chip model is UNKNOWN - not guessed.");
        return std::string();
    }

    Log(2, "[ACK] Loader reported chip type: " + chip);
    return chip;
}

bool SpdFdlEngine::ErasePartition(const std::string& partitionName) {
    if (partitionName.empty()) {
        Log(4, "Erase request rejected: empty partition name.");
        return false;
    }

    Log(0, "Erasing Unisoc partition '" + partitionName + "'...");

    // CMD_ERASE_FLASH payload: name[72 UTF-16LE] + size[4 LE] (0 = whole partition)
    std::vector<uint8_t> payload = EncodePartitionName(partitionName);
    AppendLe32(payload, 0);

    uint16_t respType = 0;
    std::vector<uint8_t> respPayload;
    if (SendFdl(SpdBslProtocol::CMD_ERASE_FLASH, payload.data(), payload.size(), respType, respPayload, 8000) &&
        respType == SpdBslProtocol::REP_ACK) {
        Log(2, "[+] [ACK] Erase of '" + partitionName + "' accepted by the loader. Partition content is NOT read back - verify on the device.");
        return true;
    }

    Log(4, "[!] Failed to erase partition '" + partitionName + "' (reply 0x" + Hex16(respType) + ").");
    return false;
}

bool SpdFdlEngine::WritePartition(
    const std::string& partitionName,
    const uint8_t* data,
    size_t length,
    ProgressCallback progressCb
) {
    if (!data || length == 0) return false;
    if (partitionName.empty()) {
        Log(4, "Write request rejected: empty partition name.");
        return false;
    }

    Log(0, "Writing partition '" + partitionName + "' (" + std::to_string(length) + " bytes)...");

    // Partition write init packet: name[72 UTF-16LE] + size[4 LE]
    std::vector<uint8_t> initPayload = EncodePartitionName(partitionName);
    AppendLe32(initPayload, static_cast<uint32_t>(length));

    uint16_t respType = 0;
    std::vector<uint8_t> respPayload;
    if (!SendFdl(SpdBslProtocol::CMD_START_DATA, initPayload.data(), initPayload.size(), respType, respPayload, 5000) ||
        respType != SpdBslProtocol::REP_ACK) {
        Log(4, "Partition write start failed for " + partitionName);
        return false;
    }

    size_t offset = 0;
    while (offset < length) {
        if (IsAborted()) {
            Log(3, "Write of '" + partitionName + "' aborted by user at offset " + std::to_string(offset) + ".");
            return false;
        }

        size_t chunkSize = std::min<size_t>(FDL_CHUNK_SIZE, length - offset);
        if (!SendFdl(SpdBslProtocol::CMD_MID_DATA, data + offset, chunkSize, respType, respPayload, 4000) ||
            respType != SpdBslProtocol::REP_ACK) {
            Log(4, "Partition write failed at offset " + std::to_string(offset));
            return false;
        }

        offset += chunkSize;
        if (progressCb) {
            float pct = static_cast<float>(offset) / static_cast<float>(length);
            progressCb(pct, "Writing " + partitionName + "...");
        }
    }

    if (!SendFdl(SpdBslProtocol::CMD_END_DATA, nullptr, 0, respType, respPayload, 4000) ||
        respType != SpdBslProtocol::REP_ACK) {
        Log(4, "Partition write end failed for " + partitionName);
        return false;
    }

    Log(2, "[+] [ACK] Write of '" + partitionName + "' accepted by the loader. Contents are NOT read back - verify on the device.");
    return true;
}

bool SpdFdlEngine::RebootDevice() {
    Log(0, "Dispatching Normal Reset / Reboot to Unisoc device...");
    uint16_t respType = 0;
    std::vector<uint8_t> respPayload;
    return SendFdl(SpdBslProtocol::CMD_NORMAL_RESET, nullptr, 0, respType, respPayload, 2000) &&
           respType == SpdBslProtocol::REP_ACK;
}

bool SpdFdlEngine::ReadDevicePartitionTable(std::vector<SpdPartitionEntry>& outPartitions) {
    outPartitions.clear();

    if (!m_port.IsOpen()) {
        Log(4, "Partition table query skipped: the BSL transport is not open.");
        return false;
    }

    Log(0, "Querying device partition table via READ_PARTITION (0x2D)...");

    uint16_t respType = 0;
    std::vector<uint8_t> respPayload;
    if (!SendFdl(SpdBslProtocol::CMD_READ_PARTITION, nullptr, 0, respType, respPayload, 6000)) {
        Log(4, "Partition table query failed: no verified READ_PARTITION reply (timeout or frame/checksum error).");
        return false;
    }

    if (respType == SpdBslProtocol::REP_INCOMPATIBLE_PARTITION) {
        Log(4, "Loader reported the partition table format as incompatible (0x96).");
        return false;
    }
    if (respType == SpdBslProtocol::REP_UNSUPPORTED_COMMAND) {
        Log(4, "Loader does not support READ_PARTITION (0xFE).");
        return false;
    }
    // Some FDL2 builds answer READ_PARTITION with a plain ACK (0x80) that still
    // carries the 76-byte records, so accept that form too.
    const bool ackWithRecords = respType == SpdBslProtocol::REP_ACK &&
                                !respPayload.empty() &&
                                respPayload.size() % PARTITION_RECORD_SIZE == 0;

    if (respType != SpdBslProtocol::REP_READ_PARTITION && !ackWithRecords) {
        Log(4, "Unexpected reply 0x" + Hex16(respType) + " to READ_PARTITION (" +
               std::to_string(respPayload.size()) + " byte payload).");
        return false;
    }

    if (ackWithRecords) {
        Log(3, "Loader answered READ_PARTITION with ACK 0x80 plus " +
               std::to_string(respPayload.size() / PARTITION_RECORD_SIZE) +
               " partition record(s); parsed as a table reply.");
    }

    const size_t recordCount = respPayload.size() / PARTITION_RECORD_SIZE;
    if (recordCount == 0) {
        Log(4, "READ_PARTITION reply carried " + std::to_string(respPayload.size()) +
               " bytes - not enough for one 76-byte record.");
        return false;
    }
    if (respPayload.size() % PARTITION_RECORD_SIZE != 0) {
        Log(3, "Trailing " + std::to_string(respPayload.size() % PARTITION_RECORD_SIZE) +
               " byte(s) after the last partition record were ignored.");
    }

    for (size_t rec = 0; rec < recordCount; ++rec) {
        const uint8_t* base = respPayload.data() + (rec * PARTITION_RECORD_SIZE);

        std::string name;
        for (size_t i = 0; i + 1 < 72; i += 2) {
            const uint16_t ch = static_cast<uint16_t>(base[i]) | (static_cast<uint16_t>(base[i + 1]) << 8);
            if (ch == 0) break;
            if (ch < 0x20 || ch > 0x7E) {
                // Non-ASCII name: keep it out of the printable report but do not invent text.
                continue;
            }
            name.push_back(static_cast<char>(ch));
        }

        if (name.empty()) continue;

        const uint32_t size = static_cast<uint32_t>(base[72]) |
                              (static_cast<uint32_t>(base[73]) << 8) |
                              (static_cast<uint32_t>(base[74]) << 16) |
                              (static_cast<uint32_t>(base[75]) << 24);

        outPartitions.push_back({name, static_cast<uint64_t>(size)});
    }

    if (outPartitions.empty()) {
        Log(4, "READ_PARTITION reply contained no named partition record.");
        return false;
    }

    Log(2, "[ACK] Loader reported " + std::to_string(outPartitions.size()) +
           " partition(s) (name + size only - no LBA map).");
    return true;
}

bool SpdFdlEngine::ReadPartitionStream(
    const std::string& partitionName,
    uint64_t expectedSize,
    ProgressCallback progressCb,
    const std::function<bool(const uint8_t*, size_t)>& sink
) {
    if (partitionName.empty()) {
        Log(4, "Read request rejected: empty partition name.");
        return false;
    }
    if (expectedSize == 0) {
        Log(4, "Read of '" + partitionName + "' rejected: the expected size is unknown, so a complete read cannot be proven.");
        return false;
    }
    if (expectedSize > 0xFFFFFFFFull) {
        Log(4, "Read of '" + partitionName + "' rejected: " + std::to_string(expectedSize) +
               " bytes exceeds the 32-bit READ_MIDST offset limit.");
        return false;
    }
    if (!m_port.IsOpen()) {
        Log(4, "Read of '" + partitionName + "' rejected: the BSL transport is not open.");
        return false;
    }

    Log(0, "Reading partition '" + partitionName + "' (" + std::to_string(expectedSize) +
           " bytes) via READ_START/READ_MIDST...");

    // READ_START payload: name[72 UTF-16LE] + size[4 LE] (0 = device default)
    std::vector<uint8_t> startPayload = EncodePartitionName(partitionName);
    AppendLe32(startPayload, 0);

    uint16_t respType = 0;
    std::vector<uint8_t> respPayload;
    if (!SendFdl(SpdBslProtocol::CMD_READ_START, startPayload.data(), startPayload.size(), respType, respPayload, 6000) ||
        respType != SpdBslProtocol::REP_ACK) {
        Log(4, "READ_START for '" + partitionName + "' was not acknowledged (reply 0x" + Hex16(respType) + ").");
        return false;
    }

    uint64_t received = 0;
    while (received < expectedSize) {
        if (IsAborted()) {
            Log(3, "Read of '" + partitionName + "' aborted by user after " +
                   std::to_string(received) + " of " + std::to_string(expectedSize) + " bytes.");
            return false;
        }

        const uint32_t want = static_cast<uint32_t>(
            std::min<uint64_t>(READ_MIDST_CHUNK, expectedSize - received));

        std::vector<uint8_t> midPayload;
        midPayload.reserve(8);
        AppendLe32(midPayload, want);
        AppendLe32(midPayload, static_cast<uint32_t>(received));

        respType = 0;
        respPayload.clear();
        if (!SendFdl(SpdBslProtocol::CMD_READ_MIDST, midPayload.data(), midPayload.size(), respType, respPayload, 8000)) {
            Log(4, "READ_MIDST at offset " + std::to_string(received) +
                   " failed: no verified reply (timeout or frame/checksum error).");
            return false;
        }

        if (respType == SpdBslProtocol::REP_INCOMPATIBLE_PARTITION) {
            Log(4, "Loader reported the partition/offset as incompatible (0x96) at offset " + std::to_string(received) + ".");
            return false;
        }
        if (respType == SpdBslProtocol::REP_UNSUPPORTED_COMMAND) {
            Log(4, "Loader does not support READ_MIDST (0xFE) at offset " + std::to_string(received) + ".");
            return false;
        }
        if (respType == SpdBslProtocol::REP_OPERATION_FAILED) {
            Log(4, "Loader reported the read as failed (0x84) at offset " + std::to_string(received) + ".");
            return false;
        }
        if (respType != SpdBslProtocol::REP_READ_FLASH) {
            Log(4, "Unexpected reply 0x" + Hex16(respType) + " to READ_MIDST at offset " + std::to_string(received) + ".");
            return false;
        }
        if (respPayload.empty()) {
            Log(4, "Loader returned an empty READ_FLASH payload at offset " + std::to_string(received) + ".");
            return false;
        }
        if (static_cast<uint64_t>(respPayload.size()) > (expectedSize - received)) {
            Log(4, "Loader returned " + std::to_string(respPayload.size()) + " bytes at offset " +
                   std::to_string(received) + ", more than the " + std::to_string(expectedSize) +
                   " bytes expected in total.");
            return false;
        }
        if (!sink(respPayload.data(), respPayload.size())) {
            Log(4, "Storing read data failed at offset " + std::to_string(received) + ".");
            return false;
        }

        received += respPayload.size();
        if (progressCb) {
            float pct = static_cast<float>(static_cast<double>(received) / static_cast<double>(expectedSize));
            progressCb(pct, "Reading " + partitionName + "...");
        }
    }

    if (received != expectedSize) {
        Log(4, "Read of '" + partitionName + "' ended at " + std::to_string(received) +
               " of " + std::to_string(expectedSize) + " bytes.");
        return false;
    }

    respType = 0;
    respPayload.clear();
    if (!SendFdl(SpdBslProtocol::CMD_READ_END, nullptr, 0, respType, respPayload, 5000) ||
        respType != SpdBslProtocol::REP_ACK) {
        Log(4, "READ_END for '" + partitionName + "' was not acknowledged (reply 0x" + Hex16(respType) + ").");
        return false;
    }

    Log(2, "[ACK] Read of '" + partitionName + "' completed: " + std::to_string(received) +
           " bytes, READ_END acknowledged.");
    return true;
}

bool SpdFdlEngine::ReadPartition(
    const std::string& partitionName,
    uint64_t expectedSize,
    const std::string& outFilePath,
    ProgressCallback progressCb
) {
    if (outFilePath.empty()) {
        Log(4, "Read of '" + partitionName + "' rejected: no output file path given.");
        return false;
    }

    const std::string partialPath = outFilePath + ".partial";
    std::error_code ec;

    std::ofstream out(partialPath, std::ios::binary | std::ios::trunc);
    if (!out) {
        Log(4, "Read of '" + partitionName + "' aborted: cannot create " + partialPath + ".");
        return false;
    }

    const bool streamed = ReadPartitionStream(
        partitionName, expectedSize, progressCb,
        [&out](const uint8_t* data, size_t len) {
            out.write(reinterpret_cast<const char*>(data), static_cast<std::streamsize>(len));
            return out.good();
        });

    out.flush();
    const bool written = out.good();
    out.close();

    if (!streamed || !written) {
        std::filesystem::remove(partialPath, ec);
        Log(4, "Read of '" + partitionName + "' failed; discarded " + partialPath + " (target file left untouched).");
        return false;
    }

    const auto actualSize = std::filesystem::file_size(partialPath, ec);
    if (ec || actualSize != expectedSize) {
        std::filesystem::remove(partialPath, ec);
        Log(4, "Read of '" + partitionName + "' produced an unexpected file size (" +
               (ec ? std::string("unknown") : std::to_string(actualSize)) + " of " +
               std::to_string(expectedSize) + " bytes); discarded " + partialPath + ".");
        return false;
    }

    // Only replace the destination once the stream is complete and exact.
    std::filesystem::remove(outFilePath, ec);
    ec.clear();
    std::filesystem::rename(partialPath, outFilePath, ec);
    if (ec) {
        std::filesystem::remove(partialPath, ec);
        Log(4, "Read of '" + partitionName + "' streamed " + std::to_string(expectedSize) +
               " bytes but the file could not be moved to " + outFilePath + " (" + ec.message() + ").");
        return false;
    }

    Log(2, "[+] Partition '" + partitionName + "' read to " + outFilePath + " (" +
           std::to_string(expectedSize) + " bytes, read-back count verified).");
    return true;
}

bool SpdFdlEngine::ReadPartitionToBuffer(
    const std::string& partitionName,
    uint64_t expectedSize,
    std::vector<uint8_t>& outData,
    ProgressCallback progressCb
) {
    outData.clear();

    if (expectedSize > MAX_PARTITION_READ_BUFFER) {
        Log(4, "Read of '" + partitionName + "' into memory refused: " + std::to_string(expectedSize) +
               " bytes exceeds the 64 MiB in-memory cap. Use a file read instead.");
        return false;
    }

    std::vector<uint8_t> data;
    if (expectedSize > 0) {
        data.reserve(static_cast<size_t>(expectedSize));
    }

    const bool ok = ReadPartitionStream(
        partitionName, expectedSize, progressCb,
        [&data](const uint8_t* chunk, size_t len) {
            data.insert(data.end(), chunk, chunk + len);
            return true;
        });

    if (!ok) {
        Log(4, "Read of '" + partitionName + "' into memory failed; no data returned.");
        return false;
    }

    outData = std::move(data);
    return true;
}

} // namespace BSLab
