#pragma once

#include <windows.h>
#include <string>
#include <vector>
#include <cstdint>
#include "IBslTransport.h"

namespace BSLab {

/**
 * COM port transport.
 * Implements IBslTransport so the Unisoc BSL code can run over a real serial
 * port as well as over the BootROM's USB bulk endpoints.
 */
class WinSerialPort : public IBslTransport {
public:
    WinSerialPort();
    ~WinSerialPort() override;

    bool Open(const std::string& port_name, uint32_t baud_rate = 115200);
    const std::string& GetPortName() const { return m_portName; }
    void Close();
    bool IsOpen() const override;

    bool Purge() override;
    bool SetDtr(bool enable);
    bool SetRts(bool enable);
    bool SetDTR(bool enable) { return SetDtr(enable); }
    bool SetRTS(bool enable) { return SetRts(enable); }
    bool SetBaudRate(uint32_t baud_rate) override;

    size_t WriteByte(uint8_t byte) override;
    size_t Write(const uint8_t* data, size_t length) override;

    bool ReadByte(uint8_t& out_byte, uint32_t timeout_ms = 120) override;
    int ReadByte(uint32_t timeout_ms = 120);
    size_t Read(uint8_t* buffer, size_t length, uint32_t timeout_ms = 120) override;
    size_t Read(std::vector<uint8_t>& buffer, size_t length, uint32_t timeout_ms = 120);

private:
    HANDLE m_hPort;
    std::string m_portName;
    OVERLAPPED m_osRead;
    OVERLAPPED m_osWrite;
    bool m_isOpen;
};

} // namespace BSLab
