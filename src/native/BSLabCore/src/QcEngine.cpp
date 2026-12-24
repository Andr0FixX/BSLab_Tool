#include "QcEngine.h"
#include <iomanip>
#include <sstream>

namespace BSLab {

namespace {
std::string ToHex8(uint32_t value) {
    std::ostringstream ss;
    ss << std::uppercase << std::hex << std::setw(8) << std::setfill('0') << value;
    return ss.str();
}
} // namespace

QcEngine::QcEngine(BSLab_LogCallback log_cb)
    : m_log_cb(log_cb), m_sahara(log_cb), m_firehose(log_cb) {
}

QcEngine::~QcEngine() {
    if (m_port.IsOpen()) {
        m_port.Close();
    }
}

void QcEngine::Log(BSLab_LogLevel level, const std::string& msg) {
    if (m_log_cb) {
        m_log_cb(static_cast<int>(level), msg.c_str());
    }
}

bool QcEngine::SaharaConnect(
    const std::string& port_name,
    uint32_t& msm_id,
    uint32_t& oem_id,
    uint32_t& model_id,
    std::string& pk_hash
) {
    msm_id = 0;
    oem_id = 0;
    model_id = 0;
    pk_hash.clear();
    m_sahara_ready = false;

    Log(BSLAB_LOG_BROM, "Opening Qualcomm HS-USB QDLoader 9008 Port: " + port_name + "...");

    if (!m_port.Open(port_name, 115200)) {
        Log(BSLAB_LOG_ERROR, "[-] Failed to open " + port_name + " (Port may be locked or device disconnected).");
        return false;
    }

    // 1. Execute Sahara Handshake
    if (!m_sahara.Handshake(m_port, 8000)) {
        m_port.Close();
        return false;
    }

    // 2. Read the real HW_ID / OEM_ID / PK_HASH from Sahara.
    if (m_sahara.ReadChipIdV3(m_port, msm_id, oem_id, model_id, pk_hash)) {
        Log(BSLAB_LOG_INFO, "[EDL] Programmer match inputs: HW_ID=0x" + ToHex8(msm_id) +
                            " OEM_ID=0x" + ToHex8(oem_id) + " PK_HASH=" +
                            (pk_hash.empty() ? std::string("unknown") : pk_hash));
    } else {
        Log(BSLAB_LOG_WARN, "[EDL] Sahara chip ID read failed; programmer match is unverified.");
    }

    m_sahara_ready = true;
    return true;
}

bool QcEngine::BootFirehose(
    const std::wstring& programmer_path,
    BSLab_ProgressCallback progress_cb
) {
    if (!m_sahara_ready || !m_port.IsOpen()) {
        Log(BSLAB_LOG_ERROR, "[-] Firehose boot refused: no open Sahara session on this port.");
        return false;
    }

    // 1. Upload Firehose Programmer into SoC DRAM
    if (!m_sahara.UploadProgrammer(m_port, programmer_path, progress_cb)) {
        m_sahara_ready = false;
        m_port.Close();
        return false;
    }

    // 2. Configure Firehose Storage Mode
    if (!m_firehose.Configure(m_port, QcStorageType::EMMC)) {
        Log(BSLAB_LOG_ERROR, "[-] Firehose storage configuration failed; aborting EDL session.");
        m_sahara_ready = false;
        m_port.Close();
        return false;
    }

    // 3. Multi-LUN GPT scan (UFS presents a GPT per LUN; LUN 0 is not assumed only).
    if (m_firehose.ScanAllLuns(m_port, m_cached_partitions)) {
        Log(BSLAB_LOG_SUCCESS, "[+] Multi-LUN scan loaded " + std::to_string(m_cached_partitions.size()) + " partitions.");
    } else {
        Log(BSLAB_LOG_WARN, "[!] Multi-LUN scan found no GPT on LUN 0..4; partition operations will fail until a GPT is read.");
    }

    m_sahara_ready = false;
    Log(BSLAB_LOG_SUCCESS, "[+] Qualcomm Snapdragon Engine Ready! Storage & Partition Doctor Active.");
    return true;
}

void QcEngine::CloseSession() {
    m_sahara_ready = false;
    if (m_port.IsOpen()) {
        m_port.Close();
    }
}

bool QcEngine::ConnectAndBootFirehose(
    const std::string& port_name,
    const std::wstring& programmer_path,
    BSLab_ProgressCallback progress_cb
) {
    Log(BSLAB_LOG_INFO, "[EDL] Legacy connect: the caller supplied the programmer path. Sahara IDs are read for evidence only; no ID match is applied here.");
    uint32_t msm_id = 0, oem_id = 0, model_id = 0;
    std::string pk_hash;
    if (!SaharaConnect(port_name, msm_id, oem_id, model_id, pk_hash)) {
        return false;
    }
    return BootFirehose(programmer_path, progress_cb);
}

bool QcEngine::ReadGPT(std::vector<GptPartition>& out_partitions, int lun) {
    bool ok = m_firehose.ReadGPT(m_port, out_partitions, lun);
    if (ok) {
        m_cached_partitions = out_partitions;
    }
    return ok;
}

bool QcEngine::ReadAllLuns(std::vector<GptPartition>& out_partitions) {
    bool ok = m_firehose.ScanAllLuns(m_port, out_partitions);
    if (ok) {
        m_cached_partitions = out_partitions;
    }
    return ok;
}

bool QcEngine::ResetFRP(BSLab_ProgressCallback progress_cb) {
    if (m_cached_partitions.empty()) {
        ReadGPT(m_cached_partitions);
    }
    return m_firehose.ResetFRP(m_port, m_cached_partitions, progress_cb);
}

bool QcEngine::FactoryReset(bool wipe_frp, BSLab_ProgressCallback progress_cb) {
    if (m_cached_partitions.empty()) {
        ReadGPT(m_cached_partitions);
    }
    return m_firehose.FactoryResetSafe(m_port, m_cached_partitions, wipe_frp, progress_cb);
}

bool QcEngine::FlashPartition(
    const std::string& name,
    uint64_t start_lba,
    uint64_t sector_count,
    const std::wstring& image_path,
    BSLab_ProgressCallback progress_cb
) {
    return m_firehose.FlashPartition(m_port, name, start_lba, sector_count, image_path, progress_cb);
}

bool QcEngine::ReadPartition(
    const std::string& name,
    uint64_t start_lba,
    uint64_t sector_count,
    const std::wstring& out_path,
    BSLab_ProgressCallback progress_cb
) {
    return m_firehose.ReadPartition(m_port, name, start_lba, sector_count, out_path, progress_cb);
}

bool QcEngine::ErasePartition(
    const std::string& name,
    uint64_t start_lba,
    uint64_t sector_count,
    BSLab_ProgressCallback progress_cb
) {
    return m_firehose.ErasePartition(m_port, name, start_lba, sector_count, progress_cb);
}

bool QcEngine::Reboot() {
    return m_firehose.Reboot(m_port);
}

} // namespace BSLab
