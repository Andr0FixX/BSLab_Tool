using System;
using System.Collections.Generic;
using System.IO;
using BSLabTool.UI.Services;
using FluentAssertions;
using Xunit;

namespace BSLabTool.Tests.Unit
{
    /// <summary>
    /// Focused checks for the two-phase Qualcomm EDL connect flow and the manual
    /// programmer bypass. The native calls are replaced by in-memory fakes.
    /// </summary>
    public class QcEdlConnectFlowTests
    {
        private sealed class Fake
        {
            public int SaharaCalls;
            public int ResolveCalls;
            public int BootCalls;
            public int CloseCalls;
            public string? LastPort;
            public string? LastHwId;
            public string? LastOemId;
            public string? LastPkHash;
            public string? LastBootPath;
            public List<string> Logs { get; } = new();

            public (bool ok, uint hwId, uint oemId, string pkHash) SaharaResult = (true, 0x000460E1, 0x00000000, "143a8953");
            public Exception? SaharaThrows;
            public (bool ok, string path, string reason) ResolveResult = (true, "/loaders/qualcomm/matched.mbn", string.Empty);
            public Exception? ResolveThrows;
            public bool BootResult = true;
            public Exception? BootThrows;
            public bool ManualIsLoader = true;
            public bool Exists = true;

            public QcEdlConnectFlow.Ops Ops() => new()
            {
                SaharaConnect = port =>
                {
                    SaharaCalls++;
                    LastPort = port;
                    if (SaharaThrows != null) throw SaharaThrows;
                    return SaharaResult;
                },
                ResolveProgrammer = (hw, oem, pk, storage) =>
                {
                    ResolveCalls++;
                    LastHwId = hw;
                    LastOemId = oem;
                    LastPkHash = pk;
                    if (ResolveThrows != null) throw ResolveThrows;
                    return ResolveResult;
                },
                BootFirehose = path =>
                {
                    BootCalls++;
                    LastBootPath = path;
                    if (BootThrows != null) throw BootThrows;
                    return BootResult;
                },
                CloseSession = () => CloseCalls++,
                FullPathOf = p => "/loaders/qualcomm/" + p,
                IsLoaderFile = _ => ManualIsLoader,
                FileExists = _ => Exists
            };
        }

        [Fact]
        public void Two_Phase_Auto_Connect_Runs_Sahara_Then_Matches_Then_Boots_Firehose()
        {
            var fake = new Fake();
            var result = QcEdlConnectFlow.Connect(
                "COM5", null, allowManual: false, fake.Logs.Add, fake.Ops());

            result.Ok.Should().BeTrue();
            result.UsedPath.Should().Be("/loaders/qualcomm/matched.mbn");
            fake.SaharaCalls.Should().Be(1);
            fake.LastPort.Should().Be("COM5");
            fake.ResolveCalls.Should().Be(1);
            fake.LastHwId.Should().Be("0x000460E1");
            fake.LastOemId.Should().Be("0x00000000");
            fake.LastPkHash.Should().Be("143a8953");
            fake.BootCalls.Should().Be(1);
            fake.LastBootPath.Should().Be("/loaders/qualcomm/matched.mbn");
            fake.CloseCalls.Should().Be(0);
            fake.Logs.Should().Contain(l => l.Contains("Sahara chip ID: HW_ID=0x000460E1 OEM_ID=0x00000000 PK_HASH=143a8953"));
            fake.Logs.Should().Contain(l => l.Contains("Programmer matched to Sahara HW_ID=0x000460E1"));
        }

        [Fact]
        public void Sahara_Failure_Stops_Before_Any_Match_Or_Upload()
        {
            var fake = new Fake { SaharaResult = (false, 0, 0, string.Empty) };
            var result = QcEdlConnectFlow.Connect("COM5", null, false, fake.Logs.Add, fake.Ops());

            result.Ok.Should().BeFalse();
            result.UsedPath.Should().BeEmpty();
            fake.ResolveCalls.Should().Be(0);
            fake.BootCalls.Should().Be(0);
            fake.CloseCalls.Should().Be(0);
            fake.Logs.Should().Contain(l => l.Contains("Sahara connect failed on COM5. Nothing was uploaded."));
        }

        [Fact]
        public void Sahara_Exception_Is_Logged_And_Stops_The_Flow()
        {
            var fake = new Fake { SaharaThrows = new InvalidOperationException("port busy") };
            var result = QcEdlConnectFlow.Connect("COM5", null, false, fake.Logs.Add, fake.Ops());

            result.Ok.Should().BeFalse();
            fake.ResolveCalls.Should().Be(0);
            fake.BootCalls.Should().Be(0);
            fake.Logs.Should().Contain(l => l.Contains("EDL Sahara connect threw: port busy"));
        }

        [Fact]
        public void No_Programmer_Match_Closes_The_Session_And_Uploads_Nothing()
        {
            var fake = new Fake
            {
                ResolveResult = (false, string.Empty, "[EDL] No programmer for HW_ID=0x000999E1 OEM_ID=0x00000000. Cannot proceed.")
            };
            var result = QcEdlConnectFlow.Connect("COM5", null, false, fake.Logs.Add, fake.Ops());

            result.Ok.Should().BeFalse();
            result.UsedPath.Should().BeEmpty();
            fake.BootCalls.Should().Be(0);
            fake.CloseCalls.Should().Be(1);
            fake.Logs.Should().Contain(l => l.Contains("No programmer for HW_ID=0x000999E1"));
            fake.Logs.Should().Contain(l => l.Contains("No matching Firehose programmer. Nothing was uploaded."));
        }

        [Fact]
        public void Zero_Sahara_Ids_Are_Rejected_By_The_Real_Matcher()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "bslab_qc_flow_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(tempRoot, "qualcomm"));
                File.WriteAllText(
                    Path.Combine(tempRoot, "qualcomm", "loader_manifest.json"),
                    """{ "loaders": [ { "hwid": "00000000", "pk_hash": "00000000", "path": "qualcomm/generic_zero.bin" } ] }""");

                var fake = new Fake { SaharaResult = (true, 0, 0, string.Empty) };
                var ops = new QcEdlConnectFlow.Ops
                {
                    SaharaConnect = fake.Ops().SaharaConnect,
                    ResolveProgrammer = (hw, oem, pk, storage) =>
                    {
                        bool ok = LoaderResolver.TryResolveQualcommProgrammer(hw, oem, pk, storage, out string path, out string reason, tempRoot);
                        return (ok, path, reason);
                    },
                    BootFirehose = fake.Ops().BootFirehose,
                    CloseSession = fake.Ops().CloseSession,
                    FullPathOf = fake.Ops().FullPathOf,
                    IsLoaderFile = fake.Ops().IsLoaderFile,
                    FileExists = fake.Ops().FileExists
                };

                var result = QcEdlConnectFlow.Connect("COM5", null, false, fake.Logs.Add, ops);

                result.Ok.Should().BeFalse();
                fake.BootCalls.Should().Be(0);
                fake.CloseCalls.Should().Be(1);
                fake.Logs.Should().Contain(l => l.Contains("Cannot proceed"));
            }
            finally
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }

        [Fact]
        public void Manual_Programmer_Bypasses_Id_Match_And_Still_Boots_Firehose()
        {
            var fake = new Fake();
            var result = QcEdlConnectFlow.Connect(
                "COM5", "my_firehose.mbn", allowManual: true, fake.Logs.Add, fake.Ops());

            result.Ok.Should().BeTrue();
            result.UsedPath.Should().Be("/loaders/qualcomm/my_firehose.mbn");
            fake.SaharaCalls.Should().Be(1);
            fake.ResolveCalls.Should().Be(0);
            fake.BootCalls.Should().Be(1);
            fake.LastBootPath.Should().Be("/loaders/qualcomm/my_firehose.mbn");
            fake.CloseCalls.Should().Be(0);
            fake.Logs.Should().Contain(l => l.Contains("Manual programmer selected; Sahara ID match skipped by user choice: my_firehose.mbn"));
        }

        [Fact]
        public void Manual_Programmer_Is_Ignored_When_Manual_Mode_Is_Off()
        {
            var fake = new Fake();
            var result = QcEdlConnectFlow.Connect(
                "COM5", "my_firehose.mbn", allowManual: false, fake.Logs.Add, fake.Ops());

            result.Ok.Should().BeTrue();
            fake.ResolveCalls.Should().Be(1);
            fake.LastBootPath.Should().Be("/loaders/qualcomm/matched.mbn");
            fake.Logs.Should().NotContain(l => l.Contains("Manual programmer selected"));
        }

        [Fact]
        public void Invalid_Manual_Programmer_Fails_Closed_And_Uploads_Nothing()
        {
            var fake = new Fake { ManualIsLoader = false };
            var result = QcEdlConnectFlow.Connect(
                "COM5", "not_a_loader.bin", allowManual: true, fake.Logs.Add, fake.Ops());

            result.Ok.Should().BeFalse();
            fake.ResolveCalls.Should().Be(0);
            fake.BootCalls.Should().Be(0);
            fake.CloseCalls.Should().Be(1);
            fake.Logs.Should().Contain(l => l.Contains("Manual programmer is not a valid Qualcomm Firehose file or is missing"));
        }

        [Fact]
        public void Missing_Matched_Programmer_File_Fails_Closed()
        {
            var fake = new Fake { Exists = false };
            var result = QcEdlConnectFlow.Connect("COM5", null, false, fake.Logs.Add, fake.Ops());

            result.Ok.Should().BeFalse();
            fake.BootCalls.Should().Be(0);
            fake.CloseCalls.Should().Be(1);
            fake.Logs.Should().Contain(l => l.Contains("Matched programmer file is missing on disk"));
        }

        [Fact]
        public void Programmer_Match_Exception_Is_Logged_Closes_The_Session_And_Uploads_Nothing()
        {
            var fake = new Fake { ResolveThrows = new InvalidOperationException("manifest unreadable") };
            var result = QcEdlConnectFlow.Connect("COM5", null, false, fake.Logs.Add, fake.Ops());

            result.Ok.Should().BeFalse();
            fake.BootCalls.Should().Be(0);
            fake.CloseCalls.Should().Be(1);
            fake.Logs.Should().Contain(l => l.Contains("Programmer match threw: manifest unreadable"));
        }

        [Fact]
        public void Firehose_Boot_Failure_Returns_The_Used_Path_And_Logs_The_Real_Error()
        {
            var fake = new Fake { BootResult = false };
            var result = QcEdlConnectFlow.Connect("COM5", null, false, fake.Logs.Add, fake.Ops());

            result.Ok.Should().BeFalse();
            result.UsedPath.Should().Be("/loaders/qualcomm/matched.mbn");
            fake.Logs.Should().Contain(l => l.Contains("Firehose boot/config failed on COM5 with matched.mbn."));
        }

        [Fact]
        public void Firehose_Boot_Exception_Is_Logged_And_Not_Hidden()
        {
            var fake = new Fake { BootThrows = new InvalidOperationException("usb write failed") };
            var result = QcEdlConnectFlow.Connect("COM5", null, false, fake.Logs.Add, fake.Ops());

            result.Ok.Should().BeFalse();
            fake.Logs.Should().Contain(l => l.Contains("Firehose boot threw: usb write failed"));
        }
    }
}
