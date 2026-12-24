/**
 * BS Lab Tool v2.0 PRO — Enterprise Native Core Engine
 * Architecture: C++20 Win32 High-Speed Hardware Abstraction Layer
 * Exports standard C-ABI interface for C# WPF (.NET) P/Invoke Interop
 * 
 * Proprietary to: BS Lab & Mobile Traders (Syed Bisharat Ali)
 */

#pragma once

#ifdef _WIN32
    #ifdef BSLABCORE_EXPORTS
        #define BSLAB_API extern "C" __declspec(dllexport)
    #else
        #define BSLAB_API extern "C" __declspec(dllimport)
    #endif
#else
    #define BSLAB_API extern "C"
#endif

#include <stdint.h>
#include <stdbool.h>

#ifdef __cplusplus
extern "C" {
#endif

// Log Levels matching C# UI Console
typedef enum {
    BSLAB_LOG_INFO    = 0,
    BSLAB_LOG_BROM    = 1,
    BSLAB_LOG_SUCCESS = 2,
    BSLAB_LOG_WARN    = 3,
    BSLAB_LOG_ERROR   = 4,
    BSLAB_LOG_DEBUG   = 5
} BSLab_LogLevel;

// Callback Signatures for Non-Blocking C# WPF Telemetry
typedef void (*BSLab_ProgressCallback)(int overall_pct, int file_pct, const char* part_name, const char* status_text);
typedef void (*BSLab_LogCallback)(int log_level, const char* message);

// ============================================================================
// SYSTEM & CORE ENGINE INITIALIZATION
// ============================================================================

#define BSLABCORE_ABI_VERSION 1u
BSLAB_API const char* BSLab_GetVersion(void);
// Returns the major ABI version implemented by this library. Call before any other
// API and reject the library unless this equals BSLABCORE_ABI_VERSION.
BSLAB_API uint32_t BSLab_GetAbiVersion(void);

BSLAB_API bool BSLab_Initialize(BSLab_LogCallback log_cb);
BSLAB_API void BSLab_Shutdown(void);

// ============================================================================
// MEDIATEK (MTK) HIGH-SPEED PROTOCOL ENGINE
// ============================================================================

/**
 * Executes sub-millisecond 4-Phase MTK BROM/Preloader Hardware Synchronization.
 * @param port_name e.g. "COM12"
 * @param timeout_ms Max milliseconds to wait for connection
 * @param out_hw_code Pointer to store detected Chipset ID (e.g. 0x6768 for Helio G85)
 * @return true if 4-Phase handshake verified
 */
BSLAB_API bool BSLab_MTK_SyncHandshake(
    const char* port_name,
    int timeout_ms,
    uint16_t* out_hw_code
);

/**
 * High-Speed Slot-Aware Firmware Flasher via authenticated Download Agent (DA).
 */
BSLAB_API bool BSLab_MTK_LoadDA(
    const char* port_name,
    const char* da_path,
    BSLab_ProgressCallback progress_cb
);

/**
 * Reads Live GPT Partition Table from eMMC / UFS storage.
 * Returns UTF-8 JSON representation in out_json_buffer.
 */
BSLAB_API bool BSLab_MTK_ReadGPT(
    const char* port_name,
    char* out_json_buffer,
    int max_buffer_len,
    int* out_partition_count
);

/**
 * High-Speed Zero-Copy Partition Flasher via Win32 MapViewOfFile.
 */
BSLAB_API bool BSLab_MTK_FlashPartition(
    const char* port_name,
    const char* partition_name,
    uint64_t start_lba,
    const wchar_t* image_path,
    BSLab_ProgressCallback progress_cb
);

/**
 * Dumps a raw partition image to disk.
 */
BSLAB_API bool BSLab_MTK_DumpPartition(
    const char* port_name,
    const char* partition_name,
    uint64_t start_lba,
    uint64_t sector_count,
    const wchar_t* output_path,
    BSLab_ProgressCallback progress_cb
);

/**
 * Erases/Formats an LBA block range (e.g. frp, userdata, metadata).
 */
BSLAB_API bool BSLab_MTK_ErasePartition(
    const char* port_name,
    const char* partition_name,
    uint64_t start_lba,
    uint64_t sector_count,
    BSLab_ProgressCallback progress_cb
);

// Legacy entry point. preloader_path, auth_path and force_brom are retained for ABI
// compatibility but are not implemented; use BSLab_MTK_FlashFirmwareEx for new callers.
BSLAB_API bool BSLab_MTK_FlashFirmware(
    const char* port_name,
    const char* scatter_path,
    const char* da_path,
    const char* preloader_path,
    const char* auth_path,
    bool force_brom,
    bool reboot_after,
    BSLab_ProgressCallback progress_cb
);

// Flash only the selected scatter entries. selected_partitions_csv is a comma-separated
// allow-list; null/empty means all entries. protect_bootloaders skips preloader/
// bootloader/xbl families even when they appear in the list. Returns false unless every
// requested partition was written and acknowledged by the device.
BSLAB_API bool BSLab_MTK_FlashFirmwareEx(
    const char* port_name,
    const char* scatter_path,
    const char* da_path,
    const char* selected_partitions_csv,
    bool protect_bootloaders,
    bool reboot_after,
    BSLab_ProgressCallback progress_cb
);

// Requests the active native MTK flash loop to stop at the next chunk/partition boundary.
BSLAB_API void BSLab_MTK_RequestAbort();

/**
 * One-Click Service Operations
 */
BSLAB_API bool BSLab_MTK_ResetFRP(
    const char* port_name,
    const char* da_path,
    BSLab_ProgressCallback progress_cb
);

BSLAB_API bool BSLab_MTK_FactoryReset(
    const char* port_name,
    const char* da_path,
    bool wipe_frp,
    BSLab_ProgressCallback progress_cb
);

/**
 * 1-Click Xiaomi / Redmi / POCO Mi Account Cloud Lock Bypass.
 */
BSLAB_API bool BSLab_MTK_ResetMiAccount(
    const char* port_name,
    BSLab_ProgressCallback progress_cb
);

/**
 * 1-Click Network & IMEI Safeguard: Dumps NVRAM, NVDATA, protect1, protect2.
 */
BSLAB_API bool BSLab_MTK_BackupNVRAM(
    const char* port_name,
    const wchar_t* backup_folder,
    BSLab_ProgressCallback progress_cb
);

/**
 * 1-Click Network & IMEI Safeguard: Restores NVRAM, NVDATA, protect1, protect2.
 */
BSLAB_API bool BSLab_MTK_RestoreNVRAM(
    const char* port_name,
    const wchar_t* backup_folder,
    BSLab_ProgressCallback progress_cb
);

/**
 * 1-Click Instant Bootloader Unlock (seccfg patch).
 */
BSLAB_API bool BSLab_MTK_UnlockBootloader(
    const char* port_name,
    BSLab_ProgressCallback progress_cb
);

/**
 * Preloader-to-BROM Force Glitch: Forces locked preloader into BROM without testpoint.
 */
BSLAB_API bool BSLab_MTK_ForceBROM(
    const char* port_name
);

/**
 * Disables SLA/DAA in BROM (Kamakiri-style) so unsigned DA is accepted.
 */
BSLAB_API bool BSLab_MTK_BypassSlaDaa(
    const char* port_name
);

/**
 * Crashes the running preloader and forces the device into BROM mode.
 */
BSLAB_API bool BSLab_MTK_CrashPreloaderToBrom(
    const char* port_name
);

/**
 * Dumps the preloader region from the device to out_path.
 */
BSLAB_API bool BSLab_MTK_DumpPreloader(
    const char* port_name,
    const char* out_path
);

BSLAB_API bool BSLab_MTK_Reboot(
    const char* port_name,
    int reboot_mode // 0=Normal, 1=Fastboot, 2=Recovery
);

// ============================================================================
// PHASE 4: QUALCOMM SNAPDRAGON EDL 9008 SAHARA & FIREHOSE ENGINE
// ============================================================================

/**
 * Connects to Qualcomm HS-USB QDLoader 9008, negotiates Sahara, and injects Firehose.
 */
BSLAB_API bool BSLab_QC_ConnectEDL(
    const char* port_name,
    const wchar_t* programmer_path,
    BSLab_ProgressCallback progress_cb
);

/**
 * Two-phase Qualcomm EDL connect, phase 1: open the port, run the Sahara handshake and
 * read the real MSM_ID / OEM_ID / MODEL_ID / PK_HASH from the device. The full
 * 16-hex HW_ID is MSM_ID (8) + OEM_ID (4) + MODEL_ID (4). The port stays open in
 * image-transfer-pending mode so the caller can match a programmer to those IDs.
 * Returns false when the port cannot be opened or the Sahara handshake fails.
 */
BSLAB_API bool BSLab_QC_SaharaConnect(
    const char* port_name,
    uint32_t* out_hw_id,
    uint32_t* out_oem_id,
    uint32_t* out_model_id,
    char* out_pk_hash,
    int pk_hash_len
);

/**
 * Two-phase Qualcomm EDL connect, phase 2: upload the caller-matched Firehose programmer,
 * configure Firehose and scan all LUNs. Fails when no Sahara session is open.
 */
BSLAB_API bool BSLab_QC_BootFirehose(
    const wchar_t* programmer_path,
    BSLab_ProgressCallback progress_cb
);

/**
 * Closes the open Qualcomm EDL session (for example when no programmer matched the IDs).
 */
BSLAB_API void BSLab_QC_CloseSession(void);

/**
 * Reads Live GPT from Snapdragon Storage via Firehose XML.
 */
BSLAB_API bool BSLab_QC_ReadGPT(
    const char* port_name,
    char* out_json_buffer,
    int max_buffer_len,
    int* out_partition_count
);

/**
 * Requests cancellation of the running Qualcomm Firehose read.
 */
BSLAB_API void BSLab_QC_Abort();

/**
 * Reads a raw sector range from a Qualcomm partition into a local file (Firehose <read>).
 * Returns true only when every requested byte was received and written to disk.
 *
 * BSLab_QC_ReadPartition(port, name, start_sector, sector_count, out_path, cb)
 */
BSLAB_API bool BSLab_QC_ReadPartition(
    const char* port_name,
    const char* partition_name,
    uint64_t start_lba,
    uint64_t sector_count,
    const wchar_t* out_path,
    BSLab_ProgressCallback progress_cb
);

/**
 * High-Speed Zero-Copy Flashing on Qualcomm EDL.
 */
BSLAB_API bool BSLab_QC_FlashPartition(
    const char* port_name,
    const char* partition_name,
    uint64_t start_lba,
    uint64_t sector_count,
    const wchar_t* image_path,
    BSLab_ProgressCallback progress_cb
);

/**
 * Erases Flash sector range on Qualcomm EDL.
 */
BSLAB_API bool BSLab_QC_ErasePartition(
    const char* port_name,
    const char* partition_name,
    uint64_t start_lba,
    uint64_t sector_count,
    BSLab_ProgressCallback progress_cb
);

/**
 * 1-Click Qualcomm FRP Reset.
 */
BSLAB_API bool BSLab_QC_ResetFRP(
    const char* port_name,
    BSLab_ProgressCallback progress_cb
);

/**
 * 1-Click Qualcomm Safe Factory Reset.
 */
BSLAB_API bool BSLab_QC_FactoryReset(
    const char* port_name,
    bool wipe_frp,
    BSLab_ProgressCallback progress_cb
);

/**
 * Reboot Qualcomm Device to System.
 */
BSLAB_API bool BSLab_QC_Reboot(
    const char* port_name
);

// ============================================================================
// PHASE 5: SAMSUNG ODIN & MODEM PROTOCOL ENGINE
// ============================================================================

/**
 * Scans connected Samsung devices (Modem, CDC, and Download Mode ports).
 * Returns JSON array in out_json_buffer.
 */
BSLAB_API bool BSLab_Samsung_ScanDevices(
    char* out_json_buffer,
    int max_buffer_len,
    int* out_device_count
);

/**
 * Verifies Samsung .tar.md5 file integrity.
 */
BSLAB_API bool BSLab_Samsung_VerifyTarMd5(
    const char* file_path,
    BSLab_ProgressCallback progress_cb,
    char* out_status_msg,
    int max_msg_len
);

/**
 * Inspects members inside a Samsung TAR or TAR.MD5 archive without unpacking.
 * Returns JSON array in out_json_buffer.
 */
BSLAB_API bool BSLab_Samsung_InspectTar(
    const char* file_path,
    char* out_json_buffer,
    int max_buffer_len,
    int* out_member_count
);

/**
 * Parses binary Samsung PIT file and returns structured partitions JSON.
 */
BSLAB_API bool BSLab_Samsung_ParsePit(
    const char* pit_path,
    char* out_json_buffer,
    int max_buffer_len,
    int* out_entry_count
);

/**
 * Executes Odin Download Mode hardware sync handshake.
 */
BSLAB_API bool BSLab_Samsung_Handshake(
    const char* port_name
);

/**
 * Flashes 4-File Samsung firmware (BL, AP, CP, CSC, PIT) in high-speed hardware mode.
 */
BSLAB_API bool BSLab_Samsung_FlashFirmware(
    const char* port_name,
    const char* bl_path,
    const char* ap_path,
    const char* cp_path,
    const char* csc_path,
    const char* pit_path,
    bool repartition,
    bool auto_reboot,
    BSLab_ProgressCallback progress_cb
);

/**
 * Aborts any ongoing Samsung flashing operation.
 */
BSLAB_API void BSLab_Samsung_Abort(void);

/**
 * Launches Official Samsung Odin3 with pre-configured slots and options.
 */
BSLAB_API bool BSLab_Samsung_LaunchOfficialOdin(
    const char* bl_path,
    const char* ap_path,
    const char* cp_path,
    const char* csc_path,
    const char* pit_path,
    bool repartition,
    bool auto_reboot
);

/**
 * Reads detailed Samsung device info via Modem AT port (Model, IMEI, Baseband, CSC).
 * Returns JSON in out_json_buffer.
 */
BSLAB_API bool BSLab_Samsung_Modem_ReadInfo(
    const char* port_name,
    char* out_json_buffer,
    int max_buffer_len
);

/**
 * Triggers reboot to Odin Download Mode from Modem / MTP mode.
 */
BSLAB_API bool BSLab_Samsung_Modem_RebootDownload(
    const char* port_name
);

/**
 * Executes 1-Click CSC carrier change via Modem AT commands.
 */
BSLAB_API bool BSLab_Samsung_Modem_ChangeCSC(
    const char* port_name,
    const char* target_csc,
    bool reboot_after
);

/**
 * Reads Knox Guard, Knox Warranty bit, and FRP lock status.
 * Returns JSON in out_json_buffer.
 */
BSLAB_API bool BSLab_Samsung_Modem_ReadKnoxSecurity(
    const char* port_name,
    char* out_json_buffer,
    int max_buffer_len
);

// ============================================================================
// PHASE 6: UNISOC / SPREADTRUM (SPD) PROTOCOL ENGINE
// ============================================================================

/**
 * Scans connected Unisoc / Spreadtrum COM ports.
 * Returns JSON array in out_json_buffer.
 */
BSLAB_API bool BSLab_Unisoc_ScanPorts(
    char* out_json_buffer,
    int max_buffer_len,
    int* out_count
);

/**
 * Reports whether a Unisoc USB device (VID_1782&PID_4D00) is plugged in.
 * Returns 1 when present, 0 when absent. Presence only: whether WinUSB owns the
 * device is reported by BSLab_Unisoc_Connect, because opening it here could
 * disturb the BootROM state.
 */
BSLAB_API int BSLab_Unisoc_UsbBulkPresence(void);

/**
 * Parses a Unisoc .PAC firmware archive.
 * Returns JSON object with version, product name, and partitions in out_json_buffer.
 */
BSLAB_API bool BSLab_Unisoc_ParsePac(
    const char* pac_path,
    char* out_json_buffer,
    int max_buffer_len,
    int* out_count
);

/**
 * Connects to Unisoc BROM (0x7E sync) and loads FDL1/FDL2 from a PAC, or from
 * the standalone paths given to BSLab_Unisoc_SetFdlPaths when pac_path is empty.
 */
BSLAB_API bool BSLab_Unisoc_Connect(
    const char* port_name,
    const char* pac_path,
    BSLab_ProgressCallback progress_cb,
    int baud_rate = 115200
);

/**
 * Registers standalone FDL1 / FDL2 loader binaries (empty string = not used).
 * Connects with an empty pac_path then load these files instead of a PAC.
 * Full PAC flashing still requires a PAC archive.
 */
BSLAB_API bool BSLab_Unisoc_SetFdlPaths(
    const char* fdl1_path,
    const char* fdl2_path
);

/**
 * Flashes complete PAC firmware archive to Unisoc device.
 */
BSLAB_API bool BSLab_Unisoc_FlashFirmware(
    const char* port_name,
    const char* pac_path,
    bool reboot_after,
    BSLab_ProgressCallback progress_cb
);

/**
 * 1-Click Unisoc FRP Reset (erases persist / misc / frp).
 */
BSLAB_API bool BSLab_Unisoc_ResetFRP(
    const char* port_name,
    const char* pac_path,
    BSLab_ProgressCallback progress_cb
);

/**
 * 1-Click Unisoc Safe Factory Reset (erases userdata & cache).
 */
BSLAB_API bool BSLab_Unisoc_FactoryReset(
    const char* port_name,
    const char* pac_path,
    BSLab_ProgressCallback progress_cb
);

/**
 * Reboots Unisoc device to system.
 */
BSLAB_API bool BSLab_Unisoc_Reboot(
    const char* port_name
);

/**
 * Aborts ongoing Unisoc operation.
 */
BSLAB_API void BSLab_Unisoc_Abort(void);

/**
 * Reads one Unisoc partition into a local file through the FDL read path.
 * size_bytes must come from the device table or PAC; the read only succeeds when
 * exactly that many bytes arrived and the loader acknowledged READ_END.
 */
BSLAB_API bool BSLab_Unisoc_ReadPartition(
    const char* port_name,
    const char* pac_path,
    const char* partition_name,
    uint64_t size_bytes,
    const wchar_t* out_path,
    BSLab_ProgressCallback progress_cb
);

/**
 * Reads the Unisoc partition table as JSON.
 * "from_uefi_gpt" is true only when an on-device UEFI GPT was parsed; otherwise the
 * entries are the loader's name+size list with LBA 0 (no sector map is invented).
 */
BSLAB_API bool BSLab_Unisoc_ReadGPT(
    const char* port_name,
    const char* pac_path,
    char* out_json_buffer,
    int max_buffer_len,
    int* out_count,
    BSLab_ProgressCallback progress_cb
);

/**
 * Backs up NV / calibration partitions (empty CSV = built-in candidate list) into out_dir
 * and writes backup_manifest.json with byte counts and SHA-256 hashes.
 * Also returns the manifest JSON in out_manifest_json when a buffer is supplied.
 */
BSLAB_API bool BSLab_Unisoc_BackupSecurity(
    const char* port_name,
    const char* pac_path,
    const wchar_t* out_dir,
    const char* partitions_csv,
    char* out_manifest_json,
    int max_buffer_len,
    BSLab_ProgressCallback progress_cb
);

/**
 * Writes one raw image file into one Unisoc partition through the FDL write path.
 * The image is read from disk first; the write starts only when the file is non-empty
 * and fits the size the loader reports for that partition. ACK-only: the partition
 * content is not read back, so the result is not verified.
 */
BSLAB_API bool BSLab_Unisoc_FlashPartition(
    const char* port_name,
    const char* pac_path,
    const char* partition_name,
    const wchar_t* image_path,
    BSLab_ProgressCallback progress_cb
);

/**
 * Erases one Unisoc partition (CMD_ERASE_FLASH). ACK-only: content is not read back.
 */
BSLAB_API bool BSLab_Unisoc_ErasePartition(
    const char* port_name,
    const char* pac_path,
    const char* partition_name,
    BSLab_ProgressCallback progress_cb
);

// ============================================================================
// PHASE 5: HUAWEI / HISILICON KIRIN RESCUE & MANUFACTURE MODE ENGINE
// ============================================================================

/**
 * Scans connected Huawei ports (USB COM 1.0, PCUI, Modem).
 * Returns JSON array of port objects.
 */
BSLAB_API bool BSLab_Huawei_ScanPorts(
    char* out_json_buffer,
    int buffer_size,
    int* out_count
);

/**
 * Injects multi-stage Kirin Bootloader into HUAWEI USB COM 1.0 device.
 * Wakes up CPU and reboots device into Fastboot Rescue Mode.
 */
BSLAB_API bool BSLab_Huawei_Kirin_BootRescue(
    const char* port_name,
    const char* chipset_hint,
    BSLab_ProgressCallback progress_cb
);

/**
 * Queries Huawei Manufacture Mode (*#*#2846579#*#*) device telemetry.
 * Returns JSON object with model, IMEI, build, battery level.
 */
BSLAB_API bool BSLab_Huawei_PCUI_ReadInfo(
    const char* port_name,
    char* out_json_buffer,
    int buffer_size
);

/**
 * Sends a raw AT command over Huawei PCUI COM port.
 */
BSLAB_API bool BSLab_Huawei_PCUI_SendAt(
    const char* port_name,
    const char* at_command,
    char* out_response_buffer,
    int buffer_size
);

/**
 * Reboots Huawei phone from PCUI Manufacture Mode to Fastboot Rescue Mode.
 */
BSLAB_API bool BSLab_Huawei_PCUI_RebootFastboot(
    const char* port_name
);

/**
 * Executes 1-Click Huawei FRP Reset in Fastboot Rescue Mode.
 */
BSLAB_API bool BSLab_Huawei_Fastboot_ResetFRP(
    const char* target_serial
);

/**
 * Queries Fastboot variable (e.g. "product", "all").
 */
BSLAB_API bool BSLab_Huawei_Fastboot_GetVar(
    const char* var_name,
    const char* target_serial,
    char* out_response_buffer,
    int buffer_size
);

/**
 * Reboots Huawei device from Fastboot to normal OS.
 */
BSLAB_API bool BSLab_Huawei_Fastboot_Reboot(
    const char* target_serial
);

/**
 * Aborts any ongoing Huawei operation.
 */
BSLAB_API void BSLab_Huawei_Abort(void);

/**
 * Run Kirin Head Resend exploit over a serial port.
 */
BSLAB_API bool BSLab_Huawei_RunKirinExploit(
    const char* port_name,
    const char* xloader_path,
    const char* chipset,
    BSLab_LogCallback log_cb
);

// ============================================================================
// PARTITION DOCTOR & SURGICAL FLASHER (ZERO-DATA-LOSS FORENSIC ENGINE)
// ============================================================================

/**
 * Identifies binary magic signature of raw partition/image chunk.
 * Returns magic string in out_magic_name (e.g. "BOOT_IMG", "AVB_VBMETA", "DTBO", "DYNAMIC_SUPER", "ELF_BOOTLOADER", "SPARSE_IMAGE").
 */
BSLAB_API bool BSLab_PartitionDoctor_IdentifyMagic(
    const uint8_t* buffer,
    int buffer_size,
    char* out_magic_name,
    int max_name_len
);

/**
 * Checks whether partition is protected against flashing/wiping (Userdata, NVRAM, EFS, FRP, Persist).
 * Hard-locked against surgical unbricking to guarantee 100% Zero Data Loss.
 */
BSLAB_API bool BSLab_PartitionDoctor_IsProtected(
    const char* partition_name
);

/**
 * Forensically inspects partition header against name and expected signatures.
 * Returns detailed health verdict and parameters in JSON format.
 */
BSLAB_API bool BSLab_PartitionDoctor_InspectHeader(
    const char* partition_name,
    const uint8_t* header_buffer,
    int buffer_size,
    char* out_json_buffer,
    int max_json_len
);

/**
 * Pre-flash safety verification: reads first 4KB of image, verifies magic against target partition.
 * Blocks invalid flashing (e.g. DTBO into Boot) to prevent bricking.
 */
BSLAB_API bool BSLab_PartitionDoctor_VerifyImageBeforeFlash(
    const char* partition_name,
    const char* image_path,
    char* out_error_buffer,
    int max_error_len
);

/**
 * Forensically evaluates Fastboot 'getvar all' output.
 * Detects unbootable A/B slots, missing/zero-sized partitions, and formulates INSTANT_FIX or surgical plan.
 */
BSLAB_API bool BSLab_PartitionDoctor_AnalyzeFastbootGetvar(
    const char* getvar_all_output,
    char* out_json_buffer,
    int max_json_len
);

/**
 * Extracts a single partition image from a directory or TAR/TAR.MD5 container.
 */
BSLAB_API bool BSLab_PartitionDoctor_ExtractSingleImage(
    const char* source_path,
    const char* target_partition,
    const char* destination_dir,
    char* out_image_path,
    int max_path_len,
    char* out_error_buffer,
    int max_error_len
);

/**
 * Surgically flashes a single partition via Fastboot with zero data loss guarantee.
 */
BSLAB_API bool BSLab_PartitionDoctor_SurgicalFlashFastboot(
    const char* target_partition,
    const char* image_path,
    const char* serial,
    char* out_log_buffer,
    int max_log_len,
    char* out_error_buffer,
    int max_error_len
);

// ============================================================================
// PHASE 7: QUALCOMM DIAGNOSTIC PROTOCOL & QCN BASEBAND ENGINE
// ============================================================================

/**
 * Validates IMEI and computes 15th Luhn checksum digit if 14 digits given.
 */
BSLAB_API bool BSLab_QC_Diag_ValidateImei(
    const char* imei,
    char* out_full_imei,
    int max_imei_len,
    char* out_error,
    int max_err_len
);

/**
 * Encodes 15-digit IMEI to Qualcomm 9-byte BCD (3GPP TS 24.008 format).
 */
BSLAB_API bool BSLab_QC_Diag_EncodeImeiBcd(
    const char* imei15,
    uint8_t* out_bcd9,
    int max_bcd_len
);

/**
 * Decodes Qualcomm 9-byte BCD into 15-digit IMEI string.
 */
BSLAB_API bool BSLab_QC_Diag_DecodeImeiBcd(
    const uint8_t* bcd9,
    int bcd_len,
    char* out_imei15,
    int max_imei_len
);

/**
 * Parses QCN / XQCN calibration file and returns JSON summary of NV items.
 */
BSLAB_API bool BSLab_QC_Diag_InspectQcn(
    const char* qcn_path,
    char* out_json_buffer,
    int max_json_len,
    int* out_record_count
);

/**
 * Patches QCN file on disk with custom IMEI 1 and optional IMEI 2.
 */
BSLAB_API bool BSLab_QC_Diag_PatchQcnFile(
    const char* in_qcn_path,
    const char* out_qcn_path,
    const char* imei1,
    const char* imei2,
    int* out_patched_count,
    char* out_status_msg,
    int max_msg_len
);

/**
 * Sends 6-digit SPC unlock code to live Qualcomm Diagnostic COM port.
 */
BSLAB_API bool BSLab_QC_Diag_SendSPC(
    const char* port_name,
    const char* spc_code,
    bool* out_unlocked
);

/**
 * Reads Primary IMEI (NV 550) and Secondary IMEI (NV 650) from live device.
 */
BSLAB_API bool BSLab_QC_Diag_ReadIMEI(
    const char* port_name,
    char* out_imei1,
    int max_len1,
    char* out_imei2,
    int max_len2
);

/**
 * Writes Primary IMEI (NV 550) and optional Secondary IMEI (NV 650) to live device.
 */
BSLAB_API bool BSLab_QC_Diag_WriteIMEI(
    const char* port_name,
    const char* imei1,
    const char* imei2
);

/**
 * Restores complete QCN file to live phone with optional on-the-fly IMEI replacement.
 */
BSLAB_API bool BSLab_QC_Diag_RestoreQCN(
    const char* port_name,
    const char* qcn_path,
    const char* custom_imei1,
    const char* custom_imei2,
    BSLab_ProgressCallback progress_cb
);

/**
 * Backs up essential RF calibration & Baseband NV items to a QCN file.
 */
BSLAB_API bool BSLab_QC_Diag_BackupQCN(
    const char* port_name,
    const char* out_qcn_path,
    BSLab_ProgressCallback progress_cb
);

/**
 * Sends phone mode reset (0x29, 0x01) to reboot device after calibration.
 */
BSLAB_API bool BSLab_QC_Diag_Reboot(
    const char* port_name
);

/**
 * Aborts active Diag/QCN operation.
 */
BSLAB_API void BSLab_QC_Diag_Abort();

// ============================================================================
// PHASE 8: UNIVERSAL FIRMWARE UNPACKER ENGINE (PAYLOAD.BIN, SPARSE, SUPER, APP)
// ============================================================================

/**
 * Identifies container/archive type by inspecting magic header.
 */
BSLAB_API int BSLab_Unpacker_IdentifyType(
    const char* file_path,
    char* out_type_name,
    int max_name_len
);

/**
 * Decompresses Android Sparse Image to raw linear image (simg2img).
 */
BSLAB_API bool BSLab_Unpacker_UnsparseImage(
    const char* sparse_path,
    const char* out_raw_path,
    BSLab_ProgressCallback progress_cb
);

/**
 * Unpacks dynamic partitions (system, vendor, product, etc.) from super.img.
 */
BSLAB_API bool BSLab_Unpacker_UnpackSuper(
    const char* super_path,
    const char* out_dir,
    char* out_json_buffer,
    int max_json_len,
    int* out_file_count,
    BSLab_ProgressCallback progress_cb
);

/**
 * Inspects Android OTA payload.bin and returns JSON list of partitions.
 */
BSLAB_API bool BSLab_Unpacker_InspectPayloadBin(
    const char* payload_path,
    char* out_json_buffer,
    int max_json_len,
    int* out_partition_count
);

/**
 * Unpacks specified (or all) partitions from Android OTA payload.bin.
 * target_partitions_csv: comma-separated list of partition names (e.g. "boot,vbmeta,init_boot") or empty for all.
 */
BSLAB_API bool BSLab_Unpacker_UnpackPayloadBin(
    const char* payload_path,
    const char* out_dir,
    const char* target_partitions_csv,
    char* out_json_buffer,
    int max_json_len,
    int* out_file_count,
    BSLab_ProgressCallback progress_cb
);

/**
 * Extracts partition images from Huawei / Honor UPDATE.APP package.
 */
BSLAB_API bool BSLab_Unpacker_UnpackHuaweiApp(
    const char* app_path,
    const char* out_dir,
    char* out_json_buffer,
    int max_json_len,
    int* out_file_count,
    BSLab_ProgressCallback progress_cb
);

/**
 * Aborts any ongoing unpacking operation.
 */
BSLAB_API void BSLab_Unpacker_Abort();



#ifdef __cplusplus
}
#endif
