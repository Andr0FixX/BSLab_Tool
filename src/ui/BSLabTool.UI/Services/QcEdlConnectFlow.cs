using System;
using System.IO;

namespace BSLabTool.UI.Services
{
    internal readonly record struct QcEdlConnectResult(bool Ok, string UsedPath);

    /// <summary>
    /// Two-phase Qualcomm EDL connect. Phase 1 reads the real Sahara HW_ID / OEM_ID /
    /// PK_HASH. Phase 2 uploads the Firehose programmer, either matched to those IDs
    /// or chosen by the user in manual mode. No generic programmer fallback is used.
    /// Native calls are injected so tests can run the flow without a device.
    /// </summary>
    internal static class QcEdlConnectFlow
    {
        internal sealed class Ops
        {
            public required Func<string, (bool ok, uint hwId, uint oemId, uint modelId, string pkHash)> SaharaConnect { get; init; }
            public required Func<string, string, string, string, string?, (bool ok, string path, string reason)> ResolveProgrammer { get; init; }
            public required Func<string, bool> BootFirehose { get; init; }
            public required Action CloseSession { get; init; }
            public required Func<string, string> FullPathOf { get; init; }
            public required Func<string, bool> IsLoaderFile { get; init; }
            public required Func<string, bool> FileExists { get; init; }
        }

        internal static QcEdlConnectResult Connect(
            string port,
            string? manualProgrammer,
            bool allowManual,
            Action<string> log,
            Ops ops)
        {
            bool saharaOk;
            uint hwId = 0, oemId = 0, modelId = 0;
            string pkHash = string.Empty;
            try
            {
                (saharaOk, hwId, oemId, modelId, pkHash) = ops.SaharaConnect(port);
            }
            catch (Exception ex)
            {
                log($"[-] EDL Sahara connect threw: {ex.Message}");
                return new QcEdlConnectResult(false, string.Empty);
            }

            if (!saharaOk)
            {
                log($"[-] Sahara connect failed on {port}. Nothing was uploaded.");
                return new QcEdlConnectResult(false, string.Empty);
            }

            string hw8 = $"{hwId:X8}";
            string oem4 = $"{oemId & 0xFFFF:X4}";
            string model4 = $"{modelId & 0xFFFF:X4}";
            string hwHex = $"0x{hw8}{oem4}{model4}";
            string oemHex = $"0x{oem4}";
            string modelHex = $"0x{model4}";
            log($"[EDL] Sahara chip ID: HW_ID={hwHex} (MSM_ID=0x{hw8} OEM_ID={oemHex} MODEL_ID={modelHex}) PK_HASH={(string.IsNullOrWhiteSpace(pkHash) ? "unknown" : pkHash)}");

            string progPath;
            if (allowManual && !string.IsNullOrWhiteSpace(manualProgrammer))
            {
                string manualFull = ops.FullPathOf(manualProgrammer);
                if (!ops.IsLoaderFile(manualFull) || !ops.FileExists(manualFull))
                {
                    log($"[-] [EDL] Manual programmer is not a valid Qualcomm Firehose file or is missing: {manualProgrammer}. Nothing was uploaded.");
                    CloseQuietly(ops, log);
                    return new QcEdlConnectResult(false, string.Empty);
                }
                progPath = manualFull;
                log($"[EDL] Manual programmer selected; Sahara ID match skipped by user choice: {Path.GetFileName(progPath)}");
            }
            else
            {
                bool matched;
                string reason;
                try
                {
                    (matched, progPath, reason) = ops.ResolveProgrammer(hw8, oemHex, modelHex, pkHash, null);
                }
                catch (Exception ex)
                {
                    log($"[-] [EDL] Programmer match threw: {ex.Message}");
                    CloseQuietly(ops, log);
                    return new QcEdlConnectResult(false, string.Empty);
                }

                if (!matched || string.IsNullOrWhiteSpace(progPath))
                {
                    log(string.IsNullOrWhiteSpace(reason)
                        ? $"[EDL] No programmer for HW_ID={hwHex}. Cannot proceed."
                        : reason);
                    log("[-] No matching Firehose programmer. Nothing was uploaded.");
                    CloseQuietly(ops, log);
                    return new QcEdlConnectResult(false, string.Empty);
                }

                if (!ops.FileExists(progPath))
                {
                    log($"[-] Matched programmer file is missing on disk: {progPath}. Nothing was uploaded.");
                    CloseQuietly(ops, log);
                    return new QcEdlConnectResult(false, string.Empty);
                }

                log($"[EDL] Programmer matched to Sahara HW_ID={hwHex}: {Path.GetFileName(progPath)}");
            }

            bool bootOk;
            try
            {
                bootOk = ops.BootFirehose(progPath);
            }
            catch (Exception ex)
            {
                log($"[-] Firehose boot threw: {ex.Message}");
                return new QcEdlConnectResult(false, string.Empty);
            }

            if (!bootOk)
            {
                log($"[-] Firehose boot/config failed on {port} with {Path.GetFileName(progPath)}.");
                return new QcEdlConnectResult(false, progPath);
            }

            return new QcEdlConnectResult(true, progPath);
        }

        private static void CloseQuietly(Ops ops, Action<string> log)
        {
            try
            {
                ops.CloseSession();
            }
            catch (Exception ex)
            {
                log($"[!] EDL session close threw: {ex.Message}");
            }
        }
    }
}
