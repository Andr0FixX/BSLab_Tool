using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace BSLabTool.UI.Services
{
    /// <summary>
    /// Context captured next to a result so a support engineer can reconstruct what happened.
    /// </summary>
    public sealed class OperationAuditContext
    {
        public string? Port { get; init; }
        public string? Mode { get; init; }
        public string? DeviceSerial { get; init; }
        public string? Chipset { get; init; }
        public string? Platform { get; init; }
    }

    public interface IOperationAuditLog
    {
        Task RecordAsync(OperationResult result, OperationAuditContext context, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Writes one JSON record per operation under logs/ops. Failures are swallowed on purpose:
    /// auditing must never break a repair, but the failure is traced for diagnostics.
    /// </summary>
    public sealed class FileOperationAuditLog : IOperationAuditLog
    {
        private readonly string _directory;

        public FileOperationAuditLog(string? directory = null)
        {
            _directory = string.IsNullOrWhiteSpace(directory)
                ? Path.Combine(AppPaths.BaseDirectory, @"logs\ops")
                : directory!;
        }

        public string DirectoryPath => _directory;

        public async Task RecordAsync(
            OperationResult result,
            OperationAuditContext context,
            CancellationToken cancellationToken = default)
        {
            if (result == null) return;

            try
            {
                Directory.CreateDirectory(_directory);

                string stamp = result.CompletedAtUtc.ToLocalTime().ToString("yyyyMMdd_HHmmss_fff");
                string safeName = MakeSafeFileToken(result.OperationName);
                string path = Path.Combine(_directory, $"{stamp}_{safeName}.json");

                var payload = new Dictionary<string, object?>
                {
                    ["operation"] = result.OperationName,
                    ["status"] = result.Status.ToString(),
                    ["code"] = result.Code,
                    ["message"] = result.Message,
                    ["durationMs"] = Math.Round(result.Duration.TotalMilliseconds, 1),
                    ["completedAtUtc"] = result.CompletedAtUtc,
                    ["port"] = context?.Port,
                    ["mode"] = context?.Mode,
                    ["deviceSerial"] = context?.DeviceSerial,
                    ["chipset"] = context?.Chipset,
                    ["platform"] = context?.Platform,
                    ["evidence"] = result.Evidence
                };

                string json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
                await File.WriteAllTextAsync(path, json, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Caller cancelled: do not fail the operation because of auditing.
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[OperationAuditLog] Failed to write audit record: {ex.Message}");
            }
        }

        private static string MakeSafeFileToken(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "operation";

            var sb = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
            }

            string token = sb.ToString().Trim('_');
            return token.Length == 0 ? "operation" : token;
        }
    }
}
