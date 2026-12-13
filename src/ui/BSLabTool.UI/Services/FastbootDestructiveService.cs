using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace BSLabTool.UI.Services
{
    public enum FastbootOperationStatus
    {
        Success,
        Failed,
        Blocked,
        Unverified
    }

    public sealed class FastbootOperationResult
    {
        public FastbootOperationStatus Status { get; }
        public string Operation { get; }
        public string Message { get; }
        public IReadOnlyList<string> Outputs { get; }

        public bool IsSuccess => Status == FastbootOperationStatus.Success;

        public FastbootOperationResult(
            FastbootOperationStatus status,
            string operation,
            string message,
            IReadOnlyList<string>? outputs = null)
        {
            Status = status;
            Operation = operation;
            Message = message;
            Outputs = outputs ?? Array.Empty<string>();
        }
    }

    public sealed class FastbootPreflightResult
    {
        public bool DevicePresent { get; init; }
        public string Product { get; init; } = "";
        public string Unlocked { get; init; } = "";
        public string CurrentSlot { get; init; } = "";
        public IReadOnlyList<string> BlockingFindings { get; init; } = Array.Empty<string>();

        public bool BootloaderUnlocked =>
            FastbootOutputParser.IsUnlockedValue(Unlocked);

        public bool IsSafeToFlash =>
            DevicePresent && BootloaderUnlocked && BlockingFindings.Count == 0;
    }

    /// <summary>
    /// Single guarded entry point for destructive Fastboot operations. Every caller
    /// must pass a Fastboot command runner, so the service can run the same preflight,
    /// typed confirmation and result parsing regardless of which window started it.
    /// </summary>
    public static class FastbootDestructiveService
    {
        public static FastbootPreflightResult EvaluatePreflight(
            string devicesOutput,
            string productOutput,
            string unlockedOutput,
            string slotOutput,
            bool requireUnlocked = true)
        {
            var findings = new List<string>();

            bool devicePresent = FastbootOutputParser.IsDeviceListed(devicesOutput);
            string product = FastbootOutputParser.GetVarValue(productOutput, "product").Trim();
            string unlocked = FastbootOutputParser.GetVarValue(unlockedOutput, "unlocked").Trim();
            string slot = FastbootOutputParser.GetVarValue(slotOutput, "current-slot").Trim();

            if (!devicePresent)
            {
                findings.Add("No Fastboot device is listed.");
            }

            if (string.IsNullOrWhiteSpace(product))
            {
                findings.Add("Device product codename could not be read.");
            }

            if (requireUnlocked && string.IsNullOrWhiteSpace(unlocked))
            {
                findings.Add("Bootloader unlock state was not reported; refusing to flash.");
            }
            else if (requireUnlocked && !FastbootOutputParser.IsUnlockedValue(unlocked))
            {
                findings.Add($"Bootloader is locked (unlocked={unlocked}); destructive Fastboot operations are blocked.");
            }

            return new FastbootPreflightResult
            {
                DevicePresent = devicePresent,
                Product = product,
                Unlocked = unlocked,
                CurrentSlot = slot,
                BlockingFindings = findings
            };
        }

        public static async Task<FastbootPreflightResult> PreflightAsync(
            Func<string, Task<string>> runFastboot,
            bool requireUnlocked = true)
        {
            string devices = await runFastboot("devices");
            string product = await runFastboot("getvar product");
            string unlocked = await runFastboot("getvar unlocked");
            string slot = await runFastboot("getvar current-slot");

            return EvaluatePreflight(devices, product, unlocked, slot, requireUnlocked);
        }

        public static async Task<FastbootOperationResult> FlashPartitionAsync(
            string partitionName,
            string imagePath,
            Func<string, Task<string>> runFastboot,
            Action<string> log)
        {
            string operation = $"fastboot flash {partitionName}";

            if (string.IsNullOrWhiteSpace(partitionName))
                return Blocked(operation, "Partition name is empty.");

            if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
                return Blocked(operation, $"Image file was not found: {imagePath}");

            var preflight = await PreflightAsync(runFastboot, requireUnlocked: true);
            if (!preflight.IsSafeToFlash)
                return Blocked(operation, FormatPreflightBlock(preflight), log);

            if (!QcCriticalPartitionGuard.Guard(
                    $"flash partition '{partitionName}'",
                    partitionName,
                    log))
            {
                return Blocked(operation, "Flash cancelled by typed confirmation guard.");
            }

            string output = await runFastboot($"flash {partitionName} \"{imagePath}\"");
            return ParseSingle(operation, output, log);
        }

        public static async Task<FastbootOperationResult> ErasePartitionsAsync(
            IReadOnlyList<string> partitions,
            string confirmationWord,
            Func<string, Task<string>> runFastboot,
            Action<string> log)
        {
            string operation = $"fastboot erase {string.Join(", ", partitions)}";

            if (partitions == null || partitions.Count == 0)
                return Blocked(operation, "No partitions were supplied.");

            var preflight = await PreflightAsync(runFastboot, requireUnlocked: true);
            if (!preflight.IsSafeToFlash)
                return Blocked(operation, FormatPreflightBlock(preflight), log);

            if (!QcCriticalPartitionGuard.Guard(
                    $"erase partition(s) {string.Join(", ", partitions)}",
                    confirmationWord,
                    log))
            {
                return Blocked(operation, "Erase cancelled by typed confirmation guard.");
            }

            var outputs = new List<string>();
            bool allAccepted = true;

            foreach (string partition in partitions)
            {
                string output = await runFastboot($"erase {partition}");
                outputs.Add($"{partition}: {output.Trim()}");
                if (!FastbootOutputParser.IsCommandSuccessful(output))
                    allAccepted = false;
            }

            if (allAccepted)
            {
                log($"[+] {operation} completed; every erase command was accepted by Fastboot.");
                return new FastbootOperationResult(
                    FastbootOperationStatus.Success,
                    operation,
                    "Every erase command was accepted by Fastboot.",
                    outputs);
            }

            log($"[-] {operation} failed or was not accepted. Do not claim success.");
            return new FastbootOperationResult(
                FastbootOperationStatus.Failed,
                operation,
                "One or more erase commands failed or were not accepted.",
                outputs);
        }

        public static async Task<FastbootOperationResult> UnlockBootloaderAsync(
            Func<string, Task<string>> runFastboot,
            Action<string> log)
        {
            const string operation = "fastboot unlock bootloader";

            var preflight = await PreflightAsync(runFastboot, requireUnlocked: false);
            if (!preflight.DevicePresent)
                return Blocked(operation, FormatPreflightBlock(preflight), log);

            if (preflight.BootloaderUnlocked)
                return Blocked(operation, "Bootloader is already unlocked; no unlock command was sent.");

            if (!QcCriticalPartitionGuard.Guard(
                    "unlock bootloader (this normally wipes user data)",
                    "UNLOCK",
                    log))
            {
                return Blocked(operation, "Unlock cancelled by typed confirmation guard.");
            }

            var outputs = new List<string>();
            string output = await runFastboot("oem unlock");
            outputs.Add(output.Trim());
            if (FastbootOutputParser.IsCommandSuccessful(output))
                return ParseSingle(operation, output, log, outputs);

            log("[*] 'oem unlock' was not accepted; trying 'flashing unlock'.");
            string output2 = await runFastboot("flashing unlock");
            outputs.Add(output2.Trim());
            return ParseSingle(operation, output2, log, outputs);
        }

        private static FastbootOperationResult Blocked(
            string operation,
            string message,
            Action<string>? log = null)
        {
            log?.Invoke($"[-] {operation} blocked: {message}");
            return new FastbootOperationResult(FastbootOperationStatus.Blocked, operation, message);
        }

        private static string FormatPreflightBlock(FastbootPreflightResult preflight)
        {
            if (preflight.BlockingFindings.Count == 0)
                return "Preflight failed.";
            return string.Join(" ", preflight.BlockingFindings);
        }

        private static FastbootOperationResult ParseSingle(
            string operation,
            string output,
            Action<string> log,
            IReadOnlyList<string>? allOutputs = null)
        {
            var outputs = allOutputs ?? new[] { output.Trim() };

            if (FastbootOutputParser.IsCommandSuccessful(output))
            {
                log($"[+] {operation} completed and was accepted by Fastboot.");
                return new FastbootOperationResult(
                    FastbootOperationStatus.Success,
                    operation,
                    "Command accepted by Fastboot.",
                    outputs);
            }

            if (FastbootOutputParser.IsFlashFailureLine(output))
            {
                log($"[-] {operation} failed: {output.Trim()}");
                return new FastbootOperationResult(
                    FastbootOperationStatus.Failed,
                    operation,
                    "Fastboot reported a failure.",
                    outputs);
            }

            log($"[!] {operation} result is UNVERIFIED: {output.Trim()}");
            return new FastbootOperationResult(
                FastbootOperationStatus.Unverified,
                operation,
                "Fastboot output did not confirm completion.",
                outputs);
        }
    }
}
