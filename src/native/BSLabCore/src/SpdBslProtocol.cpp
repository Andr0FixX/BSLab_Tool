#include "SpdBslProtocol.h"
#include <chrono>
#include <thread>
#include <cstring>

namespace BSLab {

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
    WinSerialPort& port,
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
    WinSerialPort& port,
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

int SpdBslProtocol::SyncDevice(WinSerialPort& port, int attempts, size_t* outBytesReceived, int baudRate) {
    if (outBytesReceived) *outBytesReceived = 0;
    if (!port.IsOpen()) return 0;

    const uint8_t syncByte = FRAME_DELIMITER;
    size_t totalBytes = 0;

    // Candidate baud rates: start at the requested one, then fall back to 921600.
    int baudCandidates[2] = { baudRate, 921600 };
    const int candidateCount = (baudRate == 921600) ? 1 : 2;

    for (int ci = 0; ci < candidateCount; ++ci) {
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
        if (execAcked) {
            for (int i = 0; i < attempts; ++i) {
                // Burst: the ROM only latches 0x7E while it is between frames.
                for (int burst = 0; burst < 8; ++burst) {
                    port.Write(&syncByte, 1);
                    std::this_thread::sleep_for(std::chrono::milliseconds(5));
                }

                // Listen up to 200 ms for the delimiter the ROM echoes back.
                const auto listenStart = std::chrono::steady_clock::now();
                while (std::chrono::duration_cast<std::chrono::milliseconds>(
                           std::chrono::steady_clock::now() - listenStart).count() < 200) {
                    uint8_t resp[64];
                    const size_t readCount = port.Read(resp, sizeof(resp), 50);
                    if (readCount == 0) continue;

                    totalBytes += readCount;
                    if (outBytesReceived) *outBytesReceived = totalBytes;
                    for (size_t j = 0; j < readCount; ++j) {
                        if (resp[j] == FRAME_DELIMITER) {
                            if (outBytesReceived) *outBytesReceived = totalBytes;
                            return static_cast<int>(totalBytes);
                        }
                    }
                }
            }
        }

        // No 0x7E echo at this baud: try the next candidate baud rate.
    }

    if (outBytesReceived) *outBytesReceived = totalBytes;
    return 0;
}

} // namespace BSLab
