#pragma once

#include <cstdint>
#include <cstddef>

namespace BSLab {

/**
 * Byte stream used by the Unisoc BSL framing code.
 *
 * A COM port and the raw USB bulk endpoints of the BootROM both implement this,
 * so SpdBslProtocol and SpdFdlEngine do not care which one carries the bytes.
 * Every method reports real results: no call returns success for a transfer that
 * did not happen.
 */
class IBslTransport {
public:
    virtual ~IBslTransport() = default;

    virtual bool IsOpen() const = 0;

    /** Drops pending input and output data. */
    virtual bool Purge() = 0;

    /**
     * Sets the line speed.
     * USB bulk has no baud rate: a USB transport accepts the call and ignores it.
     */
    virtual bool SetBaudRate(uint32_t baudRate) = 0;

    /** Writes length bytes. Returns the number of bytes the transport accepted. */
    virtual size_t Write(const uint8_t* data, size_t length) = 0;

    virtual size_t WriteByte(uint8_t byte) { return Write(&byte, 1); }

    /** Returns false on timeout or when the transport is closed. */
    virtual bool ReadByte(uint8_t& outByte, uint32_t timeoutMs = 120) = 0;

    /** Returns the number of bytes read; 0 means timeout or closed transport. */
    virtual size_t Read(uint8_t* buffer, size_t length, uint32_t timeoutMs = 120) = 0;
};

} // namespace BSLab
