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
    int physical_partition_lun
) {
    Log(BSLAB_LOG_BROM, "[⚡ FIREHOSE] Reading GPT Sectors (LBA 0..67) on LUN " + std::to_string(physical_partition_lun) + "...");

    // Request 68 sectors (34 primary + protective MBR = 34KB)
    std::stringstream ss;
    ss << "<?xml version=\"1.0\" encoding=\"UTF-8\" ?>\n"
       << "<data>\n"
       << "  <read SECTOR_SIZE_IN_BYTES=\"512\" num_partition_sectors=\"68\" physical_partition_number=\""
       << physical_partition_lun << "\" start_sector=\"0\" />\n"
       << "</data>\n";

    std::string resp;
    if (!SendXmlCommand(port, ss.str(), resp, 3000)) {
        Log(BSLAB_LOG_ERROR, "[-] Device rejected Firehose GPT read command.");
        return false;
    }

    // Read the raw binary sector payload streamed back by Firehose. Never synthesize
    // a partition layout when the device did not return a real GPT: flashing against
    // guessed LBAs can write to the wrong blocks and hard-brick the device.
    const size_t expectedBytes = 68 * 512;
    std::vector<uint8_t> rawGpt(expectedBytes, 0);
    size_t received = port.Read(rawGpt, expectedBytes, 3000);

    if (received < expectedBytes) {
        Log(BSLAB_LOG_ERROR, "[-] Qualcomm GPT read returned only " + std::to_string(received) +
                             " of " + std::to_string(expectedBytes) + " bytes; refusing to guess a partition layout.");
        return false;
    }

    if (rawGpt.size() < sizeof(GptHeaderRaw) + 512 ||
        *reinterpret_cast<const uint64_t*>(rawGpt.data() + 512) != 0x5452415020494645ULL) {
        Log(BSLAB_LOG_ERROR, "[-] Qualcomm GPT read did not contain a valid EFI PART header; refusing to guess a partition layout.");
        return false;
    }

    bool parseOk = GptParser::Parse(rawGpt.data(), rawGpt.size(), out_partitions);
    if (parseOk && !out_partitions.empty()) {
        Log(BSLAB_LOG_SUCCESS, "[+] Successfully loaded " + std::to_string(out_partitions.size()) + " Qualcomm partitions from GPT!");
    } else {
        Log(BSLAB_LOG_ERROR, "[-] Failed to parse Qualcomm GPT partition table binary.");
        return false;
    }
    return true;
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

    const size_t chunkSize = 262144; // 256 KB (under MaxPayloadSizeToTargetInBytes)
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

    // 3. Stream data directly in 256KB chunks (Zero Copy)
    const size_t chunkSize = 262144; // 256 KB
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
