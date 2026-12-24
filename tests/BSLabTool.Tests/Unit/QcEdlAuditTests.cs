using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using BSLabTool.UI.Services;
using FluentAssertions;
using Xunit;

namespace BSLabTool.Tests.Unit
{
    /// <summary>
    /// Focused checks for the Qualcomm EDL audit fixes:
    /// Sahara HELLO/mode parsing, honest USB 3 reporting, real Sahara ID programmer
    /// matching and the Xiaomi VID_2717/brand EDL check.
    /// </summary>
    public class QcEdlAuditTests
    {
        private static string RepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "BSLabTool.sln"))) return dir.FullName;
                dir = dir.Parent;
            }
            throw new InvalidOperationException(
                $"Could not locate BSLabTool.sln above '{AppContext.BaseDirectory}'.");
        }

        private static string Native(string fileName) =>
            File.ReadAllText(Path.Combine(RepoRoot(), "src", "native", "BSLabCore", "src", fileName));

        [Fact]
        public void Sahara_Sends_Active_48_Byte_Hello_And_Rejects_Bad_Lengths()
        {
            string source = Native("QcSahara.cpp");

            source.Should().Contain("hostHello.hdr.cmd = static_cast<uint32_t>(SaharaCmd::HELLO);");
            source.Should().Contain("hostHello.version = 2;");
            source.Should().Contain("hostHello.min_version = 1;");
            source.Should().Contain("hostHello.max_cmd_len = 1024;");
            source.Should().Contain("hostHello.mode = 0;");
            source.Should().Contain("sizeof(hostHello)");
            source.Should().Contain("pHdr->length < sizeof(SaharaPktHdr) || pHdr->length > 4096");
        }

        [Fact]
        public void Sahara_Reads_Hello_Response_Mode_At_Payload_Offset_12_And_Aborts_NonZero()
        {
            // SaharaHelloPkt: header 8 + version 4 + min 4 + max_cmd_len 4 => mode is at
            // packet offset 20, which is payload offset 12.
            string source = Native("QcSahara.cpp");

            source.Should().Contain("std::memcpy(&mode, payload_buf.data() + 12, sizeof(mode));");
            source.Should().Contain("if (mode != 0)");
            source.Should().Contain("Fresh EDL entry required.");
        }

        [Fact]
        public void Sahara_Hello_Miss_Warns_That_Usb3_Port_Change_Is_Manual()
        {
            string source = Native("QcSahara.cpp");

            source.Should().Contain("Hello missed. Unplug and re-enter EDL.");
            source.Should().Contain("move it to a USB 2.0 port or a USB 2.0 hub.");
            source.Should().Contain("The tool cannot switch the USB port itself.");
        }

        [Fact]
        public void Usb3_Fallback_Reports_Detection_Only_Not_An_Automatic_Switch()
        {
            string transport = Native("WinUsbBulkTransport.cpp");
            transport.Should().Contain("The tool cannot switch the USB port.");
            transport.Should().Contain("m_superSpeed");

            string unisoc = Native("UnisocEngine.cpp");
            unisoc.Should().Contain("usb->IsSuperSpeed()");
            unisoc.Should().Contain("The tool cannot switch the USB port.");

            string ui = File.ReadAllText(Path.Combine(RepoRoot(), "src", "ui", "BSLabTool.UI", "MainWindow.xaml.cs"));
            ui.Should().NotContain("USB 3: fallback");
            ui.Should().Contain("USB 3: detect and warn only, manual port change");
        }

        [Fact]
        public void Programmer_Matching_Uses_Sahara_HwId_And_PkHash()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "bslab_qc_match_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(tempRoot, "qualcomm"));
                string manifest = """
                {
                  "loaders": [
                    { "hwid": "000460E100000000", "pk_hash": "143a8953", "storage": "emmc", "path": "qualcomm/emmc_hwid.bin" },
                    { "hwid": "000460E100000000", "pk_hash": "20161721", "storage": "ufs",  "path": "qualcomm/ufs_pk.bin" },
                    { "hwid": "0000000000000000", "pk_hash": "00000000", "path": "qualcomm/generic_zero.bin" }
                  ]
                }
                """;
                File.WriteAllText(Path.Combine(tempRoot, "qualcomm", "loader_manifest.json"), manifest);

                // Exact full HW_ID + PK_HASH wins.
                LoaderResolver.TryResolveQualcommProgrammer(
                    "0x000460E1", "0x00000000", "0x00000000", "20161721", "ufs",
                    out string exactPath, out string exactReason, tempRoot)
                    .Should().BeTrue();
                exactPath.Should().EndWith(Path.Combine("qualcomm", "ufs_pk.bin"));
                exactReason.Should().BeEmpty();

                // Full HW_ID match when the PK_HASH differs.
                LoaderResolver.TryResolveQualcommProgrammer(
                    "0x000460E1", "0x00000000", "0x00000000", "DEADBEEF", null,
                    out string hwidPath, out _, tempRoot)
                    .Should().BeTrue();
                hwidPath.Should().EndWith(Path.Combine("qualcomm", "emmc_hwid.bin"));

                // PK_HASH match when HW_ID is unknown.
                LoaderResolver.TryResolveQualcommProgrammer(
                    "0x000999E1", "0x00000000", "0x00000000", "143a8953", null,
                    out string pkPath, out _, tempRoot)
                    .Should().BeTrue();
                pkPath.Should().EndWith(Path.Combine("qualcomm", "emmc_hwid.bin"));

                // No match: fail closed with the real IDs in the reason.
                LoaderResolver.TryResolveQualcommProgrammer(
                    "0x000999E1", "0x00000000", "0x00000000", "12345678", null,
                    out string missPath, out string missReason, tempRoot)
                    .Should().BeFalse();
                missPath.Should().BeEmpty();
                missReason.Should().Contain("No programmer for HW_ID=0x000999E100000000");

                // Zero placeholder tokens must never match the zero manifest entry.
                LoaderResolver.TryResolveQualcommProgrammer(
                    "0x00000000", "0x00000000", "0x00000000", "00000000", null,
                    out string zeroPath, out _, tempRoot)
                    .Should().BeFalse();
                zeroPath.Should().BeEmpty();
            }
            finally
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }

        [Fact]
        public void Programmer_Matching_Requires_Full_HwId_Not_Just_Msm_Id()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "bslab_qc_fullhw_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(tempRoot, "qualcomm"));
                string manifest = """
                {
                  "loaders": [
                    { "hwid": "001060E100190004", "pk_hash": "aaaaaaaaaaaaaaaa", "path": "qualcomm/sv55.bin" },
                    { "hwid": "001060E100040000", "pk_hash": "bbbbbbbbbbbbbbbb", "path": "qualcomm/qm215.bin" }
                  ]
                }
                """;
                File.WriteAllText(Path.Combine(tempRoot, "qualcomm", "loader_manifest.json"), manifest);

                // Same MSM_ID, different OEM/model: each full HW_ID gets its own loader.
                LoaderResolver.TryResolveQualcommProgrammer(
                    "0x001060E1", "0x0004", "0x0000", "DEADBEEF", null,
                    out string qmPath, out _, tempRoot)
                    .Should().BeTrue();
                qmPath.Should().EndWith(Path.Combine("qualcomm", "qm215.bin"));

                LoaderResolver.TryResolveQualcommProgrammer(
                    "0x001060E1", "0x0019", "0x0004", "DEADBEEF", null,
                    out string svPath, out _, tempRoot)
                    .Should().BeTrue();
                svPath.Should().EndWith(Path.Combine("qualcomm", "sv55.bin"));

                // Another model on the same MSM_ID must not fall back to the first entry.
                LoaderResolver.TryResolveQualcommProgrammer(
                    "0x001060E1", "0x0099", "0x0001", "DEADBEEF", null,
                    out string missPath, out string missReason, tempRoot)
                    .Should().BeFalse();
                missPath.Should().BeEmpty();
                missReason.Should().Contain("No programmer for HW_ID=0x001060E100990001");
            }
            finally
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }

        [Fact]
        public void Programmer_Matching_Uses_Content_Verified_Sha384_PkHash()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "bslab_qc_pk384_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(tempRoot, "qualcomm"));
                string manifest = """
                {
                  "loaders": [
                    { "hwid": "001060E100040000", "pk_hash": "168d0bad52b5d5cb", "pk_hash_sha384": "bdc93625f90990e2", "path": "qualcomm/qm215.bin" }
                  ]
                }
                """;
                File.WriteAllText(Path.Combine(tempRoot, "qualcomm", "loader_manifest.json"), manifest);

                // Device reports a SHA384 PK_HASH whose prefix is in pk_hash_sha384 only.
                string sha384Full = "bdc93625f90990e2" + new string('A', 80);
                LoaderResolver.TryResolveQualcommProgrammer(
                    "0x000999E1", "0x00000000", "0x00000000", sha384Full, null,
                    out string path, out string reason, tempRoot)
                    .Should().BeTrue();
                path.Should().EndWith(Path.Combine("qualcomm", "qm215.bin"));
            }
            finally
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }

        [Fact]
        public void Programmer_Matching_Accepts_Verified_Hwid_Alias()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "bslab_qc_alias_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(tempRoot, "qualcomm"));
                string manifest = """
                {
                  "loaders": [
                    { "hwid": "007BC0E100000000", "hwid_aliases": ["007B40E100000000"], "pk_hash": "cc3153a80293939b", "path": "qualcomm/opx.bin" }
                  ]
                }
                """;
                File.WriteAllText(Path.Combine(tempRoot, "qualcomm", "loader_manifest.json"), manifest);

                LoaderResolver.TryResolveQualcommProgrammer(
                    "0x007B40E1", "0x00000000", "0x00000000", "DEADBEEF", null,
                    out string path, out string reason, tempRoot)
                    .Should().BeTrue();
                path.Should().EndWith(Path.Combine("qualcomm", "opx.bin"));
            }
            finally
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }

        [Fact]
        public void Qualcomm_Manifest_PkHash_Values_Are_Verified_Content_Prefixes()
        {
            string manifestPath = Path.Combine(RepoRoot(), "resources", "loaders", "qualcomm", "loader_manifest.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            var loaders = doc.RootElement.GetProperty("loaders").EnumerateArray().ToList();
            loaders.Count.Should().BeGreaterThan(800);

            foreach (var loader in loaders)
            {
                string pk = loader.GetProperty("pk_hash").GetString() ?? string.Empty;
                if (pk == "UNKNOWN") continue;
                pk.Should().MatchRegex("^[0-9a-f]{16}$");
                pk.Should().NotBe("0000000000000000");
            }

            foreach (var loader in loaders)
            {
                string hwid = loader.GetProperty("hwid").GetString() ?? string.Empty;
                if (hwid == "UNKNOWN") continue;
                hwid.Should().MatchRegex("^[0-9A-F]{16}$");
                hwid.Substring(0, 8).Should().NotBe("00000000");
                if (loader.TryGetProperty("hwid_aliases", out var aliases))
                {
                    foreach (var alias in aliases.EnumerateArray())
                    {
                        alias.GetString().Should().MatchRegex("^[0-9A-F]{16}$");
                    }
                }
            }

            // Schok QM215 loader name has no IDs. PK_HASH comes from the exact file
            // content hash (temblast table), and HWID from the exact file SHA256 match
            // in hoplik/Firehose-Finder ForFound.xml / ForFilter.xml.
            bool schokOk = loaders.Any(l =>
                (l.GetProperty("path").GetString() ?? string.Empty).EndsWith("schok/prog_emmc_firehose_QM215.mbn") &&
                l.GetProperty("hwid").GetString() == "001060E100040000" &&
                l.GetProperty("pk_hash").GetString() == "168d0bad52b5d5cb" &&
                l.GetProperty("pk_hash_sha384").GetString() == "bdc93625f90990e2");
            schokOk.Should().BeTrue();
        }

        [Fact]
        public void Programmer_Matching_Accepts_The_Full_40_Hex_Sahara_PkHash_By_Its_8_Hex_Prefix()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "bslab_qc_pk_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(tempRoot, "qualcomm"));
                string manifest = """
                {
                  "loaders": [
                    { "hwid": "000460E100000000", "pk_hash": "143A8953", "path": "qualcomm/emmc_prefix.bin" },
                    { "hwid": "000999E100000000", "pk_hash": "DEADBEEF", "path": "qualcomm/other.bin" },
                    { "hwid": "000111E100000000", "pk_hash": "00000000", "path": "qualcomm/zero_placeholder.bin" }
                  ]
                }
                """;
                File.WriteAllText(Path.Combine(tempRoot, "qualcomm", "loader_manifest.json"), manifest);

                // Prefix match: manifest 8 hex, Sahara 40 hex (lower/upper case mixed).
                // HW_ID 0x000777E1 is not in the manifest, so only PK_HASH can match.
                const string fullHash = "143a8953A1B2C3D4E5F60718293A4B5C6D7E8F90";
                LoaderResolver.TryResolveQualcommProgrammer(
                    "0x000777E1", "0x00000000", "0x00000000", fullHash, null,
                    out string path, out string reason, tempRoot)
                    .Should().BeTrue();
                path.Should().EndWith(Path.Combine("qualcomm", "emmc_prefix.bin"));
                reason.Should().BeEmpty();

                // A known HW_ID still matches by HW_ID even when the full hash prefix differs.
                const string wrongHash = "FFFFFFFFA1B2C3D4E5F60718293A4B5C6D7E8F90";
                LoaderResolver.TryResolveQualcommProgrammer(
                    "0x000460E1", "0x00000000", "0x00000000", wrongHash, null,
                    out string hwidPath, out _, tempRoot)
                    .Should().BeTrue();
                hwidPath.Should().EndWith(Path.Combine("qualcomm", "emmc_prefix.bin"));

                // Unknown HW_ID with a wrong prefix must fail closed.
                LoaderResolver.TryResolveQualcommProgrammer(
                    "0x000888E1", "0x00000000", "0x00000000", wrongHash, null,
                    out string missPath, out string missReason, tempRoot)
                    .Should().BeFalse();
                missPath.Should().BeEmpty();
                missReason.Should().Contain("No programmer for HW_ID=0x000888E100000000");

                // A zero placeholder in the manifest never matches a real hash.
                LoaderResolver.PkHashMatches("00000000", fullHash).Should().BeFalse();

                // A wrong prefix must not match, and a hash shorter than 8 hex is not a prefix.
                LoaderResolver.PkHashMatches("DEADBEEF", fullHash).Should().BeFalse();
                LoaderResolver.PkHashMatches("143a", fullHash).Should().BeFalse();
                LoaderResolver.PkHashMatches("143A8953", "143A8953A1B2C3D4E5F60718293A4B5C6D7E8F90").Should().BeTrue();
            }
            finally
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }

        [Theory]
        [InlineData("QDLoader 9008 (COM5)", @"USB\VID_2717&PID_9008\5&1234", true)]
        [InlineData("Xiaomi USB Device", @"USB\VID_05C6&PID_9008\5&1234", true)]
        [InlineData("Qualcomm HS-USB QDLoader 9008 (COM4)", @"USB\VID_05C6&PID_9008\5&1234", false)]
        [InlineData("Xiaomi Redmi Note 12 (ADB)", @"USB\VID_2717&PID_FF40\5&1234", false)]
        [InlineData("Redmi QDLoader 9008 (COM7)", @"USB\VID_05C6&PID_9008\5&1234", true)]
        [InlineData("Xiaomi MTP Device", @"USB\VID_2717&PID_FF48&MI_00\5&1234", false)]
        public void Xiaomi_Edl_Check_Requires_Vid2717_Or_Brand_Plus_Edl_Evidence(
            string name, string pnpId, bool expected)
        {
            XiaomiEdlDetector.IsXiaomiEdl(name, pnpId).Should().Be(expected);
        }
    }
}
