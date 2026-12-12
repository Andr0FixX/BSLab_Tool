#pragma once

#include <vector>
#include <cstdint>
#include <cstddef>
#include <string>
#include "WinSerialPort.h"

namespace BSLab {

class SpdBslProtocol {
public:
    static constexpr uint8_t FRAME_DELIMITER = 0x7E;
    static constexpr uint8_t ESCAPE_BYTE     = 0x7D;

    // The frame length field is 16-bit, so a single payload cannot exceed this.
    static constexpr size_t  MAX_PAYLOAD_BYTES = 0xFFFF;

    /**
     * Trailer integrity check of the Unisoc download protocol.
     * The BROM speaks CRC16; once FDL1 has been executed the download agent
     * expects the 16-bit ones-complement checksum for FDL1/FDL2 traffic.
     */
    enum class FrameCheck { Crc16, Checksum };

    // Standard BSL commands
    static constexpr uint16_t CMD_CONNECT         = 0x00;
    static constexpr uint16_t CMD_START_DATA      = 0x01;
    static constexpr uint16_t CMD_MID_DATA        = 0x02;
    static constexpr uint16_t CMD_END_DATA        = 0x03;
    static constexpr uint16_t CMD_EXEC_DATA       = 0x04;
    static constexpr uint16_t CMD_NORMAL_RESET    = 0x05;
    static constexpr uint16_t CMD_READ_FLASH      = 0x06;
    static constexpr uint16_t CMD_READ_CHIP_TYPE  = 0x07;
    static constexpr uint16_t CMD_CHANGE_BAUD     = 0x09;
    static constexpr uint16_t CMD_ERASE_FLASH     = 0x0A;
    static constexpr uint16_t CMD_READ_START      = 0x10;
    static constexpr uint16_t CMD_READ_MIDST      = 0x11;
    static constexpr uint16_t CMD_READ_END        = 0x12;
    static constexpr uint16_t CMD_POWER_OFF       = 0x17;
    static constexpr uint16_t CMD_READ_PARTITION  = 0x2D;
    static constexpr uint16_t CMD_CHECK_BAUD      = 0x7E;

    // Standard BSL responses
    static constexpr uint16_t REP_ACK                    = 0x80;
    static constexpr uint16_t REP_VER                    = 0x81;
    static constexpr uint16_t REP_OPERATION_FAILED       = 0x84;
    static constexpr uint16_t REP_READ_FLASH             = 0x93;
    static constexpr uint16_t REP_READ_CHIP_TYPE         = 0x94;
    static constexpr uint16_t REP_INCOMPATIBLE_PARTITION = 0x96;
    static constexpr uint16_t REP_READ_PARTITION         = 0xBA;
    static constexpr uint16_t REP_UNSUPPORTED_COMMAND    = 0xFE;

    /**
     * Applies HDLC byte-stuffing (0x7E -> 0x7D 0x5E, 0x7D -> 0x7D 0x5D).
     */
    static std::vector<uint8_t> EscapePayload(const uint8_t* data, size_t len);

    /**
     * Reverses HDLC byte-stuffing.
     */
    static std::vector<uint8_t> UnescapePayload(const uint8_t* data, size_t len);

    /**
     * CRC16-CCITT used by the Unisoc BROM (polynomial 0x11021, initial value 0).
     */
    static uint16_t Crc16(const uint8_t* data, size_t len);

    /**
     * 16-bit ones-complement checksum used once FDL1 is running: little-endian
     * word sum, end-around carry, complement, and a byte swap for odd lengths.
     */
    static uint16_t Checksum(const uint8_t* data, size_t len);

    /**
     * Builds a complete framed BSL packet:
     * 0x7E + Escape(type[2 BE] + len[2 BE] + payload + check[2 BE]) + 0x7E
     * Returns an empty vector when the request cannot be framed (bad payload
     * pointer or a length that does not fit the 16-bit length field).
     */
    static std::vector<uint8_t> FramePacket(
        uint16_t cmdType,
        const uint8_t* payload,
        size_t payloadLen,
        FrameCheck check = FrameCheck::Crc16
    );

    /**
     * Sends one framed command and waits for one reply frame.
     *
     * The reply frame must be complete (exactly one delimiter-framed packet
     * whose declared length matches the received byte count) and its trailer
     * must match the CRC16/checksum of header+payload. A truncated, oversized
     * or corrupt reply is reported as a failure instead of being parsed.
     *
     * Returns true only when a verified reply frame was received; the caller
     * decides what the reply type means.
     */
    static bool Transact(
        WinSerialPort& port,
        uint16_t cmdType,
        const uint8_t* payload,
        size_t payloadLen,
        uint16_t& outRespType,
        std::vector<uint8_t>& outRespPayload,
        uint32_t timeoutMs = 3000,
        FrameCheck check = FrameCheck::Crc16
    );

    /**
     * Sends a framed BSL command over the serial port and requires an ACK reply.
     * Kept for the existing BROM-side call sites; delegates to Transact.
     */
    static bool SendCommand(
        WinSerialPort& port,
        uint16_t cmdType,
        const uint8_t* payload,
        size_t payloadLen,
        uint16_t& outRespType,
        std::vector<uint8_t>& outRespPayload,
        uint32_t timeoutMs = 3000
    );

    /**
     * Traps the Unisoc BROM bootloader.
     *
     * Modern chips need an EXEC_DATA (0x04) frame with a valid CRC16 before they
     * answer the 0x7E (CHECK_BAUD) sync burst. The sequence is:
     *   1. EXEC_DATA (0x04) with CRC16 -> wait for ACK
     *   2. CHECK_BAUD (0x7E) burst -> wait for a 0x7E echo
     * If no ACK is received after 3 retries at baudRate, the baud rate is changed
     * to 921600 and the sequence is repeated.
     *
     * Returns the number of bytes received on success (a 0x7E echo was seen), or 0
     * when the device stayed silent. outBytesReceived (optional) reports how many
     * bytes the port produced, including partial replies, so the caller can tell
     * "device is silent" from "device speaks, but no 0x7E edge".
     */
    static int SyncDevice(WinSerialPort& port, int attempts = 30, size_t* outBytesReceived = nullptr, int baudRate = 115200);
};

} // namespace BSLab
