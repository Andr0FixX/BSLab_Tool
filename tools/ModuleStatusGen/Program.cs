using System;
using System.IO;
using System.Text;
using BSLabTool.UI.Services;

namespace BSLab.ModuleStatusGen
{
    /// <summary>
    /// Writes (or verifies) the README "Verified Module Status" block from FeatureGate.
    /// Usage:
    ///   dotnet run --project tools/ModuleStatusGen            # regenerate README block
    ///   dotnet run --project tools/ModuleStatusGen -- --check # exit 1 when README is stale
    /// </summary>
    internal static class Program
    {
        private const string SolutionFile = "BSLabTool.sln";
        private const string ReadmeFile = "README.md";

        private static int Main(string[] args)
        {
            bool checkOnly = Array.Exists(args, a => string.Equals(a, "--check", StringComparison.OrdinalIgnoreCase));

            string? root = FindRepositoryRoot();
            if (root == null)
            {
                Console.Error.WriteLine($"[X] Could not locate {SolutionFile} above '{Directory.GetCurrentDirectory()}'.");
                return 2;
            }

            string readmePath = Path.Combine(root, ReadmeFile);
            if (!File.Exists(readmePath))
            {
                Console.Error.WriteLine($"[X] README not found: {readmePath}");
                return 2;
            }

            string current = File.ReadAllText(readmePath);
            string newLine = current.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

            if (!ModuleStatusReport.TryApply(current, out string updated, newLine))
            {
                Console.Error.WriteLine(
                    "[X] Could not update README: it needs the generated markers, or the " +
                    $"'{ModuleStatusReport.InsertBeforeHeading}' heading to insert before.");
                return 2;
            }

            if (string.Equals(Normalize(current), Normalize(updated), StringComparison.Ordinal))
            {
                Console.WriteLine("[+] README module status is up to date.");
                return 0;
            }

            if (checkOnly)
            {
                Console.Error.WriteLine(
                    "[X] README module status is stale. Run without --check to regenerate:\n" +
                    "    dotnet run --project tools/ModuleStatusGen");
                return 1;
            }

            File.WriteAllText(readmePath, updated, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            Console.WriteLine($"[+] Updated {readmePath}");
            return 0;
        }

        private static string Normalize(string value) =>
            value.Replace("\r\n", "\n").Replace('\r', '\n');

        private static string? FindRepositoryRoot()
        {
            var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, SolutionFile))) return dir.FullName;
                dir = dir.Parent;
            }

            return null;
        }
    }
}
