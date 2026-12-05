#include "SamsungPitReader.h"
#include <fstream>
#include <cstring>
#include <sstream>
#include <iomanip>
#include <algorithm>

namespace BSLab {

static inline uint32_t ReadU32LE(const uint8_t* p) {
    return static_cast<uint32_t>(p[0]) |
          (static_cast<uint32_t>(p[1]) << 8) |
          (static_cast<uint32_t>(p[2]) << 16) |
          (static_cast<uint32_t>(p[3]) << 24);
}

static inline uint32_t ReadU32BE(const uint8_t* p) {
    return (static_cast<uint32_t>(p[0]) << 24) |
           (static_cast<uint32_t>(p[1]) << 16) |
           (static_cast<uint32_t>(p[2]) << 8) |
            static_cast<uint32_t>(p[3]);
}

static inline bool IsPrintableFieldByte(uint8_t c) {
    return c >= 0x20 && c <= 0x7E;
}

// Reads a fixed-width text field (partition name / flash filename).
// Returns an empty string unless the field starts with printable text and is
// either NUL-terminated or printable through the whole field, so reading a
// wrong field offset yields nothing instead of garbage.
static std::string ReadFieldString(const uint8_t* p, size_t len) {
    if (!p || len == 0 || !IsPrintableFieldByte(p[0])) return std::string();
    size_t n = 0;
    while (n < len && p[n] != 0) {
        if (!IsPrintableFieldByte(p[n])) return std::string();
        ++n;
    }
    std::string s(reinterpret_cast<const char*>(p), n);
    while (!s.empty() && s.back() == ' ') s.pop_back();
    return s;
}

static std::string DefaultImageName(const std::string& partName) {
    std::string s = partName;
    for (char& c : s) {
        if (c >= 'A' && c <= 'Z') c = static_cast<char>(c - 'A' + 'a');
    }
    return s + ".img";
}

bool SamsungPitReader::ParsePitBytes(
    const uint8_t* data,
    size_t length,
    std::vector<SamsungNativePitEntry>& outEntries,
    std::string& outError
) {
    outEntries.clear();
    if (!data || length < 28) {
        outError = "PIT data too short (< 28 bytes)";
        return false;
    }

    uint32_t magic = ReadU32LE(data);
    bool isBigEndian = false;

    if (magic != PIT_MAGIC_SIG && magic != PIT_MAGIC_LE_SIG) {
        uint32_t magicBe = ReadU32BE(data);
        if (magicBe == PIT_MAGIC_SIG) {
            isBigEndian = true;
        } else {
            // Check fallback string scan
            auto fallback = ParsePitStringsFallback(data, length);
            if (!fallback.empty()) {
                outEntries = std::move(fallback);
                outError = "PIT magic not recognised (0x" + std::to_string(magic) +
                           "); partition names come from a string scan and carry no geometry.";
                return true;
            }
            std::ostringstream ss;
            ss << "Invalid PIT Magic: 0x" << std::hex << magic << " (expected 0x12349876)";
            outError = ss.str();
            return false;
        }
    }

    uint32_t entryCount = isBigEndian ? ReadU32BE(data + 4) : ReadU32LE(data + 4);
    if (entryCount == 0) {
        entryCount = isBigEndian ? ReadU32BE(data + 8) : ReadU32LE(data + 8);
        entryCount = std::min<uint32_t>(128, entryCount);
    }

    auto rd32 = [&](const uint8_t* p) {
        return isBigEndian ? ReadU32BE(p) : ReadU32LE(p);
    };

    // Header size, entry size and name field offset differ per PIT flavour:
    //   Samsung    : 28-byte header, 132-byte entries, name at +0x10
    //   MTK        : 28-byte header, 136-byte entries, name at +0x20
    //   Spreadtrum : 32-byte header, 132-byte entries, name at +0x20
    // The flash filename always sits 32 bytes after the name field. Since a
    // name is only accepted when the field really holds a C-string, the layout
    // that finds the most valid names is the real one; picking it first lets a
    // single pass build the entries.
    struct PitLayout { size_t headerSize; size_t entrySize; size_t nameOff; };
    static const PitLayout kLayouts[] = {
        {28, 132, 16},
        {28, 136, 32},
        {32, 132, 32},
    };

    auto scoreLayout = [&](const PitLayout& layout) {
        size_t score = 0;
        for (size_t i = 0, pos = layout.headerSize;
             i < entryCount && pos + layout.entrySize <= length;
             ++i, pos += layout.entrySize) {
            if (ReadFieldString(data + pos + layout.nameOff, 32).size() >= 2) ++score;
        }
        return score;
    };

    const PitLayout* layout = &kLayouts[0];
    size_t bestScore = scoreLayout(*layout);
    for (const auto& candidate : kLayouts) {
        size_t score = scoreLayout(candidate);
        if (score > bestScore) {
            bestScore = score;
            layout = &candidate;
        }
    }

    if (bestScore > 0) {
        size_t pos = layout->headerSize;
        while (pos + layout->entrySize <= length && outEntries.size() < entryCount) {
            const uint8_t* block = data + pos;
            pos += layout->entrySize;

            std::string partName = ReadFieldString(block + layout->nameOff, 32);
            if (partName.size() < 2) continue;

            SamsungNativePitEntry entry;
            entry.binary_type = rd32(block + 0);
            entry.device_type = rd32(block + 4);
            entry.partition_id = rd32(block + 8);
            entry.partition_type = rd32(block + 12);
            entry.partition_name = partName;

            std::string fileName = ReadFieldString(block + layout->nameOff + 32, 32);
            entry.flash_filename = fileName.empty() ? DefaultImageName(partName) : fileName;

            entry.block_start = rd32(block + 80);
            entry.block_count = rd32(block + 84);
            entry.size_mb = (static_cast<double>(entry.block_count) * 512.0) / (1024.0 * 1024.0);
            entry.filesystem = (entry.partition_type == 0) ? "Raw / Binary"
                             : (entry.partition_type == 2 ? "EXT4 / F2FS" : "Partition");

            outEntries.push_back(entry);
        }
    }

    if (outEntries.empty()) {
        outEntries = ParsePitStringsFallback(data, length);
        if (!outEntries.empty()) {
            outError = "No structured PIT entry could be parsed; partition names come from a "
                       "string scan and carry no geometry.";
        }
    }

    return !outEntries.empty();
}

bool SamsungPitReader::ParsePitFile(
    const std::string& filePath,
    std::vector<SamsungNativePitEntry>& outEntries,
    std::string& outError
) {
    std::ifstream file(filePath, std::ios::binary | std::ios::ate);
    if (!file.is_open()) {
        outError = "PIT file not found: " + filePath;
        return false;
    }

    std::streamsize size = file.tellg();
    if (size <= 0) {
        outError = "PIT file is empty: " + filePath;
        return false;
    }

    file.seekg(0, std::ios::beg);
    std::vector<uint8_t> buffer(static_cast<size_t>(size));
    if (!file.read(reinterpret_cast<char*>(buffer.data()), size)) {
        outError = "Failed to read PIT file contents: " + filePath;
        return false;
    }

    return ParsePitBytes(buffer.data(), buffer.size(), outEntries, outError);
}

std::vector<SamsungNativePitEntry> SamsungPitReader::ParsePitStringsFallback(const uint8_t* data, size_t length) {
    std::vector<SamsungNativePitEntry> list;
    if (!data || length == 0) return list;

    static const char* knownParts[] = {
        "BOOT", "RECOVERY", "SYSTEM", "USERDATA", "CACHE", "EFS", "RADIO",
        "PARAM", "PERSISTENT", "MISC", "MODEM", "SUPER", "DTBO", "VBMETA"
    };

    for (const char* part : knownParts) {
        size_t pLen = std::strlen(part);
        for (size_t i = 0; i + pLen <= length; ++i) {
            if (std::memcmp(data + i, part, pLen) == 0) {
                // Only the name is real here; offsets and sizes are left at zero instead of
                // inventing a layout that a flash could then act on.
                SamsungNativePitEntry entry;
                entry.partition_name = part;
                entry.flash_filename = DefaultImageName(part);
                entry.filesystem = "Unknown (name scan only)";
                entry.inferred = true;

                list.push_back(entry);
                break;
            }
        }
    }
    return list;
}

std::string SamsungPitReader::ToJson(const std::vector<SamsungNativePitEntry>& entries) {
    std::ostringstream ss;
    ss << "[";
    for (size_t i = 0; i < entries.size(); ++i) {
        const auto& e = entries[i];
        if (i > 0) ss << ",";
        ss << "{";
        ss << "\"index\":" << (i + 1) << ",";
        ss << "\"name\":\"" << e.partition_name << "\",";
        ss << "\"filename\":\"" << e.flash_filename << "\",";
        ss << "\"binary_type\":" << e.binary_type << ",";
        ss << "\"device_type\":" << e.device_type << ",";
        ss << "\"partition_id\":" << e.partition_id << ",";
        ss << "\"partition_type\":" << e.partition_type << ",";
        ss << "\"block_start\":" << e.block_start << ",";
        ss << "\"block_count\":" << e.block_count << ",";
        ss << "\"size_mb\":" << std::fixed << std::setprecision(2) << e.size_mb << ",";
        ss << "\"filesystem\":\"" << e.filesystem << "\",";
        ss << "\"inferred\":" << (e.inferred ? "true" : "false");
        ss << "}";
    }
    ss << "]";
    return ss.str();
}

} // namespace BSLab
