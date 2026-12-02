using System;
using System.Threading;
using System.Threading.Tasks;
using BSLabTool.UI.Native;

namespace BSLabTool.UI.Services
{
    public enum QcOperationStatus
    {
        Success,
        Failed,
        Unverified,
        Cancelled
    }

    public enum QcDestructiveOperation
    {
        FlashPartition,
        ErasePartition,
        ResetFrp,
        FactoryReset
    }

    public sealed class QcOperationResult
    {
        public QcOperationStatus Status { get; }
        public string Operation { get; }
        public string? Message { get; }
        public Exception? Exception { get; }

        public bool IsSuccess => Status == QcOperationStatus.Success;

        public QcOperationResult(
            QcOperationStatus status,
            string operation,
            string? message = null,
            Exception? exception = null)
        {
            Status = status;
            Operation = operation;
            Message = message;
            Exception = exception;
        }
    }

    public sealed class QcDestructiveAuthorization
    {
        internal QcDestructiveAuthorization(QcDestructiveOperation operation)
        {
            Operation = operation;
        }

        internal QcDestructiveOperation Operation { get; }
    }

    public static class QcDestructiveService
    {
        private static readonly AsyncLocal<string?> _lastNativeStatus = new();

        internal static void ObserveNativeLog(string message)
        {
            if (message.Contains("[UNVERIFIED]", StringComparison.Ordinal))
                _lastNativeStatus.Value = "UNVERIFIED";
            else if (message.Contains("[-]", StringComparison.Ordinal) || message.Contains("NAK", StringComparison.Ordinal))
                _lastNativeStatus.Value = "FAILED";
            else if (message.Contains("[+]", StringComparison.Ordinal))
                _lastNativeStatus.Value = "SUCCESS";
        }

        public static QcDestructiveAuthorization? AuthorizeOperation(
            QcDestructiveOperation operation,
            string operationName,
            string confirmationWord,
            Action<string> log)
        {
            return QcCriticalPartitionGuard.Guard(operationName, confirmationWord, log)
                ? new QcDestructiveAuthorization(operation)
                : null;
        }

        public static QcDestructiveAuthorization? AuthorizePartition(
            QcDestructiveOperation operation,
            string partitionName,
            string action,
            Action<string> log)
        {
            if (QcCriticalPartitionGuard.Confirm(partitionName, action))
                return new QcDestructiveAuthorization(operation);

            log($"[*] {action} cancelled by critical partition guard for '{partitionName}'.");
            return null;
        }

        public static Task<QcOperationResult> ResetFrpAsync(
            QcDestructiveAuthorization authorization,
            string port,
            BSLabProgressCallback progress,
            bool rebootOnSuccess = false)
        {
            return ExecuteAsync(
                authorization,
                QcDestructiveOperation.ResetFrp,
                "Qualcomm FRP reset",
                () =>
                {
                    bool ok = BSLabBridge.BSLab_QC_ResetFRP(port, progress);
                    if (ok && rebootOnSuccess)
                        BSLabBridge.BSLab_QC_Reboot(port);
                    return ok;
                });
        }

        public static Task<QcOperationResult> FactoryResetAsync(
            QcDestructiveAuthorization authorization,
            string port,
            bool wipeFrp,
            BSLabProgressCallback progress,
            bool rebootOnSuccess = false)
        {
            return ExecuteAsync(
                authorization,
                QcDestructiveOperation.FactoryReset,
                "Qualcomm factory reset",
                () =>
                {
                    bool ok = BSLabBridge.BSLab_QC_FactoryReset(port, wipeFrp, progress);
                    if (ok && rebootOnSuccess)
                        BSLabBridge.BSLab_QC_Reboot(port);
                    return ok;
                });
        }

        public static Task<QcOperationResult> FlashPartitionAsync(
            QcDestructiveAuthorization authorization,
            string port,
            string partitionName,
            ulong startLba,
            ulong sectorCount,
            string imagePath,
            BSLabProgressCallback progress)
        {
            return ExecuteAsync(
                authorization,
                QcDestructiveOperation.FlashPartition,
                $"flash '{partitionName}'",
                () => BSLabBridge.BSLab_QC_FlashPartition(
                    port,
                    partitionName,
                    startLba,
                    sectorCount,
                    imagePath,
                    progress));
        }

        public static Task<QcOperationResult> ErasePartitionAsync(
            QcDestructiveAuthorization authorization,
            string port,
            string partitionName,
            ulong startLba,
            ulong sectorCount,
            BSLabProgressCallback progress)
        {
            return ExecuteAsync(
                authorization,
                QcDestructiveOperation.ErasePartition,
                $"erase '{partitionName}'",
                () => BSLabBridge.BSLab_QC_ErasePartition(
                    port,
                    partitionName,
                    startLba,
                    sectorCount,
                    progress));
        }

        private static async Task<QcOperationResult> ExecuteAsync(
            QcDestructiveAuthorization authorization,
            QcDestructiveOperation expectedOperation,
            string operationName,
            Func<bool> nativeOperation)
        {
            if (authorization == null)
                throw new ArgumentNullException(nameof(authorization));
            if (authorization.Operation != expectedOperation)
                throw new ArgumentException("Authorization does not match the requested destructive operation.", nameof(authorization));

            return await Task.Run(() =>
            {
                _lastNativeStatus.Value = null;

                try
                {
                    bool ok = nativeOperation();
                    return MapNativeResult(ok, _lastNativeStatus.Value, operationName);
                }
                catch (Exception ex)
                {
                    return MapNativeResult(false, _lastNativeStatus.Value, operationName, ex);
                }
            });
        }

        internal static QcOperationResult MapNativeResult(
            bool ok,
            string? lastNativeStatus,
            string operationName,
            Exception? exception = null)
        {
            // A true native return must not override an explicit failure or
            // ambiguous completion captured from the native log stream.
            if (lastNativeStatus == "UNVERIFIED")
            {
                return new QcOperationResult(
                    QcOperationStatus.Unverified,
                    operationName,
                    "Command was sent, but device completion was ambiguous.");
            }

            if (lastNativeStatus == "FAILED")
            {
                return new QcOperationResult(
                    QcOperationStatus.Failed,
                    operationName,
                    exception?.Message ?? "Native operation logged a failure.",
                    exception);
            }

            if (ok)
                return new QcOperationResult(QcOperationStatus.Success, operationName);

            return new QcOperationResult(
                QcOperationStatus.Failed,
                operationName,
                exception?.Message ?? "Native operation reported failure.",
                exception);
        }
    }
}
