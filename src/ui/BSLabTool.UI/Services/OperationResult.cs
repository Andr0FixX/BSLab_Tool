using System;
using System.Collections.Generic;
using System.Linq;

namespace BSLabTool.UI.Services
{
    /// <summary>
    /// Outcome of a hardware or file operation. Phase 0 honest-reporting contract:
    /// nothing may be reported as successful without evidence collected from the device
    /// or from the produced artifact.
    /// </summary>
    public enum OperationStatus
    {
        Succeeded = 0,
        Unverified = 1,
        Failed = 2,
        Unsupported = 3,
        Cancelled = 4
    }

    public sealed class OperationResult
    {
        private static readonly IReadOnlyDictionary<string, string> NoEvidence =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private OperationResult(
            string operationName,
            OperationStatus status,
            string code,
            string message,
            IReadOnlyDictionary<string, string> evidence,
            TimeSpan duration)
        {
            OperationName = operationName ?? string.Empty;
            Status = status;
            Code = code ?? string.Empty;
            Message = message ?? string.Empty;
            Evidence = evidence ?? NoEvidence;
            Duration = duration;
            CompletedAtUtc = DateTimeOffset.UtcNow;
        }

        public string OperationName { get; }
        public OperationStatus Status { get; }
        public string Code { get; }
        public string Message { get; }
        public IReadOnlyDictionary<string, string> Evidence { get; }
        public TimeSpan Duration { get; }
        public DateTimeOffset CompletedAtUtc { get; }

        public bool IsSuccess => Status == OperationStatus.Succeeded;

        /// <summary>
        /// Builds the evidence dictionary used by the success/unverified factories.
        /// </summary>
        public static IReadOnlyDictionary<string, string> EvidenceOf(params (string Key, string Value)[] entries)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (entries != null)
            {
                foreach (var (key, value) in entries)
                {
                    if (string.IsNullOrWhiteSpace(key)) continue;
                    map[key.Trim()] = value ?? string.Empty;
                }
            }
            return map;
        }

        /// <summary>
        /// Only legal way to report success. A success without at least one evidence
        /// entry is a defect by contract, so the factory rejects it.
        /// </summary>
        public static OperationResult Succeeded(
            string operationName,
            string code,
            string message,
            IReadOnlyDictionary<string, string> evidence,
            TimeSpan duration = default)
        {
            if (evidence == null || evidence.Count == 0)
            {
                throw new ArgumentException(
                    "A success result requires at least one piece of device/artifact evidence.",
                    nameof(evidence));
            }

            return new OperationResult(operationName, OperationStatus.Succeeded, code, message, evidence, duration);
        }

        public static OperationResult Succeeded(
            string operationName,
            string code,
            string message,
            params (string Key, string Value)[] evidence)
        {
            return Succeeded(operationName, code, message, EvidenceOf(evidence));
        }

        /// <summary>
        /// Command was sent / file was produced but the final state could not be verified.
        /// </summary>
        public static OperationResult Unverified(
            string operationName,
            string code,
            string message,
            IReadOnlyDictionary<string, string>? evidence = null,
            TimeSpan duration = default)
        {
            return new OperationResult(operationName, OperationStatus.Unverified, code, message, evidence ?? NoEvidence, duration);
        }

        public static OperationResult Failed(
            string operationName,
            string code,
            string message,
            IReadOnlyDictionary<string, string>? evidence = null,
            TimeSpan duration = default)
        {
            return new OperationResult(operationName, OperationStatus.Failed, code, message, evidence ?? NoEvidence, duration);
        }

        public static OperationResult Unsupported(
            string operationName,
            string message,
            string code = "UNSUPPORTED",
            TimeSpan duration = default)
        {
            return new OperationResult(operationName, OperationStatus.Unsupported, code, message, NoEvidence, duration);
        }

        public static OperationResult Cancelled(
            string operationName,
            string message,
            string code = "CANCELLED",
            TimeSpan duration = default)
        {
            return new OperationResult(operationName, OperationStatus.Cancelled, code, message, NoEvidence, duration);
        }

        public OperationResult WithDuration(TimeSpan duration)
        {
            return new OperationResult(OperationName, Status, Code, Message, Evidence, duration);
        }

        /// <summary>
        /// Single-line log rendering. The status token is fixed so support logs can be parsed.
        /// </summary>
        public string ToLogLine()
        {
            string marker = Status switch
            {
                OperationStatus.Succeeded => "[OK]",
                OperationStatus.Unverified => "[UNVERIFIED]",
                OperationStatus.Failed => "[FAILED]",
                OperationStatus.Unsupported => "[UNSUPPORTED]",
                _ => "[CANCELLED]"
            };

            string evidence = Evidence.Count == 0
                ? "evidence=none"
                : "evidence=" + string.Join(", ", Evidence.Select(kv => $"{kv.Key}:{kv.Value}"));

            return $"{marker} {OperationName} ({Code}) {Message} | {evidence} | {Duration.TotalMilliseconds:F0} ms";
        }

        public override string ToString() => ToLogLine();
    }
}
