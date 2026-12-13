using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BSLabTool.UI.Services
{
    /// <summary>Exit code + captured output of one process run.</summary>
    public readonly struct ProcessRunResult
    {
        public ProcessRunResult(int exitCode, string output, bool timedOut)
        {
            ExitCode = exitCode;
            Output = output;
            TimedOut = timedOut;
        }

        public int ExitCode { get; }
        public string Output { get; }
        public bool TimedOut { get; }
        public bool Success => !TimedOut && ExitCode == 0;

        /// <summary>First non-empty, non-separator line — what a log wants to show.</summary>
        public string FirstLine()
        {
            foreach (string raw in (Output ?? string.Empty).Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.All(c => c == '-' || c == '='))
                {
                    continue;
                }
                return line.Length > 180 ? line[..180] + "…" : line;
            }
            return "no output";
        }
    }

    /// <summary>
    /// Thin, honest process runner: no shell, no invented output. A timeout is reported
    /// as a timeout, and a failed start carries the real exception text.
    /// </summary>
    public static class ProcessRunner
    {
        public static async Task<ProcessRunResult> RunAsync(
            string fileName,
            string arguments,
            int timeoutMs,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var psi = new ProcessStartInfo(fileName, arguments)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };

                using var process = Process.Start(psi);
                if (process == null)
                {
                    return new ProcessRunResult(-1, "Failed to start " + fileName + ".", false);
                }

                Task<string> stdout = process.StandardOutput.ReadToEndAsync();
                Task<string> stderr = process.StandardError.ReadToEndAsync();

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(timeoutMs);

                try
                {
                    await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // The process may have exited between the timeout and this Kill, and a
                    // child that is already gone throws. Neither case changes the outcome,
                    // which is the -1 below, so the exception is not worth reporting.
                    try { process.Kill(entireProcessTree: true); } catch { }
                    bool userCancelled = cancellationToken.IsCancellationRequested;
                    return new ProcessRunResult(
                        -1,
                        userCancelled
                            ? "Cancelled by user."
                            : $"Timed out after {timeoutMs / 1000}s.",
                        !userCancelled);
                }

                string output = string.Join("\n", new[] { await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false) }
                    .Where(s => !string.IsNullOrWhiteSpace(s))).Trim();

                return new ProcessRunResult(process.ExitCode, output, false);
            }
            catch (Exception ex)
            {
                return new ProcessRunResult(-1, "Error: " + ex.Message, false);
            }
        }
    }
}
