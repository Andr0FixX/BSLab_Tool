#pragma once

#include <string>
#include <vector>
#include <atomic>
#include <mutex>
#include <memory>
#include <functional>
#include "WinSerialPort.h"
#include "SpdBslProtocol.h"
#include "SpdPacParser.h"
#include "SpdFdlEngine.h"

namespace BSLab {

class WinUsbBulkTransport;

struct UnisocPortInfo {
    std::string port;
    std::string description;
    std::string hwid;
};

/** One partition as reported by the Unisoc read path. */
struct UnisocPartitionInfo {
    int index = 0;
    std::string name;
    uint64_t start_lba = 0;   // 0 when the loader exposed no LBA map
    uint64_t end_lba = 0;
    uint64_t sector_count = 0;
    uint64_t size_bytes = 0;
    std::string size_str;
    std::string filesystem;
    bool is_slot_a = false;
    bool is_slot_b = false;
};

/**
 * Result of a Unisoc partition-table read.
 * from_uefi_gpt is true only when a real GPT header + entry array was parsed;
 * otherwise the entries come from the loader's name+size table and carry no LBA.
 */
struct UnisocGptResult {
    bool from_uefi_gpt = false;
    std::string source_partition;
    uint32_t sector_size = 512;
    std::vector<UnisocPartitionInfo> partitions;
    std::string notes;
};

class UnisocEngine {
public:
    using LogCallback = std::function<void(int level, const std::string& msg)>;
    using ProgressCallback = std::function<void(int overall_pct, int file_pct, const char* part_name, const char* status_text)>;

    // Default NV / calibration partitions attempted by BackupSecurity.
    static const std::vector<std::string>& DefaultSecurityPartitions();

    explicit UnisocEngine(LogCallback logger = nullptr);
    ~UnisocEngine();

    void SetLogger(LogCallback logger) { m_logger = logger; }

    /**
     * Enumerate all connected Unisoc / Spreadtrum COM ports.
     */
    static std::vector<UnisocPortInfo> ScanPorts();

    /**
     * Registers standalone FDL1 / FDL2 loader binaries.
     * The next Connect() with an empty PAC path loads these files instead of
     * extracting the loaders from an archive. Full PAC flashing still needs a PAC.
     */
    bool SetStandaloneFdlPaths(
        const std::string& fdl1Path,
        const std::string& fdl2Path
    );

    /**
     * Connects to device, traps BSL 0x7E sync, and loads FDL1/FDL2 from a PAC,
     * or from the standalone FDL paths registered with SetStandaloneFdlPaths().
     */
    bool Connect(
        const std::string& portName,
        const std::string& pacPath = "",
        ProgressCallback progressCb = nullptr,
        int baudRate = 115200
    );

    /**
     * Flashes complete PAC firmware archive to target device.
     */
    bool FlashFirmware(
        const std::string& portName,
        const std::string& pacPath,
        bool rebootAfter = true,
        ProgressCallback progressCb = nullptr
    );

    /**
     * Flashes only the comma-separated partition names (empty string = every
     * downloadable, non-FDL partition). Names are matched case-insensitively.
     */
    bool FlashSelected(
        const std::string& portName,
        const std::string& pacPath,
        const std::string& partitionsCsv,
        bool rebootAfter = true,
        ProgressCallback progressCb = nullptr
    );

    /**
     * 1-Click FRP Unlock for Unisoc devices (erases persist / misc).
     */
    bool ResetFRP(
        const std::string& portName,
        const std::string& pacPath = "",
        ProgressCallback progressCb = nullptr
    );

    /**
     * 1-Click Factory Reset for Unisoc devices (erases userdata & cache).
     */
    bool FactoryReset(
        const std::string& portName,
        const std::string& pacPath = "",
        ProgressCallback progressCb = nullptr
    );

    /**
     * Erases one partition through the FDL erase command (ACK-only, not read back).
     */
    bool ErasePartition(
        const std::string& portName,
        const std::string& pacPath,
        const std::string& partitionName,
        ProgressCallback progressCb = nullptr
    );

    /**
     * Writes one raw image file into a single partition through the FDL write path.
     * The image is read from disk first and the write starts only when the file is
     * non-empty and no larger than the size the loader reports for that partition
     * (when the loader reports a size). ACK-only: the partition is not read back.
     */
    bool FlashPartition(
        const std::string& portName,
        const std::string& pacPath,
        const std::string& partitionName,
        const std::string& imagePath,
        ProgressCallback progressCb = nullptr
    );

    /**
     * Streams one partition into outFilePath.
     * expectedSize must come from the caller (device table / PAC); the read is
     * only accepted when exactly that many bytes arrived and READ_END was ACKed.
     */
    bool ReadPartition(
        const std::string& portName,
        const std::string& pacPath,
        const std::string& partitionName,
        uint64_t expectedSize,
        const std::string& outFilePath,
        ProgressCallback progressCb = nullptr
    );

    /**
     * Reads the partition table.
     * When a gpt/pgpt/sgpt partition is readable its UEFI GPT is parsed
     * (from_uefi_gpt = true, real LBAs). Otherwise the loader's name+size table
     * is returned with from_uefi_gpt = false and every LBA left at 0 - no LBA
     * is ever invented.
     */
    bool ReadGPT(
        const std::string& portName,
        const std::string& pacPath,
        UnisocGptResult& outResult,
        ProgressCallback progressCb = nullptr
    );

    /**
     * Backs up the NV / calibration partitions (or the caller's CSV list) into
     * outDir and writes backup_manifest.json with byte counts and SHA-256.
     * Files are re-read from disk for hashing; device contents are not re-read.
     */
    bool BackupSecurity(
        const std::string& portName,
        const std::string& pacPath,
        const std::string& outDir,
        const std::string& partitionsCsv,
        std::string& outManifestJson,
        ProgressCallback progressCb = nullptr
    );

    /**
     * Reboots device to system.
     */
    bool Reboot(const std::string& portName);

    /**
     * Aborts any ongoing Unisoc operation.
     */
    void Abort();

private:
    void Log(int level, const std::string& msg);

    //
    // The Unisoc BootROM can answer on two different transports:
    //  - raw USB bulk endpoints (WinUSB), used by the UMS9230 BROM, and
    //  - a classic COM port, used by older Unisoc chips.
    // Only one of them is open at a time; Port() returns the active one.
    //
    IBslTransport& Port();
    bool IsTransportOpen() const;
    void CloseTransports();
    // Tries the USB bulk transport first. Returns false (with a log line that
    // says why) when the device is absent or not bound to WinUSB.
    bool OpenUsbBulk();

    std::unique_ptr<WinUsbBulkTransport> m_usb;

    // Builds an FDL engine on the live port with the trailer mode the current
    // session expects (CRC16 in BROM, checksum once FDL1 is executing) and this
    // engine's abort flag attached.
    std::unique_ptr<SpdFdlEngine> CreateFdl();

    // Reuses the live FDL session when one is already open (multi-partition
    // reads keep one session instead of re-trapping BROM), otherwise connects.
    bool EnsureSession(
        const std::string& portName,
        const std::string& pacPath,
        ProgressCallback progressCb
    );

    std::atomic<bool> m_abortRequested{false};
    // Streams the registered standalone FDL1/FDL2 files into RAM on the live port.
    bool LoadStandaloneFdl(ProgressCallback progressCb);

    std::atomic<bool> m_fdlActive{false};
    std::string m_standaloneFdl1Path;
    std::string m_standaloneFdl2Path;
    std::mutex m_mutex;
    WinSerialPort m_serial;
    LogCallback m_logger;
};

} // namespace BSLab
