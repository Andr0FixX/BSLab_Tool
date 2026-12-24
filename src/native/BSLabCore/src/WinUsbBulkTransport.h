#pragma once

#include <string>
#include <vector>
#include <cstdint>
#include <windows.h>
#include "IBslTransport.h"

namespace BSLab {

/**
 * Raw USB bulk transport for the Unisoc BootROM.
 *
 * The UMS9230 (Tiger T612) BootROM does not speak CDC serial framing. Its
 * "SPRD U2S Diag" port is a bulk device: a vendor control transfer
 * (bmRequestType 0x21, bRequest 0, wValue 1) activates the endpoints, and the
 * BSL frames then travel over bulk OUT 0x02 / bulk IN 0x81.
 *
 * The device is opened through WinUSB. This only works when the device is bound
 * to the WinUSB driver (Zadig). When the COM driver (usb2ser.sys) still owns the
 * device, Open() fails and reports the real reason; the caller then falls back
 * to the COM port.
 */
class WinUsbBulkTransport : public IBslTransport {
public:
    static constexpr uint16_t UNISOC_VID = 0x1782;
    static constexpr uint16_t UNISOC_PID = 0x4D00;
    static constexpr uint8_t  BULK_OUT_ENDPOINT = 0x02;
    static constexpr uint8_t  BULK_IN_ENDPOINT  = 0x81;

    WinUsbBulkTransport();
    ~WinUsbBulkTransport() override;

    /**
     * True when a device with VID_1782&PID_4D00 is plugged in.
     * This only lists the device; it does not open it.
     */
    static bool IsDevicePresent();

    /** Human readable device name used in log lines. */
    static std::string DeviceLabel();

    /**
     * Finds the device, opens it through WinUSB, verifies the bulk endpoints and
     * sends the vendor activation request.
     * On failure the device is closed again and outError says why.
     */
    bool Open(std::string* outError = nullptr);

    void Close();

    bool IsOpen() const override;
    bool Purge() override;
    // Bulk transfers ignore the line speed; the value is kept for log output only.
    bool SetBaudRate(uint32_t baudRate) override;

    size_t Write(const uint8_t* data, size_t length) override;
    bool ReadByte(uint8_t& outByte, uint32_t timeoutMs = 120) override;
    size_t Read(uint8_t* buffer, size_t length, uint32_t timeoutMs = 120) override;

    /** e.g. "OUT 0x02 / IN 0x81 (bulk, 512-byte packets)". */
    const std::string& EndpointSummary() const { return m_endpointSummary; }

    const std::string& DevicePath() const { return m_devicePath; }

    /** Reason the last Open() call failed; empty after a successful open. */
    const std::string& LastError() const { return m_lastError; }

    /** Last transport warning (for example a USB 3 SuperSpeed bulk-IN timeout). */
    const std::string& LastWarning() const { return m_lastWarning; }

    /** True when the negotiated bulk endpoint packet size indicates SuperSpeed. */
    bool IsSuperSpeed() const { return m_superSpeed; }

private:
    bool OpenDevicePath(const std::wstring& path, std::string& error);
    bool QueryBulkPipes(std::string& error);
    bool ActivateBulkEndpoints(std::string& error);

    /** One bulk read into the receive buffer. Returns bytes added. */
    size_t FillReceiveBuffer(size_t wanted, uint32_t timeoutMs);

    HANDLE m_device = INVALID_HANDLE_VALUE;
    void* m_winUsb = nullptr;             // WINUSB_INTERFACE_HANDLE
    HANDLE m_readEvent = nullptr;
    HANDLE m_writeEvent = nullptr;

    uint8_t m_pipeIn = 0;
    uint8_t m_pipeOut = 0;
    uint16_t m_packetSizeIn = 0;
    uint16_t m_packetSizeOut = 0;

    std::vector<uint8_t> m_rxBuffer;
    size_t m_rxPos = 0;

    // One long-lived bulk read. It is never cancelled on timeout, so bytes that
    // arrive between two polls are kept instead of being thrown away.
    std::vector<uint8_t> m_pendingData;
    OVERLAPPED m_pendingRead{};
    bool m_readPending = false;

    std::string m_devicePath;
    std::string m_endpointSummary;
    std::string m_lastError;
    std::string m_lastWarning;
    bool m_superSpeed = false;
    uint32_t m_baudRate = 115200;
};

} // namespace BSLab
