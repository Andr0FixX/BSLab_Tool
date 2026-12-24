#include "QcSahara.h"
#include <fstream>
#include <filesystem>
#include <sstream>
#include <iomanip>
#include <thread>
#include <chrono>
#include <cstring>

namespace BSLab {

QcSahara::QcSahara(BSLab_LogCallback log_cb)
    : m_log_cb(log_cb) {
}

void QcSahara::Log(BSLab_LogLevel level, const std::string& msg) {
    if (m_log_cb) {
        m_log_cb(static_cast<int>(level), msg.c_str());
    }
}

bool QcSahara::Handshake(WinSerialPort& port, int timeout_ms) {
    Log(BSLAB_LOG_BROM, "[⚡ EDL 9008] Arm-and-wait: listening for Qualcomm Sahara HELLO before/at EDL entry...");

    port.Purge();

    // Arm-and-wait: open and listen BEFORE the device enters EDL. Many devices do not
    // send HELLO first, so if no packet arrives quickly the host sends HELLO (48 bytes)
    // to trigger the device response. The hello is sent once per EDL entry; a timeout
    // means the entry was missed and requires an unplug/replug.
    std::vector<uint8_t> hdr_buf;
    size_t got = port.Read(hdr_buf, sizeof(SaharaPktHdr), 500);
    if (got != sizeof(SaharaPktHdr)) {
        SaharaHelloPkt hostHello;
        std::memset(&hostHello, 0, sizeof(hostHello));
        hostHello.hdr.cmd = static_cast<uint32_t>(SaharaCmd::HELLO);
        hostHello.hdr.length = sizeof(SaharaHelloPkt);
        hostHello.version = 2;
        hostHello.min_version = 1;
        hostHello.max_cmd_len = 1024;
        hostHello.mode = 0;

        Log(BSLAB_LOG_INFO, "[*] [SAHARA] Device did not send HELLO first. Sending active host HELLO (48 bytes)...");
        if (port.Write(reinterpret_cast<const uint8_t*>(&hostHello), sizeof(hostHello)) != sizeof(hostHello)) {
            Log(BSLAB_LOG_ERROR, "[-] Failed to send active Sahara HELLO.");
            return false;
        }

        hdr_buf.clear();
        got = port.Read(hdr_buf, sizeof(SaharaPktHdr), timeout_ms);
    }

    if (got != sizeof(SaharaPktHdr)) {
        Log(BSLAB_LOG_ERROR, "[SAHARA] Hello missed. Unplug and re-enter EDL.");
        Log(BSLAB_LOG_WARN, "[SAHARA] If the device is on a USB 3.x port, move it to a USB 2.0 port or a USB 2.0 hub. "
                             "The tool cannot switch the USB port itself.");
        return false;
    }

    const SaharaPktHdr* pHdr = reinterpret_cast<const SaharaPktHdr*>(hdr_buf.data());

    if (pHdr->cmd != static_cast<uint32_t>(SaharaCmd::HELLO)) {
        Log(BSLAB_LOG_ERROR, "[-] Unexpected Sahara Packet ID received: 0x" + std::to_string(pHdr->cmd));
        return false;
    }

    // Device data: the length field is never trusted. A value below the header size
    // underflowed to ~4 GB before, and an absurd value would try to allocate it.
    if (pHdr->length < sizeof(SaharaPktHdr) || pHdr->length > 4096) {
        Log(BSLAB_LOG_ERROR, "[-] Sahara HELLO carried an impossible length (" + std::to_string(pHdr->length) +
                             " bytes); the transfer is stopped.");
        return false;
    }

    size_t payload_len = pHdr->length - sizeof(SaharaPktHdr);
    std::vector<uint8_t> payload_buf;
    if (port.Read(payload_buf, payload_len, 2000) != payload_len) {
        Log(BSLAB_LOG_ERROR, "[-] Incomplete Sahara Hello payload received.");
        return false;
    }

    // HELLO_RESP mode is at packet offset +20 (payload offset +12), little-endian uint32.
    uint32_t mode = 0;
    if (payload_buf.size() >= 16) {
        std::memcpy(&mode, payload_buf.data() + 12, sizeof(mode));
    }
    Log(BSLAB_LOG_INFO, "[*] [SAHARA] HELLO_RESP mode=" + std::to_string(mode) + " (0=Image Transfer Pending).");
    if (mode != 0) {
        Log(BSLAB_LOG_ERROR, "[-] [SAHARA] Device hello mode=" + std::to_string(mode) +
                             " is not image-transfer mode. Fresh EDL entry required.");
        return false;
    }

    Log(BSLAB_LOG_SUCCESS, "[+] Qualcomm Snapdragon device detected: Sahara HELLO packet and payload received.");

    // Send Hello Response
    return SendHelloResponse(port);
}

bool QcSahara::SendHelloResponse(WinSerialPort& port) {
    SaharaHelloPkt resp;
    std::memset(&resp, 0, sizeof(resp));

    resp.hdr.cmd = static_cast<uint32_t>(SaharaCmd::HELLO_RESP);
    resp.hdr.length = sizeof(SaharaHelloPkt);
    resp.version = 2;
    resp.min_version = 1;
    resp.max_cmd_len = 1024;
    resp.mode = 0; // Image Transfer Pending Mode

    if (port.Write(reinterpret_cast<const uint8_t*>(&resp), sizeof(resp)) != sizeof(resp)) {
        Log(BSLAB_LOG_ERROR, "[-] Failed to transmit Sahara Hello Response.");
        return false;
    }

    Log(BSLAB_LOG_INFO, "[*] Sahara Hello Response acknowledged by host.");
    return true;
}

bool QcSahara::SendDone(WinSerialPort& port) {
    SaharaDonePkt done;
    done.hdr.cmd = static_cast<uint32_t>(SaharaCmd::DONE);
    done.hdr.length = sizeof(SaharaDonePkt);

    if (port.Write(reinterpret_cast<const uint8_t*>(&done), sizeof(done)) != sizeof(done)) {
        return false;
    }

    // Await DONE_RESP from Qualcomm device
    std::vector<uint8_t> resp;
    if (port.Read(resp, sizeof(SaharaPktHdr) + 4, 3000) >= sizeof(SaharaPktHdr)) {
        const SaharaPktHdr* pResp = reinterpret_cast<const SaharaPktHdr*>(resp.data());
        if (pResp->cmd == static_cast<uint32_t>(SaharaCmd::DONE_RESP)) {
            Log(BSLAB_LOG_SUCCESS, "[+] Sahara Image Transfer DONE confirmed by Snapdragon CPU!");
            return true;
        }
        Log(BSLAB_LOG_WARN, "[UNVERIFIED] Sahara DONE was not confirmed by the device.");
        return false;
    }

    Log(BSLAB_LOG_WARN, "[UNVERIFIED] Timeout waiting for Sahara DONE_RESP.");
    return false;
}

bool QcSahara::ReadChipIdV3(
    WinSerialPort& port,
    uint32_t& msm_id,
    uint32_t& oem_id,
    uint32_t& model_id,
    std::string& pk_hash,
    int timeout_ms
) {
    msm_id = 0;
    oem_id = 0;
    model_id = 0;
    pk_hash.clear();

    SaharaPktHdr req;
    req.cmd = static_cast<uint32_t>(SaharaCmd::CHIP_ID_V3_READ);
    req.length = sizeof(SaharaPktHdr);
    if (port.Write(reinterpret_cast<const uint8_t*>(&req), sizeof(req)) != sizeof(req)) {
        Log(BSLAB_LOG_ERROR, "[-] Failed to send Sahara CHIP_ID_V3_READ command.");
        return false;
    }

    std::vector<uint8_t> hdr_buf;
    if (port.Read(hdr_buf, sizeof(SaharaPktHdr), timeout_ms) != sizeof(SaharaPktHdr)) {
        Log(BSLAB_LOG_ERROR, "[-] No response to Sahara CHIP_ID_V3_READ.");
        return false;
    }

    const SaharaPktHdr* pHdr = reinterpret_cast<const SaharaPktHdr*>(hdr_buf.data());
    if (pHdr->length < sizeof(SaharaPktHdr) || pHdr->length > 4096) {
        Log(BSLAB_LOG_ERROR, "[-] Invalid Sahara CHIP_ID_V3_READ response length.");
        return false;
    }

    size_t payload_len = pHdr->length - sizeof(SaharaPktHdr);
    std::vector<uint8_t> payload;
    if (payload_len > 0 && port.Read(payload, payload_len, timeout_ms) != payload_len) {
        Log(BSLAB_LOG_ERROR, "[-] Incomplete Sahara CHIP_ID_V3_READ payload.");
        return false;
    }

    if (payload.size() >= 12) {
        std::memcpy(&msm_id, payload.data(), sizeof(msm_id));
        std::memcpy(&oem_id, payload.data() + 4, sizeof(oem_id));
        std::memcpy(&model_id, payload.data() + 8, sizeof(model_id));
    }

    if (payload.size() >= 32) {
        std::ostringstream hash;
        hash << std::hex << std::setfill('0');
        for (size_t i = 12; i < 32 && i < payload.size(); ++i) {
            hash << std::setw(2) << static_cast<int>(payload[i]);
        }
        pk_hash = hash.str();
    }

    std::ostringstream log;
    log << "[SAHARA] MSM_ID=0x" << std::hex << std::uppercase << msm_id
        << " OEM_ID=0x" << oem_id
        << " PKHash=" << (pk_hash.empty() ? std::string("unknown") : pk_hash);
    Log(BSLAB_LOG_SUCCESS, log.str());
    return true;
}

bool QcSahara::UploadProgrammer(
    WinSerialPort& port,
    const std::wstring& programmer_path,
    BSLab_ProgressCallback progress_cb
) {
    Log(BSLAB_LOG_BROM, "[⚡ EDL 9008] Opening Firehose Programmer binary...");

    std::ifstream file(std::filesystem::path(programmer_path), std::ios::binary | std::ios::ate);
    if (!file.is_open()) {
        Log(BSLAB_LOG_ERROR, "[-] Cannot open Firehose programmer file on disk.");
        return false;
    }

    std::streamsize progSize = file.tellg();
    file.seekg(0, std::ios::beg);

    if (progSize < 1024) {
        Log(BSLAB_LOG_ERROR, "[-] Firehose programmer binary is invalid or corrupted.");
        return false;
    }

    std::vector<uint8_t> progData(progSize);
    if (!file.read(reinterpret_cast<char*>(progData.data()), progSize)) {
        Log(BSLAB_LOG_ERROR, "[-] Failed to read Firehose programmer into memory.");
        return false;
    }

    Log(BSLAB_LOG_INFO, "[*] Firehose Programmer loaded (" + std::to_string(progSize / 1024) + " KB). Negotiating Sahara memory slices...");

    // Loop serving device READ_DATA requests
    bool transferComplete = false;
    size_t totalStreamed = 0;

    while (!transferComplete) {
        std::vector<uint8_t> reqHdrBuf;
        if (port.Read(reqHdrBuf, sizeof(SaharaPktHdr), 4000) != sizeof(SaharaPktHdr)) {
            Log(BSLAB_LOG_ERROR, "[-] Timeout waiting for Sahara READ_DATA request.");
            return false;
        }

        const SaharaPktHdr* pReq = reinterpret_cast<const SaharaPktHdr*>(reqHdrBuf.data());

        if (pReq->cmd == static_cast<uint32_t>(SaharaCmd::READ_DATA)) {
            // Read the rest of the packet using its own length field, with a cap, so a
            // short or oversized packet never leaves bytes in the buffer for the next parse.
            if (pReq->length < sizeof(SaharaPktHdr) || pReq->length > 128) {
                Log(BSLAB_LOG_ERROR, "[-] Sahara READ_DATA carried an impossible length (" +
                                     std::to_string(pReq->length) + " bytes).");
                return false;
            }

            const size_t bodyLen = pReq->length - sizeof(SaharaPktHdr);
            std::vector<uint8_t> reqBody;
            if (port.Read(reqBody, bodyLen, 1000) != bodyLen) {
                Log(BSLAB_LOG_ERROR, "[-] Sahara READ_DATA body was short; the request cannot be served.");
                return false;
            }

            // The Sahara spec uses 64-bit image_id, offset and length (24 bytes). The
            // older 32-bit layout is kept as a fallback for short packets.
            uint64_t offset = 0;
            uint64_t length = 0;
            if (reqBody.size() >= 24) {
                std::memcpy(&offset, reqBody.data() + 8, sizeof(offset));
                std::memcpy(&length, reqBody.data() + 16, sizeof(length));
            } else if (reqBody.size() >= 12) {
                uint32_t offset32 = 0;
                uint32_t length32 = 0;
                std::memcpy(&offset32, reqBody.data() + 4, sizeof(offset32));
                std::memcpy(&length32, reqBody.data() + 8, sizeof(length32));
                offset = offset32;
                length = length32;
            } else {
                Log(BSLAB_LOG_ERROR, "[-] Sahara READ_DATA body is too short to read offset and length.");
                return false;
            }

            // Overflow-safe bounds check: offset + length must stay inside the image.
            if (offset > progData.size() || length > progData.size() - offset) {
                Log(BSLAB_LOG_ERROR, "[-] Out-of-bounds request from device: offset " + std::to_string(offset) +
                                     " length " + std::to_string(length) + " for a " +
                                     std::to_string(progData.size()) + " byte programmer.");
                return false;
            }

            // Stream requested slice of programmer into Snapdragon SRAM
            if (port.Write(progData.data() + offset, static_cast<size_t>(length)) != length) {
                Log(BSLAB_LOG_ERROR, "[-] I/O error transmitting programmer slice.");
                return false;
            }

            totalStreamed += length;
            int pct = static_cast<int>((totalStreamed * 100) / progSize);
            if (progress_cb) {
                progress_cb(pct * 25 / 100, pct, "Sahara", "Injecting Firehose Programmer...");
            }
        }
        else if (pReq->cmd == static_cast<uint32_t>(SaharaCmd::END_IMAGE_TX)) {
            // Read remaining 8 bytes of END_IMAGE_TX. A short read is reported, not ignored.
            std::vector<uint8_t> endBody;
            if (port.Read(endBody, 8, 1000) != 8) {
                Log(BSLAB_LOG_WARN, "[UNVERIFIED] END_IMAGE_TX body was short; the transaction end may be incomplete.");
            }

            Log(BSLAB_LOG_SUCCESS, "[+] Device received all programmer slices. Acknowledging END_IMAGE_TX.");
            transferComplete = true;
        }
        else {
            Log(BSLAB_LOG_ERROR, "Received unexpected Sahara opcode: " + std::to_string(pReq->cmd) + "; aborting programmer upload.");
            return false;
        }
    }

    // Complete Sahara mode and branch execution to Firehose in SoC DRAM
    bool doneConfirmed = SendDone(port);
    if (!doneConfirmed) {
        Log(BSLAB_LOG_WARN, "[UNVERIFIED] Sahara DONE_RESP was not received; Firehose execution is not confirmed.");
    }

    // Give Snapdragon SoC 200ms to jump into Firehose runtime
    std::this_thread::sleep_for(std::chrono::milliseconds(200));
    port.Purge();

    if (doneConfirmed) {
        Log(BSLAB_LOG_SUCCESS, "[+] [ACK] Sahara confirmed the programmer upload with DONE_RESP. Firehose XML handshake is NOT verified - the next command must confirm it.");
    } else {
        Log(BSLAB_LOG_SUCCESS, "[+] Programmer image was transferred, but no DONE_RESP was received; Firehose execution is UNVERIFIED.");
    }
    return true;
}

} // namespace BSLab
