using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;

namespace BSLabTool.UI.Services
{
    /// <summary>
    /// Elevation and UAC helpers. Everything here reports the real Windows answer:
    /// <see cref="IsElevated"/> comes from the process token, and a failed
    /// <see cref="TryStartElevated"/> carries the Win32 error instead of pretending
    /// the operation ran.
    /// </summary>
    public static class ElevationHelper
    {
        /// <summary>True when the current process token is a member of the Administrators role.</summary>
        public static bool IsElevated()
        {
            try
            {
                using WindowsIdentity identity = WindowsIdentity.GetCurrent();
                var principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Starts a process with the UAC prompt. Returns the process on success, or null
        /// with the real error text when the user cancels or Windows refuses (1223 = cancelled).
        /// </summary>
        public static Process? TryStartElevated(
            string fileName,
            string arguments,
            bool waitForExit,
            out string error,
            int waitTimeoutMs = 180_000)
        {
            error = string.Empty;
            try
            {
                var info = new ProcessStartInfo(fileName, arguments)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };

                Process process = Process.Start(info)!;
                if (process == null)
                {
                    error = "Process.Start returned null for " + fileName + ".";
                    return null;
                }

                if (!waitForExit)
                {
                    return process;
                }

                if (!process.WaitForExit(waitTimeoutMs))
                {
                    error = $"{Path.GetFileName(fileName)} did not finish within {waitTimeoutMs / 1000}s.";
                    return process;
                }

                return process;
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                error = "UAC prompt was cancelled. Nothing was installed.";
                return null;
            }
            catch (Exception ex)
            {
                error = "Elevation failed: " + ex.Message;
                return null;
            }
        }

        /// <summary>
        /// Runs a helper tool elevated and returns its exit code. -1 means the helper
        /// never ran (UAC cancelled), which is reported as a failure, not as success.
        /// </summary>
        public static int RunElevated(string fileName, string arguments, out string error, int timeoutMs = 180_000)
        {
            Process? process = TryStartElevated(fileName, arguments, waitForExit: true, out error, timeoutMs);
            if (process == null)
            {
                return -1;
            }

            try
            {
                return process.HasExited ? process.ExitCode : -1;
            }
            finally
            {
                process.Dispose();
            }
        }
    }
}
