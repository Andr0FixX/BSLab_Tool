#pragma once

#include "WinSerialPort.h"
#include "QcSahara.h"
#include "QcFirehose.h"
#include "GptParser.h"
#include "../include/BSLabCore.h"
#include <string>
#include <vector>

namespace BSLab {

class QcEngine {
public:
    QcEngine(BSLab_LogCallback log_cb = nullptr);
    ~QcEngine();

    // Connects to COM port, executes Sahara handshake, and injects Firehose Programmer
    // (legacy one-call path; the programmer is used as supplied).
    bool ConnectAndBootFirehose(
        const std::string& port_name,
        const std::wstring& programmer_path,
        BSLab_ProgressCallback progress_cb = nullptr
    );

    // Phase 1: open the port, run Sahara handshake and read the real HW_ID / OEM_ID / PK_HASH.
    // The port stays open in image-transfer-pending mode for BootFirehose().
    bool SaharaConnect(
        const std::string& port_name,
        uint32_t& msm_id,
        uint32_t& oem_id,
        uint32_t& model_id,
        std::string& pk_hash
    );

    // Phase 2: upload the caller-matched programmer, configure Firehose and scan all LUNs.
    bool BootFirehose(
        const std::wstring& programmer_path,
        BSLab_ProgressCallback progress_cb = nullptr
    );

    // Closes an open Sahara session (for example when no programmer matched the chip ID).
    void CloseSession();

    // Reads Live GPT from LUN 0
    bool ReadGPT(std::vector<GptPartition>& out_partitions, int lun = 0);

    // Scans LUN 0..4 and returns partitions with duplicate/empty names normalized.
    bool ReadAllLuns(std::vector<GptPartition>& out_partitions);

    // 1-Click Service Operations
    bool ResetFRP(BSLab_ProgressCallback progress_cb = nullptr);
    bool FactoryReset(bool wipe_frp, BSLab_ProgressCallback progress_cb = nullptr);
    bool FlashPartition(const std::string& name, uint64_t start_lba, uint64_t sector_count, const std::wstring& image_path, BSLab_ProgressCallback progress_cb = nullptr);
    bool ReadPartition(const std::string& name, uint64_t start_lba, uint64_t sector_count, const std::wstring& out_path, BSLab_ProgressCallback progress_cb = nullptr);
    bool ErasePartition(const std::string& name, uint64_t start_lba, uint64_t sector_count, BSLab_ProgressCallback progress_cb = nullptr);
    bool Reboot();

    WinSerialPort& GetPort() { return m_port; }

private:
    BSLab_LogCallback m_log_cb;
    WinSerialPort m_port;
    QcSahara m_sahara;
    QcFirehose m_firehose;
    std::vector<GptPartition> m_cached_partitions;
    bool m_sahara_ready = false;

    void Log(BSLab_LogLevel level, const std::string& msg);
};

} // namespace BSLab
