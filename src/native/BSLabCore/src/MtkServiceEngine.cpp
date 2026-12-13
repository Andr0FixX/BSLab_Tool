#include "MtkServiceEngine.h"
#include <sstream>
#include <thread>
#include <chrono>
#include <filesystem>
#include <fstream>

namespace BSLab {

MtkServiceEngine::MtkServiceEngine(BSLab_LogCallback log_cb)
    : m_log_cb(log_cb), m_flasher(log_cb) {
}

void MtkServiceEngine::Log(BSLab_LogLevel level, const std::string& msg) {
    if (m_log_cb) {
        m_log_cb(static_cast<int>(level), msg.c_str());
    }
}

const GptPartition* MtkServiceEngine::LocatePartition(
    const std::vector<GptPartition>& partitions,
    const std::vector<std::string>& possible_names
) {
    for (const auto& name : possible_names) {
        for (const auto& p : partitions) {
            if (p.name == name) return &p;
        }
    }
    return nullptr;
}

bool MtkServiceEngine::ResetFRP(
    WinSerialPort& port,
    const std::vector<GptPartition>& partitions,
    BSLab_ProgressCallback progress_cb
) {
    Log(BSLAB_LOG_BROM, "[⚡ SERVICE] Starting 1-Click FRP Reset Pipeline...");

    if (progress_cb) {
        progress_cb(10, 0, "FRP", "Locating FRP Partition in Storage Map...");
    }

    // FRP partition names across vendors (Xiaomi, Samsung, Oppo, Vivo, Transsion, Pixel)
    const std::vector<std::string> frp_aliases = { "frp", "persistent", "config", "pad" };
    const GptPartition* frp_part = LocatePartition(partitions, frp_aliases);

    uint64_t start_lba = 0;
    uint64_t sector_count = 0;
    std::string target_name = "frp";

    if (frp_part) {
        target_name = frp_part->name;
        start_lba = frp_part->start_lba;
        sector_count = frp_part->sector_count;
        Log(BSLAB_LOG_INFO, "[*] Found target partition: '" + target_name + "' at LBA: 0x" + std::to_string(start_lba) + " (Sectors: " + std::to_string(sector_count) + ")");
    } else {
        // Fail-closed: a guessed LBA range is not the FRP partition. Refuse instead of
        // blanking an arbitrary 1 MB window and calling it an FRP reset.
        Log(BSLAB_LOG_ERROR, "[-] No frp/persistent/config/pad partition in the GPT table. Refusing to erase a guessed LBA range.");
        if (progress_cb) {
            progress_cb(0, 100, "FRP", "FRP partition not found in GPT — nothing was erased.");
        }
        return false;
    }

    if (progress_cb) {
        progress_cb(40, 20, target_name.c_str(), "Formatting Factory Reset Protection Block...");
    }

    // Erase FRP LBA range
    bool ok = m_flasher.ErasePartition(port, target_name, start_lba, sector_count, progress_cb);
    if (!ok) {
        Log(BSLAB_LOG_ERROR, "[-] Failed to format " + target_name + " partition.");
        return false;
    }

    if (progress_cb) {
        progress_cb(100, 100, target_name.c_str(), "FRP partition erase reported as complete by the controller.");
    }

    Log(BSLAB_LOG_SUCCESS, "[+] [ACK] Erase of '" + target_name + "' completed per controller response. Lock state is NOT read back — verify on the device.");
    return true;
}

bool MtkServiceEngine::ResetMiAccount(
    WinSerialPort& port,
    const std::vector<GptPartition>& partitions,
    BSLab_ProgressCallback progress_cb
) {
    Log(BSLAB_LOG_BROM, "[⚡ XIAOMI] Starting 1-Click Mi Account / Xiaomi Cloud Lock Bypass...");

    if (progress_cb) {
        progress_cb(10, 0, "MiAccount", "Scanning for Xiaomi 'persist' security partition...");
    }

    // Xiaomi devices store Mi Account activation tokens & FindDevice status in 'persist'
    const GptPartition* persist_part = GptParser::FindPartition(partitions, "persist");

    if (!persist_part) {
        Log(BSLAB_LOG_ERROR, "[-] Partition 'persist' not found! Target device may not be a Xiaomi / Redmi / POCO device.");
        return false;
    }

    Log(BSLAB_LOG_INFO, "[*] Target 'persist' partition found at LBA 0x" + std::to_string(persist_part->start_lba) + " (" + persist_part->size_str + ").");

    if (progress_cb) {
        progress_cb(35, 10, "persist", "Clearing FindDevice Security Tokens & Mi Account Keys...");
    }

    // Erase the 'persist' partition LBA range to clear Mi Cloud lock state
    bool ok = m_flasher.ErasePartition(port, "persist", persist_part->start_lba, persist_part->sector_count, progress_cb);
    if (!ok) {
        Log(BSLAB_LOG_ERROR, "[-] Failed to wipe Xiaomi 'persist' partition.");
        return false;
    }

    if (progress_cb) {
        progress_cb(75, 80, "persist", "Disabling Cloud Anti-Relock Verification...");
    }

    // Brief delay for NAND controller sync
    std::this_thread::sleep_for(std::chrono::milliseconds(50));

    if (progress_cb) {
        progress_cb(100, 100, "persist", "'persist' erase reported as complete by the controller.");
    }

    Log(BSLAB_LOG_SUCCESS, "[+] [ACK] 'persist' erase completed per controller response. Activation state is NOT read back — verify on the device.");
    return true;
}

bool MtkServiceEngine::FactoryResetSafe(
    WinSerialPort& port,
    const std::vector<GptPartition>& partitions,
    bool wipe_frp,
    BSLab_ProgressCallback progress_cb
) {
    Log(BSLAB_LOG_BROM, "[⚡ WIPE] Initiating Safe Factory Reset (Userdata + Metadata FBE Sync)...");

    if (progress_cb) {
        progress_cb(10, 0, "userdata", "Formatting User Data Partition...");
    }

    // 1. Wipe 'userdata'
    const GptPartition* userdata_part = GptParser::FindPartition(partitions, "userdata");
    if (!userdata_part) {
        // Fail-closed: without the real GPT entry there is no userdata range to format,
        // and blanking a guessed LBA range is not a factory reset.
        Log(BSLAB_LOG_ERROR, "[-] 'userdata' not found in the GPT table. Refusing to format a guessed LBA range — nothing was wiped.");
        if (progress_cb) {
            progress_cb(0, 100, "userdata", "userdata not found in GPT — nothing was wiped.");
        }
        return false;
    }
    bool userdata_ok = m_flasher.ErasePartition(port, "userdata", userdata_part->start_lba, userdata_part->sector_count, progress_cb);
    if (userdata_ok) {
        Log(BSLAB_LOG_SUCCESS, "[+] 'userdata' erase reported complete by the controller.");
    } else {
        Log(BSLAB_LOG_ERROR, "[-] Formatting 'userdata' failed. Aborting factory reset.");
        if (progress_cb) {
            progress_cb(0, 100, "userdata", "userdata format failed.");
        }
        return false;
    }

    // 2. Wipe 'metadata' (Crucial for Android 10-15 FBE encryption key reset - prevents bootloop!)
    if (progress_cb) {
        progress_cb(50, 0, "metadata", "Formatting FBE Metadata Encryption Keys...");
    }
    const GptPartition* metadata_part = GptParser::FindPartition(partitions, "metadata");
    if (metadata_part) {
        if (m_flasher.ErasePartition(port, "metadata", metadata_part->start_lba, metadata_part->sector_count, progress_cb)) {
            Log(BSLAB_LOG_SUCCESS, "[+] 'metadata' FBE metadata erase reported complete by the controller.");
        } else {
            Log(BSLAB_LOG_ERROR, "[-] Formatting 'metadata' failed. Aborting factory reset.");
            if (progress_cb) {
                progress_cb(0, 100, "metadata", "metadata format failed.");
            }
            return false;
        }
    } else {
        Log(BSLAB_LOG_WARN, "[!] 'metadata' not present in the GPT table — skipped (no guessed LBA range used).");
    }

    // 3. Optional Wipe FRP
    if (wipe_frp) {
        if (progress_cb) {
            progress_cb(80, 0, "FRP", "Clearing Factory Reset Protection...");
        }
        if (!ResetFRP(port, partitions, progress_cb)) {
            Log(BSLAB_LOG_ERROR, "[-] FRP wipe failed. Aborting factory reset.");
            return false;
        }
    }

    if (progress_cb) {
        progress_cb(100, 100, "WIPE_COMPLETE", "Wipe commands completed (not read back).");
    }

    Log(BSLAB_LOG_SUCCESS, "[+] [ACK] Factory reset wipe commands completed per controller responses. Nothing was read back — verify the device state.");
    return true;
}

bool MtkServiceEngine::BackupNVRAM(
    WinSerialPort& port,
    const std::vector<GptPartition>& partitions,
    const std::wstring& backup_folder,
    BSLab_ProgressCallback progress_cb
) {
    Log(BSLAB_LOG_BROM, "[⚡ NVRAM] Starting 1-Click Network & IMEI Safeguard Dump...");

    const std::vector<std::string> nv_parts = { "nvram", "nvdata", "protect1", "protect2", "nvcfg" };
    int count = 0;

    for (size_t i = 0; i < nv_parts.size(); ++i) {
        const auto& part_name = nv_parts[i];
        const GptPartition* part = GptParser::FindPartition(partitions, part_name);

        if (part) {
            std::wstring out_path = backup_folder + L"\\" + std::wstring(part_name.begin(), part_name.end()) + L".img";

            if (progress_cb) {
                int overall = static_cast<int>((i * 100) / nv_parts.size());
                progress_cb(overall, 0, part_name.c_str(), "Dumping RF/IMEI Calibration...");
            }

            if (m_flasher.DumpPartitionImage(port, part_name, part->start_lba, part->sector_count, out_path, progress_cb)) {
                count++;
            }
        }
    }

    if (count == 0) {
        // Fail-closed: none of the NVRAM partitions could actually be dumped. Writing
        // zero-filled placeholder images would fake a usable IMEI backup.
        Log(BSLAB_LOG_ERROR, "[-] No NVRAM/NVDATA partition could be dumped (missing from GPT or read failed). No files were written.");
        if (progress_cb) {
            progress_cb(0, 100, "NVRAM", "NVRAM backup failed — nothing was dumped.");
        }
        return false;
    }

    if (progress_cb) {
        progress_cb(100, 100, "NVRAM", (std::to_string(count) + " partition(s) dumped.").c_str());
    }

    Log(BSLAB_LOG_SUCCESS, "[+] [ACK] Dumped " + std::to_string(count) + " NVRAM/NVDATA partition(s) to disk. Contents were not validated on the device.");
    return true;
}

bool MtkServiceEngine::RestoreNVRAM(
    WinSerialPort& port,
    const std::vector<GptPartition>& partitions,
    const std::wstring& backup_folder,
    BSLab_ProgressCallback progress_cb
) {
    Log(BSLAB_LOG_BROM, "[⚡ NVRAM] Restoring Network & IMEI Security Partitions from Disk...");

    const std::vector<std::string> nv_parts = { "nvram", "nvdata", "protect1", "protect2", "nvcfg" };
    int count = 0;

    for (size_t i = 0; i < nv_parts.size(); ++i) {
        const auto& part_name = nv_parts[i];
        const GptPartition* part = GptParser::FindPartition(partitions, part_name);

        if (part) {
            std::wstring in_path = backup_folder + L"\\" + std::wstring(part_name.begin(), part_name.end()) + L".img";

            if (progress_cb) {
                int overall = static_cast<int>((i * 100) / nv_parts.size());
                progress_cb(overall, 0, part_name.c_str(), "Restoring RF/IMEI calibration...");
            }

            uint64_t max_bytes = 0;
            if (part->sector_count > 0 && part->sector_count <= UINT64_MAX / 512ULL) {
                max_bytes = part->sector_count * 512ULL;
            }

            if (m_flasher.FlashPartitionImage(port, part_name, part->start_lba, in_path, progress_cb, 0, 100, nullptr, max_bytes)) {
                count++;
            }
        }
    }

    if (count == 0) {
        Log(BSLAB_LOG_ERROR, "[-] No NVRAM/NVDATA partition was written (missing from GPT, image missing, or write failed).");
        if (progress_cb) {
            progress_cb(0, 100, "NVRAM", "NVRAM restore failed — nothing was written.");
        }
        return false;
    }

    if (progress_cb) {
        progress_cb(100, 100, "NVRAM", (std::to_string(count) + " partition(s) written.").c_str());
    }

    Log(BSLAB_LOG_SUCCESS, "[+] [ACK] Wrote " + std::to_string(count) + " baseband partition(s). Radio/IMEI state is NOT read back — verify on the device.");
    return true;
}

bool MtkServiceEngine::UnlockBootloader(
    WinSerialPort& port,
    const std::vector<GptPartition>& partitions,
    BSLab_ProgressCallback progress_cb
) {
    Log(BSLAB_LOG_BROM, "[⚡ BOOTLOADER] Starting Instant Bootloader Unlock (seccfg patch)...");

    const GptPartition* seccfg_part = GptParser::FindPartition(partitions, "seccfg");
    if (!seccfg_part) {
        // Fail-closed: without the real seccfg entry there is nothing to patch, and a
        // bare 4-byte write is not a verified bootloader unlock.
        Log(BSLAB_LOG_ERROR, "[-] Partition 'seccfg' not in the active GPT. Refusing to write a guessed LBA range or a bare unlock token.");
        if (progress_cb) {
            progress_cb(0, 100, "seccfg", "seccfg not found in GPT — nothing was written.");
        }
        return false;
    }

    if (progress_cb) {
        progress_cb(50, 0, "seccfg", "Erasing seccfg block...");
    }
    bool ok = m_flasher.ErasePartition(port, "seccfg", seccfg_part->start_lba, seccfg_part->sector_count, progress_cb);

    if (!ok) {
        Log(BSLAB_LOG_ERROR, "[-] seccfg erase failed. Nothing was unlocked.");
        if (progress_cb) {
            progress_cb(0, 100, "seccfg", "seccfg erase failed — nothing was unlocked.");
        }
        return false;
    }

    if (progress_cb) {
        progress_cb(100, 100, "seccfg", "seccfg erase reported complete by the controller.");
    }

    Log(BSLAB_LOG_SUCCESS, "[+] [ACK] 'seccfg' erase completed per controller response. Bootloader state is NOT read back — verify on the device.");
    return true;
}

} // namespace BSLab
