#include "UniversalUnpackerEngine.h"
#include <fstream>
#include <sstream>
#include <iostream>
#include <algorithm>
#include <cstring>
#include <filesystem>
#include <memory>

namespace BSLab {

// =========================================================================
// PROTOBUF LIGHTWEIGHT HELPER FOR ANDROID OTA PAYLOAD.BIN
// =========================================================================

namespace {

uint16_t ReadLe16At(const uint8_t* p) {
    return static_cast<uint16_t>(p[0]) |
          (static_cast<uint16_t>(p[1]) << 8);
}

uint32_t ReadLe32At(const uint8_t* p) {
    return static_cast<uint32_t>(p[0]) |
          (static_cast<uint32_t>(p[1]) << 8) |
          (static_cast<uint32_t>(p[2]) << 16) |
          (static_cast<uint32_t>(p[3]) << 24);
}

uint64_t ReadLe64At(const uint8_t* p) {
    return static_cast<uint64_t>(ReadLe32At(p)) |
          (static_cast<uint64_t>(ReadLe32At(p + 4)) << 32);
}

bool ReadVarint(const uint8_t*& ptr, const uint8_t* end, uint64_t& val) {
    val = 0;
    int shift = 0;
    while (ptr < end) {
        uint8_t b = *ptr++;
        val |= static_cast<uint64_t>(b & 0x7F) << shift;
        if ((b & 0x80) == 0) return true;
        shift += 7;
        if (shift > 64) return false;
    }
    return false;
}

struct RawExtent {
    uint64_t start_block = 0;
    uint64_t num_blocks = 0;
};

struct RawOperation {
    uint32_t type = 0;
    uint64_t data_offset = 0;
    uint64_t data_length = 0;
    uint64_t dst_length = 0;
    std::vector<RawExtent> extents;
};

struct RawPartition {
    std::string name;
    uint64_t size = 0;
    std::vector<RawOperation> operations;
};

// update_engine operation type for OP_ZERO.
constexpr uint32_t kOpZero = 6;

RawExtent ParseExtentMsg(const uint8_t* data, size_t length) {
    RawExtent ext;
    const uint8_t* ptr = data;
    const uint8_t* end = data + length;
    while (ptr < end) {
        uint64_t tag = 0;
        if (!ReadVarint(ptr, end, tag)) break;
        uint32_t field = static_cast<uint32_t>(tag >> 3);
        uint32_t wire = static_cast<uint32_t>(tag & 7);

        if (wire == 0) { // Varint
            uint64_t val = 0;
            if (!ReadVarint(ptr, end, val)) break;
            if (field == 1) ext.start_block = val;
            else if (field == 2) ext.num_blocks = val;
        } else if (wire == 2) { // Length-delimited
            uint64_t len = 0;
            if (!ReadVarint(ptr, end, len) || ptr + len > end) break;
            ptr += len;
        } else if (wire == 5) { // 32-bit
            ptr += 4;
        } else if (wire == 1) { // 64-bit
            ptr += 8;
        } else {
            break;
        }
    }
    return ext;
}

RawOperation ParseOperationMsg(const uint8_t* data, size_t length) {
    RawOperation op;
    const uint8_t* ptr = data;
    const uint8_t* end = data + length;
    while (ptr < end) {
        uint64_t tag = 0;
        if (!ReadVarint(ptr, end, tag)) break;
        uint32_t field = static_cast<uint32_t>(tag >> 3);
        uint32_t wire = static_cast<uint32_t>(tag & 7);

        if (wire == 0) { // Varint
            uint64_t val = 0;
            if (!ReadVarint(ptr, end, val)) break;
            if (field == 1) op.type = static_cast<uint32_t>(val);
            else if (field == 2) op.data_offset = val;
            else if (field == 3) op.data_length = val;
            else if (field == 7) op.dst_length = val;
        } else if (wire == 2) { // Length-delimited (extents)
            uint64_t len = 0;
            if (!ReadVarint(ptr, end, len) || ptr + len > end) break;
            if (field == 6) { // dst_extents
                op.extents.push_back(ParseExtentMsg(ptr, static_cast<size_t>(len)));
            }
            ptr += len;
        } else if (wire == 5) {
            ptr += 4;
        } else if (wire == 1) {
            ptr += 8;
        } else {
            break;
        }
    }
    return op;
}

RawPartition ParsePartitionMsg(const uint8_t* data, size_t length) {
    RawPartition p;
    const uint8_t* ptr = data;
    const uint8_t* end = data + length;
    while (ptr < end) {
        uint64_t tag = 0;
        if (!ReadVarint(ptr, end, tag)) break;
        uint32_t field = static_cast<uint32_t>(tag >> 3);
        uint32_t wire = static_cast<uint32_t>(tag & 7);

        if (wire == 0) {
            uint64_t val = 0;
            if (!ReadVarint(ptr, end, val)) break;
        } else if (wire == 2) {
            uint64_t len = 0;
            if (!ReadVarint(ptr, end, len) || ptr + len > end) break;
            if (field == 1) { // partition_name
                p.name.assign(reinterpret_cast<const char*>(ptr), static_cast<size_t>(len));
            } else if (field == 4) { // PartitionInfo
                const uint8_t* infoPtr = ptr;
                const uint8_t* infoEnd = ptr + len;
                while (infoPtr < infoEnd) {
                    uint64_t infoTag = 0;
                    if (!ReadVarint(infoPtr, infoEnd, infoTag)) break;
                    if ((infoTag >> 3) == 1 && (infoTag & 7) == 0) {
                        ReadVarint(infoPtr, infoEnd, p.size);
                    } else if ((infoTag & 7) == 2) {
                        uint64_t skipLen = 0;
                        if (ReadVarint(infoPtr, infoEnd, skipLen)) infoPtr += skipLen;
                    }
                }
            } else if (field == 5) { // operations
                p.operations.push_back(ParseOperationMsg(ptr, static_cast<size_t>(len)));
            }
            ptr += len;
        } else if (wire == 5) {
            ptr += 4;
        } else if (wire == 1) {
            ptr += 8;
        } else {
            break;
        }
    }
    return p;
}

// =========================================================================
// CRC32 / SHA-256 FOR THE liblp METADATA CHECKSUMS
// =========================================================================

struct Crc32Table {
    uint32_t values[256];
    Crc32Table() {
        for (uint32_t i = 0; i < 256; ++i) {
            uint32_t c = i;
            for (int bit = 0; bit < 8; ++bit) {
                c = (c & 1) ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
            }
            values[i] = c;
        }
    }
};

inline uint32_t Rotr32(uint32_t value, int bits) {
    return (value >> bits) | (value << (32 - bits));
}

void Sha256Block(uint32_t state[8], const uint8_t* block) {
    static const uint32_t kRound[64] = {
        0x428a2f98u, 0x71374491u, 0xb5c0fbcfu, 0xe9b5dba5u, 0x3956c25bu, 0x59f111f1u, 0x923f82a4u, 0xab1c5ed5u,
        0xd807aa98u, 0x12835b01u, 0x243185beu, 0x550c7dc3u, 0x72be5d74u, 0x80deb1feu, 0x9bdc06a7u, 0xc19bf174u,
        0xe49b69c1u, 0xefbe4786u, 0x0fc19dc6u, 0x240ca1ccu, 0x2de92c6fu, 0x4a7484aau, 0x5cb0a9dcu, 0x76f988dau,
        0x983e5152u, 0xa831c66du, 0xb00327c8u, 0xbf597fc7u, 0xc6e00bf3u, 0xd5a79147u, 0x06ca6351u, 0x14292967u,
        0x27b70a85u, 0x2e1b2138u, 0x4d2c6dfcu, 0x53380d13u, 0x650a7354u, 0x766a0abbu, 0x81c2c92eu, 0x92722c85u,
        0xa2bfe8a1u, 0xa81a664bu, 0xc24b8b70u, 0xc76c51a3u, 0xd192e819u, 0xd6990624u, 0xf40e3585u, 0x106aa070u,
        0x19a4c116u, 0x1e376c08u, 0x2748774cu, 0x34b0bcb5u, 0x391c0cb3u, 0x4ed8aa4au, 0x5b9cca4fu, 0x682e6ff3u,
        0x748f82eeu, 0x78a5636fu, 0x84c87814u, 0x8cc70208u, 0x90befffau, 0xa4506cebu, 0xbef9a3f7u, 0xc67178f2u
    };

    uint32_t w[64];
    for (int i = 0; i < 16; ++i) {
        w[i] = (static_cast<uint32_t>(block[i * 4]) << 24) |
               (static_cast<uint32_t>(block[i * 4 + 1]) << 16) |
               (static_cast<uint32_t>(block[i * 4 + 2]) << 8) |
                static_cast<uint32_t>(block[i * 4 + 3]);
    }
    for (int i = 16; i < 64; ++i) {
        uint32_t s0 = Rotr32(w[i - 15], 7) ^ Rotr32(w[i - 15], 18) ^ (w[i - 15] >> 3);
        uint32_t s1 = Rotr32(w[i - 2], 17) ^ Rotr32(w[i - 2], 19) ^ (w[i - 2] >> 10);
        w[i] = w[i - 16] + s0 + w[i - 7] + s1;
    }

    uint32_t a = state[0], b = state[1], c = state[2], d = state[3];
    uint32_t e = state[4], f = state[5], g = state[6], h = state[7];

    for (int i = 0; i < 64; ++i) {
        uint32_t s1 = Rotr32(e, 6) ^ Rotr32(e, 11) ^ Rotr32(e, 25);
        uint32_t ch = (e & f) ^ (~e & g);
        uint32_t temp1 = h + s1 + ch + kRound[i] + w[i];
        uint32_t s0 = Rotr32(a, 2) ^ Rotr32(a, 13) ^ Rotr32(a, 22);
        uint32_t maj = (a & b) ^ (a & c) ^ (b & c);
        uint32_t temp2 = s0 + maj;

        h = g;
        g = f;
        f = e;
        e = d + temp1;
        d = c;
        c = b;
        b = a;
        a = temp1 + temp2;
    }

    state[0] += a; state[1] += b; state[2] += c; state[3] += d;
    state[4] += e; state[5] += f; state[6] += g; state[7] += h;
}

// =========================================================================
// ANDROID DYNAMIC PARTITIONS (liblp metadata used by super.img / lpunpack)
// =========================================================================

// Reads bytes at a given offset of the *expanded* image straight from a sparse container.
// This lets a sparse file be checked for LP geometry before paying for a full expansion.
bool SparseExpandedBytesAt(const std::string& sparsePath, uint64_t expandedOffset,
                           uint8_t* out, size_t length) {
    std::ifstream in(sparsePath, std::ios::binary);
    if (!in.is_open() || !out || length == 0) return false;

    uint8_t header[28] = { 0 };
    in.read(reinterpret_cast<char*>(header), sizeof(header));
    if (in.gcount() < static_cast<std::streamsize>(sizeof(header))) return false;
    if (ReadLe32At(header) != UniversalUnpackerEngine::SPARSE_HEADER_MAGIC) return false;

    uint16_t fileHdrSz = static_cast<uint16_t>(header[6] | (header[7] << 8));
    uint16_t chunkHdrSz = static_cast<uint16_t>(header[8] | (header[9] << 8));
    uint32_t blkSz = ReadLe32At(header + 10);
    uint32_t totalChunks = ReadLe32At(header + 18);

    if (blkSz == 0 || chunkHdrSz < 12) return false;

    if (fileHdrSz > sizeof(header)) {
        in.clear();
        in.seekg(fileHdrSz, std::ios::beg);
    }

    uint64_t expandedPos = 0;

    for (uint32_t i = 0; i < totalChunks; ++i) {
        std::streamoff chunkStart = static_cast<std::streamoff>(in.tellg());

        uint8_t chunk[12] = { 0 };
        in.read(reinterpret_cast<char*>(chunk), sizeof(chunk));
        if (in.gcount() < static_cast<std::streamsize>(sizeof(chunk))) return false;

        uint16_t type = static_cast<uint16_t>(chunk[0] | (chunk[1] << 8));
        uint32_t chunkBlocks = ReadLe32At(chunk + 4);
        uint32_t totalSz = ReadLe32At(chunk + 8);
        uint64_t dataBytes = static_cast<uint64_t>(chunkBlocks) * blkSz;

        if (type == UniversalUnpackerEngine::CHUNK_TYPE_RAW) {
            if (expandedOffset >= expandedPos && expandedOffset + length <= expandedPos + dataBytes) {
                in.clear();
                in.seekg(chunkStart + chunkHdrSz + static_cast<std::streamoff>(expandedOffset - expandedPos),
                         std::ios::beg);
                in.read(reinterpret_cast<char*>(out), static_cast<std::streamsize>(length));
                return in.gcount() == static_cast<std::streamsize>(length);
            }
        } else if (expandedOffset >= expandedPos && expandedOffset < expandedPos + dataBytes) {
            // A FILL / DONT_CARE chunk covers the offset: it cannot hold LP geometry.
            return false;
        }

        expandedPos += dataBytes;

        in.clear();
        in.seekg(chunkStart + (totalSz > 0 ? static_cast<std::streamoff>(totalSz)
                                          : static_cast<std::streamoff>(chunkHdrSz)),
                 std::ios::beg);
    }

    return false;
}

constexpr uint32_t LP_GEOMETRY_MAGIC = 0x616C4467; // "gDla"
constexpr uint32_t LP_HEADER_MAGIC   = 0x414C5030; // "0PLA"
constexpr uint32_t LP_PARTITION_RESERVED_BYTES = 4096;
constexpr uint32_t LP_METADATA_GEOMETRY_SIZE   = 4096;
constexpr uint32_t LP_TARGET_TYPE_LINEAR = 0;
constexpr uint32_t LP_TARGET_TYPE_ZERO   = 1;

struct LpTableDesc {
    uint32_t offset = 0;
    uint32_t numEntries = 0;
    uint32_t entrySize = 0;
};

struct LpExtent {
    uint64_t numSectors = 0;
    uint32_t targetType = 0;
    uint64_t targetData = 0;
    uint32_t targetSource = 0;
};

struct LpPartition {
    std::string name;
    uint32_t firstExtent = 0;
    uint32_t numExtents = 0;
    uint64_t size = 0;
};

struct LpMetadata {
    uint32_t blockDeviceCount = 0;
    std::vector<LpPartition> partitions;
    std::vector<LpExtent> extents;
};

// A partition name comes from the image, so it is checked before it is used as a file name.
bool IsSafePartitionName(const std::string& name) {
    if (name.empty() || name.size() > 36) return false;
    if (name.find("..") != std::string::npos) return false;
    for (char c : name) {
        if (c == '/' || c == '\\' || c == ':' || c == '*' || c == '?' ||
            c == '"' || c == '<' || c == '>' || c == '|') {
            return false;
        }
        if (static_cast<unsigned char>(c) < 0x20) return false;
    }
    return true;
}

// Parses one metadata slot. Every table offset/length is range-checked against the slot
// size, so a damaged header makes the whole parse fail instead of reading past the buffer.
bool ParseLpMetadata(const std::vector<uint8_t>& meta, LpMetadata& out) {
    out = LpMetadata();
    if (meta.size() < 80) return false;

    const uint8_t* p = meta.data();
    if (ReadLe32At(p) != LP_HEADER_MAGIC) return false;

    uint16_t majorVersion = static_cast<uint16_t>(p[4] | (p[5] << 8));
    if (majorVersion != 1) return false;

    uint32_t headerSize = ReadLe32At(p + 8);
    uint32_t tablesSize = ReadLe32At(p + 16);
    if (headerSize < 80 || headerSize > meta.size()) return false;
    if (tablesSize > meta.size() - headerSize) return false;

    LpTableDesc partitions{ ReadLe32At(p + 24), ReadLe32At(p + 28), ReadLe32At(p + 32) };
    LpTableDesc extents{ ReadLe32At(p + 36), ReadLe32At(p + 40), ReadLe32At(p + 44) };
    LpTableDesc blockDevices{ ReadLe32At(p + 60), ReadLe32At(p + 64), ReadLe32At(p + 68) };

    auto tableFits = [tablesSize](const LpTableDesc& table, uint32_t minEntrySize) {
        if (table.numEntries == 0) return true;
        if (table.entrySize < minEntrySize) return false;
        uint64_t end = static_cast<uint64_t>(table.offset) +
                       static_cast<uint64_t>(table.numEntries) * table.entrySize;
        return end <= tablesSize;
    };

    if (!tableFits(partitions, 52) || !tableFits(extents, 24) || !tableFits(blockDevices, 64)) {
        return false;
    }

    const uint8_t* tables = p + headerSize;

    // Header and table checksums: a corrupted metadata block must never be extracted from.
    std::vector<uint8_t> headerForHash(p, p + headerSize);
    std::fill(headerForHash.begin() + 12, headerForHash.begin() + 16, 0);
    if (UniversalUnpackerEngine::Crc32(headerForHash.data(), headerForHash.size()) != ReadLe32At(p + 12)) {
        return false;
    }
    if (UniversalUnpackerEngine::Crc32(tables, tablesSize) != ReadLe32At(p + 20)) {
        return false;
    }

    for (uint32_t i = 0; i < partitions.numEntries; ++i) {
        const uint8_t* entry = tables + partitions.offset + static_cast<size_t>(i) * partitions.entrySize;

        char rawName[37] = { 0 };
        std::memcpy(rawName, entry, 36);

        LpPartition part;
        part.name = rawName;
        part.firstExtent = ReadLe32At(entry + 36);
        part.numExtents = ReadLe32At(entry + 40);

        if (part.name.empty()) continue;
        if (static_cast<uint64_t>(part.firstExtent) + part.numExtents > extents.numEntries) {
            return false;
        }
        if (part.numExtents == 0) continue;

        out.partitions.push_back(std::move(part));
    }

    for (uint32_t i = 0; i < extents.numEntries; ++i) {
        const uint8_t* entry = tables + extents.offset + static_cast<size_t>(i) * extents.entrySize;

        LpExtent extent;
        extent.numSectors = ReadLe64At(entry);
        extent.targetType = ReadLe32At(entry + 8);
        extent.targetData = ReadLe64At(entry + 12);
        extent.targetSource = ReadLe32At(entry + 20);
        out.extents.push_back(extent);
    }

    for (auto& part : out.partitions) {
        for (uint32_t e = 0; e < part.numExtents; ++e) {
            part.size += out.extents[part.firstExtent + e].numSectors * 512ULL;
        }
    }

    out.blockDeviceCount = blockDevices.numEntries;
    return !out.partitions.empty();
}

} // anonymous namespace

// =========================================================================
// UNIVERSAL UNPACKER ENGINE CORE IMPLEMENTATION
// =========================================================================

FirmwareContainerType UniversalUnpackerEngine::IdentifyFileType(const std::string& filePath) {
    std::ifstream file(filePath, std::ios::binary);
    if (!file.is_open()) return FirmwareContainerType::UNKNOWN;

    uint32_t magic = 0;
    file.read(reinterpret_cast<char*>(&magic), sizeof(magic));
    if (file.gcount() < 4) return FirmwareContainerType::UNKNOWN;

    if (magic == PAYLOAD_MAGIC) {
        return FirmwareContainerType::PAYLOAD_BIN;
    }
    if (magic == SPARSE_HEADER_MAGIC) {
        return FirmwareContainerType::ANDROID_SPARSE;
    }
    if (magic == HUAWEI_APP_MAGIC) {
        return FirmwareContainerType::HUAWEI_UPDATE_APP;
    }

    // Check at offset 4096 (0x1000) for Android Super / Logical Partition header
    file.seekg(4096, std::ios::beg);
    uint32_t lpMagic = 0;
    file.read(reinterpret_cast<char*>(&lpMagic), sizeof(lpMagic));
    if (file.gcount() == 4 && lpMagic == LP_METADATA_MAGIC) {
        return FirmwareContainerType::ANDROID_SUPER;
    }

    return FirmwareContainerType::GENERIC_ARCHIVE;
}

const char* UniversalUnpackerEngine::FirmwareTypeToString(FirmwareContainerType type) {
    switch (type) {
        case FirmwareContainerType::PAYLOAD_BIN:       return "Android OTA Payload.bin";
        case FirmwareContainerType::ANDROID_SPARSE:     return "Android Sparse Image (simg2img)";
        case FirmwareContainerType::ANDROID_SUPER:      return "Android Dynamic Super Partition (super.img)";
        case FirmwareContainerType::HUAWEI_UPDATE_APP:  return "Huawei Official UPDATE.APP";
        case FirmwareContainerType::GENERIC_ARCHIVE:    return "Generic Firmware Archive";
        default:                                        return "Unknown Format";
    }
}

bool UniversalUnpackerEngine::IsSparseImage(const std::string& filePath) {
    std::ifstream file(filePath, std::ios::binary);
    if (!file.is_open()) return false;
    uint32_t magic = 0;
    file.read(reinterpret_cast<char*>(&magic), sizeof(magic));
    return (file.gcount() == 4 && magic == SPARSE_HEADER_MAGIC);
}

bool UniversalUnpackerEngine::UnsparseImage(
    const std::string& sparsePath,
    const std::string& outRawPath,
    std::function<void(float, const std::string&)> progressCb
) {
    s_abortRequested = false;
    std::ifstream in(sparsePath, std::ios::binary);
    if (!in.is_open()) return false;

    std::ofstream out(outRawPath, std::ios::binary);
    if (!out.is_open()) return false;

    uint8_t header[28] = { 0 };
    in.read(reinterpret_cast<char*>(header), sizeof(header));
    if (in.gcount() < 28) return false;

    uint32_t magic = ReadLe32At(header);
    if (magic != SPARSE_HEADER_MAGIC) {
        // Copying a flat file is not a sparse conversion, so this refuses rather than
        // reporting a conversion that never happened.
        return false;
    }

    uint16_t fileHdrSz   = ReadLe16At(header + 6);
    uint16_t chunkHdrSz  = ReadLe16At(header + 8);
    uint32_t blkSz       = ReadLe32At(header + 10);
    uint32_t totalBlks   = ReadLe32At(header + 14);
    uint32_t totalChunks = ReadLe32At(header + 18);

    if (blkSz == 0 || chunkHdrSz < 12) return false;

    if (fileHdrSz > 28) {
        in.seekg(fileHdrSz - 28, std::ios::cur);
    }

    std::vector<uint8_t> ioBuffer(4 * 1024 * 1024);
    std::vector<uint8_t> zeroBuffer(1024 * 1024, 0);
    bool truncated = false;
    bool streamDesync = false;

    for (uint32_t i = 0; i < totalChunks && !s_abortRequested; ++i) {
        uint8_t chunkHdr[12] = { 0 };
        in.read(reinterpret_cast<char*>(chunkHdr), sizeof(chunkHdr));
        if (in.gcount() < 12) {
            truncated = true;
            break;
        }

        uint16_t chunkType = ReadLe16At(chunkHdr);
        uint32_t chunkSz   = ReadLe32At(chunkHdr + 4); // in blocks
        uint32_t totalSz   = ReadLe32At(chunkHdr + 8);

        if (chunkHdrSz > 12) {
            in.seekg(chunkHdrSz - 12, std::ios::cur);
        }

        uint64_t dataBytes = static_cast<uint64_t>(chunkSz) * blkSz;

        // total_sz is the number of file bytes the chunk occupies, so it has to agree with
        // the payload this loop will consume. Anything else means the next chunk would be
        // read from the wrong offset, which would silently produce a corrupt raw image.
        if (chunkType == CHUNK_TYPE_RAW) {
            // libsparse counts the chunk header, some writers store the payload length only.
            uint64_t totalWithHeader = static_cast<uint64_t>(chunkHdrSz) + dataBytes;
            if (static_cast<uint64_t>(totalSz) != totalWithHeader &&
                static_cast<uint64_t>(totalSz) != dataBytes) {
                streamDesync = true;
                break;
            }
        } else if (chunkType == CHUNK_TYPE_DONT_CARE) {
            // No payload is stored for don't-care blocks; the zeros are synthesised here.
            if (totalSz != 0 && static_cast<uint64_t>(totalSz) != chunkHdrSz) {
                streamDesync = true;
                break;
            }
        } else if (chunkType == CHUNK_TYPE_FILL || chunkType == CHUNK_TYPE_CRC32) {
            // Both store exactly one 4-byte value after the chunk header.
            if (static_cast<uint64_t>(totalSz) != static_cast<uint64_t>(chunkHdrSz) + 4 &&
                totalSz != 4) {
                streamDesync = true;
                break;
            }
        }

        if (chunkType == CHUNK_TYPE_RAW) {
            uint64_t remaining = dataBytes;
            while (remaining > 0 && !s_abortRequested) {
                size_t toRead = static_cast<size_t>(std::min<uint64_t>(remaining, ioBuffer.size()));
                in.read(reinterpret_cast<char*>(ioBuffer.data()), toRead);
                std::streamsize readBytes = in.gcount();
                if (readBytes <= 0) {
                    truncated = true;
                    break;
                }
                out.write(reinterpret_cast<const char*>(ioBuffer.data()), readBytes);
                if (!out.good()) {
                    truncated = true;
                    break;
                }
                remaining -= readBytes;
            }
        } else if (chunkType == CHUNK_TYPE_FILL) {
            uint32_t fillPattern = 0;
            in.read(reinterpret_cast<char*>(&fillPattern), sizeof(fillPattern));
            // Fill 64KB block pattern
            std::vector<uint32_t> fillBlock(blkSz / 4, fillPattern);
            for (uint32_t b = 0; b < chunkSz && !s_abortRequested; ++b) {
                out.write(reinterpret_cast<const char*>(fillBlock.data()), blkSz);
            }
        } else if (chunkType == CHUNK_TYPE_DONT_CARE) {
            uint64_t remaining = dataBytes;
            while (remaining > 0 && !s_abortRequested) {
                size_t toWrite = static_cast<size_t>(std::min<uint64_t>(remaining, zeroBuffer.size()));
                out.write(reinterpret_cast<const char*>(zeroBuffer.data()), toWrite);
                remaining -= toWrite;
            }
        } else if (chunkType == CHUNK_TYPE_CRC32) {
            in.seekg(4, std::ios::cur);
        }

        if (progressCb && (i % 20 == 0 || i == totalChunks - 1)) {
            float pct = static_cast<float>(i + 1) / static_cast<float>(totalChunks);
            std::string status = "Unsparsing chunk " + std::to_string(i + 1) + "/" + std::to_string(totalChunks);
            progressCb(pct, status);
        }
    }

    out.flush();
    out.close();

    if (s_abortRequested || truncated || streamDesync) return false;

    // Read-back check: the raw image must hold exactly the block count the header promised.
    std::error_code ec;
    uint64_t expectedSize = static_cast<uint64_t>(totalBlks) * blkSz;
    uint64_t actualSize = static_cast<uint64_t>(std::filesystem::file_size(outRawPath, ec));
    if (ec || actualSize != expectedSize) return false;

    return true;
}

bool UniversalUnpackerEngine::UnpackSuperImage(
    const std::string& superPath,
    const std::string& outDir,
    std::vector<ExtractedPartitionInfo>& outFiles,
    std::function<void(float, const std::string&)> progressCb
) {
    s_abortRequested = false;
    outFiles.clear();
    std::filesystem::create_directories(outDir);

    std::string workingPath = superPath;
    std::string tempRawPath;
    bool createdTemp = false;

    if (IsSparseImage(superPath)) {
        // Only expand when the expanded image really starts with LP geometry.
        uint8_t geometryMagic[4] = { 0 };
        if (!SparseExpandedBytesAt(superPath, LP_PARTITION_RESERVED_BYTES,
                                   geometryMagic, sizeof(geometryMagic))) {
            return false;
        }
        if (ReadLe32At(geometryMagic) != LP_GEOMETRY_MAGIC) return false;

        tempRawPath = (std::filesystem::path(outDir) / "_bslab_super_sparse_raw.img").string();
        if (progressCb) progressCb(0.02f, "Expanding sparse super.img to a temporary raw image...");

        if (!UnsparseImage(superPath, tempRawPath, progressCb)) {
            std::error_code ec;
            std::filesystem::remove(tempRawPath, ec);
            return false;
        }

        workingPath = tempRawPath;
        createdTemp = true;
    }

    bool extracted = ExtractSuperImageFromRaw(workingPath, outDir, outFiles, progressCb);

    // The expanded copy is scratch space only; it never outlives this call.
    if (createdTemp) {
        std::error_code ec;
        std::filesystem::remove(workingPath, ec);
    }

    if (!extracted) outFiles.clear();
    return extracted;
}

bool UniversalUnpackerEngine::ExtractSuperImageFromRaw(
    const std::string& superPath,
    const std::string& outDir,
    std::vector<ExtractedPartitionInfo>& outFiles,
    std::function<void(float, const std::string&)> progressCb
) {
    // outDir and outFiles are prepared by UnpackSuperImage; this only fills outFiles.
    std::ifstream in(superPath, std::ios::binary);
    if (!in.is_open()) return false;

    // Geometry lives in the second 4 KiB block: magic, sizes and the slot layout.
    uint8_t geometry[LP_METADATA_GEOMETRY_SIZE] = { 0 };
    in.seekg(LP_PARTITION_RESERVED_BYTES, std::ios::beg);
    in.read(reinterpret_cast<char*>(geometry), sizeof(geometry));
    if (in.gcount() < static_cast<std::streamsize>(sizeof(geometry))) return false;
    if (ReadLe32At(geometry) != LP_GEOMETRY_MAGIC) return false;

    // The geometry checksum is a SHA-256 over the structure with its checksum field zeroed.
    uint32_t geometryStructSize = ReadLe32At(geometry + 4);
    if (geometryStructSize < 52 || geometryStructSize > LP_METADATA_GEOMETRY_SIZE) return false;

    std::vector<uint8_t> geometryForHash(geometry, geometry + geometryStructSize);
    std::fill(geometryForHash.begin() + 8, geometryForHash.begin() + 40, 0);
    if (Sha256(geometryForHash.data(), geometryForHash.size()) !=
        std::vector<uint8_t>(geometry + 8, geometry + 40)) {
        return false;
    }

    uint32_t metadataMaxSize = ReadLe32At(geometry + 40);
    uint32_t metadataSlotCount = ReadLe32At(geometry + 44);
    uint32_t logicalBlockSize = ReadLe32At(geometry + 48);

    if (metadataMaxSize == 0 || metadataMaxSize > 16u * 1024 * 1024) return false;
    if (metadataSlotCount == 0 || logicalBlockSize == 0 || logicalBlockSize % 512 != 0) return false;

    // Primary slot first; the backup slot only when the primary is not usable.
    LpMetadata metadata;
    bool parsed = false;
    for (uint32_t slot = 0; slot < metadataSlotCount && !parsed; ++slot) {
        std::vector<uint8_t> slotData(metadataMaxSize);
        std::streamoff slotOffset = static_cast<std::streamoff>(LP_PARTITION_RESERVED_BYTES) +
                                    LP_METADATA_GEOMETRY_SIZE +
                                    static_cast<std::streamoff>(slot) * metadataMaxSize;
        in.clear();
        in.seekg(slotOffset, std::ios::beg);
        in.read(reinterpret_cast<char*>(slotData.data()), slotData.size());
        if (in.gcount() < static_cast<std::streamsize>(slotData.size())) break;
        parsed = ParseLpMetadata(slotData, metadata);
    }

    if (!parsed) return false;

    // super.img holds a single block device; a multi-device layout cannot be mapped onto one file.
    if (metadata.blockDeviceCount != 1) return false;

    in.clear();
    in.seekg(0, std::ios::end);
    uint64_t fileSize = static_cast<uint64_t>(in.tellg());
    if (fileSize == 0) return false;

    std::vector<uint8_t> ioBuffer(1024 * 1024);
    std::vector<uint8_t> zeroBuffer(1024 * 1024, 0);

    // A failed extraction never leaves a partial result list behind.
    auto abortExtraction = [&outFiles]() {
        outFiles.clear();
        return false;
    };

    for (size_t i = 0; i < metadata.partitions.size(); ++i) {
        const LpPartition& part = metadata.partitions[i];

        if (s_abortRequested) return abortExtraction();
        if (!IsSafePartitionName(part.name)) return abortExtraction();

        std::string outPath = (std::filesystem::path(outDir) / (part.name + ".img")).string();
        std::ofstream out(outPath, std::ios::binary | std::ios::trunc);
        if (!out.is_open()) return abortExtraction();

        bool ok = true;
        uint64_t written = 0;

        for (uint32_t e = 0; e < part.numExtents && ok; ++e) {
            const LpExtent& extent = metadata.extents[part.firstExtent + e];
            uint64_t bytes = extent.numSectors * 512ULL;

            if (bytes == 0) continue;

            if (extent.targetType == LP_TARGET_TYPE_ZERO) {
                uint64_t remaining = bytes;
                while (remaining > 0) {
                    size_t chunk = static_cast<size_t>(std::min<uint64_t>(remaining, zeroBuffer.size()));
                    out.write(reinterpret_cast<const char*>(zeroBuffer.data()), chunk);
                    if (!out.good()) { ok = false; break; }
                    remaining -= chunk;
                }
            } else if (extent.targetType == LP_TARGET_TYPE_LINEAR && extent.targetSource == 0) {
                uint64_t offset = extent.targetData * 512ULL;
                if (offset > fileSize || bytes > fileSize - offset) { ok = false; break; }

                in.clear();
                in.seekg(static_cast<std::streamoff>(offset), std::ios::beg);

                uint64_t remaining = bytes;
                while (remaining > 0 && !s_abortRequested) {
                    size_t chunk = static_cast<size_t>(std::min<uint64_t>(remaining, ioBuffer.size()));
                    in.read(reinterpret_cast<char*>(ioBuffer.data()), chunk);
                    std::streamsize n = in.gcount();
                    if (n <= 0) break;
                    out.write(reinterpret_cast<const char*>(ioBuffer.data()), n);
                    if (!out.good()) break;
                    remaining -= static_cast<uint64_t>(n);
                }

                if (remaining != 0) { ok = false; break; }
            } else {
                // Unknown target type or a second block device: no guessing.
                ok = false;
                break;
            }

            written += bytes;
        }

        out.close();

        // The image must hold exactly the size its extents declare.
        if (!ok || !out.good() || s_abortRequested || written != part.size) {
            std::error_code ec;
            std::filesystem::remove(outPath, ec);
            return abortExtraction();
        }

        ExtractedPartitionInfo info;
        info.name = part.name + ".img";
        info.path = outPath;
        info.size = written;
        outFiles.push_back(std::move(info));

        if (progressCb) {
            float pct = static_cast<float>(i + 1) / static_cast<float>(metadata.partitions.size());
            progressCb(pct, "Extracted " + part.name + ".img");
        }
    }

    return !outFiles.empty();
}

bool UniversalUnpackerEngine::InspectPayloadBin(
    const std::string& payloadPath,
    std::vector<PayloadPartition>& outPartitions,
    std::string& outError
) {
    outPartitions.clear();
    std::ifstream f(payloadPath, std::ios::binary);
    if (!f.is_open()) {
        outError = "Failed to open payload.bin file.";
        return false;
    }

    uint32_t magic = 0;
    f.read(reinterpret_cast<char*>(&magic), 4);
    if (magic != PAYLOAD_MAGIC) {
        outError = "Invalid OTA payload header magic (Expected 'CrAU').";
        return false;
    }

    // Read big-endian uint64 file format version
    uint8_t vBytes[8];
    f.read(reinterpret_cast<char*>(vBytes), 8);
    uint64_t version = 0;
    for (int i = 0; i < 8; ++i) version = (version << 8) | vBytes[i];

    // Read big-endian uint64 manifest size
    uint8_t mBytes[8];
    f.read(reinterpret_cast<char*>(mBytes), 8);
    uint64_t manifestSize = 0;
    for (int i = 0; i < 8; ++i) manifestSize = (manifestSize << 8) | mBytes[i];

    if (manifestSize == 0 || manifestSize > 100 * 1024 * 1024) {
        outError = "Corrupted or oversized payload manifest.";
        return false;
    }

    uint32_t metadataSigSize = 0;
    if (version >= 2) {
        uint8_t sBytes[4];
        f.read(reinterpret_cast<char*>(sBytes), 4);
        for (int i = 0; i < 4; ++i) metadataSigSize = (metadataSigSize << 8) | sBytes[i];
    }

    std::vector<uint8_t> manifest(manifestSize);
    f.read(reinterpret_cast<char*>(manifest.data()), manifestSize);
    if (f.gcount() < static_cast<std::streamsize>(manifestSize)) {
        outError = "Truncated payload manifest.";
        return false;
    }

    // Parse top-level protobuf manifest
    const uint8_t* ptr = manifest.data();
    const uint8_t* end = manifest.data() + manifest.size();
    uint32_t blockSize = 4096;

    while (ptr < end) {
        uint64_t tag = 0;
        if (!ReadVarint(ptr, end, tag)) break;
        uint32_t field = static_cast<uint32_t>(tag >> 3);
        uint32_t wire = static_cast<uint32_t>(tag & 7);

        if (wire == 0) { // Varint
            uint64_t val = 0;
            if (!ReadVarint(ptr, end, val)) break;
            if (field == 3) blockSize = static_cast<uint32_t>(val);
        } else if (wire == 2) { // Length-delimited
            uint64_t len = 0;
            if (!ReadVarint(ptr, end, len) || ptr + len > end) break;
            if (field == 1) { // PartitionUpdate
                RawPartition rp = ParsePartitionMsg(ptr, static_cast<size_t>(len));
                PayloadPartition pp;
                pp.name = rp.name;
                pp.size = rp.size;
                pp.block_size = blockSize;
                outPartitions.push_back(std::move(pp));
            }
            ptr += len;
        } else if (wire == 5) {
            ptr += 4;
        } else if (wire == 1) {
            ptr += 8;
        } else {
            break;
        }
    }

    return !outPartitions.empty();
}

bool UniversalUnpackerEngine::UnpackPayloadBin(
    const std::string& payloadPath,
    const std::string& outDir,
    const std::vector<std::string>& targetPartitions,
    std::vector<ExtractedPartitionInfo>& outFiles,
    std::function<void(float, const std::string&)> progressCb
) {
    s_abortRequested = false;
    outFiles.clear();
    std::filesystem::create_directories(outDir);

    std::ifstream f(payloadPath, std::ios::binary);
    if (!f.is_open()) return false;

    uint32_t magic = 0;
    f.read(reinterpret_cast<char*>(&magic), 4);
    if (magic != PAYLOAD_MAGIC) return false;

    uint8_t vBytes[8];
    f.read(reinterpret_cast<char*>(vBytes), 8);
    uint64_t version = 0;
    for (int i = 0; i < 8; ++i) version = (version << 8) | vBytes[i];

    uint8_t mBytes[8];
    f.read(reinterpret_cast<char*>(mBytes), 8);
    uint64_t manifestSize = 0;
    for (int i = 0; i < 8; ++i) manifestSize = (manifestSize << 8) | mBytes[i];

    if (manifestSize == 0 || manifestSize > 100 * 1024 * 1024) {
        return false;
    }

    uint32_t metadataSigSize = 0;
    if (version >= 2) {
        uint8_t sBytes[4];
        f.read(reinterpret_cast<char*>(sBytes), 4);
        for (int i = 0; i < 4; ++i) metadataSigSize = (metadataSigSize << 8) | sBytes[i];
    }

    std::vector<uint8_t> manifest(manifestSize);
    f.read(reinterpret_cast<char*>(manifest.data()), manifestSize);
    f.seekg(metadataSigSize, std::ios::cur);
    uint64_t dataStartOffset = static_cast<uint64_t>(f.tellg());

    // Parse partitions
    const uint8_t* ptr = manifest.data();
    const uint8_t* end = manifest.data() + manifest.size();
    uint32_t blockSize = 4096;
    std::vector<RawPartition> partitions;

    while (ptr < end) {
        uint64_t tag = 0;
        if (!ReadVarint(ptr, end, tag)) break;
        uint32_t field = static_cast<uint32_t>(tag >> 3);
        uint32_t wire = static_cast<uint32_t>(tag & 7);

        if (wire == 0) {
            uint64_t val = 0;
            if (!ReadVarint(ptr, end, val)) break;
            if (field == 3) blockSize = static_cast<uint32_t>(val);
        } else if (wire == 2) {
            uint64_t len = 0;
            if (!ReadVarint(ptr, end, len) || ptr + len > end) break;
            if (field == 1) {
                partitions.push_back(ParsePartitionMsg(ptr, static_cast<size_t>(len)));
            }
            ptr += len;
        } else if (wire == 5) {
            ptr += 4;
        } else if (wire == 1) {
            ptr += 8;
        } else {
            break;
        }
    }

    std::vector<RawPartition> selected;
    if (!targetPartitions.empty()) {
        for (auto& p : partitions) {
            for (const auto& t : targetPartitions) {
                if (_stricmp(p.name.c_str(), t.c_str()) == 0) {
                    selected.push_back(std::move(p));
                    break;
                }
            }
        }
    } else {
        selected = std::move(partitions);
    }

    size_t total = selected.size();
    std::vector<uint8_t> chunkBuf;
    bool failed = false;

    for (size_t i = 0; i < total && !s_abortRequested; ++i) {
        const auto& part = selected[i];
        std::string outPath = (std::filesystem::path(outDir) / (part.name + ".img")).string();
        std::ofstream outF(outPath, std::ios::binary);
        if (!outF.is_open()) {
            failed = true;
            break;
        }

        for (const auto& op : part.operations) {
            if (s_abortRequested) break;

            if (op.data_length > 0) {
                f.seekg(dataStartOffset + op.data_offset, std::ios::beg);
                if (chunkBuf.size() < op.data_length) chunkBuf.resize(op.data_length);
                f.read(reinterpret_cast<char*>(chunkBuf.data()), op.data_length);
                if (static_cast<uint64_t>(f.gcount()) != op.data_length) {
                    failed = true;
                    break;
                }
            }

            for (const auto& ext : op.extents) {
                uint64_t writeOffset = ext.start_block * blockSize;
                uint64_t writeBytes = ext.num_blocks * blockSize;
                outF.seekp(writeOffset, std::ios::beg);

                if (op.type == kOpZero) {
                    std::vector<uint8_t> zeros(65536, 0);
                    uint64_t rem = writeBytes;
                    while (rem > 0) {
                        size_t toWrite = static_cast<size_t>(std::min<uint64_t>(rem, zeros.size()));
                        outF.write(reinterpret_cast<const char*>(zeros.data()), toWrite);
                        rem -= toWrite;
                    }
                } else {
                    size_t toWrite = static_cast<size_t>(std::min<uint64_t>(writeBytes, op.data_length));
                    if (toWrite > 0) {
                        outF.write(reinterpret_cast<const char*>(chunkBuf.data()), toWrite);
                    }
                }
            }
        }
        outF.close();
        if (!outF.good()) {
            failed = true;
            break;
        }

        ExtractedPartitionInfo info;
        info.name = part.name + ".img";
        info.path = outPath;
        info.size = std::filesystem::file_size(outPath);
        outFiles.push_back(std::move(info));

        if (progressCb) {
            float pct = static_cast<float>(i + 1) / static_cast<float>(total);
            progressCb(pct, "Extracted " + part.name + ".img");
        }
    }

    if (failed || s_abortRequested) {
        // Do not hand back partially written images as extracted partitions.
        outFiles.clear();
        return false;
    }

    return !outFiles.empty();
}

bool UniversalUnpackerEngine::UnpackHuaweiUpdateApp(
    const std::string& appPath,
    const std::string& outDir,
    std::vector<ExtractedPartitionInfo>& outFiles,
    std::function<void(float, const std::string&)> progressCb
) {
    s_abortRequested = false;
    outFiles.clear();
    std::filesystem::create_directories(outDir);

    std::ifstream f(appPath, std::ios::binary);
    if (!f.is_open()) return false;

    struct AppEntry {
        std::string name;
        uint64_t offset = 0;
        uint32_t size = 0;
    };
    std::vector<AppEntry> entries;

    // Scan headers (0x55, 0xAA, 0x5A, 0xA5)
    while (!s_abortRequested) {
        uint32_t magic = 0;
        f.read(reinterpret_cast<char*>(&magic), 4);
        if (f.gcount() < 4) break;

        if (magic != HUAWEI_APP_MAGIC) {
            // Seek ahead 1 byte
            f.seekg(-3, std::ios::cur);
            continue;
        }

        uint32_t headerSize = 0;
        f.read(reinterpret_cast<char*>(&headerSize), 4);
        if (headerSize < 76 || headerSize > 2048) continue;

        f.seekg(16, std::ios::cur);

        uint32_t payloadSize = 0;
        f.read(reinterpret_cast<char*>(&payloadSize), 4);

        f.seekg(32, std::ios::cur);

        char rawName[16] = { 0 };
        f.read(rawName, 16);
        std::string cleanName;
        for (int c = 0; c < 16 && rawName[c] != '\0'; ++c) {
            if (rawName[c] >= 32 && rawName[c] <= 126) cleanName += rawName[c];
        }
        if (cleanName.empty()) {
            cleanName = "PARTITION_" + std::to_string(entries.size() + 1);
        }

        uint32_t alreadyRead = 4 + 4 + 16 + 4 + 32 + 16;
        if (headerSize > alreadyRead) {
            f.seekg(headerSize - alreadyRead, std::ios::cur);
        }

        AppEntry entry;
        entry.name = cleanName;
        entry.offset = static_cast<uint64_t>(f.tellg());
        entry.size = payloadSize;
        entries.push_back(std::move(entry));

        // Skip payload & 4-byte alignment padding
        f.seekg(payloadSize, std::ios::cur);
        uint32_t rem = payloadSize % 4;
        if (rem > 0) f.seekg(4 - rem, std::ios::cur);
    }

    if (entries.empty()) return false;

    f.clear(); // Clear EOF flag from first scanning pass

    size_t total = entries.size();
    std::vector<uint8_t> buffer(1024 * 1024); // 1MB buffer
    bool failed = false;

    for (size_t i = 0; i < total && !s_abortRequested; ++i) {
        const auto& e = entries[i];
        std::string filename = e.name;
        if (filename.length() < 4 || filename.substr(filename.length() - 4) != ".img") {
            filename += ".img";
        }

        std::string outPath = (std::filesystem::path(outDir) / filename).string();
        f.seekg(e.offset, std::ios::beg);

        std::ofstream outF(outPath, std::ios::binary);
        if (!outF.is_open()) {
            failed = true;
            break;
        }

        uint64_t copied = 0;
        uint32_t remaining = e.size;
        while (remaining > 0 && !s_abortRequested) {
            size_t toRead = std::min<size_t>(remaining, buffer.size());
            f.read(reinterpret_cast<char*>(buffer.data()), toRead);
            std::streamsize n = f.gcount();
            if (n <= 0) break;
            outF.write(reinterpret_cast<const char*>(buffer.data()), n);
            if (!outF.good()) break;
            copied += static_cast<uint64_t>(n);
            remaining -= static_cast<uint32_t>(n);
        }
        outF.close();

        // The header size is a claim; only the bytes actually copied are evidence.
        if (copied != e.size || !outF.good()) {
            failed = true;
            break;
        }

        ExtractedPartitionInfo info;
        info.name = filename;
        info.path = outPath;
        info.size = copied;
        outFiles.push_back(std::move(info));

        if (progressCb) {
            float pct = static_cast<float>(i + 1) / static_cast<float>(total);
            progressCb(pct, "Extracted " + filename);
        }
    }

    if (failed || s_abortRequested) {
        outFiles.clear();
        return false;
    }

    return !outFiles.empty();
}

uint32_t UniversalUnpackerEngine::Crc32(const uint8_t* data, size_t length) {
    static const Crc32Table table;
    uint32_t crc = 0xFFFFFFFFu;
    for (size_t i = 0; i < length; ++i) {
        crc = table.values[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
    }
    return crc ^ 0xFFFFFFFFu;
}

std::vector<uint8_t> UniversalUnpackerEngine::Sha256(const uint8_t* data, size_t length) {
    uint32_t state[8] = {
        0x6a09e667u, 0xbb67ae85u, 0x3c6ef372u, 0xa54ff53au,
        0x510e527fu, 0x9b05688cu, 0x1f83d9abu, 0x5be0cd19u
    };

    size_t offset = 0;
    for (; offset + 64 <= length; offset += 64) {
        Sha256Block(state, data + offset);
    }

    uint8_t tail[128] = { 0 };
    size_t remaining = length - offset;
    if (remaining > 0) std::memcpy(tail, data + offset, remaining);
    tail[remaining] = 0x80;

    size_t tailSize = (remaining + 1 + 8 <= 64) ? 64 : 128;
    uint64_t bitLength = static_cast<uint64_t>(length) * 8;
    for (int i = 0; i < 8; ++i) {
        tail[tailSize - 1 - i] = static_cast<uint8_t>((bitLength >> (8 * i)) & 0xFF);
    }

    Sha256Block(state, tail);
    if (tailSize == 128) Sha256Block(state, tail + 64);

    std::vector<uint8_t> digest(32);
    for (int i = 0; i < 8; ++i) {
        digest[i * 4] = static_cast<uint8_t>((state[i] >> 24) & 0xFF);
        digest[i * 4 + 1] = static_cast<uint8_t>((state[i] >> 16) & 0xFF);
        digest[i * 4 + 2] = static_cast<uint8_t>((state[i] >> 8) & 0xFF);
        digest[i * 4 + 3] = static_cast<uint8_t>(state[i] & 0xFF);
    }
    return digest;
}

void UniversalUnpackerEngine::Abort() {
    s_abortRequested = true;
}

} // namespace BSLab
