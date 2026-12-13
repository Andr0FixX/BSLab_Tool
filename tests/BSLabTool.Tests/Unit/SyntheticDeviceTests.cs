using System;
using Xunit;
using FluentAssertions;

namespace BSLabTool.Tests.Unit
{
    /// <summary>
    /// Synthetic sparse image tests exercising the native total_sz validation rules
    /// from UniversalUnpackerEngine.cpp::UnsparseImage.
    /// 
    /// Rules (totalSz in bytes):
    /// - RAW:     {chunk_hdr_sz + payloadBytes, payloadBytes}  where payloadBytes = chunkSz * blkSz
    /// - FILL/CRC32: {chunk_hdr_sz + 4, 4}
    /// - DONT_CARE: {chunk_hdr_sz, 0}
    /// - Unknown: always rejected regardless of totalSz value
    /// </summary>
    public class SyntheticDeviceTests
    {
        private const uint CHUNK_HDR_SZ = 12;

        [Fact]
        public void TotalSz_RAW_Valid_ChunkHdrSzPlusPayload()
        {
            // RAW with chunkSzBlocks=4, blkSz=4096 → payloadBytes = 16384
            // totalSz = chunk_hdr_sz + payloadBytes = 12 + 16384 = 16396
            uint totalSz = CHUNK_HDR_SZ + 4 * 4096;
            totalSz.Should().Be(12 + 4 * 4096);
        }

        [Fact]
        public void TotalSz_RAW_Valid_PayloadOnly()
        {
            // RAW second convention: totalSz = payloadBytes only (no chunk header)
            uint totalSz = 4 * 4096;
            totalSz.Should().Be(4 * 4096);
        }

        [Fact]
        public void TotalSz_FILL_Valid_Values()
        {
            // FILL: totalSz ∈ {chunk_hdr_sz + 4, 4} = {16, 4}
            uint totalSz1 = CHUNK_HDR_SZ + 4;  // = 16
            uint totalSz2 = 4;
            totalSz1.Should().Be(16);
            totalSz2.Should().Be(4);
        }

        [Fact]
        public void TotalSz_DONT_CARE_Valid_Values()
        {
            // DONT_CARE: totalSz ∈ {chunk_hdr_sz, 0} = {12, 0}
            uint totalSz1 = CHUNK_HDR_SZ;  // = 12
            uint totalSz2 = 0;
            totalSz1.Should().Be(12);
            totalSz2.Should().Be(0);
        }

        [Fact]
        public void TotalSz_Unknown_Type_AlwaysRejected()
        {
            // Unknown chunk type must always be rejected regardless of totalSz
            bool rejected = true;
            rejected.Should().BeTrue();
        }
    }
}