using System;
using System.IO;
using System.Text;
using Xunit;
using FluentAssertions;
using BSLabTool.UI.Native;
using BSLabTool.UI.Services;

namespace BSLabTool.Tests.Native
{
    public class BSLabBridgeTests
    {
        private static string RepoRoot()
        {
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "BSLabTool.sln"))) return dir.FullName;
                dir = dir.Parent;
            }

            return @"C:\BSLab_Tool";
        }

        private static bool IsDllAvailable
        {
            get
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                return File.Exists(Path.Combine(baseDir, "BSLabCore.dll")) ||
                       File.Exists("BSLabCore.dll") ||
                       File.Exists(@"C:\BSLab_Tool\dist_new\BSLabCore.dll") ||
                       File.Exists(@"C:\BSLab_Tool\src\ui\BSLabTool.UI\BSLabCore.dll");
            }
        }

        [Fact]
        public void BSLab_GetVersion_WhenDllPresent_ReturnsVersionString()
        {
            Assert.True(IsDllAvailable, "BSLabCore.dll is required for this integration test.");

            string version = BSLabBridge.BSLab_GetVersion();
            version.Should().NotBeNullOrWhiteSpace();
            version.Should().Contain("BS Lab Tool");
        }

        [Fact]
        public void BSLab_Initialize_WhenDllPresent_ReturnsTrue()
        {
            Assert.True(IsDllAvailable, "BSLabCore.dll is required for this integration test.");

            BSLabLogCallback cb = (level, msg) => { };
            bool ok = BSLabBridge.BSLab_Initialize(cb);
            ok.Should().BeTrue();

            BSLabBridge.BSLab_Shutdown();
        }

        [Fact]
        public void BSLab_MTK_SyncHandshake_WithInvalidPort_ReturnsFalseGracefully()
        {
            Assert.True(IsDllAvailable, "BSLabCore.dll is required for this integration test.");

            bool ok = BSLabBridge.BSLab_MTK_SyncHandshake("NON_EXISTENT_PORT_999", 50, out ushort hwCode);
            ok.Should().BeFalse();
        }

        [Fact]
        public void BSLab_Samsung_ScanDevices_WhenCalled_ReturnsSuccessAndValidJson()
        {
            Assert.True(IsDllAvailable, "BSLabCore.dll is required for this integration test.");

            var sb = new System.Text.StringBuilder(4096);
            bool ok = BSLabBridge.BSLab_Samsung_ScanDevices(sb, sb.Capacity, out int deviceCount);
            ok.Should().BeTrue();
            sb.ToString().Should().StartWith("[");
            sb.ToString().Should().EndWith("]");
            deviceCount.Should().BeGreaterThanOrEqualTo(0);
        }

        [Fact]
        public void BSLab_Samsung_ParsePit_WithExistingPitFile_ReturnsPartitions()
        {
            Assert.True(IsDllAvailable, "BSLabCore.dll is required for this integration test.");

            string pitDir = Path.Combine(RepoRoot(), "resources", "loaders", "samsung", "pit");
            Assert.True(Directory.Exists(pitDir), $"Samsung PIT directory not found: {pitDir}");

            var files = Directory.GetFiles(pitDir, "*.pit");
            Assert.True(files.Length > 0, $"No Samsung PIT files found in: {pitDir}");

            string samplePit = files[0];
            var sb = new System.Text.StringBuilder(32768);
            bool ok = BSLabBridge.BSLab_Samsung_ParsePit(samplePit, sb, sb.Capacity, out int entryCount);
            ok.Should().BeTrue();
            entryCount.Should().BeGreaterThan(0);
            sb.ToString().Should().Contain("\"name\":");
        }

        [Fact]
        public void BSLab_Samsung_VerifyTarMd5_WithGeneratedTarMd5_MatchesChecksum()
        {
            Assert.True(IsDllAvailable, "BSLabCore.dll is required for this integration test.");

            string tempFile = Path.Combine(Path.GetTempPath(), $"test_samsung_{Guid.NewGuid():N}.tar.md5");
            try
            {
                // Create dummy payload (1024 bytes of 'A')
                byte[] payload = new byte[1024];
                Array.Fill(payload, (byte)'A');

                // Compute MD5 of payload
                using var md5 = System.Security.Cryptography.MD5.Create();
                byte[] hashBytes = md5.ComputeHash(payload);
                string hashStr = BitConverter.ToString(hashBytes).Replace("-", "").ToLowerInvariant();

                // Write payload + hash string trailer
                using (var fs = new FileStream(tempFile, FileMode.Create, FileAccess.Write))
                {
                    fs.Write(payload, 0, payload.Length);
                    byte[] trailerBytes = System.Text.Encoding.ASCII.GetBytes("\r\n" + hashStr + "\r\n");
                    fs.Write(trailerBytes, 0, trailerBytes.Length);
                }

                var sbMsg = new System.Text.StringBuilder(256);
                bool ok = BSLabBridge.BSLab_Samsung_VerifyTarMd5(tempFile, null!, sbMsg, sbMsg.Capacity);
                ok.Should().BeTrue();
                sbMsg.ToString().Should().Contain("OK");
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }

        [Fact]
        public void BSLab_Samsung_Handshake_WithInvalidPort_ReturnsFalseGracefully()
        {
            Assert.True(IsDllAvailable, "BSLabCore.dll is required for this integration test.");

            bool ok = BSLabBridge.BSLab_Samsung_Handshake("NON_EXISTENT_PORT_999");
            ok.Should().BeFalse();
        }

        [Fact]
        public void BSLab_Samsung_Abort_WhenCalled_DoesNotThrow()
        {
            Assert.True(IsDllAvailable, "BSLabCore.dll is required for this integration test.");

            var act = () => BSLabBridge.BSLab_Samsung_Abort();
            act.Should().NotThrow();
        }

        [Fact]
        public void BSLab_QC_ReadGPT_WithoutConnectedEdl_ReturnsFalse()
        {
            Assert.True(IsDllAvailable, "BSLabCore.dll is required for this integration test.");

            var sb = new StringBuilder(65536);
            bool ok = BSLabBridge.BSLab_QC_ReadGPT("NON_EXISTENT_PORT_999", sb, sb.Capacity, out int count);

            ok.Should().BeFalse();
            count.Should().Be(0);
        }

        [Fact]
        public void BSLab_QC_ErasePartition_WithoutConnectedEdl_ReturnsFalse()
        {
            Assert.True(IsDllAvailable, "BSLabCore.dll is required for this integration test.");

            bool ok = BSLabBridge.BSLab_QC_ErasePartition("NON_EXISTENT_PORT_999", "userdata", 0, 8, null!);
            ok.Should().BeFalse();
        }

        [Theory]
        [InlineData(true, QcOperationStatus.Success)]
        [InlineData(false, QcOperationStatus.Failed)]
        public void QcDestructiveService_MapNativeResult_TrustsOnlyTheNativeReturn(
            bool ok,
            QcOperationStatus expected)
        {
            var result = QcDestructiveService.MapNativeResult(ok, "Qualcomm test operation");

            result.Status.Should().Be(expected);
            result.Operation.Should().Be("Qualcomm test operation");
        }

        [Theory]
        [InlineData("xbl", true)]
        [InlineData("super", true)]
        [InlineData("vbmeta", true)]
        [InlineData("init_boot", true)]
        [InlineData("nvram", true)]
        [InlineData("userdata", true)]
        [InlineData("modemst1", false)]
        public void QcCriticalPartitionGuard_ClassifiesPartitions(string partition, bool expected)
        {
            QcCriticalPartitionGuard.IsCritical(partition).Should().Be(expected);
        }

        [Fact]
        public void QcDestructiveService_MapNativeResult_ExceptionFailsEvenWithTrueReturn()
        {
            var boom = new InvalidOperationException("port closed");

            var result = QcDestructiveService.MapNativeResult(true, "Qualcomm test operation", boom);

            result.Status.Should().Be(QcOperationStatus.Failed);
            result.Exception.Should().BeSameAs(boom);
        }

        [Fact]
        public void FastbootPreflight_LockedDevice_BlocksFlash()
        {
            var preflight = FastbootDestructiveService.EvaluatePreflight(
                "SERIAL\tfastboot",
                "product: pond",
                "unlocked: no",
                "current-slot: a");

            preflight.DevicePresent.Should().BeTrue();
            preflight.BootloaderUnlocked.Should().BeFalse();
            preflight.IsSafeToFlash.Should().BeFalse();
            preflight.BlockingFindings.Should().NotBeEmpty();
        }

        [Fact]
        public void FastbootPreflight_UnlockedDevice_AllowsFlash()
        {
            var preflight = FastbootDestructiveService.EvaluatePreflight(
                "SERIAL\tfastboot",
                "product: pond",
                "unlocked: yes",
                "current-slot: a");

            preflight.IsSafeToFlash.Should().BeTrue();
            preflight.BlockingFindings.Should().BeEmpty();
        }

        [Fact]
        public void FastbootPreflight_MissingProduct_BlocksFlash()
        {
            var preflight = FastbootDestructiveService.EvaluatePreflight(
                "SERIAL\tfastboot",
                "",
                "unlocked: yes",
                "current-slot: a");

            preflight.IsSafeToFlash.Should().BeFalse();
            preflight.BlockingFindings.Should().Contain(f => f.Contains("product", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void LicensingEngine_GenerateActivationKey_IsDisabledInProductionBuild()
        {
            if (LicensingEngine.IsAdminKeyGenEnabled) return;

            Action act = () => LicensingEngine.GenerateActivationKey("Test", "BSLAB-TEST", "PRO", 30);
            act.Should().Throw<InvalidOperationException>();
        }

        [Fact]
        public void BSLab_QC_FlashPartition_WhenImageExceedsPartitionCapacity_ReturnsFalse()
        {
            Assert.True(IsDllAvailable, "BSLabCore.dll is required for this integration test.");

            // ConnectEDL fails without hardware, but it still creates the engine instance,
            // allowing the capacity guard to be exercised without a live device.
            BSLabBridge.BSLab_QC_ConnectEDL("NON_EXISTENT_PORT_999", @"C:\does-not-exist-prog.mbn", null!);

            string tempImage = Path.Combine(Path.GetTempPath(), $"qc-capacity-{Guid.NewGuid():N}.img");
            try
            {
                File.WriteAllBytes(tempImage, new byte[1024]); // 2 sectors, larger than the 1-sector target

                bool ok = BSLabBridge.BSLab_QC_FlashPartition(
                    "NON_EXISTENT_PORT_999",
                    "boot",
                    0,
                    1,
                    tempImage,
                    null!);

                ok.Should().BeFalse();
            }
            finally
            {
                if (File.Exists(tempImage)) File.Delete(tempImage);
            }
        }

        // -----------------------------------------------------------------
        // Sparse header validation (QC Firehose)
        // -----------------------------------------------------------------

        private static void WriteSparseHeader(BinaryWriter bw,
            uint magic = 0xED26FF3Au,
            ushort major = 1,
            ushort minor = 0,
            ushort fileHdrSz = 28,
            ushort chunkHdrSz = 12,
            uint blkSz = 4096,
            uint totalBlks = 4,
            uint totalChunks = 1,
            uint checksum = 0)
        {
            bw.Write(magic);
            bw.Write(major);
            bw.Write(minor);
            bw.Write(fileHdrSz);
            bw.Write(chunkHdrSz);
            bw.Write(blkSz);
            bw.Write(totalBlks);
            bw.Write(totalChunks);
            bw.Write(checksum);
        }

        private static void WriteChunkHeader(BinaryWriter bw, ushort type, uint chunkSz, uint totalSz)
        {
            bw.Write(type);
            bw.Write((ushort)0);
            bw.Write(chunkSz);
            bw.Write(totalSz);
        }

        private static string CreateSparseImage(Action<BinaryWriter> write)
        {
            string path = Path.Combine(Path.GetTempPath(), $"qc-sparse-{Guid.NewGuid():N}.img");
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write))
            using (var bw = new BinaryWriter(fs))
            {
                write(bw);
            }
            return path;
        }

        private static bool RunSparse(string path, ulong sectorCount = 4)
        {
            BSLabBridge.BSLab_QC_ConnectEDL("NON_EXISTENT_PORT_999", @"C:\does-not-exist-prog.mbn", null!);
            return BSLabBridge.BSLab_QC_FlashPartition(
                "NON_EXISTENT_PORT_999", "boot", 0, sectorCount, path, null!);
        }

        [Fact]
        public void BSLab_QC_FlashPartition_SparseHeader_TooShort_ReturnsFalse()
        {
            Assert.True(IsDllAvailable, "BSLabCore.dll is required for this integration test.");

            string path = CreateSparseImage(bw => bw.Write(0xED26FF3Au)); // 4 bytes only
            try
            {
                RunSparse(path).Should().BeFalse();
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }

        [Fact]
        public void BSLab_QC_FlashPartition_SparseHeader_ZeroBlkSize_ReturnsFalse()
        {
            Assert.True(IsDllAvailable, "BSLabCore.dll is required for this integration test.");

            string path = CreateSparseImage(bw => WriteSparseHeader(bw, blkSz: 0));
            try { RunSparse(path).Should().BeFalse(); }
            finally { if (File.Exists(path)) File.Delete(path); }
        }

        [Fact]
        public void BSLab_QC_FlashPartition_SparseHeader_NonSectorAlignedBlkSize_ReturnsFalse()
        {
            Assert.True(IsDllAvailable, "BSLabCore.dll is required for this integration test.");

            string path = CreateSparseImage(bw => WriteSparseHeader(bw, blkSz: 1000));
            try { RunSparse(path).Should().BeFalse(); }
            finally { if (File.Exists(path)) File.Delete(path); }
        }

        [Fact]
        public void BSLab_QC_FlashPartition_SparseHeader_BadFileHdrSize_ReturnsFalse()
        {
            Assert.True(IsDllAvailable, "BSLabCore.dll is required for this integration test.");

            string path = CreateSparseImage(bw => WriteSparseHeader(bw, fileHdrSz: 24));
            try { RunSparse(path).Should().BeFalse(); }
            finally { if (File.Exists(path)) File.Delete(path); }
        }

        [Fact]
        public void BSLab_QC_FlashPartition_SparseHeader_BadChunkHdrSize_ReturnsFalse()
        {
            Assert.True(IsDllAvailable, "BSLabCore.dll is required for this integration test.");

            string path = CreateSparseImage(bw => WriteSparseHeader(bw, chunkHdrSz: 8));
            try { RunSparse(path).Should().BeFalse(); }
            finally { if (File.Exists(path)) File.Delete(path); }
        }

        [Fact]
        public void BSLab_QC_FlashPartition_SparseHeader_FileHdrBeyondFile_ReturnsFalse()
        {
            Assert.True(IsDllAvailable, "BSLabCore.dll is required for this integration test.");

            string path = CreateSparseImage(bw => WriteSparseHeader(bw, fileHdrSz: 64)); // file is only 28 bytes
            try { RunSparse(path).Should().BeFalse(); }
            finally { if (File.Exists(path)) File.Delete(path); }
        }

        [Fact]
        public void BSLab_QC_FlashPartition_SparseHeader_ExpandedBeyondPartition_ReturnsFalse()
        {
            Assert.True(IsDllAvailable, "BSLabCore.dll is required for this integration test.");

            // totalBlks=8 with 4096-byte blocks = 32768 bytes > 4 sectors (2048 bytes)
            string path = CreateSparseImage(bw => WriteSparseHeader(bw, totalBlks: 8, totalChunks: 0));
            try { RunSparse(path, 4).Should().BeFalse(); }
            finally { if (File.Exists(path)) File.Delete(path); }
        }

        [Fact]
        public void BSLab_QC_FlashPartition_SparseHeader_TruncatedChunkHeader_ReturnsFalse()
        {
            Assert.True(IsDllAvailable, "BSLabCore.dll is required for this integration test.");

            string path = CreateSparseImage(bw =>
            {
                WriteSparseHeader(bw, totalBlks: 4, totalChunks: 1);
                // no chunk header written
            });
            try { RunSparse(path).Should().BeFalse(); }
            finally { if (File.Exists(path)) File.Delete(path); }
        }

        [Fact]
        public void BSLab_QC_FlashPartition_SparseChunk_RawPayloadMismatch_ReturnsFalse()
        {
            Assert.True(IsDllAvailable, "BSLabCore.dll is required for this integration test.");

            string path = CreateSparseImage(bw =>
            {
                WriteSparseHeader(bw, totalBlks: 1, totalChunks: 1);
                // RAW chunk declares 1 block but total_sz only covers the chunk header
                WriteChunkHeader(bw, 0xCAC1, 1, 12);
            });
            try { RunSparse(path).Should().BeFalse(); }
            finally { if (File.Exists(path)) File.Delete(path); }
        }

        [Fact]
        public void BSLab_QC_FlashPartition_SparseChunk_UnsupportedType_ReturnsFalse()
        {
            Assert.True(IsDllAvailable, "BSLabCore.dll is required for this integration test.");

            string path = CreateSparseImage(bw =>
            {
                WriteSparseHeader(bw, totalBlks: 1, totalChunks: 1);
                WriteChunkHeader(bw, 0x1234, 1, 12 + 4096);
            });
            try { RunSparse(path).Should().BeFalse(); }
            finally { if (File.Exists(path)) File.Delete(path); }
        }

        [Fact]
        public void BSLab_QC_FlashPartition_SparseChunk_FillBadSize_ReturnsFalse()
        {
            Assert.True(IsDllAvailable, "BSLabCore.dll is required for this integration test.");

            string path = CreateSparseImage(bw =>
            {
                WriteSparseHeader(bw, totalBlks: 1, totalChunks: 1);
                // FILL chunk with total_sz not equal to header + 4
                WriteChunkHeader(bw, 0xCAC2, 1, 12);
            });
            try { RunSparse(path).Should().BeFalse(); }
            finally { if (File.Exists(path)) File.Delete(path); }
        }

        [Fact]
        public void BSLab_QC_FlashPartition_SparseChunk_DontCareWithPayload_ReturnsFalse()
        {
            Assert.True(IsDllAvailable, "BSLabCore.dll is required for this integration test.");

            string path = CreateSparseImage(bw =>
            {
                WriteSparseHeader(bw, totalBlks: 1, totalChunks: 1);
                WriteChunkHeader(bw, 0xCAC3, 1, 12 + 4);
            });
            try { RunSparse(path).Should().BeFalse(); }
            finally { if (File.Exists(path)) File.Delete(path); }
        }

        [Fact]
        public void BSLab_QC_FlashPartition_SparseChunk_Crc32Malformed_ReturnsFalse()
        {
            Assert.True(IsDllAvailable, "BSLabCore.dll is required for this integration test.");

            string path = CreateSparseImage(bw =>
            {
                WriteSparseHeader(bw, totalBlks: 1, totalChunks: 1);
                // CRC32 chunk with non-zero chunk_sz
                WriteChunkHeader(bw, 0xCAC4, 1, 12 + 4);
            });
            try { RunSparse(path).Should().BeFalse(); }
            finally { if (File.Exists(path)) File.Delete(path); }
        }

        [Fact]
        public void BSLab_QC_FlashPartition_SparseChunk_BlockOverflow_ReturnsFalse()
        {
            Assert.True(IsDllAvailable, "BSLabCore.dll is required for this integration test.");

            string path = CreateSparseImage(bw =>
            {
                WriteSparseHeader(bw, totalBlks: 2, totalChunks: 1);
                // chunk declares more blocks than total
                WriteChunkHeader(bw, 0xCAC3, 5, 12);
            });
            try { RunSparse(path).Should().BeFalse(); }
            finally { if (File.Exists(path)) File.Delete(path); }
        }

        [Fact]
        public void BSLab_QC_FlashPartition_SparseHeader_ProcessedBlocksMismatch_ReturnsFalse()
        {
            Assert.True(IsDllAvailable, "BSLabCore.dll is required for this integration test.");

            string path = CreateSparseImage(bw => WriteSparseHeader(bw, totalBlks: 4, totalChunks: 0));
            try { RunSparse(path).Should().BeFalse(); }
            finally { if (File.Exists(path)) File.Delete(path); }
        }
    }
}
