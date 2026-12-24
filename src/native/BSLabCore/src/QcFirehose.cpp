#include "QcFirehose.h"
#include <sstream>
#include <iomanip>
#include <thread>
#include <chrono>
#include <algorithm>
#include <limits>
#include <windows.h>
#include <atomic>

namespace BSLab {

namespace {
std::atomic<bool> g_qc_abort_flag{false};

// Optimized Firehose bulk transfer chunk size (64 KB).
constexpr size_t kQcBulkChunk = 65536;

// A Firehose verdict is carried by the <response value="ACK|NAK" .../> attribute, not
// by a bare word: a genuine ACK also contains rawmode="false", so matching a loose
// "false" (or "true") mixes up success and failure in both directions.
bool ResponseIsNak(const std::string& text) {
    return text.find("value=\"NAK\"") != std::string::npos ||
           text.find("value='NAK'") != std::string::npos;
}

bool ResponseIsAck(const std::string& text) {
    return text.find("value=\"ACK\"") != std::string::npos ||
           text.find("value='ACK'") != std::string::npos;
}

enum class FirehoseVerdict { Ack, Nak, Timeout };

// Firehose may send <log> packets before the <response> packet, so packets are collected
// until an ACK/NAK arrives or the time budget runs out; a reply that carries neither is
// not an acknowledgement.
FirehoseVerdict AwaitResponse(WinSerialPort& port, int timeout_ms, std::string& out_text) {
    const auto deadline = std::chrono::steady_clock::now() + std::chrono::milliseconds(timeout_ms);
    std::vector<uint8_t> buffer(8192);

    while (std::chrono::steady_clock::now() < deadline) {
        size_t bytesRead = port.Read(buffer, buffer.size() - 1, 500);
        if (bytesRead == 0) {
            std::this_thread::sleep_for(std::chrono::milliseconds(20));
            continue;
        }

        buffer[bytesRead] = '\0';
        out_text.append(reinterpret_cast<const char*>(buffer.data()), bytesRead);

        if (ResponseIsNak(out_text)) return FirehoseVerdict::Nak;
        if (ResponseIsAck(out_text)) return FirehoseVerdict::Ack;
    }

    return FirehoseVerdict::Timeout;
}
}

void QcRequestAbort() { g_qc_abort_flag.store(true); }
bool QcAbortRequested() { return g_qc_abort_flag.load(); }
void QcClearAbort() { g_qc_abort_flag.store(false); }

QcFirehose::QcFirehose(BSLab_LogCallback log_cb)
    : m_log_cb(log_cb) {
}

void QcFirehose::Log(BSLab_LogLevel level, const std::string& msg) {
    if (m_log_cb) {
        m_log_cb(static_cast<int>(level), msg.c_str());
    }
}

bool QcFirehose::SendXmlCommand(WinSerialPort& port, const std::string& xml, std::string& out_resp, int timeout_ms) {
    out_resp.clear();

    if (port.Write(reinterpret_cast<const uint8_t*>(xml.c_str()), xml.length()) != xml.length()) {
        Log(BSLAB_LOG_ERROR, "[-] Failed to write Firehose XML packet to port.");
        return false;
    }

    FirehoseVerdict verdict = AwaitResponse(port, timeout_ms, out_resp);
    if (verdict == FirehoseVerdict::Ack) {
        return true;
    }

    if (verdict == FirehoseVerdict::Nak) {
        Log(BSLAB_LOG_WARN, "Firehose returned non-ACK status: " + out_resp);
        return false;
    }

    Log(BSLAB_LOG_WARN, "[UNVERIFIED] Firehose sent no ACK within " + std::to_string(timeout_ms) +
                        " ms, so the command is not treated as acknowledged: " + out_resp);
    return false;
}

bool QcFirehose::Configure(WinSerialPort& port, QcStorageType storage) {
    std::string memName = (storage == QcStorageType::UFS) ? "UFS" : "eMMC";
    Log(BSLAB_LOG_BROM, "[⚡ FIREHOSE] Configuring Storage Interface: " + memName + " (MaxPayload: 1MB)...");
    Log(BSLAB_LOG_INFO, "[EDL] Bulk transfer size: 64KB (optimized).");

    std::stringstream ss;
    ss << "<?xml version=\"1.0\" encoding=\"UTF-8\" ?>\n"
       << "<data>\n"
       << "  <configure MemoryName=\"" << memName << "\" Verbose=\"0\" AlwaysValidate=\"0\" MaxPayloadSizeToTargetInBytes=\"1048576\" />\n"
       << "</data>\n";

    std::string resp;
    if (!SendXmlCommand(port, ss.str(), resp, 5000)) {
        Log(BSLAB_LOG_ERROR, "[-] Firehose configure command was not acknowledged: " + resp);
        return false;
    }

    Log(BSLAB_LOG_SUCCESS, "[+] Qualcomm Firehose Configured! " + memName + " Storage Controller Online.");
    return true;
}

bool QcFirehose::ReadGPT(
    WinSerialPort& port,
    std::vector<GptPartition>& out_partitions,
    int physical_partition_lun,
    bool quiet
) {
    if (!quiet) {
        Log(BSLAB_LOG_BROM, "[⚡ FIREHOSE] Reading GPT Sectors (LBA 0..67) on LUN " + std::to_string(physical_partition_lun) + "...");
    }

    // Request 68 sectors (34 primary + protective MBR = 34KB)
    std::stringstream ss;
    ss << "<?xml version=\"1.0\" encoding=\"UTF-8\" ?>\n"
       << "<data>\n"
       << "  <read SECTOR_SIZE_IN_BYTES=\"512\" num_partition_sectors=\"68\" physical_partition_number=\""
       << physical_partition_lun << "\" start_sector=\"0\" />\n"
       << "</data>\n";

    std::string resp;
    if (!SendXmlCommand(port, ss.str(), resp, 3000)) {
        if (!quiet) Log(BSLAB_LOG_ERROR, "[-] Device rejected Firehose GPT read command.");
        return false;
    }

    // Read the raw binary sector payload streamed back by Firehose. Never synthesize
    // a partition layout when the device did not return a real GPT: flashing against
    // guessed LBAs can write to the wrong blocks and hard-brick the device.
    const size_t expectedBytes = 68 * 512;
    std::vector<uint8_t> rawGpt(expectedBytes, 0);
    size_t received = port.Read(rawGpt, expectedBytes, 3000);

    if (received < expectedBytes) {
        if (!quiet) Log(BSLAB_LOG_ERROR, "[-] Qualcomm GPT read returned only " + std::to_string(received) +
                             " of " + std::to_string(expectedBytes) + " bytes; refusing to guess a partition layout.");
        return false;
    }

    if (rawGpt.size() < sizeof(GptHeaderRaw) + 512 ||
        *reinterpret_cast<const uint64_t*>(rawGpt.data() + 512) != 0x5452415020494645ULL) {
        if (!quiet) Log(BSLAB_LOG_ERROR, "[-] Qualcomm GPT read did not contain a valid EFI PART header; refusing to guess a partition layout.");
        return false;
    }

    bool parseOk = GptParser::Parse(rawGpt.data(), rawGpt.size(), out_partitions);
    if (parseOk && !out_partitions.empty()) {
        Log(BSLAB_LOG_SUCCESS, "[+] Successfully loaded " + std::to_string(out_partitions.size()) + " Qualcomm partitions from GPT!");
    } else {
        if (!quiet) Log(BSLAB_LOG_ERROR, "[-] Failed to parse Qualcomm GPT partition table binary.");
        return false;
    }
    return true;
}

bool QcFirehose::ScanAllLuns(
    WinSerialPort& port,
    std::vector<GptPartition>& out_partitions
) {
    out_partitions.clear();
    std::vector<std::string> seenNames;
    for (int lun = 0; lun <= 4; ++lun) {
        std::vector<GptPartition> parts;
        if (!ReadGPT(port, parts, lun, true)) {
            Log(BSLAB_LOG_INFO, "[EDL] LUN " + std::to_string(lun) + ": no GPT detected.");
            continue;
        }
        for (auto& p : parts) {
            if (p.name.empty()) {
                p.name = "part" + std::to_string(p.index);
            }
            if (std::find(seenNames.begin(), seenNames.end(), p.name) != seenNames.end()) {
                p.name += "_lun" + std::to_string(lun);
            }
            seenNames.push_back(p.name);
            out_partitions.push_back(p);
        }
        Log(BSLAB_LOG_SUCCESS, "[EDL] LUN " + std::to_string(lun) + ": " + std::to_string(parts.size()) + " partitions.");
    }
    return !out_partitions.empty();
}

bool QcFirehose::ReadPartition(
    WinSerialPort& port,
    const std::string& partition_name,
    uint64_t start_sector,
    uint64_t sector_count,
    const std::wstring& out_path,
    BSLab_ProgressCallback progress_cb,
    int physical_partition_lun
) {
    if (sector_count == 0 || sector_count > (std::numeric_limits<uint64_t>::max() / 512ULL)) {
        Log(BSLAB_LOG_ERROR, "[-] Read aborted: invalid sector count for '" + partition_name + "'.");
        return false;
    }

    const uint64_t totalBytes = sector_count * 512ULL;
    QcClearAbort();
    Log(BSLAB_LOG_BROM, "[⚡ FIREHOSE] Reading '" + partition_name + "' (" + std::to_string(sector_count) +
        " sectors / " + std::to_string(totalBytes / 1024ULL) + " KB) from LUN " +
        std::to_string(physical_partition_lun) + "...");

    std::stringstream ss;
    ss << "<?xml version=\"1.0\" encoding=\"UTF-8\" ?>\n"
       << "<data>\n"
       << "  <read SECTOR_SIZE_IN_BYTES=\"512\" num_partition_sectors=\"" << sector_count
       << "\" physical_partition_number=\"" << physical_partition_lun
       << "\" start_sector=\"" << start_sector << "\" />\n"
       << "</data>\n";

    std::string resp;
    if (!SendXmlCommand(port, ss.str(), resp, 5000)) {
        Log(BSLAB_LOG_ERROR, "[-] Device rejected the Firehose read command for '" + partition_name + "': " + resp);
        return false;
    }

    HANDLE hFile = CreateFileW(
        out_path.c_str(),
        GENERIC_WRITE,
        0,
        NULL,
        CREATE_ALWAYS,
        FILE_ATTRIBUTE_NORMAL,
        NULL
    );

    if (hFile == INVALID_HANDLE_VALUE) {
        Log(BSLAB_LOG_ERROR, "[-] Cannot create the dump file on disk.");
        return false;
    }

    const size_t chunkSize = kQcBulkChunk; // 64 KB (optimized bulk transfer)
    std::vector<uint8_t> buffer(chunkSize);
    uint64_t received = 0;
    bool ok = true;
    auto startTime = std::chrono::steady_clock::now();

    while (received < totalBytes) {
        if (QcAbortRequested()) {
            Log(BSLAB_LOG_WARN, "[CANCELLED] Read of '" + partition_name + "' aborted at " +
                                std::to_string(received) + " bytes; the partial dump is not verified.");
            ok = false;
            break;
        }

        size_t want = static_cast<size_t>(std::min<uint64_t>(chunkSize, totalBytes - received));
        size_t got = port.Read(buffer, want, 8000);

        if (got == 0) {
            Log(BSLAB_LOG_ERROR, "[-] Read stalled at " + std::to_string(received) + " of " +
                                 std::to_string(totalBytes) + " bytes; the partial dump is NOT a verified copy.");
            ok = false;
            break;
        }

        DWORD written = 0;
        if (!WriteFile(hFile, buffer.data(), static_cast<DWORD>(got), &written, NULL) || written != got) {
            Log(BSLAB_LOG_ERROR, "[-] Failed writing read data to disk.");
            ok = false;
            break;
        }

        received += got;

        if (progress_cb) {
            int pct = static_cast<int>((received * 100) / totalBytes);
            auto now = std::chrono::steady_clock::now();
            double elapsed = std::chrono::duration<double>(now - startTime).count();
            double speed = (elapsed > 0.05) ? ((received / (1024.0 * 1024.0)) / elapsed) : 0.0;

            std::stringstream pss;
            pss << "Reading " << partition_name << " (" << std::fixed << std::setprecision(1) << speed << " MB/s)";
            progress_cb(pct, pct, partition_name.c_str(), pss.str().c_str());
        }
    }

    FlushFileBuffers(hFile);
    CloseHandle(hFile);

    // Firehose closes a raw read with a small XML response; a NAK invalidates the dump.
    std::vector<uint8_t> tail(4096, 0);
    size_t tailBytes = port.Read(tail, tail.size() - 1, 1500);
    if (tailBytes > 0) {
        tail[tailBytes] = '\0';
        std::string tailText = reinterpret_cast<const char*>(tail.data());
        if (ResponseIsNak(tailText)) {
            Log(BSLAB_LOG_ERROR, "[-] Device reported a read error for '" + partition_name + "': " + tailText);
            ok = false;
        }
    }

    if (!ok || received != totalBytes) {
        Log(BSLAB_LOG_ERROR, "[-] Read of '" + partition_name + "' incomplete (" + std::to_string(received) +
                             " of " + std::to_string(totalBytes) + " bytes). Do not trust this dump.");
        return false;
    }

    Log(BSLAB_LOG_SUCCESS, "[+] Read '" + partition_name + "' to file (" + std::to_string(received) + " bytes).");
    return true;
}

bool QcFirehose::FlashPartition(
    WinSerialPort& port,
    const std::string& partition_name,
    uint64_t start_sector,
    uint64_t sector_count,
    const std::wstring& image_path,
    BSLab_ProgressCallback progress_cb,
    int physical_partition_lun
) {
    // A flag left over from a previous abort must not kill this run before it starts.
    QcClearAbort();
    Log(BSLAB_LOG_BROM, "[⚡ FIREHOSE] Preparing Zero-Copy streaming flash for " + partition_name + "...");

    // 1. Open Source Image File with OS sequential scan optimization
    HANDLE hFile = CreateFileW(
        image_path.c_str(),
        GENERIC_READ,
        FILE_SHARE_READ,
        NULL,
        OPEN_EXISTING,
        FILE_ATTRIBUTE_NORMAL | FILE_FLAG_SEQUENTIAL_SCAN,
        NULL
    );

    if (hFile == INVALID_HANDLE_VALUE) {
        Log(BSLAB_LOG_ERROR, "[-] Cannot open image file on disk.");
        return false;
    }

    LARGE_INTEGER liSize;
    if (!GetFileSizeEx(hFile, &liSize)) {
        CloseHandle(hFile);
        Log(BSLAB_LOG_ERROR, "[-] Could not determine image file size.");
        return false;
    }
    uint64_t totalBytes = static_cast<uint64_t>(liSize.QuadPart);
    if (totalBytes == 0) {
        CloseHandle(hFile);
        Log(BSLAB_LOG_ERROR, "[-] Image file is empty.");
        return false;
    }

    if (sector_count == 0 || sector_count > (std::numeric_limits<uint64_t>::max() / 512ULL)) {
        CloseHandle(hFile);
        Log(BSLAB_LOG_ERROR, "[-] Target partition sector count is invalid or too large.");
        return false;
    }

    uint64_t maxBytes = sector_count * 512ULL;
    if (totalBytes > maxBytes) {
        CloseHandle(hFile);
        Log(BSLAB_LOG_ERROR, "[-] Image size (" + std::to_string(totalBytes) +
                             " bytes) exceeds target partition capacity (" + std::to_string(maxBytes) + " bytes).");
        return false;
    }

    HANDLE hMapping = CreateFileMappingW(hFile, NULL, PAGE_READONLY, 0, 0, NULL);
    if (!hMapping) {
        CloseHandle(hFile);
        Log(BSLAB_LOG_ERROR, "[-] Could not create file mapping for image.");
        return false;
    }
    const uint8_t* pMappedData = static_cast<const uint8_t*>(MapViewOfFile(hMapping, FILE_MAP_READ, 0, 0, 0));
    if (!pMappedData) {
        CloseHandle(hMapping);
        CloseHandle(hFile);
        Log(BSLAB_LOG_ERROR, "[-] Could not map image into memory.");
        return false;
    }

    // Sparse detection: Android sparse images (0xED26FF3A) are flashed chunk-by-chunk.
    if (totalBytes >= sizeof(uint32_t) &&
        *reinterpret_cast<const uint32_t*>(pMappedData) == 0xED26FF3A) {
        Log(BSLAB_LOG_INFO, "[*] Partition '" + partition_name + "' detected as Android Sparse Image (0xED26FF3A). Engaging Firehose sparse chunk streamer...");
        bool sparseOk = FlashSparseImage(port, partition_name, start_sector, sector_count, pMappedData, totalBytes, progress_cb, physical_partition_lun);
        UnmapViewOfFile(pMappedData);
        CloseHandle(hMapping);
        CloseHandle(hFile);
        return sparseOk;
    }

    // 2. Send Firehose <program> XML packet
    std::stringstream ss;
    ss << "<?xml version=\"1.0\" encoding=\"UTF-8\" ?>\n"
       << "<data>\n"
       << "  <program SECTOR_SIZE_IN_BYTES=\"512\" num_partition_sectors=\"" << sector_count
       << "\" physical_partition_number=\"" << physical_partition_lun
       << "\" start_sector=\"" << start_sector
       << "\" filename=\"" << partition_name << ".img\" />\n"
       << "</data>\n";

    std::string resp;
    if (!SendXmlCommand(port, ss.str(), resp, 3000)) {
        UnmapViewOfFile(pMappedData);
        CloseHandle(hMapping);
        CloseHandle(hFile);
        return false;
    }

    // 3. Stream data directly in 64KB chunks (Zero Copy)
    const size_t chunkSize = kQcBulkChunk;
    uint64_t sentBytes = 0;
    auto startTime = std::chrono::steady_clock::now();

    while (sentBytes < totalBytes) {
        size_t toWrite = static_cast<size_t>(std::min(static_cast<uint64_t>(chunkSize), totalBytes - sentBytes));
        if (port.Write(pMappedData + sentBytes, toWrite) != toWrite) {
            UnmapViewOfFile(pMappedData);
            CloseHandle(hMapping);
            CloseHandle(hFile);
            return false;
        }

        sentBytes += toWrite;
        int pct = static_cast<int>((sentBytes * 100) / totalBytes);

        if (progress_cb) {
            auto now = std::chrono::steady_clock::now();
            double elapsed = std::chrono::duration<double>(now - startTime).count();
            double speed = (elapsed > 0.05) ? ((sentBytes / (1024.0 * 1024.0)) / elapsed) : 0.0;

            std::stringstream pss;
            pss << "Writing " << partition_name << " (" << std::fixed << std::setprecision(1) << speed << " MB/s)";
            progress_cb(pct, pct, partition_name.c_str(), pss.str().c_str());
        }
    }

    UnmapViewOfFile(pMappedData);
    CloseHandle(hMapping);
    CloseHandle(hFile);

    // Completion is only confirmed by a Firehose <response value="ACK"/>; a log-only
    // tail or any other reply leaves the flash unverified.
    std::string finalText;
    FirehoseVerdict verdict = AwaitResponse(port, 5000, finalText);

    if (verdict == FirehoseVerdict::Nak) {
        Log(BSLAB_LOG_ERROR, "[-] Firehose rejected flash of " + partition_name + ": " + finalText);
        return false;
    }

    if (verdict != FirehoseVerdict::Ack) {
        Log(BSLAB_LOG_WARN, "[UNVERIFIED] Firehose sent no ACK for the flash of " + partition_name +
                            "; the write is not confirmed: " + finalText);
        return false;
    }

    Log(BSLAB_LOG_SUCCESS, "[+] [ACK] '" + partition_name + "' flash completed with a Firehose ACK. Partition content is NOT read back.");
    return true;
}

// Android sparse image structures (same layout as MTK sparse streamer).
#pragma pack(push, 1)
struct QcAndroidSparseHeader {
    uint32_t magic;
    uint16_t major_version;
    uint16_t minor_version;
    uint16_t file_hdr_sz;
    uint16_t chunk_hdr_sz;
    uint32_t blk_sz;
    uint32_t total_blks;
    uint32_t total_chunks;
    uint32_t image_checksum;
};
struct QcAndroidChunkHeader {
    uint16_t chunk_type;
    uint16_t reserved1;
    uint32_t chunk_sz;
    uint32_t total_sz;
};
#pragma pack(pop)

bool QcFirehose::FlashSparseImage(
    WinSerialPort& port,
    const std::string& partition_name,
    uint64_t start_sector,
    uint64_t sector_count,
    const uint8_t* pData,
    uint64_t totalBytes,
    BSLab_ProgressCallback progress_cb,
    int physical_partition_lun
) {
    if (totalBytes < sizeof(QcAndroidSparseHeader)) return false;

    const QcAndroidSparseHeader* sHdr = reinterpret_cast<const QcAndroidSparseHeader*>(pData);
    // blk_sz must be non-zero and sector-aligned (512 bytes) for this Firehose pipeline.
    if (sHdr->magic != 0xED26FF3A || sHdr->blk_sz == 0 || (sHdr->blk_sz % 512ULL) != 0) return false;
    if (sHdr->file_hdr_sz < sizeof(QcAndroidSparseHeader) ||
        sHdr->chunk_hdr_sz < sizeof(QcAndroidChunkHeader) ||
        static_cast<uint64_t>(sHdr->file_hdr_sz) > totalBytes) {
        Log(BSLAB_LOG_ERROR, "[-] Invalid Android Sparse header sizes for '" + partition_name + "'.");
        return false;
    }

    const uint64_t blk_sz = sHdr->blk_sz;
    const uint64_t partitionBytes = sector_count * 512ULL;
    // Use division to avoid uint64 overflow on total_blks * blk_sz.
    if (blk_sz == 0 || static_cast<uint64_t>(sHdr->total_blks) > (partitionBytes / blk_sz)) {
        Log(BSLAB_LOG_ERROR, "[-] Sparse image for '" + partition_name + "' expands beyond its GPT partition.");
        return false;
    }

    QcClearAbort();
    uint64_t cur_sector = start_sector;
    const uint64_t totalBlocks = sHdr->total_blks;
    uint64_t processedBlocks = 0;
    const uint8_t* ptr = pData + sHdr->file_hdr_sz;
    const uint8_t* endPtr = pData + totalBytes;

    auto startTime = std::chrono::steady_clock::now();

    for (uint32_t c = 0; c < sHdr->total_chunks; ++c) {
        if (QcAbortRequested()) {
            Log(BSLAB_LOG_WARN, "[!] Flash abort requested while streaming sparse partition '" + partition_name + "'.");
            return false;
        }

        if (ptr > endPtr || static_cast<uint64_t>(endPtr - ptr) < sHdr->chunk_hdr_sz) {
            Log(BSLAB_LOG_ERROR, "[-] Truncated sparse chunk header in '" + partition_name + "'.");
            return false;
        }

        const QcAndroidChunkHeader* cHdr = reinterpret_cast<const QcAndroidChunkHeader*>(ptr);
        const uint32_t chunk_blocks = cHdr->chunk_sz;
        // Guard against uint64 overflow of chunk_blocks * blk_sz.
        if (blk_sz != 0 && static_cast<uint64_t>(chunk_blocks) > (std::numeric_limits<uint64_t>::max() / blk_sz)) {
            Log(BSLAB_LOG_ERROR, "[-] Sparse chunk block count overflows its byte size in '" + partition_name + "'.");
            return false;
        }
        const uint64_t chunk_bytes = static_cast<uint64_t>(chunk_blocks) * blk_sz;

        if (static_cast<uint64_t>(cHdr->total_sz) < sHdr->chunk_hdr_sz ||
            static_cast<uint64_t>(cHdr->total_sz) > static_cast<uint64_t>(endPtr - ptr)) {
            Log(BSLAB_LOG_ERROR, "[-] Corrupt sparse chunk bounds in '" + partition_name + "'.");
            return false;
        }

        if (processedBlocks > totalBlocks || chunk_blocks > totalBlocks - processedBlocks) {
            Log(BSLAB_LOG_ERROR, "[-] Sparse chunk block count exceeds the declared total in '" + partition_name + "'.");
            return false;
        }

        if (cHdr->chunk_type == 0xCAC1) { // RAW
            const uint8_t* rawData = ptr + sHdr->chunk_hdr_sz;
            uint64_t rawDataLen = static_cast<uint64_t>(cHdr->total_sz) - sHdr->chunk_hdr_sz;
            if (rawDataLen != chunk_bytes) {
                Log(BSLAB_LOG_ERROR, "[-] Sparse RAW chunk payload does not match its declared block range in '" + partition_name + "'.");
                return false;
            }

            uint64_t sectors = chunk_bytes / 512ULL;
            if (sectors == 0) {
                Log(BSLAB_LOG_ERROR, "[-] Sparse RAW chunk too small in '" + partition_name + "'.");
                return false;
            }

            // Send Firehose <program> for this chunk.
            std::stringstream ss;
            ss << "<?xml version=\"1.0\" encoding=\"UTF-8\" ?>\n"
               << "<data>\n"
               << "  <program SECTOR_SIZE_IN_BYTES=\"512\" num_partition_sectors=\"" << sectors
               << "\" physical_partition_number=\"" << physical_partition_lun
               << "\" start_sector=\"" << cur_sector
               << "\" filename=\"" << partition_name << ".img\" />\n"
               << "</data>\n";
            std::string resp;
            if (!SendXmlCommand(port, ss.str(), resp, 3000)) {
                Log(BSLAB_LOG_ERROR, "[-] Firehose rejected program command for sparse chunk in '" + partition_name + "': " + resp);
                return false;
            }

            const size_t chunkSize = kQcBulkChunk;
            uint64_t sent = 0;
            while (sent < rawDataLen) {
                if (QcAbortRequested()) {
                    Log(BSLAB_LOG_WARN, "[!] Flash abort requested while streaming sparse RAW chunk in '" + partition_name + "'.");
                    return false;
                }
                size_t step = static_cast<size_t>(std::min<uint64_t>(chunkSize, rawDataLen - sent));
                if (port.Write(rawData + sent, step) != step) {
                    Log(BSLAB_LOG_ERROR, "[-] USB write failed during sparse RAW chunk in '" + partition_name + "'.");
                    return false;
                }
                sent += step;
            }

            // Await Firehose ACK for this chunk.
            std::string finalText;
            FirehoseVerdict verdict = AwaitResponse(port, 5000, finalText);
            if (verdict == FirehoseVerdict::Nak) {
                Log(BSLAB_LOG_ERROR, "[-] Firehose rejected sparse RAW chunk in '" + partition_name + "': " + finalText);
                return false;
            }
            if (verdict != FirehoseVerdict::Ack) {
                Log(BSLAB_LOG_WARN, "[UNVERIFIED] Firehose sent no ACK for sparse RAW chunk in '" + partition_name + "': " + finalText);
                return false;
            }

            cur_sector += sectors;
        } else if (cHdr->chunk_type == 0xCAC3) { // DONT_CARE
            if (static_cast<uint64_t>(cHdr->total_sz) != sHdr->chunk_hdr_sz) {
                Log(BSLAB_LOG_ERROR, "[-] Sparse DONT_CARE chunk must not contain payload bytes in '" + partition_name + "'.");
                return false;
            }
            cur_sector += (chunk_bytes / 512ULL);
        } else if (cHdr->chunk_type == 0xCAC2) { // FILL
            if (static_cast<uint64_t>(cHdr->total_sz) != static_cast<uint64_t>(sHdr->chunk_hdr_sz) + 4) {
                Log(BSLAB_LOG_ERROR, "[-] Sparse FILL chunk must contain exactly its 4-byte pattern in '" + partition_name + "'.");
                return false;
            }
            if (chunk_bytes == 0) {
                Log(BSLAB_LOG_ERROR, "[-] Sparse FILL chunk declares zero blocks in '" + partition_name + "'.");
                return false;
            }

            const uint8_t* fillPtr = ptr + sHdr->chunk_hdr_sz;
            uint32_t fillValue = static_cast<uint32_t>(fillPtr[0]) |
                                 (static_cast<uint32_t>(fillPtr[1]) << 8) |
                                 (static_cast<uint32_t>(fillPtr[2]) << 16) |
                                 (static_cast<uint32_t>(fillPtr[3]) << 24);

            uint64_t sectors = chunk_bytes / 512ULL;
            if (sectors == 0) {
                Log(BSLAB_LOG_ERROR, "[-] Sparse FILL chunk too small in '" + partition_name + "'.");
                return false;
            }
            std::stringstream ss;
            ss << "<?xml version=\"1.0\" encoding=\"UTF-8\" ?>\n"
               << "<data>\n"
               << "  <program SECTOR_SIZE_IN_BYTES=\"512\" num_partition_sectors=\"" << sectors
               << "\" physical_partition_number=\"" << physical_partition_lun
               << "\" start_sector=\"" << cur_sector
               << "\" filename=\"" << partition_name << ".img\" />\n"
               << "</data>\n";
            std::string resp;
            if (!SendXmlCommand(port, ss.str(), resp, 3000)) {
                Log(BSLAB_LOG_ERROR, "[-] Firehose rejected program command for sparse FILL chunk in '" + partition_name + "': " + resp);
                return false;
            }

            const size_t fillStepSize = kQcBulkChunk;
            std::vector<uint8_t> fillBuffer(std::min<uint64_t>(chunk_bytes, fillStepSize));
            for (size_t i = 0; i < fillBuffer.size(); ++i) {
                fillBuffer[i] = static_cast<uint8_t>((fillValue >> ((i % 4) * 8)) & 0xFF);
            }

            uint64_t sent = 0;
            while (sent < chunk_bytes) {
                if (QcAbortRequested()) {
                    Log(BSLAB_LOG_WARN, "[!] Flash abort requested while streaming sparse FILL chunk in '" + partition_name + "'.");
                    return false;
                }
                size_t step = static_cast<size_t>(std::min<uint64_t>(fillBuffer.size(), chunk_bytes - sent));
                if (port.Write(fillBuffer.data(), step) != step) {
                    Log(BSLAB_LOG_ERROR, "[-] USB write failed during sparse FILL chunk in '" + partition_name + "'.");
                    return false;
                }
                sent += step;
            }

            std::string finalText2;
            FirehoseVerdict verdict2 = AwaitResponse(port, 5000, finalText2);
            if (verdict2 == FirehoseVerdict::Nak) {
                Log(BSLAB_LOG_ERROR, "[-] Firehose rejected sparse FILL chunk in '" + partition_name + "': " + finalText2);
                return false;
            }
            if (verdict2 != FirehoseVerdict::Ack) {
                Log(BSLAB_LOG_WARN, "[UNVERIFIED] Firehose sent no ACK for sparse FILL chunk in '" + partition_name + "': " + finalText2);
                return false;
            }

            cur_sector += sectors;
        } else if (cHdr->chunk_type == 0xCAC4) { // CRC32
            if (chunk_blocks != 0 ||
                static_cast<uint64_t>(cHdr->total_sz) != static_cast<uint64_t>(sHdr->chunk_hdr_sz) + 4) {
                Log(BSLAB_LOG_ERROR, "[-] Malformed sparse CRC32 metadata chunk in '" + partition_name + "'.");
                return false;
            }
            Log(BSLAB_LOG_WARN, "[!] Sparse CRC32 metadata chunk present in '" + partition_name + "'; checksum is not recomputed by this pipeline.");
        } else {
            std::ostringstream typeHex;
            typeHex << "0x" << std::hex << std::uppercase << cHdr->chunk_type;
            Log(BSLAB_LOG_ERROR, "[-] Unsupported sparse chunk type " + typeHex.str() + " in '" + partition_name + "'.");
            return false;
        }

        processedBlocks += chunk_blocks;
        ptr += cHdr->total_sz;

        if (progress_cb) {
            int filePct = totalBlocks > 0 ? static_cast<int>((processedBlocks * 100) / totalBlocks) : 0;
            auto now = std::chrono::steady_clock::now();
            double elapsed = std::chrono::duration<double>(now - startTime).count();
            double speed = (elapsed > 0.05) ? (((processedBlocks * blk_sz) / (1024.0 * 1024.0)) / elapsed) : 0.0;
            std::stringstream pss;
            pss << "Writing " << partition_name << " (sparse, " << std::fixed << std::setprecision(1) << speed << " MB/s)";
            progress_cb(filePct, filePct, partition_name.c_str(), pss.str().c_str());
        }
    }

    if (processedBlocks != totalBlocks) {
        Log(BSLAB_LOG_ERROR, "[-] Sparse image block count mismatch in '" + partition_name + "': " +
                             std::to_string(processedBlocks) + " of " + std::to_string(totalBlocks) + ".");
        return false;
    }

    Log(BSLAB_LOG_SUCCESS, "[+] [ACK] '" + partition_name + "' sparse flash completed with Firehose ACKs. Partition content is NOT read back.");
    return true;
}

bool QcFirehose::ErasePartition(
    WinSerialPort& port,
    const std::string& partition_name,
    uint64_t start_sector,
    uint64_t sector_count,
    BSLab_ProgressCallback progress_cb,
    int physical_partition_lun
) {
    // Same as FlashPartition: an abort from an earlier operation is not this one's.
    QcClearAbort();
    Log(BSLAB_LOG_BROM, "[⚡ FIREHOSE] Erasing partition '" + partition_name + "' (Sectors: " + std::to_string(sector_count) + ")...");

    if (progress_cb) {
        progress_cb(50, 0, partition_name.c_str(), "Formatting Flash Sectors...");
    }

    std::stringstream ss;
    ss << "<?xml version=\"1.0\" encoding=\"UTF-8\" ?>\n"
       << "<data>\n"
       << "  <erase SECTOR_SIZE_IN_BYTES=\"512\" num_partition_sectors=\"" << sector_count
       << "\" physical_partition_number=\"" << physical_partition_lun
       << "\" start_sector=\"" << start_sector << "\" />\n"
       << "</data>\n";

    std::string resp;
    bool ok = SendXmlCommand(port, ss.str(), resp, 5000);

    if (progress_cb) {
        progress_cb(100, 100, partition_name.c_str(), ok ? "Erase Complete." : "Erase Failed.");
    }

    if (ok) {
        Log(BSLAB_LOG_SUCCESS, "[+] [ACK] Erase of '" + partition_name + "' accepted by Firehose. Partition state is NOT read back - verify on the device.");
    } else {
        Log(BSLAB_LOG_ERROR, "[-] Failed to erase partition '" + partition_name + "': " + resp);
    }
    return ok;
}

bool QcFirehose::ResetFRP(
    WinSerialPort& port,
    const std::vector<GptPartition>& partitions,
    BSLab_ProgressCallback progress_cb
) {
    Log(BSLAB_LOG_BROM, "[⚡ QUALCOMM] Initiating 1-Click Snapdragon FRP Reset...");

    const GptPartition* frp_part = GptParser::FindPartition(partitions, "frp");
    if (!frp_part) {
        frp_part = GptParser::FindPartition(partitions, "config");
    }

    if (!frp_part) {
        Log(BSLAB_LOG_ERROR, "[-] FRP reset aborted: neither 'frp' nor 'config' was found in the live GPT. Refusing to erase an unverified LBA.");
        return false;
    }

    return ErasePartition(port, "frp", frp_part->start_lba, frp_part->sector_count, progress_cb);
}

bool QcFirehose::FactoryResetSafe(
    WinSerialPort& port,
    const std::vector<GptPartition>& partitions,
    bool wipe_frp,
    BSLab_ProgressCallback progress_cb
) {
    Log(BSLAB_LOG_BROM, "[⚡ QUALCOMM] Initiating Safe Factory Reset (Userdata + Metadata)...");

    bool allOk = true;

    const GptPartition* ud_part = GptParser::FindPartition(partitions, "userdata");
    if (ud_part) {
        allOk = ErasePartition(port, "userdata", ud_part->start_lba, ud_part->sector_count, progress_cb) && allOk;
    } else {
        Log(BSLAB_LOG_ERROR, "[-] Factory reset aborted: 'userdata' partition was not found in the live GPT.");
        allOk = false;
    }

    const GptPartition* meta_part = GptParser::FindPartition(partitions, "metadata");
    if (meta_part) {
        allOk = ErasePartition(port, "metadata", meta_part->start_lba, meta_part->sector_count, progress_cb) && allOk;
    }

    if (wipe_frp) {
        allOk = ResetFRP(port, partitions, progress_cb) && allOk;
    }

    if (allOk) {
        Log(BSLAB_LOG_SUCCESS, "[+] [ACK] All factory-reset erase commands were accepted by Firehose. Nothing was read back - verify on the device.");
    } else {
        Log(BSLAB_LOG_ERROR, "[-] Qualcomm Snapdragon Factory Reset did not complete successfully.");
    }
    return allOk;
}

bool QcFirehose::Reboot(WinSerialPort& port) {
    Log(BSLAB_LOG_INFO, "[*] Sending Qualcomm Firehose Power Reset...");

    std::string xml = "<?xml version=\"1.0\" encoding=\"UTF-8\" ?>\n<data>\n  <power value=\"reset\" />\n</data>\n";

    // The device may reset immediately after receiving the power command, so an ACK
    // is not guaranteed. Treat the reboot as successful once the XML was written.
    bool written = port.Write(reinterpret_cast<const uint8_t*>(xml.c_str()), xml.length()) == xml.length();

    port.Close();
    if (written) {
        Log(BSLAB_LOG_SUCCESS, "[+] Device reset command sent. Snapdragon rebooting into system!");
    } else {
        Log(BSLAB_LOG_ERROR, "[-] Failed to send Qualcomm reboot command.");
    }
    return written;
}

} // namespace BSLab
