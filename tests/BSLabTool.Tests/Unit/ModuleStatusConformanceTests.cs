using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using BSLabTool.UI.Services;
using FluentAssertions;
using Xunit;

namespace BSLabTool.Tests.Unit
{
    /// <summary>
    /// Guards the honesty contract at the source level:
    ///  1. the docs catalog covers every gated module,
    ///  2. the README table is exactly what FeatureGate renders (no doc drift),
    ///  3. every module window consults FeatureGate (ratchet over a known baseline),
    ///  4. fabricated-payload markers do not spread (ratchet over a known baseline).
    /// Baselines may only be edited when the debt is actually paid or a new module is
    /// deliberately registered, and the failure message says what to change.
    /// </summary>
    public class ModuleStatusConformanceTests
    {
        private const string UiProjectRelativePath = "src/ui/BSLabTool.UI";
        private const string ViewsRelativePath = "src/ui/BSLabTool.UI/Views";

        /// <summary>Views that still do not consult FeatureGate. This list must only shrink.</summary>
        private static readonly HashSet<string> UngatedViews = new(StringComparer.OrdinalIgnoreCase)
        {
            "AdminKeyGenWindow.xaml.cs",
            "AutoUpdaterDialogWindow.xaml.cs",
            "CloudResellerPortalWindow.xaml.cs",
            "LiveUsbSnifferWindow.xaml.cs",
            "NetworkBasebandSuiteWindow.xaml.cs",
            "PartitionManagerSuiteWindow.xaml.cs",
            "UniversalFrpWizardWindow.xaml.cs",
            "UsbDriverDoctorWindow.xaml.cs",
            "VirtualDeviceSimulatorWindow.xaml.cs",
            "VisualTestPointWindow.xaml.cs",
            "WorkshopPosBillingWindow.xaml.cs",
        };

        [Fact]
        public void Catalog_Covers_Every_Gated_Module()
        {
            var gated = FeatureGate.Snapshot().Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
            var described = ModuleStatusCatalog.All.Select(d => d.Id)
                .OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();

            described.Should().BeEquivalentTo(
                gated,
                because: "every FeatureGate module needs a catalog entry so generated docs stay complete");

            ModuleStatusCatalog.All.Select(d => d.DisplayName).Should().OnlyHaveUniqueItems();
            ModuleStatusCatalog.All.Select(d => d.Note).Should().OnlyContain(note => note.Length > 20);
        }

        [Fact]
        public void Catalog_Uses_Stable_FeatureGate_Ids()
        {
            foreach (ModuleDescriptor descriptor in ModuleStatusCatalog.All)
            {
                FeatureGate.ModeOf(descriptor.Id).Should().NotBe(
                    ModuleMode.Unsupported,
                    $"{descriptor.Id} is documented but is not registered in FeatureGate");
            }
        }

        [Fact]
        public void Readme_Module_Status_Matches_FeatureGate()
        {
            string readmePath = Path.Combine(RepoRoot(), "README.md");
            File.Exists(readmePath).Should().BeTrue($"README.md should exist at {readmePath}");

            string readme = Normalize(File.ReadAllText(readmePath));
            string expected = Normalize(ModuleStatusReport.BuildMarkdown());

            readme.Should().Contain(
                expected,
                "the README module table is generated from FeatureGate; run " +
                "'dotnet run --project tools/ModuleStatusGen' and commit the result");
        }

        [Fact]
        public void Every_Module_View_Consults_FeatureGate_Or_Is_Baselined()
        {
            string viewsDir = Path.Combine(RepoRoot(), ViewsRelativePath);
            Directory.Exists(viewsDir).Should().BeTrue($"views directory should exist at {viewsDir}");

            var ungated = Directory.EnumerateFiles(viewsDir, "*.xaml.cs")
                .Where(path => !File.ReadAllText(path).Contains("FeatureGate", StringComparison.Ordinal))
                .Select(Path.GetFileName)
                .Where(name => name != null)
                .Select(name => name!)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var added = ungated.Except(UngatedViews, StringComparer.OrdinalIgnoreCase).ToList();
            var fixedOrRemoved = UngatedViews.Except(ungated, StringComparer.OrdinalIgnoreCase).ToList();

            added.Should().BeEmpty(
                "a new module window must consult FeatureGate (badge + write gate); " +
                "if the module is documented as Real, add the gate instead of the baseline");

            fixedOrRemoved.Should().BeEmpty(
                "these views now consult FeatureGate (or were deleted); remove them from UngatedViews");
        }

        [Fact]
        public void No_Stale_Editor_Artifacts_In_Source()
        {
            string srcDir = Path.Combine(RepoRoot(), "src");
            Directory.Exists(srcDir).Should().BeTrue($"source directory should exist at {srcDir}");

            string[] suffixes = { ".bak", ".cleaned", ".orig", ".rej" };

            var offenders = Directory.EnumerateFiles(srcDir, "*", SearchOption.AllDirectories)
                .Where(path => !IsBuildOutput(path))
                .Where(path => suffixes.Any(suffix =>
                    path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ||
                    path.IndexOf(suffix + "_", StringComparison.OrdinalIgnoreCase) >= 0))
                .Select(path => Path.GetRelativePath(RepoRoot(), path))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();

            offenders.Should().BeEmpty(
                "stale editor/backup copies of sources rot into fake implementations while looking authoritative; " +
                "delete them (git has the history) instead of keeping .bak_* / .cleaned files");
        }

        /// <summary>
        /// No UI code may derive a reported value from <c>new Random()</c>: a synthetic number
        /// presented as device or server data is exactly the failure this suite exists to stop.
        /// </summary>
        [Fact]
        public void No_Synthetic_Random_Values_In_Ui()
        {
            string uiDir = Path.Combine(RepoRoot(), UiProjectRelativePath);
            Directory.Exists(uiDir).Should().BeTrue($"UI project should exist at {uiDir}");

            var offenders = Directory.EnumerateFiles(uiDir, "*.cs", SearchOption.AllDirectories)
                .Where(path => !IsBuildOutput(path))
                .Where(path => File.ReadAllText(path).Contains("new Random(", StringComparison.Ordinal))
                .Select(path => Path.GetRelativePath(RepoRoot(), path))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();

            offenders.Should().BeEmpty(
                "a reported result must come from the device, the server or real I/O, never from a random generator");
        }

        /// <summary>
        /// No XAML control may ship a pre-filled 15-digit IMEI: a default identity is not device
        /// data and sits one click away from being written to a handset.
        /// </summary>
        [Fact]
        public void No_Hardcoded_Imei_Defaults_In_Xaml()
        {
            string uiDir = Path.Combine(RepoRoot(), UiProjectRelativePath);
            Directory.Exists(uiDir).Should().BeTrue($"UI project should exist at {uiDir}");

            var imeiDefault = new Regex("Text=\"\\d{15}\"", RegexOptions.IgnoreCase);

            var offenders = Directory.EnumerateFiles(uiDir, "*.xaml", SearchOption.AllDirectories)
                .Where(path => !IsBuildOutput(path))
                .Where(path => imeiDefault.IsMatch(File.ReadAllText(path)))
                .Select(path => Path.GetRelativePath(RepoRoot(), path))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();

            offenders.Should().BeEmpty(
                "an IMEI must be read from the device, never shipped as a default value");
        }

        /// <summary>
        /// No UI code may write a synthetic image payload and present it as a device dump:
        /// a placeholder .img restores to a brick, so these tokens must not come back.
        /// </summary>
        [Fact]
        public void No_Placeholder_Image_Payloads_In_Ui()
        {
            string uiDir = Path.Combine(RepoRoot(), UiProjectRelativePath);
            Directory.Exists(uiDir).Should().BeTrue($"UI project should exist at {uiDir}");

            string[] placeholders =
            {
                "BSLAB_PARTITION_IMAGE",
                "BSLAB_UNISOC_SECURITY",
                "SPRD_LOADER_HEADER",
                "PARTITIONS DUMPED SUCCESSFULLY",
            };

            var offenders = Directory.EnumerateFiles(uiDir, "*.cs", SearchOption.AllDirectories)
                .Where(path => !IsBuildOutput(path))
                .SelectMany(path => placeholders
                    .Where(token => File.ReadAllText(path).Contains(token, StringComparison.Ordinal))
                    .Select(token => $"{Path.GetRelativePath(RepoRoot(), path)}: {token}"))
                .OrderBy(entry => entry, StringComparer.OrdinalIgnoreCase)
                .ToList();

            offenders.Should().BeEmpty(
                "a dump must be the device's own bytes; placeholder payloads must never be written or logged as success");
        }

        /// <summary>
        /// Device status lives in the report that the read-only probe builds. The AI workflow
        /// executor may dispatch commands and log, but it must never write a status field:
        /// that is how "Repaired & Verified" appeared without anything being verified.
        /// </summary>
        [Fact]
        public void Ai_Workflow_Never_Writes_Device_Status()
        {
            string uiDir = Path.Combine(RepoRoot(), UiProjectRelativePath);
            Directory.Exists(uiDir).Should().BeTrue($"UI project should exist at {uiDir}");

            var statusWrite = new Regex(@"_currentAiReport\.[A-Za-z_]+\s*=(?!=)");

            var offenders = Directory.EnumerateFiles(uiDir, "*.cs", SearchOption.AllDirectories)
                .Where(path => !IsBuildOutput(path))
                .SelectMany(path => File.ReadAllLines(path)
                    .Select((line, index) => new { Path = path, Line = line, Number = index + 1 })
                    .Where(entry => statusWrite.IsMatch(entry.Line))
                    .Select(entry => $"{Path.GetRelativePath(RepoRoot(), entry.Path)}:{entry.Number}"))
                .OrderBy(entry => entry, StringComparer.OrdinalIgnoreCase)
                .ToList();

            offenders.Should().BeEmpty(
                "only the read-only probe may fill AiDiagnosticReport; the AI executor writes commands and logs, not status");
        }

        /// <summary>
        /// The Unisoc partition table must come from the device. A baked-in table would make
        /// every later erase/flash target invented LBAs, so these tokens must not return.
        /// </summary>
        [Fact]
        public void No_Fake_Unisoc_Gpt_Table_In_Ui()
        {
            string uiDir = Path.Combine(RepoRoot(), UiProjectRelativePath);
            Directory.Exists(uiDir).Should().BeTrue($"UI project should exist at {uiDir}");

            string[] tokens =
            {
                "GenerateUnisocGptPartitionTable",
                "48 Live Partitions",
                "Primary GPT Header validated",
                "SPRD BROM Zero-fill",
                "erased and verified",
            };

            var offenders = Directory.EnumerateFiles(uiDir, "*.cs", SearchOption.AllDirectories)
                .Where(path => !IsBuildOutput(path))
                .SelectMany(path => tokens
                    .Where(token => File.ReadAllText(path).Contains(token, StringComparison.Ordinal))
                    .Select(token => $"{Path.GetRelativePath(RepoRoot(), path)}: {token}"))
                .OrderBy(entry => entry, StringComparer.OrdinalIgnoreCase)
                .ToList();

            offenders.Should().BeEmpty(
                "the GPT table and erase targets must be read from the device, never generated in code");
        }

        /// <summary>
        /// Read Info may only show what the device actually reported. These fabricated
        /// telemetry strings must not come back.
        /// </summary>
        [Fact]
        public void No_Fake_Unisoc_Telemetry_In_Ui()
        {
            string uiDir = Path.Combine(RepoRoot(), UiProjectRelativePath);
            Directory.Exists(uiDir).Should().BeTrue($"UI project should exist at {uiDir}");

            string[] tokens =
            {
                "Read Info completed with 0 errors",
                "FDL1 Stage: BootROM verified",
                "Mali-G57 MP1",
                "RSA-2048 Signing Anchor",
                "prodnv Valid",
                "HDLC 0x7E Framing",
            };

            var offenders = Directory.EnumerateFiles(uiDir, "*.cs", SearchOption.AllDirectories)
                .Where(path => !IsBuildOutput(path))
                .SelectMany(path => tokens
                    .Where(token => File.ReadAllText(path).Contains(token, StringComparison.Ordinal))
                    .Select(token => $"{Path.GetRelativePath(RepoRoot(), path)}: {token}"))
                .OrderBy(entry => entry, StringComparer.OrdinalIgnoreCase)
                .ToList();

            offenders.Should().BeEmpty(
                "device telemetry must be read from the device, never printed from constants");
        }

        /// <summary>
        /// A BROM session must be reported only when one was actually opened. These
        /// fabricated handshake / FDL-upload messages must not return.
        /// </summary>
        [Fact]
        public void No_Fake_Unisoc_Brom_Handshake_In_Ui()
        {
            string uiDir = Path.Combine(RepoRoot(), UiProjectRelativePath);
            Directory.Exists(uiDir).Should().BeTrue($"UI project should exist at {uiDir}");

            string[] tokens =
            {
                "ACK OKAY",
                "FDL1 payload to SRAM",
                "uploading FDL2 to DRAM",
                "Storage and RAM Initialized",
                "Connecting to Unisoc BootROM",
            };

            var offenders = Directory.EnumerateFiles(uiDir, "*.cs", SearchOption.AllDirectories)
                .Where(path => !IsBuildOutput(path))
                .SelectMany(path => tokens
                    .Where(token => File.ReadAllText(path).Contains(token, StringComparison.Ordinal))
                    .Select(token => $"{Path.GetRelativePath(RepoRoot(), path)}: {token}"))
                .OrderBy(entry => entry, StringComparer.OrdinalIgnoreCase)
                .ToList();

            offenders.Should().BeEmpty(
                "a BROM handshake and FDL upload must be real or not claimed at all");
        }

        /// <summary>
        /// A wipe may be reported only after a real erase/flash command. These fabricated
        /// success messages must not return.
        /// </summary>
        [Fact]
        public void No_Fake_Unisoc_Factory_Reset_In_Ui()
        {
            string uiDir = Path.Combine(RepoRoot(), UiProjectRelativePath);
            Directory.Exists(uiDir).Should().BeTrue($"UI project should exist at {uiDir}");

            string[] tokens =
            {
                "Factory wipe signal acknowledged",
                "Formatted userdata partition safely",
                "automated factory reset",
                "Factory Reset completed cleanly",
            };

            var offenders = Directory.EnumerateFiles(uiDir, "*.cs", SearchOption.AllDirectories)
                .Where(path => !IsBuildOutput(path))
                .SelectMany(path => tokens
                    .Where(token => File.ReadAllText(path).Contains(token, StringComparison.Ordinal))
                    .Select(token => $"{Path.GetRelativePath(RepoRoot(), path)}: {token}"))
                .OrderBy(entry => entry, StringComparer.OrdinalIgnoreCase)
                .ToList();

            offenders.Should().BeEmpty(
                "a factory reset may only be claimed after a real erase command ran");
        }

        /// <summary>
        /// The PAC panel must list only partitions parsed from a real archive. A template
        /// plan and zero-filled "extracted" images were pure fiction.
        /// </summary>
        [Fact]
        public void No_Fake_Unisoc_Pac_Plan_In_Ui()
        {
            string uiDir = Path.Combine(RepoRoot(), UiProjectRelativePath);
            Directory.Exists(uiDir).Should().BeTrue($"UI project should exist at {uiDir}");

            string[] tokens =
            {
                "Standard Unisoc Tiger/SC Template Loaded",
                "UNPACKING SUCCEEDED",
                "fileCount = 28",
                "new byte[Math.Min(part.FileSizeBytes",
                "PAC Unpacking Complete!",
            };

            var offenders = Directory.EnumerateFiles(uiDir, "*.cs", SearchOption.AllDirectories)
                .Where(path => !IsBuildOutput(path))
                .SelectMany(path => tokens
                    .Where(token => File.ReadAllText(path).Contains(token, StringComparison.Ordinal))
                    .Select(token => $"{Path.GetRelativePath(RepoRoot(), path)}: {token}"))
                .OrderBy(entry => entry, StringComparer.OrdinalIgnoreCase)
                .ToList();

            offenders.Should().BeEmpty(
                "the PAC plan must come from the archive, never from a built-in template");
        }

        /// <summary>
        /// A partition row may only report PASS on an explicit engine ACK. Matching a
        /// loose "Successfully"/"PASS" substring in arbitrary log text marked rows PASS
        /// without any confirmation.
        /// </summary>
        [Fact]
        public void No_Substring_Based_Pac_Pass_Status_In_Ui()
        {
            string uiDir = Path.Combine(RepoRoot(), UiProjectRelativePath);
            Directory.Exists(uiDir).Should().BeTrue($"UI project should exist at {uiDir}");

            string[] tokens =
            {
                "p.Status = \"PASS\";",
                "line.Contains(\"Successfully\", StringComparison.OrdinalIgnoreCase)",
                "line.Contains(\"PASS\", StringComparison.OrdinalIgnoreCase)",
            };

            var offenders = Directory.EnumerateFiles(uiDir, "*.cs", SearchOption.AllDirectories)
                .Where(path => !IsBuildOutput(path))
                .SelectMany(path => tokens
                    .Where(token => File.ReadAllText(path).Contains(token, StringComparison.Ordinal))
                    .Select(token => $"{Path.GetRelativePath(RepoRoot(), path)}: {token}"))
                .OrderBy(entry => entry, StringComparer.OrdinalIgnoreCase)
                .ToList();

            offenders.Should().BeEmpty(
                "PASS must come from an explicit engine ACK, not from a substring match");
        }

        /// <summary>
        /// The native MTK service layer must fail closed. It used to return true without a
        /// device session, write zero-filled placeholder NVRAM images, fall back to guessed
        /// LBA offsets, and treat a bare 4-byte write as a bootloader unlock.
        /// </summary>
        [Fact]
        public void No_Fake_Mtk_Service_Fallbacks_In_Native()
        {
            string nativeDir = Path.Combine(RepoRoot(), "src", "native", "BSLabCore", "src");
            Directory.Exists(nativeDir).Should().BeTrue($"Native sources should exist at {nativeDir}");

            string core = File.ReadAllText(Path.Combine(nativeDir, "BSLabCore.cpp"));
            string engine = File.ReadAllText(Path.Combine(nativeDir, "MtkServiceEngine.cpp"));

            string[] coreTokens =
            {
                "FRP Lock Removed Successfully.",
                "Mi Account Bypass Completed.",
                "Factory Reset Completed.",
                "Backup Completed.",
                "std::vector<uint8_t> d(65536, 0);",
                "Executing FRP Partition Wipe Sequence",
            };

            string[] engineTokens =
            {
                "uint8_t unlockCmd[4]",
                "std::vector<uint8_t> dummy(65536, 0x00);",
                "Creating direct safe-vault calibration images",
                "start_lba = 0x00400000;",
                "Using MTK Standard fallback offset.",
            };

            var offenders = new List<string>();
            foreach (string token in coreTokens)
            {
                if (core.Contains(token, StringComparison.Ordinal))
                {
                    offenders.Add($"BSLabCore.cpp: {token}");
                }
            }

            foreach (string token in engineTokens)
            {
                if (engine.Contains(token, StringComparison.Ordinal))
                {
                    offenders.Add($"MtkServiceEngine.cpp: {token}");
                }
            }

            offenders.Should().BeEmpty(
                "MTK service operations must fail closed instead of faking success");
        }

        /// <summary>
        /// The MTK service/META UI must not report a completed wipe, restore or bypass
        /// that the native layer never confirmed, and AT+CFUN=1 must not count as a
        /// format acknowledgement.
        /// </summary>
        [Fact]
        public void No_Misleading_Mtk_Service_Status_In_Ui()
        {
            string uiDir = Path.Combine(RepoRoot(), UiProjectRelativePath);
            Directory.Exists(uiDir).Should().BeTrue($"UI project should exist at {uiDir}");

            string[] tokens =
            {
                "ARMED & ACTIVE (Exploit Engine Ready)",
                "Xiaomi Cloud / Mi Account Bypassed!",
                "Orange state verified",
                "Screen Locks & User Data cleared safely",
                "Sector erase command acknowledged for 0x",
                "new FileInfo(f).Length > 0) ok = true;",
                "restoreOk = resp.Contains(\"OK\");",
            };

            var offenders = Directory.EnumerateFiles(uiDir, "*.cs", SearchOption.AllDirectories)
                .Where(path => !IsBuildOutput(path))
                .SelectMany(path => tokens
                    .Where(token => File.ReadAllText(path).Contains(token, StringComparison.Ordinal))
                    .Select(token => $"{Path.GetRelativePath(RepoRoot(), path)}: {token}"))
                .OrderBy(entry => entry, StringComparer.OrdinalIgnoreCase)
                .ToList();

            offenders.Should().BeEmpty(
                "UI text must not claim a device result the native layer never verified");
        }

        /// <summary>
        /// Qualcomm destructive results used to be classified by scanning native log text
        /// for "[+]"/"[-]". Only the native return value is evidence, so the scraper must
        /// not come back.
        /// </summary>
        [Fact]
        public void No_Log_Substring_Status_In_Qc_Destructive_Service()
        {
            string service = File.ReadAllText(Path.Combine(
                RepoRoot(), "src", "ui", "BSLabTool.UI", "Services", "QcDestructiveService.cs"));

            service.Should().NotContain("ObserveNativeLog");
            service.Should().NotContain("lastNativeStatus");
            service.Should().NotContain("[+]");
            service.Should().NotContain("NAK");
        }

        /// <summary>
        /// The Samsung MTP/AT FRP flow may only claim a result after reading the
        /// provisioning flags back from the device.
        /// </summary>
        [Fact]
        public void Samsung_Frp_Flow_Requires_ReadBack_Before_Success()
        {
            string engine = File.ReadAllText(Path.Combine(
                RepoRoot(), "src", "ui", "BSLabTool.UI", "Core", "SamsungMtpAtEngine.cs"));

            engine.Should().NotContain("FRP RESET SUCCESSFUL");
            engine.Should().Contain("ConfirmSettingAsync");
            engine.Should().Contain("settings get secure");
            engine.Should().Contain("FRP reset INCOMPLETE");
        }

        /// <summary>
        /// A Qualcomm result is a controller ACK, never a verified device state, so the UI
        /// must not announce an erased FRP or a flashed partition as proven.
        /// </summary>
        [Fact]
        public void No_Misleading_Qc_Service_Status_In_Ui()
        {
            string ui = File.ReadAllText(Path.Combine(
                RepoRoot(), "src", "ui", "BSLabTool.UI", "MainWindow.xaml.cs"));

            string[] tokens =
            {
                "FRP Erased & Rebooted",
                "[SUCCESS] FRP Lock bypass commands executed",
                "Qualcomm Autopilot Succeeded",
                "FRP Reset Succeeded (100%)",
                "Partition Flashed Successfully",
            };

            foreach (string token in tokens)
            {
                ui.Should().NotContain(token, "Qualcomm results must be reported as an ACK, not as a verified device state");
            }
        }

        /// <summary>
        /// Huawei, Kirin and the MTK stream flasher only ever see a port write or a
        /// protocol ACK, never the resulting device state, so their log lines must not
        /// claim a successful injection, wipe or verified flash.
        /// </summary>
        [Fact]
        public void No_Unverified_Native_Success_Claims()
        {
            string nativeDir = Path.Combine(RepoRoot(), "src", "native", "BSLabCore", "src");

            (string File, string Token)[] claims =
            {
                ("HuaweiFastboot.cpp", "Device rebooted into normal Android OS without FRP lock."),
                ("HuaweiFastboot.cpp", "Wiped Successfully"),
                ("HuaweiFastboot.cpp", "Bypassed Successfully"),
                ("HuaweiPcuiEngine.cpp", "Device will enter Fastboot Rescue Mode."),
                ("KirinRescueEngine.cpp", "INJECTED SUCCESSFULLY"),
                ("KirinRescueEngine.cpp", "injected successfully"),
                ("MtkStreamFlasher.cpp", "dumped successfully"),
                ("MtkStreamFlasher.cpp", "flashed successfully"),
                ("MtkStreamFlasher.cpp", "formatted successfully"),
                ("MtkStreamFlasher.cpp", "Verified Successfully"),
                ("MtkStreamFlasher.cpp", "verified firmware partitions"),
                ("SamsungModemEngine.cpp", "Device Info Retrieved Successfully"),
                ("SamsungModemEngine.cpp", "Download Mode reboot signal dispatched"),
                ("SamsungModemEngine.cpp", "CSC successfully reprogrammed"),
                ("SamsungModemEngine.cpp", "Carrier features unlocked"),
                ("SamsungModemEngine.cpp", "Fallback CSC write successful"),
                ("SamsungOdinEngine.cpp", "Transferred & Flashed Successfully"),
                ("SamsungOdinEngine.cpp", "ODIN FLASHING COMPLETED SUCCESSFULLY"),
                ("SamsungOdinEngine.cpp", "verified & committed"),
                ("SamsungOdinEngine.cpp", "Odin3 Engine Dispatched Successfully"),
                ("SpdFdlEngine.cpp", "Executed Successfully"),
                ("SpdFdlEngine.cpp", "Erased Successfully"),
                ("SpdFdlEngine.cpp", "Written Successfully"),
                ("QcFirehose.cpp", "via Firehose successfully"),
                ("QcFirehose.cpp", "erased successfully"),
                ("QcFirehose.cpp", "Factory Reset complete!"),
                ("QcSahara.cpp", "Firehose Programmer Executing in RAM"),
            };

            var sources = claims
                .Select(claim => claim.File)
                .Distinct()
                .ToDictionary(file => file, file => File.ReadAllText(Path.Combine(nativeDir, file)));

            var offenders = claims
                .Where(claim => sources[claim.File].Contains(claim.Token, StringComparison.Ordinal))
                .Select(claim => $"{claim.File}: {claim.Token}")
                .ToList();

            offenders.Should().BeEmpty(
                "a port write or protocol ACK is not proof of the resulting device state");
        }

        /// <summary>
        /// A DA status pair is only successful when both bytes are 0x00, so the erase check
        /// must reject a partial status like {0x00, 0x01} instead of ANDing the bytes.
        /// </summary>
        [Fact]
        public void Mtk_Erase_Ack_Rejects_Any_NonZero_Status_Byte()
        {
            string source = File.ReadAllText(Path.Combine(
                RepoRoot(), "src", "native", "BSLabCore", "src", "MtkStreamFlasher.cpp"));

            source.Should().NotContain("ack[0] != 0 && ack[1] != 0");
            source.Should().Contain("ack[0] != 0 || ack[1] != 0");
        }

        /// <summary>
        /// Every protocol ACK pair must require both status bytes to be zero; a check that
        /// ANDs the two bytes lets a partial status such as {0x00, 0x01} through.
        /// </summary>
        [Fact]
        public void Native_Ack_Pairs_Require_Both_Status_Bytes_To_Be_Zero()
        {
            string da = File.ReadAllText(Path.Combine(
                RepoRoot(), "src", "native", "BSLabCore", "src", "DaParser.cpp"));

            da.Should().NotContain("ack[0] != 0 && ack[1] != 0");
            da.Should().NotContain("ack[0] != 0 && ack[0] != 0xD7");
            da.Should().Contain("ack[0] == 0x00 && ack[1] == 0x00");
            da.Should().Contain("ack[0] == 0 && ack[1] == 0");

            string mtk = File.ReadAllText(Path.Combine(
                RepoRoot(), "src", "native", "BSLabCore", "src", "MtkEngine.cpp"));

            mtk.Should().Contain("return status[0] == 0 && status[1] == 0;");
        }

        /// <summary>
        /// A genuine Firehose ACK contains rawmode="false", so a loose "false" match would
        /// turn success into failure; the value attribute has to be matched explicitly and
        /// the flash completion check must require an ACK instead of just any reply.
        /// </summary>
        [Fact]
        public void Firehose_Ack_Matching_Uses_The_Value_Attribute()
        {
            string source = File.ReadAllText(Path.Combine(
                RepoRoot(), "src", "native", "BSLabCore", "src", "QcFirehose.cpp"));

            source.Should().Contain("find(\"value=\\\"ACK\\\"\")");
            source.Should().Contain("find(\"value=\\\"NAK\\\"\")");
            source.Should().NotContain("find(\"false\")");
            source.Should().NotContain("find(\"true\")");
            source.Should().Contain("if (verdict != FirehoseVerdict::Ack)");
        }

        /// <summary>
        /// fastboot.exe prints its verdict with a timing suffix ("OKAY [  0.005s]"), so an
        /// exact equality check would reject every real success.
        /// </summary>
        [Fact]
        public void Fastboot_Okay_Matcher_Accepts_Timing_Suffix()
        {
            string source = File.ReadAllText(Path.Combine(
                RepoRoot(), "src", "native", "BSLabCore", "src", "HuaweiFastboot.cpp"));

            source.Should().Contain("line.compare(0, 4, \"OKAY\")");
            source.Should().NotContain("if (line == \"OKAY\") return true;");
        }

        /// <summary>
        /// A Diag reply is only evidence when the frame CRC matches, the command code is
        /// echoed and an NV reply names the item that was asked for; a short NV read must
        /// fail instead of being zero-padded into an invented value.
        /// </summary>
        [Fact]
        public void Diag_Requires_Crc_Echo_And_Item_Id_Before_Success()
        {
            string source = File.ReadAllText(Path.Combine(
                RepoRoot(), "src", "native", "BSLabCore", "src", "QcDiagQcnEngine.cpp"));

            source.Should().NotContain("still return body if command matches");
            source.Should().Contain("recvCrc != calcCrc");
            source.Should().Contain("Diag response does not echo command");
            source.Should().Contain("echoId != itemId");
            source.Should().NotContain("outData128.resize(128, 0)");
            source.Should().Contain("IMEI write was not confirmed by device read-back");
            source.Should().Contain("return (total > 0 && written == total);");
        }

        /// <summary>
        /// A QCN backup that could not read an NV item, or read nothing at all, must not be
        /// saved and reported as a backup.
        /// </summary>
        [Fact]
        public void Diag_Backup_Refuses_Unread_Items()
        {
            string source = File.ReadAllText(Path.Combine(
                RepoRoot(), "src", "native", "BSLabCore", "src", "QcDiagQcnEngine.cpp"));

            source.Should().Contain("could not be read; backup not written.");
            source.Should().Contain("No NV items were read; QCN file not written.");
            source.Should().NotContain("return (written > 0);");
        }

        /// <summary>
        /// super.img partitions are located by the liblp geometry and metadata tables. The
        /// old fixed 1 GiB windows produced real partition names over the wrong bytes, so
        /// they must stay gone and every table access must be range-checked.
        /// </summary>
        [Fact]
        public void Unpacker_Reads_Super_Lp_Metadata_Instead_Of_Guessing_Offsets()
        {
            string source = File.ReadAllText(Path.Combine(
                RepoRoot(), "src", "native", "BSLabCore", "src", "UniversalUnpackerEngine.cpp"));

            source.Should().NotContain("offset = 1048576");
            source.Should().NotContain("1073741824ULL");
            source.Should().NotContain("super_raw.img");
            source.Should().Contain("LP_GEOMETRY_MAGIC");
            source.Should().Contain("LP_HEADER_MAGIC");
            source.Should().Contain("tableFits(partitions, 52)");
            source.Should().Contain("Sha256(geometryForHash.data(), geometryForHash.size())");
            source.Should().Contain("Crc32(headerForHash.data(), headerForHash.size())");
            source.Should().Contain("Crc32(tables, tablesSize)");
            source.Should().Contain("blockDeviceCount != 1");
            source.Should().Contain("IsSafePartitionName(part.name)");
            source.Should().Contain("written != part.size");
            // A sparse super.img is expanded first, and the scratch raw image never survives.
            source.Should().Contain("SparseExpandedBytesAt");
            source.Should().Contain("_bslab_super_sparse_raw.img");
            source.Should().Contain("std::filesystem::remove(workingPath, ec);");
        }

        /// <summary>
        /// The UI's "Unpack Sparse" button must route super images to the liblp extractor instead
        /// of writing a single flat raw file.
        /// </summary>
        [Fact]
        public void Ui_Unpack_Sparse_Routes_Super_Images_To_The_Extractor()
        {
            string ui = File.ReadAllText(Path.Combine(
                RepoRoot(), "src", "ui", "BSLabTool.UI", "MainWindow.xaml.cs"));

            ui.Should().Contain("BSLab_Unpacker_IdentifyType(srcFile");
            ui.Should().Contain("BSLab_Unpacker_UnpackSuper(");
            ui.Should().Contain("_super_unpacked");
            ui.Should().Contain("isRawSuper");
        }

        /// <summary>
        /// Sparse expansion only succeeds for a real sparse header and only when the raw
        /// output holds the block count the header promised.
        /// </summary>
        [Fact]
        public void Unsparse_Verifies_Magic_And_Expanded_Size()
        {
            string source = File.ReadAllText(Path.Combine(
                RepoRoot(), "src", "native", "BSLabCore", "src", "UniversalUnpackerEngine.cpp"));

            source.Should().NotContain("// Not sparse, copy flat file");
            source.Should().Contain("actualSize != expectedSize");
            source.Should().Contain("truncated = true");
        }

        /// <summary>
        /// Payload and UPDATE.APP extraction must verify what was actually read and written;
        /// silently skipping an unopenable output is not a successful extraction.
        /// </summary>
        [Fact]
        public void Payload_And_Huawei_Extraction_Verify_Byte_Counts()
        {
            string source = File.ReadAllText(Path.Combine(
                RepoRoot(), "src", "native", "BSLabCore", "src", "UniversalUnpackerEngine.cpp"));

            source.Should().NotContain("if (!outF.is_open()) continue;");
            source.Should().Contain("f.gcount()) != op.data_length");
            source.Should().Contain("copied != e.size");
            source.Should().Contain("outFiles.clear();");
        }

        /// <summary>
        /// fastboot.exe reports "OKAY [ 0.005s]" / "FAILED (...)" per line, so the flash
        /// verdict has to come from the line prefix, not from any "okay" substring.
        /// </summary>
        [Fact]
        public void PartitionDoctor_Fastboot_Verdict_Is_Line_Based()
        {
            string source = File.ReadAllText(Path.Combine(
                RepoRoot(), "src", "native", "BSLabCore", "src", "PartitionDoctorEngine.cpp"));

            source.Should().NotContain("lowerOut.find(\"okay\")");
            source.Should().Contain("static bool FastbootOutputConfirmed");
            source.Should().Contain("if (upper.rfind(\"FAIL\", 0) == 0) return false;");
            source.Should().Contain("FastbootOutputConfirmed(rawOutput)");
        }

        /// <summary>
        /// An inspection that recognises no signature makes no health claim, and the report
        /// no longer asserts a zero-data-loss guarantee it never verified.
        /// </summary>
        [Fact]
        public void PartitionDoctor_Claims_No_Unverified_Health_Or_DataLoss_Guarantee()
        {
            string source = File.ReadAllText(Path.Combine(
                RepoRoot(), "src", "native", "BSLabCore", "src", "PartitionDoctorEngine.cpp"));

            source.Should().NotContain("zero_data_loss_guaranteed");
            source.Should().NotContain("UNKNOWN_OR_RAW");
            source.Should().Contain("UNVERIFIED_UNKNOWN");
            source.Should().Contain("INCONCLUSIVE");
        }

        /// <summary>
        /// When a PIT only yields names from a string scan, the entries must say so and carry
        /// no invented offsets or sizes.
        /// </summary>
        [Fact]
        public void Pit_Name_Scan_Entries_Are_Marked_Inferred()
        {
            string pit = File.ReadAllText(Path.Combine(
                RepoRoot(), "src", "native", "BSLabCore", "src", "SamsungPitReader.cpp"));

            pit.Should().Contain("entry.inferred = true;");
            pit.Should().Contain("\\\"inferred\\\"");
            pit.Should().NotContain("entry.block_start = idx * 0x8000");
            pit.Should().NotContain("0x10000; // 32MB default chunk");

            string odin = File.ReadAllText(Path.Combine(
                RepoRoot(), "src", "native", "BSLabCore", "src", "SamsungOdinEngine.cpp"));

            odin.Should().Contain("PIT geometry NOT verified");
        }

        private static bool IsBuildOutput(string path)
        {
            string normalized = path.Replace('\\', '/');
            return normalized.Contains("/bin/", StringComparison.OrdinalIgnoreCase) ||
                   normalized.Contains("/obj/", StringComparison.OrdinalIgnoreCase);
        }

        private static string Normalize(string value) =>
            value.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd();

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
    }
}
