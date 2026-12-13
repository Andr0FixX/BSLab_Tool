#include "SpdBslProtocol.h"
#include <chrono>
#include <thread>
#include <cstring>
#include <cstdio>
#include <filesystem>
#include <fstream>
#include <iterator>
#include <algorithm>
#include <windows.h>

namespace BSLab {

namespace {

// Sends one log line to the caller's sink. When no sink is installed the line
// goes to the debugger output so the text is never silently dropped.
void EmitLog(const SpdBslProtocol::LogCallback& log, int level, const std::string& msg) {
    if (log) {
        log(level, msg);
    } else {
        OutputDebugStringA((msg + "\n").c_str());
    }
    (void)level;
}

std::string Hex32(uint32_t value) {
    char buf[16];
    std::snprintf(buf, sizeof(buf), "0x%08X", static_cast<unsigned>(value));
    return std::string(buf);
}

} // namespace

std::vector<uint8_t> SpdBslProtocol::EscapePayload(const uint8_t* data, size_t len) {
    std::vector<uint8_t> out;
    out.reserve(len + (len / 8));
    for (size_t i = 0; i < len; ++i) {
        uint8_t b = data[i];
        if (b == FRAME_DELIMITER) {
            out.push_back(ESCAPE_BYTE);
            out.push_back(0x5E);
        } else if (b == ESCAPE_BYTE) {
            out.push_back(ESCAPE_BYTE);
            out.push_back(0x5D);
        } else {
            out.push_back(b);
        }
    }
    return out;
}

std::vector<uint8_t> SpdBslProtocol::UnescapePayload(const uint8_t* data, size_t len) {
    std::vector<uint8_t> out;
    out.reserve(len);
    bool escaped = false;
    for (size_t i = 0; i < len; ++i) {
        uint8_t b = data[i];
        if (escaped) {
            if (b == 0x5E) {
                out.push_back(FRAME_DELIMITER);
            } else if (b == 0x5D) {
                out.push_back(ESCAPE_BYTE);
            } else {
                out.push_back(b);
            }
            escaped = false;
        } else if (b == ESCAPE_BYTE) {
            escaped = true;
        } else {
            out.push_back(b);
        }
    }
    return out;
}

uint16_t SpdBslProtocol::Crc16(const uint8_t* data, size_t len) {
    uint16_t crc = 0x0000;
    for (size_t i = 0; i < len; ++i) {
        crc ^= static_cast<uint16_t>(data[i]) << 8;
        for (int bit = 0; bit < 8; ++bit) {
            if (crc & 0x8000) {
                crc = static_cast<uint16_t>((crc << 1) ^ 0x1021);
            } else {
                crc = static_cast<uint16_t>(crc << 1);
            }
        }
    }
    return crc;
}

uint16_t SpdBslProtocol::Checksum(const uint8_t* data, size_t len) {
    uint32_t sum = 0;
    size_t i = 0;
    for (; i + 1 < len; i += 2) {
        sum += static_cast<uint32_t>(data[i]) | (static_cast<uint32_t>(data[i + 1]) << 8);
    }
    if (i < len) {
        sum += data[i];
    }
    while (sum >> 16) {
        sum = (sum & 0xFFFFu) + (sum >> 16);
    }

    uint16_t result = static_cast<uint16_t>(~sum & 0xFFFFu);
    if (len & 1u) {
        // Odd-length payloads are compared with the checksum bytes swapped.
        result = static_cast<uint16_t>((result >> 8) | (result << 8));
    }
    return result;
}

std::vector<uint8_t> SpdBslProtocol::FramePacket(
    uint16_t cmdType,
    const uint8_t* payload,
    size_t payloadLen,
    FrameCheck check
) {
    if (payloadLen > MAX_PAYLOAD_BYTES) {
        // Cannot be represented in the 16-bit length field; refuse to truncate.
        return {};
    }
    if (!payload && payloadLen > 0) {
        return {};
    }

    std::vector<uint8_t> raw;
    raw.reserve(6 + payloadLen);
    // 2 bytes cmdType (Big Endian)
    raw.push_back(static_cast<uint8_t>((cmdType >> 8) & 0xFF));
    raw.push_back(static_cast<uint8_t>(cmdType & 0xFF));
    // 2 bytes payload length (Big Endian)
    raw.push_back(static_cast<uint8_t>((payloadLen >> 8) & 0xFF));
    raw.push_back(static_cast<uint8_t>(payloadLen & 0xFF));

    if (payload && payloadLen > 0) {
        raw.insert(raw.end(), payload, payload + payloadLen);
    }

    const uint16_t trailer = (check == FrameCheck::Crc16)
        ? Crc16(raw.data(), raw.size())
        : Checksum(raw.data(), raw.size());

    // 2 bytes integrity trailer (Big Endian), computed over header + payload
    raw.push_back(static_cast<uint8_t>((trailer >> 8) & 0xFF));
    raw.push_back(static_cast<uint8_t>(trailer & 0xFF));

    std::vector<uint8_t> escaped = EscapePayload(raw.data(), raw.size());

    std::vector<uint8_t> framed;
    framed.reserve(escaped.size() + 2);
    framed.push_back(FRAME_DELIMITER);
    framed.insert(framed.end(), escaped.begin(), escaped.end());
    framed.push_back(FRAME_DELIMITER);
    return framed;
}

bool SpdBslProtocol::Transact(
    IBslTransport& port,
    uint16_t cmdType,
    const uint8_t* payload,
    size_t payloadLen,
    uint16_t& outRespType,
    std::vector<uint8_t>& outRespPayload,
    uint32_t timeoutMs,
    FrameCheck check
) {
    outRespType = 0;
    outRespPayload.clear();

    if (!port.IsOpen()) return false;

    std::vector<uint8_t> packet = FramePacket(cmdType, payload, payloadLen, check);
    if (packet.empty()) return false;

    port.Purge();
    size_t written = port.Write(packet.data(), packet.size());
    if (written != packet.size()) return false;

    const auto startTime = std::chrono::steady_clock::now();
    std::vector<uint8_t> buf;
    bool inFrame = false;

    while (true) {
        const auto elapsed = std::chrono::duration_cast<std::chrono::milliseconds>(
            std::chrono::steady_clock::now() - startTime).count();
        if (elapsed > static_cast<long long>(timeoutMs)) return false;

        uint8_t b = 0;
        if (!port.ReadByte(b, 50)) continue;

        if (b == FRAME_DELIMITER) {
            if (!inFrame) {
                inFrame = true;
                buf.clear();
                continue;
            }
            inFrame = false;

            // A frame needs at least type[2] + len[2] + check[2].
            if (buf.size() < 6) {
                // Empty/stray delimiter (line noise); keep waiting for a real frame.
                buf.clear();
                continue;
            }

            std::vector<uint8_t> raw = UnescapePayload(buf.data(), buf.size());
            buf.clear();

            if (raw.size() < 6) return false;

            const uint16_t type = (static_cast<uint16_t>(raw[0]) << 8) | static_cast<uint16_t>(raw[1]);
            const uint16_t declaredLen = (static_cast<uint16_t>(raw[2]) << 8) | static_cast<uint16_t>(raw[3]);
            const size_t expectedSize = 4 + static_cast<size_t>(declaredLen) + 2;

            // Strict: the frame must carry exactly the bytes its header declares.
            if (raw.size() != expectedSize) return false;

            const uint16_t receivedCheck = (static_cast<uint16_t>(raw[raw.size() - 2]) << 8) |
                                            static_cast<uint16_t>(raw[raw.size() - 1]);
            const uint16_t calculatedCheck = (check == FrameCheck::Crc16)
                ? Crc16(raw.data(), raw.size() - 2)
                : Checksum(raw.data(), raw.size() - 2);

            if (receivedCheck != calculatedCheck) return false;

            outRespType = type;
            outRespPayload.assign(raw.begin() + 4, raw.begin() + 4 + declaredLen);
            return true;
        }

        if (inFrame) {
            buf.push_back(b);
            // Guard against a stuck stream without a closing delimiter.
            if (buf.size() > (MAX_PAYLOAD_BYTES + 16)) {
                inFrame = false;
                buf.clear();
            }
        }
    }
}

bool SpdBslProtocol::SendCommand(
    IBslTransport& port,
    uint16_t cmdType,
    const uint8_t* payload,
    size_t payloadLen,
    uint16_t& outRespType,
    std::vector<uint8_t>& outRespPayload,
    uint32_t timeoutMs
) {
    if (!Transact(port, cmdType, payload, payloadLen, outRespType, outRespPayload, timeoutMs, FrameCheck::Crc16)) {
        return false;
    }
    return outRespType == REP_ACK;
}

std::vector<std::string> SpdBslProtocol::ExploitSearchDirs() {
    std::vector<std::string> dirs;
    char exePath[MAX_PATH] = { 0 };
    const DWORD len = GetModuleFileNameA(nullptr, exePath, MAX_PATH);
    if (len > 0 && len < MAX_PATH) {
        const std::filesystem::path exeDir = std::filesystem::path(exePath).parent_path();
        dirs.push_back((exeDir / "resources" / "loaders" / "spd").string());
        dirs.push_back((exeDir / "resources" / "loaders" / "unisoc").string());
    }
    dirs.push_back("resources/loaders/spd");
    dirs.push_back("resources/loaders/unisoc");
    dirs.push_back("../resources/loaders/spd");
    dirs.push_back("../../resources/loaders/spd");
    return dirs;
}

SpdBslProtocol::ExploitResult SpdBslProtocol::SendExploitPayload(
    IBslTransport& port,
    const std::string& payloadPath,
    uint32_t address,
    LogCallback log
) {
    ExploitResult result;
    namespace fs = std::filesystem;

    // 1. Find the payload file. The path is never guessed silently: when it is
    //    missing the caller gets fileFound == false and an empty path.
    fs::path payloadFile;
    if (!payloadPath.empty()) {
        payloadFile = fs::path(payloadPath);
        if (!fs::exists(payloadFile) || !fs::is_regular_file(payloadFile)) {
            result.error = "exploit payload file not found: " + payloadPath;
            return result;
        }
    } else {
        for (const std::string& dir : ExploitSearchDirs()) {
            const fs::path candidate = fs::path(dir) / EXPLOIT_PAYLOAD_FILENAME;
            if (fs::exists(candidate) && fs::is_regular_file(candidate)) {
                payloadFile = candidate;
                break;
            }
        }
        if (payloadFile.empty()) {
            result.error = std::string("exploit payload not found: ") + EXPLOIT_PAYLOAD_FILENAME +
                           " in " + std::to_string(ExploitSearchDirs().size()) + " loader directories";
            return result;
        }
    }
    result.fileFound = true;
    result.path = payloadFile.string();

    // 2. Read it. No size is invented; the real file size is used.
    std::ifstream in(payloadFile, std::ios::binary);
    if (!in) {
        result.error = "cannot open exploit payload: " + result.path;
        return result;
    }
    std::vector<uint8_t> payload((std::istreambuf_iterator<char>(in)), std::istreambuf_iterator<char>());
    if (payload.empty()) {
        result.error = "exploit payload is empty: " + result.path;
        return result;
    }
    if (payload.size() > MAX_PAYLOAD_BYTES) {
        result.error = "exploit payload is too large: " + std::to_string(payload.size()) + " bytes";
        return result;
    }

    EmitLog(log, 1, "[UNISOC] Exploit payload loaded from: " + result.path);
    EmitLog(log, 1, "[UNISOC] Sending CVE-2022-38694 bypass payload to " + Hex32(address) +
                    " (" + std::to_string(payload.size()) + " bytes)...");

    if (!port.IsOpen()) {
        result.error = "BSL transport is not open";
        return result;
    }

    // 3. START_DATA: [addr: uint32 BE, length: uint32 BE]
    uint8_t startPayload[8];
    startPayload[0] = static_cast<uint8_t>((address >> 24) & 0xFF);
    startPayload[1] = static_cast<uint8_t>((address >> 16) & 0xFF);
    startPayload[2] = static_cast<uint8_t>((address >> 8) & 0xFF);
    startPayload[3] = static_cast<uint8_t>(address & 0xFF);
    const uint32_t size32 = static_cast<uint32_t>(payload.size());
    startPayload[4] = static_cast<uint8_t>((size32 >> 24) & 0xFF);
    startPayload[5] = static_cast<uint8_t>((size32 >> 16) & 0xFF);
    startPayload[6] = static_cast<uint8_t>((size32 >> 8) & 0xFF);
    startPayload[7] = static_cast<uint8_t>(size32 & 0xFF);

    uint16_t respType = 0;
    std::vector<uint8_t> respPayload;
    if (!Transact(port, CMD_START_DATA, startPayload, 8, respType, respPayload, 5000, FrameCheck::Crc16) ||
        respType != REP_ACK) {
        result.error = "BROM refused START_DATA for the exploit payload";
        return result;
    }

    // 4. MID_DATA chunks (BROM limit per frame).
    for (size_t offset = 0; offset < payload.size(); ) {
        const size_t chunkSize = (payload.size() - offset > 2048) ? 2048 : (payload.size() - offset);
        if (!Transact(port, CMD_MID_DATA, payload.data() + offset, chunkSize, respType, respPayload, 4000, FrameCheck::Crc16) ||
            respType != REP_ACK) {
            result.error = "BROM refused MID_DATA at offset " + std::to_string(offset);
            return result;
        }
        offset += chunkSize;
    }

    // 5. END_DATA
    if (!Transact(port, CMD_END_DATA, nullptr, 0, respType, respPayload, 4000, FrameCheck::Crc16) ||
        respType != REP_ACK) {
        result.error = "BROM refused END_DATA for the exploit payload";
        return result;
    }

    // 6. EXEC_DATA: run the payload from its RAM address.
    if (!Transact(port, CMD_EXEC_DATA, nullptr, 0, respType, respPayload, 5000, FrameCheck::Crc16) ||
        respType != REP_ACK) {
        result.error = "BROM refused EXEC_DATA for the exploit payload";
        return result;
    }

    std::this_thread::sleep_for(std::chrono::milliseconds(300));
    result.loaded = true;
    EmitLog(log, 2, "[UNISOC] CVE-2022-38694 bypass payload executed at " + Hex32(address) +
                    ". Signature check is patched; FDL1 upload follows.");
    return result;
}

int SpdBslProtocol::SyncDevice(
    IBslTransport& port,
    int attempts,
    size_t* outBytesReceived,
    int baudRate,
    LogCallback log,
    std::function<bool()> abortRequested
) {
    const auto Aborted = [&abortRequested]() {
        return abortRequested && abortRequested();
    };
    if (outBytesReceived) *outBytesReceived = 0;
    if (!port.IsOpen()) return 0;

    const uint8_t syncByte = FRAME_DELIMITER;
    size_t totalBytes = 0;

    // A phone that is still booting needs time, so the 0x7E sync is retried 5 times
    // with a 2 s pause instead of one long silent wait.
    constexpr int kSyncRounds = 5;
    constexpr int kSyncRetryDelayMs = 2000;

    // Candidate baud rates: start at the requested one, then fall back to 921600.
    int baudCandidates[2] = { baudRate, 921600 };
    const int candidateCount = (baudRate == 921600) ? 1 : 2;

    for (int ci = 0; ci < candidateCount; ++ci) {
        if (Aborted()) {
            EmitLog(log, 3, "[UNISOC] Handshake aborted by user. No FDL1 and no exploit payload were sent.");
            if (outBytesReceived) *outBytesReceived = totalBytes;
            return 0;
        }

        const int br = baudCandidates[ci];
        port.SetBaudRate(static_cast<uint32_t>(br));
        port.Purge();
        std::this_thread::sleep_for(std::chrono::milliseconds(50));

        // Step 1: EXEC_DATA (0x04) with CRC16. Retry up to 3 times for an ACK.
        bool execAcked = false;
        for (int retry = 0; retry < 3; ++retry) {
            uint16_t respType = 0;
            std::vector<uint8_t> respPayload;
            if (Transact(port, CMD_EXEC_DATA, nullptr, 0, respType, respPayload, 500, FrameCheck::Crc16)) {
                execAcked = true;
                break;
            }
            std::this_thread::sleep_for(std::chrono::milliseconds(50));
        }

        // Step 2: CHECK_BAUD (0x7E) burst. Only proceed when EXEC_DATA was ACKed;
        // modern chips stay silent until EXEC_DATA wakes them, so the burst alone
        // would never get an answer on those chips.
        if (!execAcked) continue;

        const int rounds = (attempts > 0 && attempts < kSyncRounds) ? attempts : kSyncRounds;
        bool synced = false;
        for (int round = 0; round < rounds && !synced; ++round) {
            if (round > 0) {
                EmitLog(log, 2, "[UNISOC] 0x7E sync round " + std::to_string(round) + "/" +
                                std::to_string(rounds) + " got no reply. Retrying in 2 s...");
                // Wait in short slices so an Abort does not have to wait 2 s.
                const int slices = kSyncRetryDelayMs / 200;
                for (int slice = 0; slice < slices; ++slice) {
                    if (Aborted()) break;
                    std::this_thread::sleep_for(std::chrono::milliseconds(200));
                }
            }

            if (Aborted()) {
                EmitLog(log, 3, "[UNISOC] Handshake aborted by user during the 0x7E sync. No FDL1 and no exploit payload were sent.");
                if (outBytesReceived) *outBytesReceived = totalBytes;
                return 0;
            }

            // Burst: the ROM only latches 0x7E while it is between frames.
            for (int burst = 0; burst < 8; ++burst) {
                port.Write(&syncByte, 1);
                std::this_thread::sleep_for(std::chrono::milliseconds(5));
            }

            // Listen up to 400 ms for the delimiter the ROM echoes back.
            const auto listenStart = std::chrono::steady_clock::now();
            while (std::chrono::duration_cast<std::chrono::milliseconds>(
                       std::chrono::steady_clock::now() - listenStart).count() < 400) {
                uint8_t resp[64];
                const size_t readCount = port.Read(resp, sizeof(resp), 50);
                if (readCount == 0) continue;

                totalBytes += readCount;
                if (outBytesReceived) *outBytesReceived = totalBytes;
                for (size_t j = 0; j < readCount; ++j) {
                    if (resp[j] == FRAME_DELIMITER) {
                        synced = true;
                        break;
                    }
                }
                if (synced) break;
            }
        }

        if (!synced) {
            // No 0x7E echo at this baud: try the next candidate baud rate.
            continue;
        }

        // An Abort that arrives between the ACK and the exploit stops here: nothing
        // is written to the phone after the user asked to stop.
        if (Aborted()) {
            EmitLog(log, 3, "[UNISOC] Aborted by user after the 0x7E ACK. The exploit payload was NOT sent.");
            if (outBytesReceived) *outBytesReceived = totalBytes;
            return 0;
        }

        // Handshake done. The exploit must run BEFORE the caller uploads FDL1,
        // because the BootROM rejects an unsigned FDL1 otherwise.
        const ExploitResult exploit = SendExploitPayload(port, std::string(), EXPLOIT_NO_VERIFY_ADDR_PRIMARY, log);
        if (!exploit.fileFound) {
            EmitLog(log, 3, std::string("[UNISOC] ") + EXPLOIT_PAYLOAD_FILENAME + " not found. " +
                            "Skipping CVE-2022-38694 bypass; unsigned FDL1 will be rejected.");
            return static_cast<int>(totalBytes);
        }
        if (!exploit.loaded) {
            EmitLog(log, 4, "[UNISOC] No response after exploit payload: " + exploit.error +
                            ". FDL1 is NOT sent. Check loader files.");
            if (outBytesReceived) *outBytesReceived = totalBytes;
            return 0;
        }

        return static_cast<int>(totalBytes);
    }

    if (outBytesReceived) *outBytesReceived = totalBytes;

    // Every baud rate and every round failed. The phone is not in BootROM, so the
    // CVE-2022-38694 payload is NOT sent: it only works in real BROM mode.
    EmitLog(log, 4, "[UNISOC] Device is in UBOOT/Diag mode, not BROM. Power off, hold Vol+ and Vol- together, then plug USB. Or use Test Point.");
    EmitLog(log, 4, "[UNISOC] CVE-2022-38694 payload NOT sent: the 0x7E handshake failed, so the device is not in BROM mode.");
    return 0;
}

} // namespace BSLab
