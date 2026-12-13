using System;
using System.Threading.Tasks;
using BSLabTool.UI.Native;

namespace BSLabTool.UI.Services
{
    public enum QcOperationStatus
    {
        Success,
        Failed,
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
                try
                {
                    bool ok = nativeOperation();
                    return MapNativeResult(ok, operationName);
                }
                catch (Exception ex)
                {
                    return MapNativeResult(false, operationName, ex);
                }
            });
        }

        internal static QcOperationResult MapNativeResult(
            bool ok,
            string operationName,
            Exception? exception = null)
        {
            // The native return value is the only evidence. True means the controller
            // acknowledged the command; false means it did not. Log text is never parsed
            // for status: a cheerful log line that admits there was no read-back is not proof.
            if (exception != null)
            {
                return new QcOperationResult(
                    QcOperationStatus.Failed,
                    operationName,
                    exception.Message,
                    exception);
            }

            if (ok)
                return new QcOperationResult(QcOperationStatus.Success, operationName);

            return new QcOperationResult(
                QcOperationStatus.Failed,
                operationName,
                "Native operation reported no ACK from the device.");
        }
    }
}
