#include <iostream>
#include <cassert>
#include <cstring>
#include <vector>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include "UniversalUnpackerEngine.h"
#include "../include/BSLabCore.h"

static void PutLe16(std::vector<uint8_t>& b, size_t off, uint16_t v) {
    b[off] = static_cast<uint8_t>(v & 0xFF);
    b[off + 1] = static_cast<uint8_t>((v >> 8) & 0xFF);
}

static void PutLe32(std::vector<uint8_t>& b, size_t off, uint32_t v) {
    for (int i = 0; i < 4; ++i) b[off + i] = static_cast<uint8_t>((v >> (8 * i)) & 0xFF);
}

int main() {
    std::cout << "====================================================\n";
    std::cout << "   BSLabCore Native Unit Test: Universal Unpacker   \n";
    std::cout << "====================================================\n";

    // ----------------------------------------------------
    // TEST 1: Android Sparse Image (simg2img) Decompression
    // ----------------------------------------------------
    std::cout << "[*] Test 1: Testing Android Sparse Decompression (simg2img)... ";
    {
        std::string testSparse = "test_sample.sparse";
        std::string testRaw = "test_sample_out.raw";

        std::ofstream out(testSparse, std::ios::binary);
        assert(out.is_open());

        // 28-byte Sparse Header
        uint8_t hdr[28] = { 0 };
        *reinterpret_cast<uint32_t*>(&hdr[0])  = 0xED26FF3A; // magic
        *reinterpret_cast<uint16_t*>(&hdr[4])  = 1;          // major
        *reinterpret_cast<uint16_t*>(&hdr[6])  = 28;         // file_hdr_sz
        *reinterpret_cast<uint16_t*>(&hdr[8])  = 12;         // chunk_hdr_sz
        *reinterpret_cast<uint32_t*>(&hdr[10]) = 4096;       // blk_sz (4KB)
        *reinterpret_cast<uint32_t*>(&hdr[14]) = 4;          // total_blks (4 blocks = 16KB)
        *reinterpret_cast<uint32_t*>(&hdr[18]) = 2;          // total_chunks
        out.write(reinterpret_cast<char*>(hdr), 28);

        // Chunk 1: RAW (2 blocks = 8192 bytes)
        uint8_t ch1[12] = { 0 };
        *reinterpret_cast<uint16_t*>(&ch1[0]) = 0xCAC1; // CHUNK_TYPE_RAW
        *reinterpret_cast<uint32_t*>(&ch1[4]) = 2;      // chunk_sz (2 blocks)
        *reinterpret_cast<uint32_t*>(&ch1[8]) = 12 + 8192; // total_sz
        out.write(reinterpret_cast<char*>(ch1), 12);
        std::vector<uint8_t> rawData(8192, 0xAB);
        out.write(reinterpret_cast<char*>(rawData.data()), 8192);

        // Chunk 2: FILL (2 blocks = 8192 bytes)
        uint8_t ch2[12] = { 0 };
        *reinterpret_cast<uint16_t*>(&ch2[0]) = 0xCAC2; // CHUNK_TYPE_FILL
        *reinterpret_cast<uint32_t*>(&ch2[4]) = 2;      // chunk_sz (2 blocks)
        *reinterpret_cast<uint32_t*>(&ch2[8]) = 12 + 4; // total_sz
        out.write(reinterpret_cast<char*>(ch2), 12);
        uint32_t fillVal = 0x12345678;
        out.write(reinterpret_cast<char*>(&fillVal), 4);
        out.close();

        // Verify IsSparseImage
        assert(BSLab::UniversalUnpackerEngine::IsSparseImage(testSparse));

        // Unsparse
        bool ok = BSLab::UniversalUnpackerEngine::UnsparseImage(testSparse, testRaw);
        assert(ok);
        assert(std::filesystem::exists(testRaw));
        assert(std::filesystem::file_size(testRaw) == 16384); // 4 blocks * 4096 = 16KB

        // Verify contents
        std::ifstream rawIn(testRaw, std::ios::binary);
        std::vector<uint8_t> readBack(16384);
        rawIn.read(reinterpret_cast<char*>(readBack.data()), 16384);
        rawIn.close();

        // First 8192 bytes must be 0xAB
        for (int i = 0; i < 8192; ++i) {
            assert(readBack[i] == 0xAB);
        }
        // Second 8192 bytes must be 0x12345678 repeated
        uint32_t* pWords = reinterpret_cast<uint32_t*>(&readBack[8192]);
        for (int i = 0; i < 2048; ++i) {
            assert(pWords[i] == 0x12345678);
        }

        std::filesystem::remove(testSparse);
        std::filesystem::remove(testRaw);
        std::cout << "PASSED (16KB sparse -> raw decompressed with 100% integrity)\n";
    }

    // ----------------------------------------------------
    // TEST 2: Firmware Container Type Identification
    // ----------------------------------------------------
    std::cout << "[*] Test 2: Testing Container Magic Identification... ";
    {
        // Sparse
        {
            std::ofstream f("test_magic.sparse", std::ios::binary);
            uint32_t m = 0xED26FF3A;
            f.write(reinterpret_cast<char*>(&m), 4);
            f.close();
            auto t = BSLab::UniversalUnpackerEngine::IdentifyFileType("test_magic.sparse");
            assert(t == BSLab::FirmwareContainerType::ANDROID_SPARSE);
            std::filesystem::remove("test_magic.sparse");
        }
        // Huawei
        {
            std::ofstream f("test_magic.app", std::ios::binary);
            uint32_t m = 0xA55AAA55; // 0x55, 0xAA, 0x5A, 0xA5
            f.write(reinterpret_cast<char*>(&m), 4);
            f.close();
            auto t = BSLab::UniversalUnpackerEngine::IdentifyFileType("test_magic.app");
            assert(t == BSLab::FirmwareContainerType::HUAWEI_UPDATE_APP);
            std::filesystem::remove("test_magic.app");
        }
        // Payload.bin
        {
            std::ofstream f("test_magic.bin", std::ios::binary);
            uint32_t m = 0x55417243; // "CrAU"
            f.write(reinterpret_cast<char*>(&m), 4);
            f.close();
            auto t = BSLab::UniversalUnpackerEngine::IdentifyFileType("test_magic.bin");
            assert(t == BSLab::FirmwareContainerType::PAYLOAD_BIN);
            std::filesystem::remove("test_magic.bin");
        }
        std::cout << "PASSED (Sparse, Huawei APP, and Payload.bin detected)\n";
    }

    // ----------------------------------------------------
    // TEST 3: Huawei UPDATE.APP Extraction
    // ----------------------------------------------------
    std::cout << "[*] Test 3: Testing Huawei UPDATE.APP Extractor... ";
    {
        std::string testApp = "test_update.app";
        std::string outDir = "test_huawei_extracted";

        std::ofstream out(testApp, std::ios::binary);
        // Header
        uint32_t magic = 0xA55AAA55;
        out.write(reinterpret_cast<char*>(&magic), 4);
        uint32_t hdrSize = 98;
        out.write(reinterpret_cast<char*>(&hdrSize), 4);
        // 16 dummy bytes
        uint8_t d16[16] = { 0 };
        out.write(reinterpret_cast<char*>(d16), 16);
        // Payload size: 512 bytes
        uint32_t payloadSize = 512;
        out.write(reinterpret_cast<char*>(&payloadSize), 4);
        // 32 dummy bytes
        uint8_t d32[32] = { 0 };
        out.write(reinterpret_cast<char*>(d32), 32);
        // 16 bytes partition name: "BOOT"
        char name[16] = { 0 };
        std::memcpy(name, "BOOT", 4);
        out.write(name, 16);
        // Remainder of header (98 - 76 = 22 bytes)
        uint8_t d22[22] = { 0 };
        out.write(reinterpret_cast<char*>(d22), 22);

        // Payload
        std::vector<uint8_t> payload(512, 0x77);
        out.write(reinterpret_cast<char*>(payload.data()), 512);
        out.close();

        std::vector<BSLab::ExtractedPartitionInfo> files;
        bool ok = BSLab::UniversalUnpackerEngine::UnpackHuaweiUpdateApp(testApp, outDir, files);
        assert(ok);
        assert(files.size() == 1);
        assert(files[0].name == "BOOT.img");
        assert(files[0].size == 512);

        // Verify extracted file content
        std::string bootImgPath = (std::filesystem::path(outDir) / "BOOT.img").string();
        assert(std::filesystem::exists(bootImgPath));
        std::ifstream bf(bootImgPath, std::ios::binary);
        std::vector<uint8_t> bootBytes(512);
        bf.read(reinterpret_cast<char*>(bootBytes.data()), 512);
        bf.close();
        for (int i = 0; i < 512; ++i) {
            assert(bootBytes[i] == 0x77);
        }

        std::filesystem::remove(testApp);
        std::filesystem::remove_all(outDir);
        std::cout << "PASSED (BOOT.img correctly parsed and extracted)\n";
    }

    // ----------------------------------------------------
    // TEST 4: C-ABI Exports Verification
    // ----------------------------------------------------
    std::cout << "[*] Test 4: Testing C-ABI Unpacker Export APIs... ";
    {
        char typeName[64] = { 0 };
        int typeId = BSLab_Unpacker_IdentifyType("non_existent.bin", typeName, sizeof(typeName));
        assert(typeId == 0); // UNKNOWN

        // Test abort
        BSLab_Unpacker_Abort();
        std::cout << "PASSED (C-ABI interfaces verified)\n";
    }

    // ----------------------------------------------------
    // TEST 5: super.img LP metadata partition extraction
    // ----------------------------------------------------
    std::cout << "[*] Test 5: Testing super.img LP metadata extraction... ";
    {
        std::string testSuper = "test_super.img";
        std::string outDir = "test_super_extracted";

        const uint32_t kMetaMax = 65536;
        const uint32_t kHeaderSize = 256;
        const uint64_t kSystemSectors = 8;
        const uint64_t kVendorSectors = 8;
        const uint64_t kSystemSector = 2048;   // 1 MiB into the image
        const uint64_t kVendorSector = 4096;   // 2 MiB into the image

        std::vector<uint8_t> img(static_cast<size_t>((kVendorSector + kVendorSectors) * 512), 0);

        auto wr32 = [&img](size_t off, uint32_t v) {
            img[off] = static_cast<uint8_t>(v & 0xFF);
            img[off + 1] = static_cast<uint8_t>((v >> 8) & 0xFF);
            img[off + 2] = static_cast<uint8_t>((v >> 16) & 0xFF);
            img[off + 3] = static_cast<uint8_t>((v >> 24) & 0xFF);
        };
        auto wr64 = [&img](size_t off, uint64_t v) {
            for (int b = 0; b < 8; ++b) {
                img[off + b] = static_cast<uint8_t>((v >> (8 * b)) & 0xFF);
            }
        };

        // Geometry block at 4096
        wr32(4096 + 0, 0x616C4467);
        wr32(4096 + 4, 52);
        wr32(4096 + 40, kMetaMax);
        wr32(4096 + 44, 2);           // two metadata slots (primary + backup)
        wr32(4096 + 48, 4096);        // logical block size

        // Primary metadata slot at 8192
        const size_t m = 8192;
        const uint32_t tablesSize = 2 * 52 + 2 * 24 + 64;
        wr32(m + 0, 0x414C5030);
        img[m + 4] = 1;               // major version 1
        img[m + 5] = 0;
        wr32(m + 8, kHeaderSize);
        wr32(m + 16, tablesSize);
        wr32(m + 24, 0);              // partitions: offset
        wr32(m + 28, 2);              // partitions: count
        wr32(m + 32, 52);             // partitions: entry size
        wr32(m + 36, 104);            // extents: offset
        wr32(m + 40, 2);              // extents: count
        wr32(m + 44, 24);             // extents: entry size
        wr32(m + 60, 152);            // block devices: offset
        wr32(m + 64, 1);              // block devices: count
        wr32(m + 68, 64);             // block devices: entry size

        const size_t tables = m + kHeaderSize;
        std::memcpy(&img[tables + 0], "system", 6);
        wr32(tables + 36, 0);
        wr32(tables + 40, 1);
        std::memcpy(&img[tables + 52], "vendor", 6);
        wr32(tables + 52 + 36, 1);
        wr32(tables + 52 + 40, 1);

        const size_t extents = tables + 104;
        wr64(extents + 0, kSystemSectors);
        wr32(extents + 8, 0);         // linear target
        wr64(extents + 12, kSystemSector);
        wr32(extents + 20, 0);
        wr64(extents + 24, kVendorSectors);
        wr32(extents + 32, 0);
        wr64(extents + 36, kVendorSector);
        wr32(extents + 44, 0);

        wr64(tables + 152 + 16, img.size()); // block device size

        // Tables checksum first (it is part of the header bytes), then the header checksum.
        std::vector<uint8_t> tableBytes(img.begin() + static_cast<std::ptrdiff_t>(tables),
                                        img.begin() + static_cast<std::ptrdiff_t>(tables + tablesSize));
        wr32(m + 20, BSLab::UniversalUnpackerEngine::Crc32(tableBytes.data(), tableBytes.size()));

        std::vector<uint8_t> headerBytes(img.begin() + static_cast<std::ptrdiff_t>(m),
                                         img.begin() + static_cast<std::ptrdiff_t>(m + kHeaderSize));
        std::fill(headerBytes.begin() + 12, headerBytes.begin() + 16, 0);
        wr32(m + 12, BSLab::UniversalUnpackerEngine::Crc32(headerBytes.data(), headerBytes.size()));

        // Geometry checksum is SHA-256 over the struct with its checksum field zeroed.
        std::vector<uint8_t> geometryBytes(img.begin() + 4096, img.begin() + 4096 + 52);
        std::fill(geometryBytes.begin() + 8, geometryBytes.begin() + 40, 0);
        auto geometryHash = BSLab::UniversalUnpackerEngine::Sha256(geometryBytes.data(), geometryBytes.size());
        for (size_t i = 0; i < geometryHash.size(); ++i) img[4096 + 8 + i] = geometryHash[i];

        for (uint64_t i = 0; i < kSystemSectors * 512; ++i) img[static_cast<size_t>(kSystemSector * 512 + i)] = 0xAA;
        for (uint64_t i = 0; i < kVendorSectors * 512; ++i) img[static_cast<size_t>(kVendorSector * 512 + i)] = 0xBB;

        std::ofstream sf(testSuper, std::ios::binary);
        sf.write(reinterpret_cast<const char*>(img.data()), static_cast<std::streamsize>(img.size()));
        sf.close();

        std::vector<BSLab::ExtractedPartitionInfo> files;
        bool ok = BSLab::UniversalUnpackerEngine::UnpackSuperImage(testSuper, outDir, files);
        assert(ok);
        assert(files.size() == 2);
        assert(files[0].name == "system.img" && files[0].size == kSystemSectors * 512);
        assert(files[1].name == "vendor.img" && files[1].size == kVendorSectors * 512);

        std::ifstream sysIn((std::filesystem::path(outDir) / "system.img").string(), std::ios::binary);
        std::vector<uint8_t> sysBytes(kSystemSectors * 512);
        sysIn.read(reinterpret_cast<char*>(sysBytes.data()), static_cast<std::streamsize>(sysBytes.size()));
        sysIn.close();
        for (uint8_t b : sysBytes) assert(b == 0xAA);

        std::ifstream venIn((std::filesystem::path(outDir) / "vendor.img").string(), std::ios::binary);
        std::vector<uint8_t> venBytes(kVendorSectors * 512);
        venIn.read(reinterpret_cast<char*>(venBytes.data()), static_cast<std::streamsize>(venBytes.size()));
        venIn.close();
        for (uint8_t b : venBytes) assert(b == 0xBB);

        // A single flipped byte in the metadata tables must be caught by the tables checksum.
        std::vector<uint8_t> corruptedTables = img;
        corruptedTables[tables + 5] ^= 0xFF;
        {
            std::ofstream bad("test_super_corrupt.img", std::ios::binary);
            bad.write(reinterpret_cast<const char*>(corruptedTables.data()),
                      static_cast<std::streamsize>(corruptedTables.size()));
            bad.close();
        }
        {
            std::vector<BSLab::ExtractedPartitionInfo> none;
            bool badOk = BSLab::UniversalUnpackerEngine::UnpackSuperImage("test_super_corrupt.img", "test_super_corrupt_out", none);
            assert(!badOk);
            assert(none.empty());
            std::filesystem::remove_all("test_super_corrupt_out");
            std::filesystem::remove("test_super_corrupt.img");
        }

        // Corrupting the geometry checksum must be caught as well.
        std::vector<uint8_t> badGeometry = img;
        badGeometry[4096 + 8] ^= 0xFF;
        {
            std::ofstream bad("test_geometry_corrupt.img", std::ios::binary);
            bad.write(reinterpret_cast<const char*>(badGeometry.data()),
                      static_cast<std::streamsize>(badGeometry.size()));
            bad.close();
        }
        {
            std::vector<BSLab::ExtractedPartitionInfo> none;
            bool badOk = BSLab::UniversalUnpackerEngine::UnpackSuperImage("test_geometry_corrupt.img", "test_geometry_corrupt_out", none);
            assert(!badOk);
            assert(none.empty());
            std::filesystem::remove_all("test_geometry_corrupt_out");
            std::filesystem::remove("test_geometry_corrupt.img");
        }

        // A sparse super.img is expanded to a temporary raw image, extracted, then cleaned up.
        {
            const uint32_t blkSz = 4096;
            uint32_t totalBlks = static_cast<uint32_t>((img.size() + blkSz - 1) / blkSz);

            std::vector<uint8_t> sparse(28, 0);
            PutLe32(sparse, 0, 0xED26FF3A);
            PutLe16(sparse, 4, 1);           // major version
            PutLe16(sparse, 6, 28);          // file header size
            PutLe16(sparse, 8, 12);          // chunk header size
            PutLe32(sparse, 10, blkSz);
            PutLe32(sparse, 14, totalBlks);
            PutLe32(sparse, 18, 1);          // single RAW chunk

            std::vector<uint8_t> chunk(12, 0);
            PutLe16(chunk, 0, 0xCAC1);       // CHUNK_TYPE_RAW
            PutLe32(chunk, 4, totalBlks);
            PutLe32(chunk, 8, 12 + totalBlks * blkSz);
            sparse.insert(sparse.end(), chunk.begin(), chunk.end());

            std::vector<uint8_t> padded(img);
            padded.resize(static_cast<size_t>(totalBlks) * blkSz, 0);
            sparse.insert(sparse.end(), padded.begin(), padded.end());

            {
                std::ofstream sp("test_super_sparse.img", std::ios::binary);
                sp.write(reinterpret_cast<const char*>(sparse.data()),
                         static_cast<std::streamsize>(sparse.size()));
            }

            std::vector<BSLab::ExtractedPartitionInfo> sparseFiles;
            bool sparseOk = BSLab::UniversalUnpackerEngine::UnpackSuperImage(
                "test_super_sparse.img", "test_super_sparse_out", sparseFiles);
            assert(sparseOk);
            assert(sparseFiles.size() == 2);

            std::string sparseSystem = (std::filesystem::path("test_super_sparse_out") / "system.img").string();
            std::ifstream spSys(sparseSystem, std::ios::binary);
            std::vector<uint8_t> spBytes(4096);
            spSys.read(reinterpret_cast<char*>(spBytes.data()), 4096);
            spSys.close();
            for (uint8_t b : spBytes) assert(b == 0xAA);

            // Also make sure the scratch raw expansion was deleted.
            assert(!std::filesystem::exists(
                std::filesystem::path("test_super_sparse_out") / "_bslab_super_sparse_raw.img"));

            std::filesystem::remove("test_super_sparse.img");
            std::filesystem::remove_all("test_super_sparse_out");
        }

        std::filesystem::remove(testSuper);
        std::filesystem::remove_all(outDir);
        std::cout << "PASSED (system.img and vendor.img read from LP extents; sparse super expanded and cleaned; corrupt metadata rejected)\n";
    }

    // ----------------------------------------------------
    // TEST 6: liblp checksum primitives against published vectors
    // ----------------------------------------------------
    std::cout << "[*] Test 6: Testing SHA-256 and CRC32 against published vectors... ";
    {
        const uint8_t expectedEmptySha[32] = {
            0xE3, 0xB0, 0xC4, 0x42, 0x98, 0xFC, 0x1C, 0x14, 0x9A, 0xFB, 0xF4, 0xC8, 0x99, 0x6F, 0xB9, 0x24,
            0x27, 0xAE, 0x41, 0xE4, 0x64, 0x9B, 0x93, 0x4C, 0xA4, 0x95, 0x99, 0x1B, 0x78, 0x52, 0xB8, 0x55
        };
        const uint8_t expectedAbcSha[32] = {
            0xBA, 0x78, 0x16, 0xBF, 0x8F, 0x01, 0xCF, 0xEA, 0x41, 0x41, 0x40, 0xDE, 0x5D, 0xAE, 0x22, 0x23,
            0xB0, 0x03, 0x61, 0xA3, 0x96, 0x17, 0x7A, 0x9C, 0xB4, 0x10, 0xFF, 0x61, 0xF2, 0x00, 0x15, 0xAD
        };

        std::vector<uint8_t> emptySha = BSLab::UniversalUnpackerEngine::Sha256(nullptr, 0);
        assert(emptySha == std::vector<uint8_t>(expectedEmptySha, expectedEmptySha + 32));

        const uint8_t abc[3] = { 'a', 'b', 'c' };
        std::vector<uint8_t> abcSha = BSLab::UniversalUnpackerEngine::Sha256(abc, 3);
        assert(abcSha == std::vector<uint8_t>(expectedAbcSha, expectedAbcSha + 32));

        const uint8_t check[] = { '1', '2', '3', '4', '5', '6', '7', '8', '9' };
        assert(BSLab::UniversalUnpackerEngine::Crc32(check, sizeof(check)) == 0xCBF43926u);

        std::cout << "PASSED (SHA-256 and CRC32 match published test vectors)\n";
    }

    std::cout << "\n====================================================\n";
    std::cout << " ✅ ALL UNIVERSAL UNPACKER TESTS PASSED (0 ERRORS)\n";
    std::cout << "====================================================\n";
    return 0;
}
