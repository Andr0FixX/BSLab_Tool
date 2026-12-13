#pragma once

#include <string>
#include <vector>
#include <cstdint>
#include <functional>
#include <atomic>
#include "WinSerialPort.h"
#include "IBslTransport.h"
#include "SpdBslProtocol.h"

namespace BSLab {

/** One record of the loader-reported partition table (name + size only, no LBA). */
struct SpdPartitionEntry {
    std::string name;
    uint64_t size = 0;
};

class SpdFdlEngine {
public:
    using LogCallback = std::function<void(int level, const std::string& msg)>;
    using ProgressCallback = std::function<void(float pct, const std::string& status)>;

    // Default RAM execution addresses for modern Unisoc chipsets (T606, T612, T616, SC9863A)
    // UMS9230 / Tiger T612 loads FDL1 at 0x65000800 (verified for the Beam 1.0 target).
    static constexpr uint32_t FDL1_ADDR_TIGER = 0x65000800;
    static constexpr uint32_t FDL2_ADDR_TIGER = 0x9E000000;
    static constexpr size_t FDL_CHUNK_SIZE    = 2048; // 2KB chunks for BSL MID_DATA

    // Largest partition a caller may pull into RAM through ReadPartitionToBuffer.
    static constexpr uint64_t MAX_PARTITION_READ_BUFFER = 64ull * 1024ull * 1024ull;

    explicit SpdFdlEngine(IBslTransport& serialPort, LogCallback logger = nullptr);
    ~SpdFdlEngine() = default;

    /**
     * Selects the frame trailer used for every following command.
     * BROM traffic uses CRC16; once FDL1 is executing, FDL1/FDL2 expect the
     * 16-bit ones-complement checksum.
     */
    void SetFrameCheck(SpdBslProtocol::FrameCheck mode);
    SpdBslProtocol::FrameCheck GetFrameCheck() const;

    /**
     * Lets the owner abort a long read/write from another thread.
     * The flag is polled between chunks; no command is left half-sent.
     */
    void SetAbortFlag(const std::atomic<bool>* abortFlag);
    void RequestAbort();

    /**
     * Streams FDL binary into target RAM and triggers CPU execution.
     */
    bool LoadFdl(
        const uint8_t* fdlData,
        size_t fdlSize,
        uint32_t loadAddr,
        const std::string& fdlName = "FDL1",
        ProgressCallback progressCb = nullptr
    );

    /**
     * Queries hardware chip type or SoC ID from device.
     * Returns an empty string when the loader gives no usable answer - the
     * chip model is never guessed.
     */
    std::string ReadChipInfo();

    /**
     * Erases a specific partition on the target eMMC/UFS storage (e.g. persist, misc, userdata).
     */
    bool ErasePartition(const std::string& partitionName);

    /**
     * Writes raw partition data in high-speed chunked blocks.
     */
    bool WritePartition(
        const std::string& partitionName,
        const uint8_t* data,
        size_t length,
        ProgressCallback progressCb = nullptr
    );

    /**
     * Sends system reset / reboot command.
     */
    bool RebootDevice();

    /**
     * Queries the partition table the loader reports (CMD_READ_PARTITION -> 0xBA).
     * Each record carries a partition name and its size; the loader exposes no
     * LBA map, so this is not a GPT.
     */
    bool ReadDevicePartitionTable(std::vector<SpdPartitionEntry>& outPartitions);

    /**
     * Reads a partition into outFilePath.
     *
     * Data is streamed into <outFilePath>.partial and the file is only moved
     * into place when exactly expectedSize bytes arrived and READ_END was
     * acknowledged; otherwise the partial file is removed and the call fails.
     * expectedSize must come from the caller (device table / PAC), it is never
     * inferred from device replies.
     */
    bool ReadPartition(
        const std::string& partitionName,
        uint64_t expectedSize,
        const std::string& outFilePath,
        ProgressCallback progressCb = nullptr
    );

    /**
     * Same streaming read as ReadPartition, but into memory.
     * Refuses to buffer more than MAX_PARTITION_READ_BUFFER (64 MiB).
     */
    bool ReadPartitionToBuffer(
        const std::string& partitionName,
        uint64_t expectedSize,
        std::vector<uint8_t>& outData,
        ProgressCallback progressCb = nullptr
    );

private:
    void Log(int level, const std::string& msg);
    bool IsAborted() const;

    bool SendFdl(
        uint16_t cmdType,
        const uint8_t* payload,
        size_t payloadLen,
        uint16_t& outRespType,
        std::vector<uint8_t>& outRespPayload,
        uint32_t timeoutMs
    );

    bool ReadPartitionStream(
        const std::string& partitionName,
        uint64_t expectedSize,
        ProgressCallback progressCb,
        const std::function<bool(const uint8_t*, size_t)>& sink
    );

    static std::vector<uint8_t> EncodePartitionName(const std::string& name);
    static void AppendLe32(std::vector<uint8_t>& out, uint32_t value);
    static std::string Hex16(uint16_t value);

    IBslTransport& m_port;
    LogCallback m_logger;
    SpdBslProtocol::FrameCheck m_checkMode = SpdBslProtocol::FrameCheck::Crc16;
    const std::atomic<bool>* m_abortFlag = nullptr;
    std::atomic<bool> m_abortRequested{false};
};

} // namespace BSLab
