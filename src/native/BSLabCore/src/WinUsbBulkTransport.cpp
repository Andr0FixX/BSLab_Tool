#include "WinUsbBulkTransport.h"

#include <winusb.h>
#include <setupapi.h>
#include <algorithm>
#include <cstdio>
#include <cstring>
#include <wchar.h>

#pragma comment(lib, "winusb.lib")
#pragma comment(lib, "setupapi.lib")

namespace BSLab {

namespace {

// GUID_DEVINTERFACE_USB_DEVICE {A5DCBF10-6530-11D2-901F-00C04FB951ED}
const GUID kUsbDeviceInterfaceGuid = {
    0xA5DCBF10, 0x6530, 0x11D2, { 0x90, 0x1F, 0x00, 0xC0, 0x4F, 0xB9, 0x51, 0xED }
};

// One bulk read request. 4 KiB keeps a whole BSL frame in one transfer and is a
// multiple of every packet size the BootROM uses.
constexpr size_t kMaxBulkRead = 4096;

// Bulk writes are split into 64 KB transfers (optimized for USB 2.0 and 3.x).
constexpr size_t kMaxBulkWriteChunk = 65536;

std::string ErrorText(DWORD code) {
    char buffer[512] = { 0 };
    const DWORD length = FormatMessageA(
        FORMAT_MESSAGE_FROM_SYSTEM | FORMAT_MESSAGE_IGNORE_INSERTS,
        nullptr, code, 0, buffer, sizeof(buffer), nullptr);

    std::string text = "error " + std::to_string(static_cast<unsigned long>(code));
    if (length > 0) {
        std::string message(buffer, length);
        while (!message.empty() &&
               (message.back() == '\n' || message.back() == '\r' || message.back() == ' ')) {
            message.pop_back();
        }
        if (!message.empty()) text += " (" + message + ")";
    }
    return text;
}

std::string WideToUtf8(const std::wstring& wide) {
    if (wide.empty()) return std::string();
    const int needed = WideCharToMultiByte(CP_UTF8, 0, wide.c_str(), -1, nullptr, 0, nullptr, nullptr);
    if (needed <= 1) return std::string();
    std::string out(static_cast<size_t>(needed - 1), '\0');
    WideCharToMultiByte(CP_UTF8, 0, wide.c_str(), -1, out.data(), needed, nullptr, nullptr);
    return out;
}

/** True when the device instance / hardware ID text names VID_1782&PID_4D00. */
bool ContainsUnisocId(const wchar_t* text, size_t maxChars) {
    if (!text || maxChars == 0) return false;
    std::wstring haystack(text, wcsnlen(text, maxChars));
    for (auto& ch : haystack) {
        ch = static_cast<wchar_t>(towupper(ch));
    }
    return haystack.find(L"VID_1782&PID_4D00") != std::wstring::npos;
}

/** Every present USB device interface whose instance ID matches the Unisoc IDE. */
std::vector<std::wstring> FindUnisocDevicePaths() {
    std::vector<std::wstring> paths;

    HDEVINFO deviceInfo = SetupDiGetClassDevsW(
        &kUsbDeviceInterfaceGuid, nullptr, nullptr, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
    if (deviceInfo == INVALID_HANDLE_VALUE) return paths;

    for (DWORD index = 0; ; ++index) {
        SP_DEVICE_INTERFACE_DATA interfaceData{};
        interfaceData.cbSize = sizeof(interfaceData);
        if (!SetupDiEnumDeviceInterfaces(deviceInfo, nullptr, &kUsbDeviceInterfaceGuid, index, &interfaceData)) {
            break;
        }

        DWORD needed = 0;
        SetupDiGetDeviceInterfaceDetailW(deviceInfo, &interfaceData, nullptr, 0, &needed, nullptr);
        if (needed == 0) continue;

        std::vector<uint8_t> buffer(needed);
        auto* detail = reinterpret_cast<PSP_DEVICE_INTERFACE_DETAIL_DATA_W>(buffer.data());
        detail->cbSize = sizeof(SP_DEVICE_INTERFACE_DETAIL_DATA_W);

        SP_DEVINFO_DATA devInfo{};
        devInfo.cbSize = sizeof(devInfo);
        if (!SetupDiGetDeviceInterfaceDetailW(deviceInfo, &interfaceData, detail, needed, nullptr, &devInfo)) {
            continue;
        }

        bool matches = false;
        wchar_t instanceId[512] = { 0 };
        if (SetupDiGetDeviceInstanceIdW(deviceInfo, &devInfo, instanceId,
                                        static_cast<DWORD>(std::size(instanceId)), nullptr)) {
            matches = ContainsUnisocId(instanceId, std::size(instanceId));
        } else {
            wchar_t hardwareIds[1024] = { 0 };
            if (SetupDiGetDeviceRegistryPropertyW(
                    deviceInfo, &devInfo, SPDRP_HARDWAREID, nullptr,
                    reinterpret_cast<PBYTE>(hardwareIds), sizeof(hardwareIds), nullptr)) {
                matches = ContainsUnisocId(hardwareIds, std::size(hardwareIds));
            }
        }

        if (matches) {
            paths.emplace_back(detail->DevicePath);
        }
    }

    SetupDiDestroyDeviceInfoList(deviceInfo);
    return paths;
}

std::wstring FindUnisocInstanceId() {
    HDEVINFO deviceInfo = SetupDiGetClassDevsW(
        &kUsbDeviceInterfaceGuid, nullptr, nullptr, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
    if (deviceInfo == INVALID_HANDLE_VALUE) return std::wstring();

    std::wstring found;
    for (DWORD index = 0; ; ++index) {
        SP_DEVICE_INTERFACE_DATA interfaceData{};
        interfaceData.cbSize = sizeof(interfaceData);
        if (!SetupDiEnumDeviceInterfaces(deviceInfo, nullptr, &kUsbDeviceInterfaceGuid, index, &interfaceData)) {
            break;
        }

        DWORD needed = 0;
        SetupDiGetDeviceInterfaceDetailW(deviceInfo, &interfaceData, nullptr, 0, &needed, nullptr);
        if (needed == 0) continue;

        std::vector<uint8_t> buffer(needed);
        auto* detail = reinterpret_cast<PSP_DEVICE_INTERFACE_DETAIL_DATA_W>(buffer.data());
        detail->cbSize = sizeof(SP_DEVICE_INTERFACE_DETAIL_DATA_W);

        SP_DEVINFO_DATA devInfo{};
        devInfo.cbSize = sizeof(devInfo);
        if (!SetupDiGetDeviceInterfaceDetailW(deviceInfo, &interfaceData, detail, needed, nullptr, &devInfo)) {
            continue;
        }

        wchar_t instanceId[512] = { 0 };
        if (!SetupDiGetDeviceInstanceIdW(deviceInfo, &devInfo, instanceId,
                                         static_cast<DWORD>(std::size(instanceId)), nullptr)) {
            continue;
        }
        if (ContainsUnisocId(instanceId, std::size(instanceId))) {
            found = instanceId;
            break;
        }
    }

    SetupDiDestroyDeviceInfoList(deviceInfo);
    return found;
}

} // namespace

WinUsbBulkTransport::WinUsbBulkTransport() {
    m_rxBuffer.clear();
    m_rxPos = 0;
    m_pendingData.resize(kMaxBulkRead);
    m_readEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    m_writeEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
}

WinUsbBulkTransport::~WinUsbBulkTransport() {
    Close();
    if (m_readEvent) {
        CloseHandle(m_readEvent);
        m_readEvent = nullptr;
    }
    if (m_writeEvent) {
        CloseHandle(m_writeEvent);
        m_writeEvent = nullptr;
    }
}

std::string WinUsbBulkTransport::DeviceLabel() {
    return "VID_1782&PID_4D00";
}

bool WinUsbBulkTransport::IsDevicePresent() {
    return !FindUnisocDevicePaths().empty();
}

bool WinUsbBulkTransport::IsOpen() const {
    return m_device != INVALID_HANDLE_VALUE && m_winUsb != nullptr;
}

bool WinUsbBulkTransport::Open(std::string* outError) {
    Close();
    m_lastError.clear();
    m_endpointSummary.clear();
    m_devicePath.clear();

    if (!m_readEvent || !m_writeEvent) {
        m_lastError = "cannot create the I/O events for the USB bulk transport";
        if (outError) *outError = m_lastError;
        return false;
    }

    const std::vector<std::wstring> paths = FindUnisocDevicePaths();
    if (paths.empty()) {
        m_lastError = "device " + DeviceLabel() + " is not present on USB";
        if (outError) *outError = m_lastError;
        return false;
    }

    std::string lastError;
    for (const std::wstring& path : paths) {
        std::string error;
        if (OpenDevicePath(path, error)) {
            m_lastError.clear();
            return true;
        }
        lastError = error;
        Close();
    }

    m_lastError = lastError.empty() ? "no usable WinUSB device interface for " + DeviceLabel()
                                    : lastError;
    if (outError) *outError = m_lastError;
    return false;
}

bool WinUsbBulkTransport::OpenDevicePath(const std::wstring& path, std::string& error) {
    m_device = CreateFileW(
        path.c_str(),
        GENERIC_READ | GENERIC_WRITE,
        FILE_SHARE_READ | FILE_SHARE_WRITE,
        nullptr,
        OPEN_EXISTING,
        FILE_ATTRIBUTE_NORMAL | FILE_FLAG_OVERLAPPED,
        nullptr);

    if (m_device == INVALID_HANDLE_VALUE) {
        error = "CreateFileW failed: " + ErrorText(GetLastError()) +
                " (the device is still bound to its COM driver)";
        return false;
    }

    WINUSB_INTERFACE_HANDLE winUsb = nullptr;
    if (!WinUsb_Initialize(m_device, &winUsb)) {
        error = "WinUsb_Initialize failed: " + ErrorText(GetLastError()) +
                " (the device driver is not WinUSB)";
        CloseHandle(m_device);
        m_device = INVALID_HANDLE_VALUE;
        return false;
    }
    m_winUsb = winUsb;
    m_devicePath = WideToUtf8(path);

    if (!QueryBulkPipes(error)) return false;
    if (!ActivateBulkEndpoints(error)) return false;

    m_rxBuffer.clear();
    m_rxPos = 0;
    return true;
}

bool WinUsbBulkTransport::QueryBulkPipes(std::string& error) {
    USB_INTERFACE_DESCRIPTOR descriptor{};
    if (!WinUsb_QueryInterfaceSettings(m_winUsb, 0, &descriptor)) {
        error = "WinUsb_QueryInterfaceSettings failed: " + ErrorText(GetLastError());
        return false;
    }

    uint8_t inPipe = 0;
    uint8_t outPipe = 0;
    uint16_t inPacket = 0;
    uint16_t outPacket = 0;

    for (UCHAR i = 0; i < descriptor.bNumEndpoints; ++i) {
        WINUSB_PIPE_INFORMATION pipe{};
        if (!WinUsb_QueryPipe(m_winUsb, 0, i, &pipe)) continue;
        if (pipe.PipeType != UsbdPipeTypeBulk) continue;

        // PipeId is the endpoint address (for example 0x81 / 0x02).
        if (USB_ENDPOINT_DIRECTION_IN(pipe.PipeId)) {
            // Prefer the documented IN endpoint, else the first bulk IN pipe.
            if (inPipe == 0 || pipe.PipeId == BULK_IN_ENDPOINT) {
                inPipe = pipe.PipeId;
                inPacket = pipe.MaximumPacketSize;
            }
        } else {
            if (outPipe == 0 || pipe.PipeId == BULK_OUT_ENDPOINT) {
                outPipe = pipe.PipeId;
                outPacket = pipe.MaximumPacketSize;
            }
        }
    }

    if (inPipe == 0 || outPipe == 0) {
        char detail[160];
        std::snprintf(detail, sizeof(detail),
                      "device has %u endpoint(s) but no bulk IN/OUT pair",
                      static_cast<unsigned>(descriptor.bNumEndpoints));
        error = detail;
        return false;
    }

    m_pipeIn = inPipe;
    m_pipeOut = outPipe;
    m_packetSizeIn = inPacket;
    m_packetSizeOut = outPacket;
    // High-Speed bulk endpoints use at most 512-byte packets; SuperSpeed uses 1024.
    m_superSpeed = (inPacket > 512 || outPacket > 512);

    char summary[160];
    std::snprintf(summary, sizeof(summary),
                  "OUT 0x%02X / IN 0x%02X (bulk, %u/%u-byte packets)",
                  static_cast<unsigned>(m_pipeOut), static_cast<unsigned>(m_pipeIn),
                  static_cast<unsigned>(m_packetSizeOut),
                  static_cast<unsigned>(m_packetSizeIn));
    m_endpointSummary = summary;
    return true;
}

bool WinUsbBulkTransport::ActivateBulkEndpoints(std::string& error) {
    // Vendor request that the Unisoc BootROM expects before it serves the bulk
    // endpoints. Without it the device ignores every bulk write.
    WINUSB_SETUP_PACKET setup{};
    setup.RequestType = 0x21;
    setup.Request = 0;
    setup.Value = 1;
    setup.Index = 0;
    setup.Length = 0;

    OVERLAPPED overlapped{};
    overlapped.hEvent = m_writeEvent;
    ResetEvent(m_writeEvent);

    ULONG transferred = 0;
    if (!WinUsb_ControlTransfer(m_winUsb, setup, nullptr, 0, &transferred, &overlapped)) {
        const DWORD lastError = GetLastError();
        if (lastError != ERROR_IO_PENDING) {
            error = "vendor control transfer (bmRequestType 0x21, bRequest 0, wValue 1) failed: " +
                    ErrorText(lastError);
            return false;
        }
        if (WaitForSingleObject(m_writeEvent, 2000) != WAIT_OBJECT_0) {
            WinUsb_AbortPipe(m_winUsb, 0);
            error = "vendor control transfer (bmRequestType 0x21, bRequest 0, wValue 1) timed out";
            return false;
        }
        if (!GetOverlappedResult(m_device, &overlapped, &transferred, FALSE)) {
            error = "vendor control transfer (bmRequestType 0x21, bRequest 0, wValue 1) failed: " +
                    ErrorText(GetLastError());
            return false;
        }
    }
    return true;
}

void WinUsbBulkTransport::Close() {
    if (m_winUsb) {
        m_readPending = false;
        WinUsb_AbortPipe(m_winUsb, m_pipeIn);
        WinUsb_AbortPipe(m_winUsb, m_pipeOut);
        WinUsb_Free(m_winUsb);
        m_winUsb = nullptr;
    }
    if (m_device != INVALID_HANDLE_VALUE) {
        CloseHandle(m_device);
        m_device = INVALID_HANDLE_VALUE;
    }
    m_rxBuffer.clear();
    m_rxPos = 0;
    m_pipeIn = 0;
    m_pipeOut = 0;
    m_packetSizeIn = 0;
    m_packetSizeOut = 0;
}

bool WinUsbBulkTransport::SetBaudRate(uint32_t baudRate) {
    // Bulk endpoints have no line speed. The value is kept only for the log.
    m_baudRate = baudRate;
    return IsOpen();
}

bool WinUsbBulkTransport::Purge() {
    if (!IsOpen()) return false;

    if (m_readPending) {
        WinUsb_AbortPipe(m_winUsb, m_pipeIn);
        WaitForSingleObject(m_readEvent, 100);
        DWORD transferred = 0;
        GetOverlappedResult(m_device, &m_pendingRead, &transferred, FALSE);
        m_readPending = false;
    }

    WinUsb_AbortPipe(m_winUsb, m_pipeOut);
    WinUsb_ResetPipe(m_winUsb, m_pipeIn);
    WinUsb_ResetPipe(m_winUsb, m_pipeOut);

    m_rxBuffer.clear();
    m_rxPos = 0;
    return true;
}

size_t WinUsbBulkTransport::FillReceiveBuffer(size_t wanted, uint32_t timeoutMs) {
    if (!IsOpen()) return 0;

    // Drop bytes that were already consumed so the buffer stays small.
    if (m_rxPos >= m_rxBuffer.size()) {
        m_rxBuffer.clear();
        m_rxPos = 0;
    } else if (m_rxPos > 0) {
        m_rxBuffer.erase(m_rxBuffer.begin(), m_rxBuffer.begin() + m_rxPos);
        m_rxPos = 0;
    }

    if (!m_readPending) {
        ResetEvent(m_readEvent);
        ZeroMemory(&m_pendingRead, sizeof(m_pendingRead));
        m_pendingRead.hEvent = m_readEvent;

        const size_t request = std::min(kMaxBulkRead, std::max<size_t>(wanted, kMaxBulkRead));
        DWORD transferred = 0;
        if (!WinUsb_ReadPipe(m_winUsb, m_pipeIn, m_pendingData.data(),
                             static_cast<DWORD>(request), &transferred, &m_pendingRead)) {
            if (GetLastError() != ERROR_IO_PENDING) {
                return 0;
            }
            m_readPending = true;
        } else {
            // The read finished during the call.
            m_rxBuffer.insert(m_rxBuffer.end(), m_pendingData.begin(),
                              m_pendingData.begin() + transferred);
            return transferred;
        }
    }

    // A pending read is never cancelled here: data that arrives after this wait
    // stays in the transfer and is picked up by the next Read/ReadByte call.
    if (WaitForSingleObject(m_readEvent, timeoutMs) != WAIT_OBJECT_0) {
        if (m_superSpeed) {
            // Detection and advice only: the transport cannot change the USB port.
            m_lastWarning = "[USB3] SuperSpeed link detected and bulk-IN timed out. The tool cannot switch the USB port. Use a USB 2.0 port or a USB 2.0 hub.";
        }
        return 0;
    }

    DWORD transferred = 0;
    if (!GetOverlappedResult(m_device, &m_pendingRead, &transferred, FALSE)) {
        m_readPending = false;
        return 0;
    }
    m_readPending = false;

    m_rxBuffer.insert(m_rxBuffer.end(), m_pendingData.begin(),
                      m_pendingData.begin() + transferred);
    return transferred;
}

bool WinUsbBulkTransport::ReadByte(uint8_t& outByte, uint32_t timeoutMs) {
    if (m_rxPos >= m_rxBuffer.size()) {
        if (FillReceiveBuffer(1, timeoutMs) == 0) return false;
    }
    if (m_rxPos >= m_rxBuffer.size()) return false;
    outByte = m_rxBuffer[m_rxPos++];
    return true;
}

size_t WinUsbBulkTransport::Read(uint8_t* buffer, size_t length, uint32_t timeoutMs) {
    if (!IsOpen() || !buffer || length == 0) return 0;

    size_t copied = 0;
    while (copied < length && m_rxPos < m_rxBuffer.size()) {
        buffer[copied++] = m_rxBuffer[m_rxPos++];
    }
    if (copied > 0) return copied;

    const size_t received = FillReceiveBuffer(length, timeoutMs);
    if (received == 0) return 0;

    while (copied < length && m_rxPos < m_rxBuffer.size()) {
        buffer[copied++] = m_rxBuffer[m_rxPos++];
    }
    return copied;
}

size_t WinUsbBulkTransport::Write(const uint8_t* data, size_t length) {
    if (!IsOpen() || !data || length == 0) return 0;

    size_t sent = 0;
    while (sent < length) {
        const DWORD chunk = static_cast<DWORD>(
            std::min<size_t>(kMaxBulkWriteChunk, length - sent));

        OVERLAPPED overlapped{};
        overlapped.hEvent = m_writeEvent;
        ResetEvent(m_writeEvent);

        DWORD written = 0;
        if (!WinUsb_WritePipe(m_winUsb, m_pipeOut,
                              const_cast<PUCHAR>(data + sent), chunk,
                              &written, &overlapped)) {
            if (GetLastError() != ERROR_IO_PENDING) {
                break;
            }
            if (WaitForSingleObject(m_writeEvent, 5000) != WAIT_OBJECT_0) {
                WinUsb_AbortPipe(m_winUsb, m_pipeOut);
                WaitForSingleObject(m_writeEvent, 50);
                break;
            }
            if (!GetOverlappedResult(m_device, &overlapped, &written, FALSE)) {
                break;
            }
        }

        if (written == 0) break;
        sent += written;
    }
    return sent;
}

} // namespace BSLab
