using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace BSLabTool.UI.Services
{
    /// <summary>
    /// Runs one hardware/file operation with a timeout, cancellation and an audit record.
    /// Every button that touches a device should go through this runner so a failure can
    /// never be rendered as a success by accident (exceptions become Failed results).
    /// </summary>
    public sealed class HardwareOpRunner
    {
        private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(5);

        private readonly IOperationAuditLog _audit;

        public HardwareOpRunner(IOperationAuditLog? audit = null)
        {
            _audit = audit ?? new FileOperationAuditLog();
        }

        public async Task<OperationResult> RunAsync(
            string operationName,
            Func<CancellationToken, Task<OperationResult>> work,
            TimeSpan? timeout = null,
            string? port = null,
            string? mode = null,
            CancellationToken externalToken = default)
        {
            if (work == null) throw new ArgumentNullException(nameof(work));

            string name = string.IsNullOrWhiteSpace(operationName) ? "UnnamedOperation" : operationName.Trim();
            TimeSpan effectiveTimeout = timeout is { TotalMilliseconds: > 0 } ? timeout.Value : DefaultTimeout;

            using var timeoutCts = new CancellationTokenSource(effectiveTimeout);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(externalToken, timeoutCts.Token);

            var stopwatch = Stopwatch.StartNew();
            OperationResult result;

            try
            {
                OperationResult? produced = await work(linkedCts.Token).ConfigureAwait(false);
                result = produced ?? OperationResult.Failed(
                    name,
                    "NULL_RESULT",
                    "The operation returned no result; nothing can be verified.");
            }
            catch (OperationCanceledException)
            {
                result = externalToken.IsCancellationRequested
                    ? OperationResult.Cancelled(name, "Operation cancelled by the technician.")
                    : OperationResult.Failed(
                        name,
                        "TIMEOUT",
                        $"Operation did not finish within {effectiveTimeout.TotalSeconds:F0}s.");
            }
            catch (Exception ex)
            {
                result = OperationResult.Failed(
                    name,
                    "EXCEPTION",
                    $"{ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                stopwatch.Stop();
            }

            result = result.WithDuration(stopwatch.Elapsed);

            await _audit.RecordAsync(
                result,
                new OperationAuditContext { Port = port, Mode = mode }).ConfigureAwait(false);

            return result;
        }

        /// <summary>
        /// Convenience wrapper for purely synchronous helpers.
        /// </summary>
        public Task<OperationResult> RunAsync(
            string operationName,
            Func<OperationResult> work,
            TimeSpan? timeout = null,
            string? port = null,
            string? mode = null,
            CancellationToken externalToken = default)
        {
            if (work == null) throw new ArgumentNullException(nameof(work));

            return RunAsync(
                operationName,
                _ => Task.Run(work, externalToken),
                timeout,
                port,
                mode,
                externalToken);
        }
    }
}
