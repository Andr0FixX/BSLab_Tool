using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace BSLabTool.UI.Services
{
    /// <summary>One OEM driver package that DriverManager knows how to install.</summary>
    public sealed record DriverEntry(string Family, string DisplayName, string InfFileName);

    /// <summary>Honest result of one pnputil /add-driver run.</summary>
    public sealed record DriverInstallResult(
        string InfPath,
        int ExitCode,
        string Output,
        DriverInstallOutcome Outcome);

    /// <summary>
    /// Installs OEM driver packages with pnputil /add-driver &lt;inf&gt; /install.
    /// Every result carries the real exit code and the real pnputil output.
    /// </summary>
    public static class DriverManager
    {
        public static readonly DriverEntry HuaweiDriver =
            new DriverEntry("Huawei", "Huawei USB COM 1.0 (WHQL)", "huawei_usb_com.inf");

        /// <summary>Driver list shown by the Huawei module and the driver doctor.</summary>
        public static readonly IReadOnlyList<DriverEntry> Drivers = new[]
        {
            HuaweiDriver,
        };

        /// <summary>Finds the INF on disk under the shipped driver folder. Null when missing.</summary>
        public static string? ResolveInfPath(DriverEntry entry)
        {
            foreach (string root in DriverPackageLocator.Candidates())
            {
                string candidate = Path.Combine(root, entry.Family.ToLowerInvariant(), entry.InfFileName);
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }

        /// <summary>
        /// Runs pnputil /add-driver &lt;inf&gt; /install on one package, elevated when needed.
        /// Never reports success unless pnputil confirmed the package was added.
        /// </summary>
        public static async Task<DriverInstallResult> InstallDriverAsync(DriverEntry entry, CancellationToken token = default)
        {
            string? infPath = ResolveInfPath(entry);
            if (infPath == null)
            {
                const string missing = "INF not found under the shipped drivers folder.";
                return new DriverInstallResult(string.Empty, -1, missing,
                    DriverPackageInspector.InterpretAddDriver(entry.InfFileName, -1, missing));
            }

            string arguments = DriverPackageInspector.BuildAddDriverArguments(infPath, install: true);
            int exit;
            string output;

            if (ElevationHelper.IsElevated())
            {
                ProcessRunResult run = await ProcessRunner.RunAsync("pnputil.exe", arguments, 120_000, token).ConfigureAwait(false);
                exit = run.TimedOut ? -1 : run.ExitCode;
                output = run.Output;
            }
            else
            {
                string error = string.Empty;
                exit = await Task.Run(() => ElevationHelper.RunElevated("pnputil.exe", arguments, out error), token).ConfigureAwait(false);
                output = exit < 0
                    ? (string.IsNullOrEmpty(error) ? "elevated pnputil did not run" : error)
                    : "elevated pnputil exit " + exit;
            }

            DriverInstallOutcome outcome = DriverPackageInspector.InterpretAddDriver(entry.InfFileName, exit, output);
            return new DriverInstallResult(infPath, exit, output, outcome);
        }
    }
}
